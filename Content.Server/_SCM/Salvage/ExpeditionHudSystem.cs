using System.Numerics;
using Content.Server.Salvage.Expeditions;
using Content.Server.Salvage.Expeditions.Structure;
using Content.Shared._SCM.Salvage;
using Content.Shared._NF.CCVar;
using Content.Shared.Cargo.Components;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.Salvage;

/// <summary>
/// Keeps <see cref="ExpeditionHudComponent"/> of expedition maps up to date. Called by the salvage system when the
/// expedition is generated, when its objectives change and when it is finished early.
/// </summary>
public sealed partial class ExpeditionHudSystem : EntitySystem
{
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private IConfigurationManager _cfg = default!;

    /// <summary>
    /// Fills the HUD info once the expedition map and its objectives are spawned.
    /// </summary>
    public void Setup(EntityUid mapUid)
    {
        if (!TryComp<SalvageExpeditionComponent>(mapUid, out var expedition))
            return;

        var hud = EnsureComp<ExpeditionHudComponent>(mapUid);
        var objectives = GetObjectives(mapUid);

        hud.EndTime = expedition.EndTime;
        hud.MissionType = expedition.MissionParams.MissionType;
        hud.ObjectiveTotal = objectives?.Count ?? 0;
        hud.ObjectiveRemaining = hud.ObjectiveTotal;
        // All objectives of a mission are the same structure or a single megafauna.
        hud.ObjectiveName = objectives is { Count: > 0 } ? Name(objectives[0]) : null;
        hud.Completed = expedition.Completed;
        hud.DungeonDirection = expedition.DungeonLocation != Vector2.Zero ? expedition.DungeonLocation.GetDir() : null;
        hud.Reward = GetReward(expedition);
        Publish(mapUid, hud); // SCM
    }

    public void SetObjectives(EntityUid mapUid, int remaining, bool completed)
    {
        if (!TryComp<ExpeditionHudComponent>(mapUid, out var hud))
            return;

        hud.ObjectiveRemaining = remaining;
        hud.Completed = completed;
        Publish(mapUid, hud); // SCM
    }

    public void SetEndTime(EntityUid mapUid, TimeSpan endTime)
    {
        if (!TryComp<ExpeditionHudComponent>(mapUid, out var hud))
            return;

        hud.EndTime = endTime;
        Publish(mapUid, hud); // SCM
    }

    // SCM-start
    private void Publish(EntityUid mapUid, ExpeditionHudComponent hud)
    {
        Dirty(mapUid, hud);
        if (!TryComp<SalvageExpeditionComponent>(mapUid, out var mission))
            return;

        PublishLayer(mapUid, mission.Basement, hud);
        PublishLayer(mapUid, mission.Airspace, hud);
        foreach (var transit in mission.TransitMaps)
            PublishLayer(mapUid, transit, hud);
    }

    internal void PublishLayer(EntityUid surface, EntityUid? layer, ExpeditionHudComponent? hud = null)
    {
        if (layer is not { } map || TerminatingOrDeleted(map) || !Resolve(surface, ref hud, false))
            return;

        var copy = EnsureComp<ExpeditionHudComponent>(map);
        copy.Surface = surface;
        copy.EndTime = hud.EndTime;
        copy.MissionType = hud.MissionType;
        copy.ObjectiveTotal = hud.ObjectiveTotal;
        copy.ObjectiveRemaining = hud.ObjectiveRemaining;
        copy.ObjectiveName = hud.ObjectiveName;
        copy.Completed = hud.Completed;
        copy.Reward = hud.Reward;
        Dirty(map, copy);
    }

    public void Clear(EntityUid surface, SalvageExpeditionComponent mission)
    {
        if (!TerminatingOrDeleted(surface))
            RemCompDeferred<ExpeditionHudComponent>(surface);
        if (mission.Basement is { } lower && !TerminatingOrDeleted(lower))
            RemCompDeferred<ExpeditionHudComponent>(lower);
        if (mission.Airspace is { } air && !TerminatingOrDeleted(air))
            RemCompDeferred<ExpeditionHudComponent>(air);
        foreach (var transit in mission.TransitMaps)
        {
            if (!TerminatingOrDeleted(transit))
                RemCompDeferred<ExpeditionHudComponent>(transit);
        }
    }
    // SCM-end

    private List<EntityUid>? GetObjectives(EntityUid mapUid)
    {
        if (TryComp<SalvageStructureExpeditionComponent>(mapUid, out var structure))
            return structure.Structures;

        if (TryComp<SalvageEliminationExpeditionComponent>(mapUid, out var elimination))
            return elimination.Megafauna;

        return null;
    }

    /// <summary>
    /// Expedition rewards are cases of credits, each worth its static price.
    /// </summary>
    private int GetReward(SalvageExpeditionComponent expedition)
    {
        if (!_cfg.GetCVar(NFCCVars.SalvageExpeditionRewardsEnabled))
            return 0;

        var reward = 0.0;
        foreach (var id in expedition.Rewards)
        {
            if (_proto.TryIndex<EntityPrototype>(id, out var proto)
                && proto.TryComp<StaticPriceComponent>(out var price, _factory))
                reward += price.Price;
        }

        return (int) reward;
    }
}
