/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207 (810f086f60), Happyowl93 and pepe.
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Content.Shared._WG.GroundCover;
using Content.Shared._WG.Liquids;
using Robust.Shared.Map.Components;

namespace Content.Client._SCM.Liquids;

/// <summary>Apply a replacement chunk, including clearing cells that have dried since the last snapshot.</summary>
public sealed partial class WGLiquidNetworkSystem : EntitySystem
{
    [Dependency] private WGLiquidSystem _liquids = default!;

    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private TurfSystem _turf = default!;

    private readonly Dictionary<EntityUid, Dictionary<Vector2i, bool>> _terrain = new();
    private const int MissingLimit = 1024;
    private readonly Dictionary<NetEntity, LinkedListNode<NetEntity>> _missing = new();
    private readonly LinkedList<NetEntity> _waiting = new();
    private readonly bool[] _present = new bool[WGSnowCover.ChunkArea];
    private readonly Dictionary<EntityUid, Dictionary<Vector2i, byte[]>> _received = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<WGLiquidChunkMessage>(OnSnapshot);
        SubscribeLocalEvent<GridStartupEvent>(OnGridStartup);
        SubscribeLocalEvent<GridRemovalEvent>(args => _terrain.Remove(args.EntityUid));
        SubscribeLocalEvent<TileChangedEvent>(OnTerrain);
        SubscribeLocalEvent<WGLiquidSurfaceComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnTerrain(ref TileChangedEvent ev)
    {
        if (!_terrain.TryGetValue(ev.Entity.Owner, out var cached) || cached.Count == 0)
            return;
        foreach (var change in ev.Changes)
            cached.Remove(WGSnowCover.ChunkOf(change.GridIndices));
    }

    /// <summary>Ordinary water tiles retain their original rendering and gameplay.</summary>
    public static bool HasOcean(IEntityManager entities, EntityUid grid) =>
        entities.HasComponent<WGSwimSurfaceComponent>(grid) ||
        entities.HasComponent<WGSwimBelowComponent>(grid) ||
        entities.TryGetComponent<WGLiquidSurfaceComponent>(grid, out var water) && (water.Columns.Count > 0 || water.Pools.Count > 0); // SCM

    /// <summary>Classify visible terrain once per chunk. Active floods bypass the cache.</summary>
    public bool HasSurface(Entity<MapGridComponent> grid, Vector2i index)
    {
        // SCM-start
        if (TryComp<WGLiquidSurfaceComponent>(grid, out var water) && water.Pools.ContainsKey(index))
            return true;
        // SCM-end
        if (_received.TryGetValue(grid.Owner, out var dynamicChunks) && dynamicChunks.ContainsKey(index))
            return true;
        if (!_terrain.TryGetValue(grid.Owner, out var cached))
            _terrain[grid.Owner] = cached = new Dictionary<Vector2i, bool>();
        if (cached.TryGetValue(index, out var wet))
            return wet;

        var min = (Vector2) index * WGSnowCover.ChunkSize;
        var bounds = new Box2(min, min + new Vector2(WGSnowCover.ChunkSize));
        var tiles = _map.GetLocalTilesIntersecting(grid.Owner, grid.Comp, bounds);
        while (tiles.MoveNext(out var tile))
        {
            var def = _turf.GetContentTileDefinition(tile);
            if (def.WGLiquidDepth > 0f || def.WGBedDepth > 0f || def.ID is "WGBeachSand" or "FloorWater")
                return cached[index] = true;
        }
        return cached[index] = false;
    }

    /// <summary>Never let obsolete grid IDs prevent a newly missed snapshot from being retried.</summary>
    private void Remember(NetEntity grid)
    {
        if (_missing.ContainsKey(grid))
            return;
        if (_missing.Count >= MissingLimit)
        {
            _missing.Remove(_waiting.First!.Value);
            _waiting.RemoveFirst();
        }
        _missing.Add(grid, _waiting.AddLast(grid));
    }

    private void OnShutdown(Entity<WGLiquidSurfaceComponent> ent, ref ComponentShutdown args)
    {
        _received.Remove(ent.Owner);
        if (ent.Comp.Columns.Count > 0)
            Remember(GetNetEntity(ent));
    }

    private void OnSnapshot(WGLiquidChunkMessage message)
    {
        if (!TryGetEntity(message.Grid, out var uid) || !TryComp<MapGridComponent>(uid, out var grid))
        {
            if (message.Cells.Length > 0)
                Remember(message.Grid);
            return;
        }

        // Validate the complete change before applying any columns.
        if (message.Cells.Length % 2 != 0 || message.Cells.Length > WGSnowCover.ChunkArea * 2)
            return;
        for (var i = 1; i < message.Cells.Length; i += 2)
        {
            if (message.Cells[i] >= message.Palette.Length)
                return;
        }

        // Walk only the previous and current wet cells, even for a single drifting patch.
        var owner = uid.Value;
        if (!_received.TryGetValue(owner, out var chunks))
        {
            if (message.Cells.Length == 0)
                return;
            _received[owner] = chunks = new();
        }

        Array.Clear(_present, 0, _present.Length);
        for (var i = 0; i < message.Cells.Length; i += 2)
        {
            var index = message.Cells[i];
            _present[index] = true;
            _liquids.SetColumn((owner, grid), WGSnowCover.TileAt(message.Chunk, index), message.Palette[message.Cells[i + 1]]);
        }
        if (chunks.Remove(message.Chunk, out var previous))
        {
            for (var i = 0; i < previous.Length; i += 2)
            {
                if (!_present[previous[i]])
                    _liquids.SetColumn((owner, grid), WGSnowCover.TileAt(message.Chunk, previous[i]), default);
            }
        }
        if (message.Cells.Length != 0)
            chunks[message.Chunk] = message.Cells;
        else if (chunks.Count == 0)
            _received.Remove(owner);
    }

    /// <summary>A snapshot can arrive before its grid enters view. Retry only when that grid appears.</summary>
    private void OnGridStartup(GridStartupEvent args)
    {
        if (_missing.Count == 0)
            return;
        var grid = GetNetEntity(args.EntityUid);
        if (!_missing.Remove(grid, out var node))
            return;
        _waiting.Remove(node);
        RaiseNetworkEvent(new WGLiquidResyncMessage { Grid = grid });
    }
}
