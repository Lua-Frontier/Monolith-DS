using Content.Shared.Popups;
using Content.Shared.Station.Components;
using Content.Shared.Shuttles.Components;
using Content.Shared.Salvage.Expeditions;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Content.Server.Salvage.Expeditions; // Frontier
using Content.Shared._NF.CCVar; // Frontier
using Content.Shared.Mind.Components; // Frontier
using Content.Shared.Mobs.Components; // Frontier
using Content.Shared.NPC.Components; // Frontier
using Content.Shared.IdentityManagement; // Frontier
using Content.Shared.NPC; // Frontier
using Content.Server._NF.Salvage; // Frontier
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems; // SCM

namespace Content.Server.Salvage;

public sealed partial class SalvageSystem
{
    public static readonly EntProtoId CoordinatesDisk = "CoordinatesDisk";
    private const float ShuttleFTLRange = 256f;
    private const float ShuttleFTLMassThreshold = 100f;

    [Dependency] private SharedPopupSystem _popupSystem = default!;
    [Dependency] private DockingSystem _docking = default!; // SCM

    private void OnSalvageClaimMessage(EntityUid uid, SalvageExpeditionConsoleComponent component, ClaimSalvageMessage args)
    {
        var station = _station.GetOwningStation(uid);

        // SCM-start
        if (!TryComp<SalvageExpeditionDataComponent>(station, out var data) || data.Claimed || data.Cooldown ||
            !data.Missions.TryGetValue(args.Index, out var missionparams) ||
            !TryComp<StationDataComponent>(station, out var stationData) ||
            _station.GetLargestGrid((station.Value, stationData)) is not { Valid: true } grid ||
            !TryComp<MapGridComponent>(grid, out var gridComp) || !HasComp<ShuttleComponent>(grid))
            return;

        var activeExpeditionCount = 0;
        var expeditionQuery = AllEntityQuery<SalvageExpeditionDataComponent>();
        while (expeditionQuery.MoveNext(out var expeditionData))
        {
            if (expeditionData.Claimed)
                activeExpeditionCount++;
        }
        // SCM-end

        if (activeExpeditionCount >= _cfgManager.GetCVar(NFCCVars.SalvageExpeditionMaxActive))
        {
            PlayDenySound(uid, component);
            _popupSystem.PopupEntity(Loc.GetString("shuttle-ftl-too-many"), uid, PopupType.MediumCaution);
            UpdateConsoles(station.Value, data);
            return;
        }
        // SCM-start
        var recharging = HasComp<FTLComponent>(grid);
        if (recharging || _shuttle.WgRefusesFtlDeparture(grid))
        {
            PlayDenySound(uid, component);
            var reason = recharging ? Loc.GetString("shuttle-ftl-recharge") : Loc.GetString("shuttle-ftl-invalid");
            _popupSystem.PopupEntity(reason, uid, PopupType.MediumCaution);
            UpdateConsoles(station.Value, data);
            return;
        }
        // SCM-end

        if (!component.Debug)
        {
            var xform = Transform(grid);
            var bounds = _transform.GetWorldMatrix(xform).TransformBox(gridComp.LocalAABB).Enlarged(ShuttleFTLRange);
            var bodyQuery = GetEntityQuery<PhysicsComponent>();
            // Keep track of docked grids to exclude them from the proximity check
            var dockedGrids = new HashSet<EntityUid>();

            // SCM-start: only our docking neighbours and their other ships are exempt.
            foreach (var dock in _docking.GetDocks(grid))
            {
                if (dock.Comp.DockedWith is not { } otherDock ||
                    !_xformQuery.TryComp(otherDock, out var otherXform) || otherXform.GridUid is not { } parent)
                    continue;

                dockedGrids.Add(parent);
                foreach (var sibling in _docking.GetDocks(parent))
                {
                    if (sibling.Comp.DockedWith is { } siblingDock &&
                        _xformQuery.TryComp(siblingDock, out var siblingXform) &&
                        siblingXform.GridUid is { } siblingGrid)
                        dockedGrids.Add(siblingGrid);
                }
            }
            // SCM-end

            var otherGrids = new List<Entity<MapGridComponent>>();
            _mapSystem.FindGridsIntersecting(xform.MapID, bounds, ref otherGrids);
            foreach (var other in otherGrids)
            {
                if (other.Owner == grid ||
                    dockedGrids.Contains(other.Owner) || // Skip grids that are docked to us or to the same parent grid
                    !bodyQuery.TryGetComponent(other.Owner, out var body) ||
                    body.Mass < ShuttleFTLMassThreshold)
                {
                    continue;
                }

                PlayDenySound(uid, component);
                _popupSystem.PopupEntity(Loc.GetString("shuttle-ftl-proximity"), uid, PopupType.Medium);
                UpdateConsoles(station.Value, data);
                return;
            }
        }
        // End Frontier

        // SCM-start
        var mission = GetMission(missionparams.MissionType, missionparams.Difficulty, missionparams.Seed);
        SpawnMission(missionparams, mission, station.Value, grid, null);
        data.ActiveMission = args.Index;
        data.CanFinish = false;
        data.NextOffer = _timing.CurTime + mission.Duration + TimeSpan.FromSeconds(1);
        // SCM-end

        UpdateConsoles(station.Value, data); // Frontier: add station
    }

    // Frontier: early expedition end
    private void OnSalvageFinishMessage(EntityUid entity, SalvageExpeditionConsoleComponent component, FinishSalvageMessage e)
    {
        var station = _station.GetOwningStation(entity);
        if (!TryComp<SalvageExpeditionDataComponent>(station, out var data) || !data.CanFinish)
            return;

        // SCM-start
        var xform = Transform(entity);
        if (ExpeditionSurface(xform.MapUid) is not { } map || !TryComp<SalvageExpeditionComponent>(map, out var expedition) ||
            !expedition.ContainsMap(map, xform.MapUid) || expedition.Closing || expedition.Aborted ||
            expedition.Station != station || expedition.Shuttle != xform.GridUid ||
            !data.Claimed || data.ActiveMission != expedition.MissionParams.Index)
        {
            // SCM-end
            PlayDenySound(entity, component);
            _popupSystem.PopupEntity(Loc.GetString("salvage-expedition-shuttle-not-found"), entity, PopupType.MediumCaution);
            UpdateConsoles(station.Value, data);
            return;
        }

        // Frontier: check if any player characters or friendly ghost roles are outside
        var query = EntityQueryEnumerator<MindContainerComponent, MobStateComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var mindContainer, out var _, out var mobXform))
        {
            if (!expedition.ContainsMap(map, mobXform.MapUid)) // SCM
                continue;

            // Not player controlled (ghosted)
            if (!mindContainer.HasMind)
                continue;

            // NPC, definitely not a person
            if (HasComp<ActiveNPCComponent>(uid) || HasComp<NFSalvageMobRestrictionsComponent>(uid))
                continue;

            // Hostile ghost role, continue
            if (TryComp(uid, out NpcFactionMemberComponent? npcFaction))
            {
                var hostileFactions = npcFaction.HostileFactions;
                if (hostileFactions.Contains("NanoTrasen")) // Nasty - what if we need pirate expeditions?
                    continue;
            }

            // Okay they're on salvage, so are they on the shuttle.
            if (mobXform.GridUid != xform.GridUid)
            {
                PlayDenySound(entity, component);
                _popupSystem.PopupEntity(Loc.GetString("salvage-expedition-not-everyone-aboard", ("target", Identity.Entity(uid, EntityManager))), entity, PopupType.MediumCaution);
                UpdateConsoles(station.Value, data);
                return;
            }
        }
        // End SalvageSystem.Runner:OnConsoleFTLAttempt

        // SCM-start
        const int departTime = 20;
        var newEndTime = _timing.CurTime + TimeSpan.FromSeconds(departTime);
        if (expedition.EndTime <= newEndTime)
            return;

        data.CanFinish = false;
        UpdateConsoles(station.Value, data);
        // SCM-end

        expedition.EndTime = newEndTime;
        expedition.Stage = ExpeditionStage.FinalCountdown;
        Dirty(map, expedition); // SCM
        _expeditionHud.SetEndTime(map, newEndTime); // SCM: expedition HUD

        Announce(map, Loc.GetString("salvage-expedition-announcement-early-finish", ("departTime", departTime))); // SCM
    }
    // End Frontier: early expedition end

    private void OnSalvageConsoleInit(Entity<SalvageExpeditionConsoleComponent> console, ref ComponentInit args)
    {
        UpdateConsole(console);
    }

    private void OnSalvageConsoleParent(Entity<SalvageExpeditionConsoleComponent> console, ref EntParentChangedMessage args)
    {
        UpdateConsole(console);
    }

    private void UpdateConsoles(EntityUid stationUid, SalvageExpeditionDataComponent component)
    {
        var state = GetState(stationUid, component); // SCM

        var query = AllEntityQuery<SalvageExpeditionConsoleComponent, UserInterfaceComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var uiComp, out var xform))
        {
            var station = _station.GetOwningStation(uid, xform);

            if (station != stationUid)
                continue;

            _ui.SetUiState((uid, uiComp), SalvageConsoleUiKey.Expedition, state);
        }
    }

    private void UpdateConsole(Entity<SalvageExpeditionConsoleComponent> component)
    {
        var station = _station.GetOwningStation(component);
        SalvageExpeditionConsoleState state;

        if (TryComp<SalvageExpeditionDataComponent>(station, out var dataComponent))
        {
            state = GetState(station.Value, dataComponent); // SCM
        }
        else
        {
            state = new SalvageExpeditionConsoleState(TimeSpan.Zero, false, true, false, 0, new List<SalvageMissionParams>()); // Frontier: add false as 4th param
        }

        _ui.SetUiState(component.Owner, SalvageConsoleUiKey.Expedition, state);
    }

    private void PlayDenySound(EntityUid uid, SalvageExpeditionConsoleComponent component)
    {
        _audio.PlayPvs(component.ErrorSound, uid);
    }
}
