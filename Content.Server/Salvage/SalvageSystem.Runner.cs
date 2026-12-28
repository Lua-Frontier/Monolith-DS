using System.Numerics;
using Content.Server.GameTicking;
using Content.Server.Salvage.Expeditions;
using Content.Server.Salvage.Expeditions.Structure;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Shared.Chat;
using Content.Shared.Mobs.Components;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Map;
using Content.Shared.Shuttles.Components;
using Content.Shared.Localizations;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Utility;
// SCM-start
using Content.Server._NF.Salvage;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared.Parallax.Biomes;
using Content.Shared._WG.LandingGuide;
using Content.Server.Body.Components;
using Content.Shared.Mobs;
using Content.Shared.Shuttles.Systems;
// SCM-end
using Content.Server._SCM.Salvage; // SCM
using Content.Server._SCM.Maps; // SCM

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    /*
     * Handles actively running a salvage expedition.
     */

    [Dependency] private GameTicker _gameTicker = default!;
    [Dependency] private WGLandingSurveySystem _landingSurvey = default!; // SCM
    [Dependency] private ExpeditionHudSystem _expeditionHud = default!; // SCM
    [Dependency] private GradualMapDeletionSystem _gradualMapDeletion = default!; // SCM
    private void InitializeRunner()
    {
        SubscribeLocalEvent<FTLRequestEvent>(OnFTLRequest);
        SubscribeLocalEvent<FTLStartedEvent>(OnFTLStarted);
        SubscribeLocalEvent<FTLCompletedEvent>(OnFTLCompleted);
        SubscribeLocalEvent<ConsoleFTLAttemptEvent>(OnConsoleFTLAttempt);
        // SCM-start
        SubscribeLocalEvent<ShuttleComponent, EntParentChangedMessage>(OnExpeditionGridMoved);
        SubscribeLocalEvent<CEZTransitMapComponent, EntityTerminatingEvent>(OnExpeditionTransitShutdown);
        SubscribeLocalEvent<FTLComponent, ComponentRemove>(OnExpeditionFlightRemoved);
        SubscribeLocalEvent<MobStateChangedEvent>(OnExpeditionMobStateChanged);
        SubscribeLocalEvent<MobStateComponent, BeingGibbedEvent>(OnExpeditionMobGibbed);
        // SCM-end
    }

    // SCM-start
    private EntityUid? ExpeditionSurface(EntityUid? map)
    {
        if (TryComp<SalvageExpeditionAirspaceComponent>(map, out var air))
            return air.Surface;
        if (TryComp<CEZTransitMapComponent>(map, out var transit))
            return transit.LowerMap;
        return map;
    }

    private void OnExpeditionGridMoved(Entity<ShuttleComponent> grid, ref EntParentChangedMessage args)
    {
        if (args.OldParent is { } old && TryComp<SalvageExpeditionComponent>(old, out var previous) &&
            previous.Shuttle == grid.Owner && previous.CoveredGround.Count != 0 &&
            !previous.Closing && !TerminatingOrDeleted(old) && TryComp<MapGridComponent>(old, out var terrain))
        {
            // Restore the surface before the crew can walk into the vacated footprint.
            RestoreExpeditionGround((old, terrain), previous);
        }

        if (args.Transform.MapUid is { } ground && TryComp<SalvageExpeditionComponent>(ground, out var landed) &&
            landed.Shuttle == grid.Owner && landed.Airspace != null && !landed.Closing &&
            TryComp<BiomeComponent>(ground, out var biome) && TryComp<MapGridComponent>(ground, out var surfaceGrid) &&
            TryComp<MapGridComponent>(grid.Owner, out var hull))
            PrepareExpeditionLanding((grid.Owner, hull), (ground, surfaceGrid), biome, landed);

        if (Transform(grid).MapUid is not { } map || !TryComp<CEZTransitMapComponent>(map, out var transit) ||
            transit.LowerMap is not { } surface || !TryComp<SalvageExpeditionComponent>(surface, out var expedition) ||
            expedition.Closing || expedition.Airspace == null || expedition.Airspace != transit.UpperMap ||
            !expedition.TransitMaps.Add(map))
            return;

        _expeditionHud.PublishLayer(surface, map);
        if (expedition.Stream != null && expedition.EndTime > _timing.CurTime)
            PlayExpeditionSong(map, expedition, expedition.SongLength - (expedition.EndTime - _timing.CurTime));
    }

    private void RestoreExpeditionGround(Entity<MapGridComponent> ground, SalvageExpeditionComponent expedition)
    {
        var changes = new List<(Vector2i, Tile)>(expedition.CoveredGround.Count);
        foreach (var (index, original) in expedition.CoveredGround)
        {
            if (!_mapSystem.TryGetTile(ground.Comp, index, out var current) || current.IsEmpty)
                changes.Add((index, original));
        }

        _mapSystem.SetTiles(ground, ground.Comp, changes);
        expedition.CoveredGround.Clear();
    }

    private void PrepareExpeditionLanding(Entity<MapGridComponent> hull, Entity<MapGridComponent> ground,
        BiomeComponent biome, SalvageExpeditionComponent expedition)
    {
        var xform = Transform(hull);
        expedition.LandingPosition = xform.LocalPosition;
        expedition.LandingRotation = xform.LocalRotation;
        expedition.LandingMoving = false;
        var footprint = new HashSet<Vector2i>();
        _landingSurvey.GetFootprint(hull, ground, footprint);
        var clear = new HashSet<Vector2i>();
        foreach (var index in footprint)
        {
            for (var x = -1; x <= 1; x++)
            for (var y = -1; y <= 1; y++)
                clear.Add(index + new Vector2i(x, y));
        }

        // Keep the biome loader and pending markers off the deck and its one-tile border.
        var changes = new List<(Vector2i, Tile)>();
        foreach (var index in clear)
        {
            var exists = _mapSystem.TryGetTile(ground.Comp, index, out var current) && !current.IsEmpty;
            if (exists)
            {
                var anchored = _mapSystem.GetAnchoredEntities(ground, ground.Comp, index);
                while (anchored.MoveNext(out var uid))
                {
                    if (!HasComp<FTLSmashImmuneComponent>(uid.Value) &&
                        _biome.WgIsBiomeSpawned((ground.Owner, biome), uid.Value, index))
                        QueueDel(uid.Value);
                }
            }

            if (!exists && _biome.WgIsPinned((ground.Owner, biome), index))
                continue;

            if (!_biome.TryGetBiomeTile(ground, ground.Comp, index, out var tile))
                continue;

            if (footprint.Contains(index))
            {
                expedition.CoveredGround.Add(index, tile.Value);
                if (exists)
                    changes.Add((index, Tile.Empty));
            }
            else if (!exists)
                changes.Add((index, tile.Value));
        }

        _biome.WgPinTiles((ground.Owner, biome), clear);
        _mapSystem.SetTiles(ground, ground.Comp, changes);
    }

    // Reveal the old surface as soon as the hull skids. Only cut out a new footprint once it settles.
    private void UpdateExpeditionLanding(EntityUid surface, SalvageExpeditionComponent expedition)
    {
        if (expedition.CoveredGround.Count == 0 && !expedition.LandingMoving)
            return;

        var ship = expedition.Shuttle;
        var landed = _xformQuery.TryComp(ship, out var xform) && xform.MapUid == surface;
        if (landed && expedition.LandingPosition == xform!.LocalPosition &&
            expedition.LandingRotation == xform.LocalRotation)
        {
            if (expedition.LandingMoving && _gridQuery.TryComp(ship, out var hull) &&
                _gridQuery.TryComp(surface, out var ground) && TryComp<BiomeComponent>(surface, out var biome))
                PrepareExpeditionLanding((ship, hull), (surface, ground), biome, expedition);
            return;
        }

        if (expedition.CoveredGround.Count != 0 && _gridQuery.TryComp(surface, out var terrain))
            RestoreExpeditionGround((surface, terrain), expedition);

        expedition.LandingMoving = landed;
        if (landed)
        {
            expedition.LandingPosition = xform!.LocalPosition;
            expedition.LandingRotation = xform.LocalRotation;
        }
    }

    private void OnExpeditionTransitShutdown(Entity<CEZTransitMapComponent> transit, ref EntityTerminatingEvent args)
    {
        if (transit.Comp.LowerMap is not { } surface || !TryComp<SalvageExpeditionComponent>(surface, out var expedition))
            return;

        // A normal transit is empty by now. External deletion can still have the crew aboard.
        if (_xformQuery.TryComp(expedition.Shuttle, out var hull) && hull.MapUid == transit.Owner)
        {
            RescueExpeditionShuttle(surface, expedition, transit.Owner);
            OnExpeditionLayerLost(surface, transit.Owner);
        }
        expedition.TransitMaps.Remove(transit.Owner);
    }

    private void OnConsoleFTLAttempt(ref ConsoleFTLAttemptEvent ev)
    {
        if (!TryComp(ev.Uid, out TransformComponent? xform) || !_shuttle.IsExpeditionMap(xform.MapUid))
            return;

        ev.Cancelled = true;
        ev.Reason = Loc.GetString("shuttle-console-in-expedition");
    }
    // SCM-end

    /// <summary>
    /// Announces status updates to salvage crewmembers on the state of the expedition.
    /// </summary>
    private void Announce(EntityUid mapUid, string text)
    {
        // SCM-start
        var recipients = Filter.BroadcastMap(Comp<MapComponent>(mapUid).MapId);
        if (TryComp<SalvageExpeditionComponent>(mapUid, out var expedition))
        {
            if (TryComp<MapComponent>(expedition.Basement, out var basement))
                recipients.AddInMap(basement.MapId);
            if (TryComp<MapComponent>(expedition.Airspace, out var air))
                recipients.AddInMap(air.MapId);
            foreach (var transit in expedition.TransitMaps)
            {
                if (TryComp<MapComponent>(transit, out var gap))
                    recipients.AddInMap(gap.MapId);
            }
        }

        _chat.ChatMessageToManyFiltered(
            recipients,
            ChatChannel.Radio,
            text,
            text,
            mapUid,
            // SCM-end
            false,
            true,
            null);
    }

    private void OnFTLRequest(ref FTLRequestEvent ev)
    {
        if (!HasComp<SalvageExpeditionComponent>(ev.MapUid) ||
            !TryComp<FTLDestinationComponent>(ev.MapUid, out var dest))
        {
            return;
        }

        // Only one shuttle can occupy an expedition.
        dest.Enabled = false;
        Dirty(ev.MapUid, dest); // SCM
        _shuttleConsoles.RefreshShuttleConsoles();
    }

    // SCM-start
    private void OnExpeditionFlightRemoved(Entity<FTLComponent> flight, ref ComponentRemove args)
    {
        // The destination stays paused until arrival, so its runner cannot recover an interrupted flight.
        var map = flight.Comp.TargetCoordinates.EntityId;
        if (!TryComp<SalvageExpeditionComponent>(map, out var expedition) ||
            expedition.Closing || expedition.Stage != ExpeditionStage.Added || expedition.Shuttle != flight.Owner ||
            TerminatingOrDeleted(map) || _xformQuery.TryComp(flight.Owner, out var xform) && xform.MapUid == map)
            return;

        var station = expedition.Station;
        DiscardExpedition(map);
        if (!TerminatingOrDeleted(station))
            RaiseLocalEvent(station, new ExpeditionSpawnCompleteEvent(station, false, expedition.MissionParams.Index));
    }
    // SCM-end

    private void OnFTLCompleted(ref FTLCompletedEvent args)
    {
        // SCM-start
        if (!TryComp<SalvageExpeditionComponent>(args.MapUid, out var component) ||
            component.Closing || component.Shuttle != args.Entity || component.Stage != ExpeditionStage.Added)
            return;

        // The FTL system just unpaused the surface and adjusted its AutoPausedField timer.
        if (component.Basement is { } basement && !TerminatingOrDeleted(basement))
            _mapSystem.SetPaused(basement, false);
        if (component.Airspace is { } air && !TerminatingOrDeleted(air))
            _mapSystem.SetPaused(air, false);

        if (component.Aborted)
        {
            ReturnAfterLayerLoss(args.MapUid, component);
            return;
        }

        _expeditionHud.SetEndTime(args.MapUid, component.EndTime);
        if (TryComp<SalvageExpeditionDataComponent>(component.Station, out var data) &&
            data.ActiveMission == component.MissionParams.Index)
        {
            data.CanFinish = true;
            UpdateConsoles(component.Station, data);
        }
        // SCM-end

        // Someone FTLd there so start announcement
        Announce(args.MapUid, Loc.GetString("salvage-expedition-announcement-countdown-minutes", ("duration", (component.EndTime - _timing.CurTime).Minutes)));

        var directionLocalization = ContentLocalizationManager.FormatDirection(component.DungeonLocation.GetDir()).ToLower();

        if (component.DungeonLocation != Vector2.Zero)
            Announce(args.MapUid, Loc.GetString("salvage-expedition-announcement-dungeon", ("direction", directionLocalization)));

        component.Stage = ExpeditionStage.Running;
        Dirty(args.MapUid, component);
    }

    private void OnFTLStarted(ref FTLStartedEvent ev)
    {
        // Started a mining mission so work out exempt entities
        if (TryComp<SalvageMiningExpeditionComponent>(
                _mapSystem.GetMapOrInvalid(_transform.GetMapId(ev.TargetCoordinates)),
                out var mining))
        {
            var ents = new List<EntityUid>();
            var xformQuery = GetEntityQuery<TransformComponent>();
            MiningTax(ents, ev.Entity, mining, xformQuery);
            mining.ExemptEntities = ents;
        }

        // SCM-start
        if (ExpeditionSurface(ev.FromMapUid) is not { } surface ||
            !TryComp<SalvageExpeditionComponent>(surface, out var expedition) ||
            !expedition.ContainsMap(surface, ev.FromMapUid))
            return;

        ResetExpeditionHeight(ev.Entity);
        if (TryComp<SalvageExpeditionDataComponent>(expedition.Station, out var station) &&
            station.ActiveMission == expedition.MissionParams.Index)
            station.CanFinish = false;

        // Instant drives raise FTLStarted before moving. Confirm departure from the map itself.
        var query = AllEntityQuery<ShuttleComponent, TransformComponent>();

        while (query.MoveNext(out _, out var xform))
        {
            if (expedition.ContainsMap(surface, xform.MapUid))
                return;
        }

        // Last shuttle has left so finish the mission.
        DeleteExpeditionMap(surface, expedition);
    }

    private void ResetExpeditionHeight(EntityUid hull)
    {
        if (!TryComp<CEZPhysicsComponent>(hull, out var physics))
            return;

        var levels = EntityManager.System<CEZLevelsSystem>();
        levels.SetZPosition((hull, physics), 0f);
        levels.SetZVelocity((hull, physics), 0f);
        levels.SetLaunchCountdown((hull, physics), 0f);
        levels.SetGroundContact((hull, physics), false);
    }

    private void DeleteExpeditionMap(EntityUid map, SalvageExpeditionComponent expedition)
    {
        // Protect a delayed inbound flight and the original grid even if its shuttle component is missing.
        if (_xformQuery.TryComp(expedition.Shuttle, out var xform) && expedition.ContainsMap(map, xform.MapUid) ||
            TryComp<FTLComponent>(expedition.Shuttle, out var inbound) &&
            inbound.State != FTLState.Cooldown && inbound.TargetCoordinates.EntityId == map)
            return;

        CloseExpedition(map, expedition);
    }

    private void ReturnExpeditionShuttles(EntityUid map, SalvageExpeditionComponent expedition, TimeSpan remaining)
    {
        var now = _timing.CurTime;
        if (now < expedition.NextReturnAttempt)
            return;

        var startup = _shuttle.DefaultStartupTime;
        if (remaining.TotalSeconds < startup)
            startup = MathF.Max(0, (float) remaining.TotalSeconds - 0.5f);

        var occupied = false;
        var retry = false;
        var shuttles = AllEntityQuery<ShuttleComponent, TransformComponent>();
        while (shuttles.MoveNext(out var uid, out var shuttle, out var xform))
        {
            if (!expedition.ContainsMap(map, xform.MapUid))
                continue;

            occupied = true;
            if (TryComp<FTLComponent>(uid, out var ftl))
            {
                retry |= ftl.State != FTLState.Starting;
                continue;
            }

            if (!_gridQuery.TryComp(uid, out var grid) || !TryFindReturnCoordinates(grid, out var target) ||
                !_shuttle.ReturnFromExpedition(map, uid, shuttle, target, startup))
                retry = true;
        }

        if (!occupied && remaining <= TimeSpan.Zero)
            DeleteExpeditionMap(map, expedition);

        var slowRetry = expedition.EndTime + TimeSpan.FromSeconds(30);
        if (now >= slowRetry && expedition.NextReturnAttempt <= slowRetry)
            Log.Warning($"Expedition {map} is waiting for shuttle departure. Retrying every 10 seconds.");

        expedition.NextReturnAttempt = now + TimeSpan.FromSeconds(now >= slowRetry ? 10 : 1);
        if (now < expedition.EndTime && (!retry || expedition.NextReturnAttempt > expedition.EndTime))
            expedition.NextReturnAttempt = expedition.EndTime;
        else if (now < slowRetry && expedition.NextReturnAttempt > slowRetry)
            expedition.NextReturnAttempt = slowRetry;
    }

    private bool TryFindReturnCoordinates(MapGridComponent shuttle, out EntityCoordinates target)
    {
        target = EntityCoordinates.Invalid;
        var mapId = _gameTicker.DefaultMap;
        if (!_mapSystem.TryGetMap(mapId, out var map))
            return false;

        const float minimumDistance = 200f;
        var search = Box2.CenteredAround(Vector2.Zero, new Vector2(minimumDistance * 2)).Union(shuttle.LocalAABB);
        var nearby = new List<Entity<MapGridComponent>>();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            var position = _random.NextVector2(750f, 3500f);
            nearby.Clear();
            _mapSystem.FindGridsIntersecting(mapId, search.Translated(position), ref nearby, approx: true, includeMap: false);
            var blocked = false;
            foreach (var (uid, grid) in nearby)
            {
                var world = _transform.GetWorldMatrix(uid);
                if (Vector2.DistanceSquared(world.Translation, position) < minimumDistance * minimumDistance ||
                    world.TransformBox(grid.LocalAABB).Intersects(shuttle.LocalAABB.Translated(position)))
                {
                    blocked = true;
                    break;
                }
            }

            if (blocked)
                continue;

            // Other expeditions may be heading back to the same sector before any arrive.
            var flights = AllEntityQuery<FTLComponent>();
            while (flights.MoveNext(out var flight))
            {
                if (flight.State != FTLState.Cooldown && flight.TargetCoordinates.EntityId == map &&
                    Vector2.DistanceSquared(flight.TargetCoordinates.Position, position) < minimumDistance * minimumDistance)
                {
                    blocked = true;
                    break;
                }
            }

            if (blocked)
                continue;

            target = new EntityCoordinates(map.Value, position);
            return true;
        }

        return false;
    }
    // SCM-end

    // Runs the expedition
    private void UpdateRunner()
    {
        RemoveEmptyExpeditionNetworks(); // SCM
        // Generic missions
        var query = AllEntityQuery<SalvageExpeditionComponent>(); // SCM

        // Run the basic mission timers (e.g. announcements, auto-FTL, completion, etc)
        while (query.MoveNext(out var uid, out var comp))
        {
            // SCM-start
            if (comp.Closing)
                continue;

            // FTL also needs Shuttle on the inbound flight while the destination is paused.
            // Only recover an accepted flight's original hull, never a cancelled generation.
            var hull = comp.Shuttle;
            if (comp.Station.IsValid() && !HasComp<ShuttleComponent>(hull) && !TerminatingOrDeleted(hull) &&
                _gridQuery.HasComp(hull) && (HasComp<FTLComponent>(hull) ||
                    _xformQuery.TryComp(hull, out var xform) && comp.ContainsMap(uid, xform.MapUid)))
                EnsureComp<ShuttleComponent>(hull);

            if (IsPaused(uid))
                continue;
            UpdateExpeditionLanding(uid, comp);
            // SCM-end

            var remaining = comp.EndTime - _timing.CurTime;
            var audioLength = comp.SongLength; // SCM

            if (comp.Stage < ExpeditionStage.FinalCountdown && remaining < TimeSpan.FromSeconds(45))
            {
                comp.Stage = ExpeditionStage.FinalCountdown;
                Dirty(uid, comp);
                Announce(uid, Loc.GetString("salvage-expedition-announcement-countdown-seconds", ("duration", TimeSpan.FromSeconds(45).Seconds)));
            }
            else if (comp.Stage < ExpeditionStage.MusicCountdown && comp.Stream == null && remaining < audioLength) // Frontier
            {
                // SCM-start
                comp.Stream = PlayExpeditionSong(uid, comp);
                if (comp.Basement is { } basement && !TerminatingOrDeleted(basement))
                    comp.BasementStream = PlayExpeditionSong(basement, comp);
                if (comp.Airspace is { } air && !TerminatingOrDeleted(air))
                    comp.AirspaceStream = PlayExpeditionSong(air, comp);
                foreach (var transit in comp.TransitMaps)
                {
                    if (!TerminatingOrDeleted(transit))
                        PlayExpeditionSong(transit, comp);
                }
                // SCM-end
                comp.Stage = ExpeditionStage.MusicCountdown;
                Dirty(uid, comp);
                Announce(uid, Loc.GetString("salvage-expedition-announcement-countdown-minutes", ("duration", audioLength.Minutes)));
            }
            else if (comp.Stage < ExpeditionStage.Countdown && remaining < TimeSpan.FromMinutes(5))
            {
                comp.Stage = ExpeditionStage.Countdown;
                Dirty(uid, comp);
                Announce(uid, Loc.GetString("salvage-expedition-announcement-countdown-minutes", ("duration", TimeSpan.FromMinutes(5).Minutes)));
            }

            // SCM-start
            if (remaining < TimeSpan.FromSeconds(_shuttle.DefaultStartupTime + 0.5f))
                ReturnExpeditionShuttles(uid, comp, remaining);
            // SCM-end
        }

        // Mining missions: NOOP since it's handled after ftling

        // Structure missions
        var structureQuery = EntityQueryEnumerator<SalvageStructureExpeditionComponent, SalvageExpeditionComponent>();

        while (structureQuery.MoveNext(out var uid, out var structure, out var comp))
        {
            if (comp.Completed || comp.Closing || comp.Aborted || comp.EndTime < _timing.CurTime) // SCM
                continue;

            var structureAnnounce = false;

            for (var i = structure.Structures.Count - 1; i >= 0; i--) // SCM
            {
                var objective = structure.Structures[i];

                if (Deleted(objective))
                {
                    structure.Structures.RemoveSwap(i);
                    structureAnnounce = true;
                }
            }

            // SCM-start
            if (!structureAnnounce)
                continue;

            Announce(uid, Loc.GetString("salvage-expedition-structure-remaining", ("count", structure.Structures.Count)));
            if (structure.Structures.Count == 0)
            {
                comp.Completed = true;
                Announce(uid, Loc.GetString("salvage-expedition-completed"));
            }

            _expeditionHud.SetObjectives(uid, structure.Structures.Count, comp.Completed);
            // SCM-end
        }
    }

    // SCM-start
    private EntityUid? PlayExpeditionSong(EntityUid map, SalvageExpeditionComponent expedition, TimeSpan offset = default)
    {
        var audio = _audio.PlayPvs(expedition.SelectedSong, map, expedition.Sound.Params);
        _audio.SetMapAudio(audio);
        if (offset > TimeSpan.Zero)
            _audio.SetPlaybackPosition(audio, (float) offset.TotalSeconds);
        return audio?.Entity;
    }

    private void OnExpeditionMobStateChanged(MobStateChangedEvent args)
    {
        if (args.NewMobState == MobState.Dead)
            OnMegafaunaKilled(args.Target);
    }

    private void OnExpeditionMobGibbed(Entity<MobStateComponent> mob, ref BeingGibbedEvent args)
    {
        OnMegafaunaKilled(mob.Owner);
    }

    // Off-grid TimedDespawn and other deletions do not count as kills.
    private void OnMegafaunaKilled(EntityUid mob)
    {
        var query = EntityQueryEnumerator<SalvageEliminationExpeditionComponent, SalvageExpeditionComponent>();
        while (query.MoveNext(out var uid, out var elimination, out var expedition))
        {
            if (expedition.Completed || expedition.Closing || expedition.Aborted ||
                expedition.EndTime < _timing.CurTime || TerminatingOrDeleted(uid) ||
                !elimination.Megafauna.Remove(mob))
                continue;

            var remaining = elimination.Megafauna.Count;
            Announce(uid, Loc.GetString("salvage-expedition-megafauna-remaining", ("count", remaining)));
            if (remaining == 0)
            {
                expedition.Completed = true;
                Announce(uid, Loc.GetString("salvage-expedition-completed"));
            }

            _expeditionHud.SetObjectives(uid, remaining, expedition.Completed);
            return;
        }
    }
    // SCM-end
}
