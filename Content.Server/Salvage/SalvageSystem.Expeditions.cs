using System.Linq;
using System.Threading;
using Content.Server._NF.Salvage; // Frontier: graceful exped spawn failures
using Content.Server._CE.ZLevels.Core; // SCM
using Content.Server.Cargo.Components;
using Content.Server.Cargo.Systems;
using Content.Server.Salvage.Expeditions;
using Content.Server.Salvage.Expeditions.Structure;
using Content.Shared.CCVar;
using Content.Shared._NF.CCVar; // Frontier
using Content.Shared._SCM.CCVar; // SCM
using Content.Shared.Examine;
using Content.Shared.Random.Helpers;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Audio;
using Robust.Shared.CPUJob.JobQueues;
using Robust.Shared.CPUJob.JobQueues.Queues;
using Content.Server.Shuttles.Systems;
using Content.Shared.Shuttles.Systems; // SCM
using Content.Server.Station.Systems;
using Content.Shared.Station.Components;
using Content.Shared.Coordinates;
using Content.Shared.Procedural;
using Content.Shared.Salvage;
using Robust.Shared.GameStates;
using Content.Server.Weather;
using Content.Shared.Weather;
using Robust.Shared.Random;
using Robust.Shared.Map;
using Content.Shared.Shuttles.Components; // Frontier
using Robust.Shared.Configuration; // Frontier
using Robust.Shared.Utility; // SCM

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    /*
     * Handles setup / teardown of salvage expeditions.
     */

    private const int MissionLimit = 5;
    [Dependency] private IConfigurationManager _cfgManager = default!; // Frontier

    private readonly JobQueue _salvageQueue = new();
    private readonly List<(SpawnSalvageMissionJob Job, CancellationTokenSource CancelToken)> _salvageJobs = new();
    private readonly List<(EntityUid Network, EntityUid Surface, EntityUid? Basement, EntityUid? Airspace)> _closingNetworks = new(); // SCM
    private readonly List<DifficultyRating> _missionDifficulties = [DifficultyRating.Moderate, DifficultyRating.Hazardous, DifficultyRating.Extreme]; // Frontier
    private const double SalvageJobTime = 0.002;

    private float _cooldown;
    private float _failedCooldown;

    private void InitializeExpeditions()
    {
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, ComponentInit>(OnSalvageConsoleInit);
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, EntParentChangedMessage>(OnSalvageConsoleParent);
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, ClaimSalvageMessage>(OnSalvageClaimMessage);
        SubscribeLocalEvent<SalvageExpeditionDataComponent, ExpeditionSpawnCompleteEvent>(OnExpeditionSpawnComplete); // Frontier: more gracefully handle expedition generation failures
        SubscribeLocalEvent<SalvageExpeditionDataComponent, ComponentShutdown>(OnExpeditionDataShutdown); // SCM
        SubscribeLocalEvent<SalvageExpeditionConsoleComponent, FinishSalvageMessage>(OnSalvageFinishMessage); // Frontier: For early finish

        SubscribeLocalEvent<SalvageExpeditionComponent, MapInitEvent>(OnExpeditionMapInit);
        // SubscribeLocalEvent<SalvageExpeditionDataComponent, EntityUnpausedEvent>(OnDataUnpaused); // Frontier

        SubscribeLocalEvent<SalvageExpeditionComponent, ComponentShutdown>(OnExpeditionShutdown);
        // SCM-start
        SubscribeLocalEvent<SalvageExpeditionBasementComponent, ComponentShutdown>(OnExpeditionBasementShutdown);
        SubscribeLocalEvent<SalvageExpeditionAirspaceComponent, ComponentShutdown>(OnExpeditionAirspaceShutdown);
        SubscribeLocalEvent<SalvageExpeditionAirspaceComponent, EntityTerminatingEvent>(OnExpeditionAirspaceTerminating);
        SubscribeLocalEvent<SalvageExpeditionComponent, EntityTerminatingEvent>(OnExpeditionTerminating);
        EntityManager.BeforeEntityFlush += OnExpeditionFlush;
        // SCM-end
        // SubscribeLocalEvent<SalvageExpeditionComponent, EntityUnpausedEvent>(OnExpeditionUnpaused); // Frontier
        SubscribeLocalEvent<SalvageExpeditionComponent, ComponentGetState>(OnExpeditionGetState);

        SubscribeLocalEvent<SalvageStructureComponent, ExaminedEvent>(OnStructureExamine);

        Subs.CVar(_cfgManager, CCVars.SalvageExpeditionCooldown, SetCooldownChange, true); // Frontier
        Subs.CVar(_cfgManager, NFCCVars.SalvageExpeditionFailedCooldown, SetFailedCooldownChange, true); // Frontier
    }

    private void OnExpeditionGetState(EntityUid uid, SalvageExpeditionComponent component, ref ComponentGetState args)
    {
        args.State = new SalvageExpeditionComponentState()
        {
            Stage = component.Stage
        };
    }

    // Frontier
    private void ShutdownExpeditions()
    {
        // SCM-start
        EntityManager.BeforeEntityFlush -= OnExpeditionFlush;
        _closingNetworks.Clear();
        foreach (var (_, cancellation) in _salvageJobs)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }
        _salvageJobs.Clear();
        // SCM-end
        _cfgManager.UnsubValueChanged(CCVars.SalvageExpeditionCooldown, SetCooldownChange);
        _cfgManager.UnsubValueChanged(NFCCVars.SalvageExpeditionFailedCooldown, SetFailedCooldownChange);
    }
    // End Frontier

    private void SetCooldownChange(float obj)
    {
        // Update the active cooldowns if we change it.
        var diff = obj - _cooldown;

        var query = AllEntityQuery<SalvageExpeditionDataComponent>();

        while (query.MoveNext(out var comp))
        {
            comp.NextOffer += TimeSpan.FromSeconds(diff);
        }

        _cooldown = obj;
    }

    private void SetFailedCooldownChange(float obj)
    {
        var diff = obj - _failedCooldown;

        var query = AllEntityQuery<SalvageExpeditionDataComponent>();

        while (query.MoveNext(out var comp))
        {
            comp.NextOffer += TimeSpan.FromSeconds(diff);
        }

        _failedCooldown = obj;
    }

    private void OnExpeditionMapInit(EntityUid uid, SalvageExpeditionComponent component, MapInitEvent args)
    {
        component.SelectedSong = _audio.ResolveSound(component.Sound);
        component.SongLength = _audio.GetAudioLength(component.SelectedSong); // SCM
    }

    // SCM-start
    private void OnExpeditionFlush()
    {
        // The engine deletes all maps and networks itself during a round reset.
        _closingNetworks.Clear();
        foreach (var (_, cancellation) in _salvageJobs)
            cancellation.Cancel();

        var query = AllEntityQuery<SalvageExpeditionComponent>();
        while (query.MoveNext(out var expedition))
        {
            expedition.Closing = true;
            expedition.Station = EntityUid.Invalid;
        }
    }

    internal void DiscardExpedition(EntityUid map)
    {
        if (!TryComp<SalvageExpeditionComponent>(map, out var expedition))
        {
            _gradualMapDeletion.QueueDelete(map);
            return;
        }

        // The job or cancelled flight owns the notification to the station.
        expedition.Station = EntityUid.Invalid;
        CloseExpedition(map, expedition);
    }

    private void CloseExpedition(EntityUid map, SalvageExpeditionComponent expedition)
    {
        if (expedition.Closing)
            return;

        expedition.Closing = true;
        RemCompDeferred<SalvageExpeditionComponent>(map);
        QueueExpeditionDeletion(map, expedition);
    }

    private void QueueExpeditionDeletion(EntityUid map, SalvageExpeditionComponent expedition)
    {
        _expeditionHud.Clear(map, expedition);
        _gradualMapDeletion.QueueDelete(map);
        if (expedition.Basement is { } basement)
            _gradualMapDeletion.QueueDelete(basement);
        if (expedition.Airspace is { } air)
            _gradualMapDeletion.QueueDelete(air);
        foreach (var transit in expedition.TransitMaps)
            _gradualMapDeletion.QueueDelete(transit);

        // DeleteMapNetwork would bypass gradual deletion. Wait for CE to detach every layer.
        if (expedition.Network is { } network)
            _closingNetworks.Add((network, map, expedition.Basement, expedition.Airspace));
    }

    private void RemoveEmptyExpeditionNetworks()
    {
        for (var i = _closingNetworks.Count - 1; i >= 0; i--)
        {
            var (network, surface, basement, airspace) = _closingNetworks[i];
            if (Exists(surface) || Exists(basement) || Exists(airspace))
                continue;

            if (!TerminatingOrDeleted(network))
                QueueDel(network);
            _closingNetworks.RemoveSwap(i);
        }
    }

    private void OnExpeditionBasementShutdown(Entity<SalvageExpeditionBasementComponent> basement, ref ComponentShutdown args)
    {
        OnExpeditionLayerLost(basement.Comp.Surface, basement.Owner);
    }

    private void OnExpeditionAirspaceShutdown(Entity<SalvageExpeditionAirspaceComponent> air, ref ComponentShutdown args)
    {
        OnExpeditionLayerLost(air.Comp.Surface, air.Owner);
    }

    private void OnExpeditionLayerLost(EntityUid surface, EntityUid layer)
    {
        if (!TryComp<SalvageExpeditionComponent>(surface, out var expedition) || expedition.Closing ||
            !expedition.ContainsMap(surface, layer) || TerminatingOrDeleted(surface))
            return;

        // Keep the remaining maps until the shuttle can leave.
        expedition.Aborted = true;
        if (expedition.Stage != ExpeditionStage.Added)
            ReturnAfterLayerLoss(surface, expedition);
    }

    private void OnExpeditionAirspaceTerminating(Entity<SalvageExpeditionAirspaceComponent> air, ref EntityTerminatingEvent args)
    {
        if (TryComp<SalvageExpeditionComponent>(air.Comp.Surface, out var mission) && mission.Airspace == air.Owner)
            RescueExpeditionShuttle(air.Comp.Surface, mission, air.Owner);
    }

    private void OnExpeditionTerminating(Entity<SalvageExpeditionComponent> mission, ref EntityTerminatingEvent args)
    {
        RescueExpeditionShuttle(mission.Owner, mission.Comp);
    }

    // External map removal recursively deletes its children before ComponentShutdown. There is no time for FTL.
    private void RescueExpeditionShuttle(EntityUid surface, SalvageExpeditionComponent mission, EntityUid? lostLayer = null)
    {
        var hull = mission.Shuttle;
        if (mission.Closing || TerminatingOrDeleted(hull) ||
            !_xformQuery.TryComp(hull, out var xform) || !mission.ContainsMap(surface, xform.MapUid) ||
            lostLayer != null && xform.MapUid != lostLayer ||
            !_gridQuery.TryComp(hull, out var grid) || !TryFindReturnCoordinates(grid, out var target))
            return;

        if (TryComp<FTLComponent>(hull, out var flight) && flight.State == FTLState.Starting)
            RemCompDeferred<FTLComponent>(hull);

        EntityManager.System<CEZLevelsSystem>().WgDestroyRiderContacts(hull);
        _transform.SetCoordinates(hull, xform, target, rotation: Angle.Zero);
        ResetExpeditionHeight(hull);
        _shuttle.Enable(hull);
    }

    private void ReturnAfterLayerLoss(EntityUid surface, SalvageExpeditionComponent expedition)
    {
        expedition.EndTime = _timing.CurTime;
        expedition.NextReturnAttempt = TimeSpan.Zero;
        expedition.Stage = ExpeditionStage.FinalCountdown;
        Dirty(surface, expedition);
        _expeditionHud.SetEndTime(surface, expedition.EndTime);
        if (TryComp<SalvageExpeditionDataComponent>(expedition.Station, out var station) &&
            station.ActiveMission == expedition.MissionParams.Index)
        {
            station.CanFinish = false;
            UpdateConsoles(expedition.Station, station);
        }
    }

    private void OnExpeditionDataShutdown(Entity<SalvageExpeditionDataComponent> station, ref ComponentShutdown args)
    {
        foreach (var (job, cancellation) in _salvageJobs)
        {
            if (job.Station == station.Owner)
                cancellation.Cancel();
        }
    }

    private void OnExpeditionShutdown(EntityUid uid, SalvageExpeditionComponent component, ref ComponentShutdown args) // SCM
    {
        component.Stream = _audio.Stop(component.Stream);
        component.BasementStream = _audio.Stop(component.BasementStream);
        component.AirspaceStream = _audio.Stop(component.AirspaceStream);
        if (!component.Closing)
        {
            RescueExpeditionShuttle(uid, component);
            component.Closing = true;
            component.Aborted = true;
            // A destination can disappear while the shuttle is already in hyperspace.
            var hull = component.Shuttle;
            if (TryComp<FTLComponent>(hull, out var flight) && flight.TargetCoordinates.EntityId == uid &&
                flight.State != FTLState.Cooldown && !TerminatingOrDeleted(hull))
            {
                if (flight.State == FTLState.Starting)
                    RemCompDeferred<FTLComponent>(hull);
                else if (_gridQuery.TryComp(hull, out var grid) && TryFindReturnCoordinates(grid, out var target))
                {
                    flight.TargetCoordinates = target;
                    Dirty(hull, flight);
                }
            }

            QueueExpeditionDeletion(uid, component);
        }

        if (TerminatingOrDeleted(component.Station) ||
            !TryComp<SalvageExpeditionDataComponent>(component.Station, out var data) ||
            !data.Claimed || data.ActiveMission != component.MissionParams.Index)
            return;

        if (component.Aborted)
        {
            RaiseLocalEvent(component.Station, new ExpeditionSpawnCompleteEvent(component.Station, false, component.MissionParams.Index));
            return;
        }

        FinishExpedition(data, uid, component, component.Station);
    }
    // SCM-end

    private void OnDataUnpaused(EntityUid uid, SalvageExpeditionDataComponent component, ref EntityUnpausedEvent args)
    {
        component.NextOffer += args.PausedTime;
    }

    private void OnExpeditionUnpaused(EntityUid uid, SalvageExpeditionComponent component, ref EntityUnpausedEvent args)
    {
        component.EndTime += args.PausedTime;
    }

    private void UpdateExpeditions()
    {
        var currentTime = _timing.CurTime;
        _salvageQueue.Process();

        // SCM-start
        for (var i = _salvageJobs.Count - 1; i >= 0; i--)
        {
            var (job, cancellation) = _salvageJobs[i];
            if (job.Status != JobStatus.Finished)
                continue;

            cancellation.Dispose();
            _salvageJobs.RemoveAt(i);
        }
        // SCM-end

        var query = EntityQueryEnumerator<SalvageExpeditionDataComponent>();
        while (query.MoveNext(out var uid, out var comp))
        {
            // Update offers
            if (comp.NextOffer > currentTime || comp.Claimed)
                continue;

            if (!HasComp<FTLComponent>(_station.GetLargestGrid((uid, Comp<StationDataComponent>(uid))))) // Frontier
                comp.Cooldown = false;
            //comp.NextOffer += TimeSpan.FromSeconds(_cooldown); // Frontier
            comp.NextOffer = currentTime + TimeSpan.FromSeconds(_cooldown); // Frontier
            GenerateMissions(comp);
            UpdateConsoles(uid, comp);
        }
    }

    private void FinishExpedition(SalvageExpeditionDataComponent component, EntityUid uid, SalvageExpeditionComponent expedition, EntityUid? shuttle)
    {
        component.CanFinish = false; // SCM
        // Finish mission cleanup.
        switch (expedition.MissionParams.MissionType)
        {
            // Handles the mining taxation.
            case SalvageMissionType.Mining:
                expedition.Completed = true;

                if (shuttle != null && TryComp<SalvageMiningExpeditionComponent>(uid, out var mining))
                {
                    var xformQuery = GetEntityQuery<TransformComponent>();
                    var entities = new List<EntityUid>();
                    MiningTax(entities, shuttle.Value, mining, xformQuery);

                    var tax = GetMiningTax(expedition.MissionParams.Difficulty);
                    _random.Shuffle(entities);

                    // TODO: urgh this pr is already taking so long I'll do this later
                    for (var i = 0; i < Math.Ceiling(entities.Count * tax); i++)
                    {
                        // QueueDel(entities[i]);
                    }
                }

                break;
        }

        // Handle payout after expedition has finished
        if (expedition.Completed)
        {
            Log.Debug($"Completed mission {expedition.MissionParams.MissionType} with seed {expedition.MissionParams.Seed}");
            component.NextOffer = _timing.CurTime + TimeSpan.FromSeconds(_cooldown);
            Announce(uid, Loc.GetString("salvage-expedition-mission-completed"));
            GiveRewards(expedition);
        }
        else
        {
            Log.Debug($"Failed mission {expedition.MissionParams.MissionType} with seed {expedition.MissionParams.Seed}");
            component.NextOffer = _timing.CurTime + TimeSpan.FromSeconds(_failedCooldown);
            Announce(uid, Loc.GetString("salvage-expedition-mission-failed"));
        }


        component.ActiveMission = 0;
        component.Cooldown = true;
        if (shuttle != null) // Frontier
            UpdateConsoles(shuttle.Value, component); // Frontier
    }

    /// <summary>
    /// Deducts ore tax for mining.
    /// </summary>
    private void MiningTax(List<EntityUid> entities, EntityUid entity, SalvageMiningExpeditionComponent mining, EntityQuery<TransformComponent> xformQuery)
    {
        if (!mining.ExemptEntities.Contains(entity))
        {
            entities.Add(entity);
        }

        var xform = xformQuery.GetComponent(entity);
        var children = xform.ChildEnumerator;

        while (children.MoveNext(out var child))
        {
            MiningTax(entities, child, mining, xformQuery);
        }
    }

    private void GenerateMissions(SalvageExpeditionDataComponent component)
    {
        component.Missions.Clear();
        var configs = Enum.GetValues<SalvageMissionType>().ToList();

        // Temporarily removed coz it SUCKS
        configs.Remove(SalvageMissionType.Mining);

        // this doesn't support having more missions than types of ratings
        // but the previous system didn't do that either.
        var allDifficulties = _missionDifficulties; // Frontier: Enum.GetValues<DifficultyRating>() < _missionDifficulties
        _random.Shuffle(allDifficulties);
        var difficulties = allDifficulties.Take(MissionLimit).ToList();
        // difficulties.Sort(); // Frontier: sort later

        // Frontier: multiple missions per difficulty
        // If we support more missions than there are accepted types, pick more until you're up to MissionLimit
        while (difficulties.Count < MissionLimit)
        {
            var difficultyIndex = _random.Next(_missionDifficulties.Count);
            difficulties.Add(_missionDifficulties[difficultyIndex]);
        }
        difficulties.Sort();
        // End Frontier: multiple missions per difficulty

        if (configs.Count == 0)
            return;

        for (var i = 0; i < MissionLimit; i++)
        {
            _random.Shuffle(configs);
            var rating = difficulties[i];

            foreach (var config in configs)
            {
                var mission = new SalvageMissionParams
                {
                    Index = component.NextIndex,
                    MissionType = config,
                    Seed = _random.Next(),
                    Difficulty = rating,
                };

                component.Missions[component.NextIndex++] = mission;
                break;
            }
        }
    }

    // SCM-start
    private SalvageExpeditionConsoleState GetState(EntityUid station, SalvageExpeditionDataComponent component)
    {
        var cooldown = component.Cooldown || !TryComp<StationDataComponent>(station, out var stationData) ||
                       _station.GetLargestGrid((station, stationData)) is not { Valid: true } grid ||
                       HasComp<FTLComponent>(grid);
        return new SalvageExpeditionConsoleState(component.NextOffer, component.Claimed, cooldown,
            component.CanFinish, component.ActiveMission, component.Missions.Values.ToList());
    }

    private void SpawnMission(SalvageMissionParams missionParams, SalvageMission mission, EntityUid station, EntityUid shuttle, EntityUid? coordinatesDisk)
    {
        var cancelToken = new CancellationTokenSource();
        var job = new SpawnSalvageMissionJob(
            SalvageJobTime,
            EntityManager,
            _timing,
            _mapSystem,
            _prototypeManager,
            _anchorable,
            _biome,
            _weather,
            _dungeon,
            _shuttle,
            _station,
            _metaData,
            this,
            station,
            shuttle,
            coordinatesDisk,
            missionParams,
            mission,
            _cfgManager.GetCVar(SCMCVars.ZLevelsGridNetworks),
            cancelToken.Token);

        _salvageJobs.Add((job, cancelToken));
        _salvageQueue.EnqueueJob(job);
    }
    // SCM-end

    private void OnStructureExamine(EntityUid uid, SalvageStructureComponent component, ExaminedEvent args)
    {
        args.PushMarkup(Loc.GetString("salvage-expedition-structure-examine"));
    }

    private void GiveRewards(SalvageExpeditionComponent comp)
    {
        if (!_cfgManager.GetCVar(NFCCVars.SalvageExpeditionRewardsEnabled))
            return;

        var palletList = new List<EntityUid>();
        var pallets = EntityQueryEnumerator<SalvageExpeditionConsoleComponent>(); // Frontier CargoPalletComponent<SalvageExpeditionConsoleComponent
        while (pallets.MoveNext(out var pallet, out var palletComp))
        {
            if (_station.GetOwningStation(pallet) == comp.Station)
            {
                palletList.Add(pallet);
            }
        }

        if (!(palletList.Count > 0))
            return;

        foreach (var reward in comp.Rewards)
        {
            Spawn(reward, _transform.GetMapCoordinates(_random.Pick(palletList)));
        }
    }

    // Frontier: handle exped spawn job failures gracefully - reset the console
    private void OnExpeditionSpawnComplete(EntityUid uid, SalvageExpeditionDataComponent component, ExpeditionSpawnCompleteEvent ev)
    {
        if (component.ActiveMission == ev.MissionIndex && !ev.Success)
        {
            component.ActiveMission = 0;
            component.Cooldown = false;
            component.CanFinish = false; // SCM
            component.NextOffer = _timing.CurTime; // SCM
            UpdateConsoles(uid, component);
        }
    }
    // End Frontier
}
