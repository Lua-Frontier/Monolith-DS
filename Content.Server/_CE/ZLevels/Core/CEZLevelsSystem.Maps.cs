/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using System.Linq;
using Content.Server._CE.ZLevels.PVS;
using Content.Shared._CE.ZLevels.Core.Components;
using JetBrains.Annotations;
using Robust.Shared.Map.Components; // LuaM
using Robust.Shared.Prototypes;

namespace Content.Server._CE.ZLevels.Core;

public sealed partial class CEZLevelsSystem
{
    /// <summary>
    /// Creates a new zLevel Map Network entity
    /// </summary>
    [PublicAPI]
    public Entity<CEZMapNetworkComponent> CreateMapNetwork(ComponentRegistry? components = null)
    {
        var ent = Spawn();

        var zLevel = EnsureComp<CEZMapNetworkComponent>(ent);
        EnsureComp<CEPvsOverrideComponent>(ent);

        zLevel.Components = components ?? new ComponentRegistry();

        return (ent, zLevel);
    }

    /// <summary>
    /// Attempts to add the specified maps to the zNetwork network at the specified depths
    /// </summary>
    [PublicAPI]
    public bool TryAddMapsIntoNetwork(Entity<CEZMapNetworkComponent> network, Dictionary<EntityUid, int> maps)
    {
        // LuaM-start: reject the whole batch before registering a map or running its MapInit.
        if (TerminatingOrDeleted(network.Owner) || EntityManager.IsQueuedForDeletion(network.Owner)
            || !TryComp<CEZMapNetworkComponent>(network.Owner, out var state) || state != network.Comp)
            return false;

        var depths = new HashSet<int>();
        foreach (var (mapUid, depth) in maps)
        {
            if (TerminatingOrDeleted(mapUid) || EntityManager.IsQueuedForDeletion(mapUid) || !HasComp<MapComponent>(mapUid)
                || TryGetMapNetwork(mapUid, out _) || state.ZLevelByEntity.ContainsKey(mapUid)
                || state.ZLevels.ContainsKey(depth) || !depths.Add(depth))
            {
                Log.Warning($"Cannot add map {mapUid} to z-network {network.Owner} at depth {depth}: invalid map, membership or depth.");
                return false;
            }
        }

        if (maps.Count == 0)
            return true;

        var min = depths.Min();
        var max = depths.Max();
        if (state.ZLevels.Count > 0)
        {
            min = Math.Min(min, state.ZLevels.Keys.Min());
            max = Math.Max(max, state.ZLevels.Keys.Max());
        }

        // SortedZLevels has a slot for every depth, including gaps.
        if ((long) max - min >= Array.MaxLength)
            return false;

        foreach (var (mapUid, depth) in maps)
        {
            state.ZLevels.Add(depth, mapUid);
            state.ZLevelByEntity.Add(mapUid, depth);
            var level = EnsureComp<CEZMapComponent>(mapUid);
            level.Depth = depth;
            level.NetworkUid = network;
        }

        state.SortedMin = min;
        state.SortedMax = max;
        state.SortedZLevels.Clear();
        state.SortedZLevels.AddRange(Enumerable.Repeat(EntityUid.Invalid, max - min + 1));
        foreach (var (depth, uid) in state.ZLevels)
        {
            if (uid is not { } map || !TryComp<CEZMapComponent>(map, out var level))
                continue;

            state.SortedZLevels[depth - min] = map;
            var above = depth < max ? state.ZLevels.GetValueOrDefault(depth + 1) : null;
            var below = depth > min ? state.ZLevels.GetValueOrDefault(depth - 1) : null;
            if (!maps.ContainsKey(map) && level.MapAbove == above && level.MapBelow == below)
                continue;

            level.MapAbove = above;
            level.MapBelow = below;
            Dirty(map, level);
        }

        Dirty(network);
        foreach (var (mapUid, depth) in maps)
        {
            var ev = new CEMapAddedIntoZNetworkEvent(network, depth);
            RaiseLocalEvent(mapUid, ref ev);
        }

        RaiseLocalEvent(network, new CEZLevelMapNetworkUpdatedEvent());

        return true;
        // LuaM-end
    }

    /// <summary>
    /// Returns the map entity at a specific depth within a z-network, or false if none exists.
    /// </summary>
    [PublicAPI]
    public bool TryGetMapAtDepth(Entity<CEZMapNetworkComponent?> network, int depth, out EntityUid mapUid)
    {
        mapUid = EntityUid.Invalid;

        if (!Resolve(network, ref network.Comp, false) ||
            !network.Comp.ZLevels.TryGetValue(depth, out var uid) ||
            uid is not { } validUid)
            return false;

        mapUid = validUid;
        return true;
    }

    /// <summary>
    /// Deletes a map z-network: queues deletion of all maps in the network, then the network entity itself.
    /// </summary>
    [PublicAPI]
    public void DeleteMapNetwork(EntityUid networkUid)
    {
        if (!TryComp<CEZMapNetworkComponent>(networkUid, out var zNet))
        {
            Log.Error($"CEZLevelsSystem: entity {networkUid} does not have CEZLevelsNetworkComponent.");
            return;
        }

        foreach (var (_, mapUid) in zNet.ZLevels)
        {
            if (mapUid != null)
                QueueDel(mapUid.Value);
        }

        QueueDel(networkUid);
    }

    // LuaM-start: a map deleted on its own stayed in the network, and the network state (sent to every player
    // every tick) then logged an error with a stack trace each time, flooding the log until the server ran out of memory
    private void OnZMapTerminating(Entity<CEZMapComponent> ent, ref EntityTerminatingEvent args)
    {
        var networkUid = ent.Comp.NetworkUid;
        if (TerminatingOrDeleted(networkUid) || !TryComp<CEZMapNetworkComponent>(networkUid, out var network))
            return;

        if (network.ZLevelByEntity.Remove(ent.Owner, out var depth))
        {
            network.ZLevels.Remove(depth);

            if (network.ZLevels.TryGetValue(depth + 1, out var above)
                && TryComp<CEZMapComponent>(above, out var aboveComp)
                && aboveComp.MapBelow == ent.Owner)
            {
                aboveComp.MapBelow = null;
                Dirty(above.Value, aboveComp);
            }

            if (network.ZLevels.TryGetValue(depth - 1, out var below)
                && TryComp<CEZMapComponent>(below, out var belowComp)
                && belowComp.MapAbove == ent.Owner)
            {
                belowComp.MapAbove = null;
                Dirty(below.Value, belowComp);
            }
        }

        var sorted = network.SortedZLevels;
        for (var i = 0; i < sorted.Count; i++)
        {
            if (sorted[i] == ent.Owner)
                sorted[i] = EntityUid.Invalid;
        }

        Dirty(networkUid, network);
    }
    // LuaM-end
}

/// <summary>
/// Called on ZLevel Network Entity, when maps added or removed from network
/// </summary>
public sealed class CEZLevelMapNetworkUpdatedEvent : EntityEventArgs;

/// <summary>
/// Called on map, when it added to ZNetwork
/// </summary>
[ByRefEvent]
public readonly struct CEMapAddedIntoZNetworkEvent(Entity<CEZMapNetworkComponent> network, int depth)
{
    public readonly Entity<CEZMapNetworkComponent> Network = network;
    public readonly int Depth = depth;
}
