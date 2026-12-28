/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using System.Numerics;
using Content.Server.Atmos.EntitySystems;
using Content.Shared._WG.Liquids;
using Content.Shared.Chemistry;
using Content.Shared.Chemistry.Components;
using Content.Shared.FixedPoint;
using Content.Shared.Examine;
using Content.Shared.Damage.Components;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Content.Shared.Movement.Components;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Player;

namespace Content.Server._WG.Liquids;

/// <summary>Short-lived contamination on infinite sources. No puddle or solution entity is required.</summary>
public sealed partial class WGSeaSpillSystem : EntitySystem
{
    [Dependency] private WGLiquidSystem _water = default!;
    [Dependency] private TurfSystem _turf = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private AtmosphereSystem _air = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private ReactiveSystem _reactive = default!;
    [Dependency] private IGameTiming _time = default!;
    [Dependency] private Content.Shared.Damage.Systems.StaminaSystem _stamina = default!;
    [Dependency] private Content.Shared.Mobs.Systems.MobStateSystem _mobs = default!;

    private const int PatchLimit = 512;
    private const int DriftBudget = 64;
    private const int PatchCapacity = 200;
    private const int DilutionPerSecond = 10;
    private const int PlumeLimit = 48;
    private readonly record struct Cell(EntityUid Grid, Vector2i At);
    private readonly Dictionary<Cell, Solution> _patches = new();
    private readonly Queue<(Cell Key, Solution Patch)> _pending = new();
    private readonly List<(Cell Key, Solution Patch)> _moving = new(DriftBudget);
    private readonly HashSet<EntityUid> _swimmers = new();
    private readonly Dictionary<EntityUid, TimeSpan> _exposure = new();
    private readonly List<EntityUid> _due = new();
    private TimeSpan _next;
    private readonly HashSet<Cell> _plumes = new();
    private TimeSpan _plumeTick;
    private static float Depth(ContentTileDefinition def) => Math.Max(def.WGBedDepth, def.WGLiquidDepth);

    private void Plume(EntityUid grid, Vector2 origin, float depth, Color color, float strength)
    {
        var cell = origin.Floored();
        if (_time.CurTime >= _plumeTick)
        {
            _plumes.Clear();
            _plumeTick = _time.CurTime + TimeSpan.FromSeconds(0.2);
        }
        if (_plumes.Count >= PlumeLimit || !_plumes.Add(new Cell(grid, cell)))
            return;
        SendPlume(grid, origin, depth, color, strength);
    }

    private void SendPlume(EntityUid grid, Vector2 origin, float depth, Color color, float strength)
    {
        RaiseNetworkEvent(new WGPlumeEvent
        {
            Grid = GetNetEntity(grid),
            Origin = origin,
            Tint = color,
            Flow = Flow(grid, origin.Floored(), depth),
            Strength = Math.Clamp(strength, 0.28f, 1.3f),
        }, Filter.Pvs(new EntityCoordinates(grid, origin)));
    }

    /// <summary>Active contaminated cells.</summary>
    public int Active => _patches.Count;

    /// <summary>Total volume absorbed into the surrounding sea, including dilution on unloading.</summary>
    public double Diluted { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<InputMoverComponent, ExaminedEvent>(OnExamine);
        SubscribeLocalEvent<InputMoverComponent, WGLiquidContactEvent>(OnWet);
        SubscribeLocalEvent<StaminaComponent, MoveEvent>(OnLayerChange);
        SubscribeLocalEvent<StaminaComponent, MapInitEvent>(OnSwimmerInit);
        SubscribeLocalEvent<WGLiquidSurfaceComponent, TileChangedEvent>(OnTerrainChanged);
        SubscribeLocalEvent<WGLiquidSurfaceComponent, EntityTerminatingEvent>(OnShutdown);
    }

    /// <summary>Sample a smooth current field shared by swimmers, inspections and drifting spills.</summary>
    public Vector2 Flow(EntityUid grid, Vector2i at, float depth)
    {
        if (depth < 1f)
            return Vector2.Zero;
        var phase = TryComp<BiomeComponent>(grid, out var biome) ? (biome.Seed & 255) * 0.02454f : 0f;
        var angle = phase + 2.4f * MathF.Sin(at.Y * 0.048f + phase) + 1.1f * MathF.Sin(at.X * 0.034f - phase);
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }

    private Vector2i Drift(EntityUid grid, Vector2i at, float depth)
    {
        var flow = Flow(grid, at, depth);
        return Math.Abs(flow.X) > Math.Abs(flow.Y)
            ? new Vector2i(Math.Sign(flow.X), 0)
            : new Vector2i(0, Math.Sign(flow.Y));
    }

    /// <summary>Retire contamination before a new floor can reuse its column.</summary>
    private void OnTerrainChanged(Entity<WGLiquidSurfaceComponent> ent, ref TileChangedEvent ev)
    {
        if (_patches.Count == 0)
            return;
        foreach (var change in ev.Changes)
        {
            var key = new Cell(ent.Owner, change.GridIndices);
            if (change.OldTile.TypeId == change.NewTile.TypeId || !_patches.Remove(key, out var patch))
                continue;
            Diluted += patch.Volume.Float();
            if (ent.Comp.Columns.TryGetValue(key.At, out var column) && column.Infinite)
                _water.SetColumn(ev.Entity, key.At, default);
        }
    }

    private void OnShutdown(Entity<WGLiquidSurfaceComponent> ent, ref EntityTerminatingEvent args)
    {
        foreach (var (key, patch) in _patches)
        {
            if (key.Grid != ent.Owner)
                continue;
            Diluted += patch.Volume.Float();
            _patches.Remove(key);
        }
    }

    /// <summary>Return the remaining undiluted fraction of a spill for inspection.</summary>
    public Solution? At(EntityUid uid, Vector2i at) => _patches.GetValueOrDefault(new Cell(uid, at));

    /// <summary>Absorb spills into open water after ordinary tile reactions.</summary>
    public bool Absorb(TileRef tile, Solution input)
    {
        var def = _turf.GetContentTileDefinition(tile);
        if (Depth(def) <= 0 || !TryComp<MapGridComponent>(tile.GridUid, out var grid))
            return false;
        if (input.Contents.Count == 1 && (input.Contents[0].Reagent.Prototype == def.Reagent ||
            def.WGBedDepth > 0 && input.Contents[0].Reagent.Prototype == "Water"))
        {
            Diluted += input.Volume.Float();
            return true;
        }

        if ((def.WGBedDepth > 0 || def.WGLiquidDepth >= WGSwimming.MinimumDepth) && input.Volume >= 1)
        {
            Plume(tile.GridUid, (Vector2) tile.GridIndices + new Vector2(0.5f), Depth(def),
                input.GetColor(_proto), input.Volume.Float() / 25f);
        }
        Deposit(new Cell(tile.GridUid, tile.GridIndices), grid, def, input);
        return true;
    }

    private void Deposit(Cell key, MapGridComponent grid, ContentTileDefinition def, Solution input)
    {
        if (!_patches.TryGetValue(key, out var patch))
        {
            if (_patches.Count >= PatchLimit)
            {
                Diluted += input.Volume.Float();
                return;
            }
            _patches[key] = patch = new Solution();
            _pending.Enqueue((key, patch));
        }

        patch.AddSolution(input, _proto);
        if (patch.Volume > PatchCapacity)
        {
            Diluted += (patch.Volume - PatchCapacity).Float();
            patch.RemoveSolution(patch.Volume - PatchCapacity);
        }
        if (def.WGBedDepth > 0)
        {
            // Subscribe to floor edits without creating a second water surface above the bed.
            EnsureComp<WGLiquidSurfaceComponent>(key.Grid);
            return;
        }
        var tint = Color.InterpolateBetween(def.WGWaterColor, patch.GetColor(_proto).WithAlpha(1f), Math.Min(0.9f, patch.Volume.Float() / 50f));
        _water.SetColumn((key.Grid, grid), key.At, new WGLiquidColumn(def.WGLiquidDepth, 0, tint, true));
        _water.RefreshTile((key.Grid, grid), key.At);
    }

    private void OnSwimmerInit(Entity<StaminaComponent> ent, ref MapInitEvent args)
    {
        if (_water.InOpenSea(ent, Transform(ent), out _)) // SCM
            TrackDiver(ent);
    }

    private void OnLayerChange(Entity<StaminaComponent> ent, ref MoveEvent args)
    {
        if (args.OldPosition.EntityId != args.NewPosition.EntityId &&
            _water.InOpenSea(ent, args.Component, out _)) // SCM
            TrackDiver(ent);
    }

    /// <summary>Divers can stop treading but must reach a dry deck or shallow water to rest.</summary>
    private void TrackDiver(Entity<StaminaComponent> ent)
    {
        _swimmers.Add(ent.Owner);
        HoldRecovery(ent.Owner, ent.Comp);
    }

    /// <summary>Keep exhausted swimmers from recovering while their head is underwater.</summary>
    internal void HoldRecovery(EntityUid uid, StaminaComponent stamina)
    {
        if (stamina.Critical || stamina.StaminaDamage <= 0f || stamina.NextUpdate >= _time.CurTime + TimeSpan.FromSeconds(1.5))
            return;
        stamina.NextUpdate = _time.CurTime + TimeSpan.FromSeconds(3);
        Dirty(uid, stamina);
    }

    /// <summary>Read the water touching the swimmer once per contact.</summary>
    internal WaterSample Sample(EntityUid uid, WGLiquidColumn column)
    {
        var xf = Transform(uid);
        // SCM-start
        var below = _water.InOpenSea(uid, xf, out _);
        if ((!below && column.Depth <= 0f) || xf.GridUid is not { } grid ||
            !TryComp<MapGridComponent>(grid, out var map) || !_map.TryGetTileRef(grid, map, xf.Coordinates, out var tile))
            return default;

        var at = tile.GridIndices;
        // SCM-end
        if (below)
            return new(grid, WGSwimming.MinimumDepth, true, At(grid, at), "Water");
        if (column.Flood)
            return new(grid, column.Depth, false, null, CompOrNull<WGFloodComponent>(grid)?.Reagent);
        if (column.Infinite)
            return new(grid, column.Depth, true, At(grid, at), _turf.GetContentTileDefinition(tile).Reagent?.Id); // SCM
        return new(grid, column.Depth, false, null, null);
    }

    /// <summary>Shared chemistry for rinsing, firefighting, inspection and touch exposure.</summary>
    internal readonly record struct WaterSample(EntityUid Grid, float Depth, bool Sea, Solution? Mix, string? Reagent)
    {
        internal bool Clean => Mix != null
            ? Mix.Volume > 0 && Mix.GetTotalPrototypeQuantity("Water") == Mix.Volume && (!Sea || Reagent == "Water")
            : Reagent == "Water";
    }

    /// <summary>Return the surrounding liquid temperature in kelvin, excluding dry compartments.</summary>
    public float? Immersion(EntityUid uid, out float fraction)
    {
        fraction = 0f;
        var xf = Transform(uid);
        if (xf.GridUid is not { } grid || !_water.Exposed(uid, xf, grid)) // SCM
            return null;
        if (_water.InOpenSea(uid, xf, out _)) // SCM
        {
            fraction = 1f;
            return 285.15f;
        }
        if (!HasComp<WGLiquidSurfaceComponent>(grid) && !HasComp<BiomeComponent>(grid) &&
            !_water.IsWet(uid))
            return null;
        var water = _water.Contact(uid);
        if (water.Depth <= 0f)
            return null;
        fraction = Math.Min(1f, water.Depth);
        if (water.Flood && HasComp<WGSwimBelowComponent>(xf.MapUid))
            return 285.15f;
        return 298.15f;
    }

    private void OnExamine(Entity<InputMoverComponent> ent, ref ExaminedEvent args)
    {
        if (!args.IsInDetailsRange || args.Examiner != ent.Owner || Immersion(ent, out _) is not { } kelvin)
            return;
        var xf = Transform(ent);
        // SCM-start
        var column = _water.Contact(ent, out var tile);
        var depth = _water.InOpenSea(ent, xf, out _) && !tile.Tile.IsEmpty
            ? _turf.GetContentTileDefinition(tile).WGBedDepth : column.Depth;
        // SCM-end
        args.PushMarkup(Loc.GetString("wg-water-reading", ("depth", MathF.Round(depth, 2)),
            ("temperature", (int) MathF.Round(kelvin - 273.15f))));
        if (column.Infinite && Drift(tile.GridUid, tile.GridIndices, depth) is var flow && flow != Vector2i.Zero) // SCM
            args.PushMarkup(Loc.GetString(flow == Vector2i.Right ? "wg-water-east" : flow == Vector2i.Left
                ? "wg-water-west" : flow == Vector2i.Up ? "wg-water-north" : "wg-water-south"));
        var water = Sample(ent, column);
        if (water.Clean)
            return;
        args.PushMarkup(Loc.GetString("wg-water-contaminated"));
    }

    private void OnWet(Entity<InputMoverComponent> ent, ref WGLiquidContactEvent args)
    {
        if (!args.Column.Flood && args.Column.Depth >= WGSwimming.MinimumDepth ||
            _water.InOpenSea(ent, Transform(ent), out _)) // SCM
            _swimmers.Add(ent);
        else
            _swimmers.Remove(ent);

        if (args.Column.Depth > 0 && !_exposure.ContainsKey(ent))
            Expose(ent, args.Column);
    }

    /// <summary>Apply a depth-scaled touch sample without consuming the shared reservoir.</summary>
    private void Expose(EntityUid target, WGLiquidColumn column)
    {
        _exposure.Remove(target);
        if (TerminatingOrDeleted(target))
            return;
        var water = Sample(target, column);
        if (water.Depth <= 0 || water.Clean)
            return;
        var dose = FixedPoint2.New(Math.Clamp(water.Depth * 2f, 0.5f, 2f));
        var mix = water.Mix;
        Solution sample;
        if (mix != null && mix.Volume > 0 && mix.Volume > mix.GetTotalPrototypeQuantity("Water"))
            sample = mix.Clone().SplitSolution(FixedPoint2.Min(dose, mix.Volume));
        else
        {
            var reagent = water.Reagent;
            if (reagent == null || reagent == "Water")
                return;
            sample = new Solution(reagent, dose);
        }

        _exposure[target] = _time.CurTime + TimeSpan.FromSeconds(2);
        _reactive.DoEntityReaction(target, sample, ReactionMethod.Touch);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_time.CurTime < _next || _pending.Count == 0 && _swimmers.Count == 0 && _exposure.Count == 0)
            return;
        _next = _time.CurTime + TimeSpan.FromSeconds(1);
        foreach (var (uid, due) in _exposure)
        {
            if (_time.CurTime >= due)
                _due.Add(uid);
        }
        foreach (var uid in _due)
            Expose(uid, TerminatingOrDeleted(uid) ? default : _water.Contact(uid));
        _due.Clear();
        // Touch reactions can change contact while this batch is running.
        _due.AddRange(_swimmers);
        foreach (var uid in _due)
        {
            if (TerminatingOrDeleted(uid))
            {
                _swimmers.Remove(uid);
                continue;
            }
            var xf = Transform(uid);
            TryComp<StaminaComponent>(uid, out var stamina);
            if (stamina != null && xf.GridUid is { } grid && _water.InOpenSea(uid, xf, out var at)) // SCM
            {
                HoldRecovery(uid, stamina);
                if (!_exposure.ContainsKey(uid) && At(grid, at) != null) // SCM
                    Expose(uid, default);
                continue;
            }
            if (!TryComp<PhysicsComponent>(uid, out var body) ||
                _water.Contact(uid, out var tile) is not { Flood: false, Depth: >= WGSwimming.MinimumDepth } column)
            {
                _swimmers.Remove(uid);
                continue;
            }
            if (stamina != null)
                TreadWater(uid, stamina);
            if (!column.Infinite || xf.ParentUid != tile.GridUid) // SCM
                continue;
            var flow = Flow(tile.GridUid, tile.GridIndices, column.Depth);
            _physics.ApplyLinearImpulse(uid, (Vector2) flow * (0.45f * body.Mass), body: body);
        }
        _due.Clear();
        Step();
    }

    /// <summary>Charge for keeping the head up even at rest. The shore restores ordinary recovery.</summary>
    private void TreadWater(EntityUid uid, StaminaComponent stamina)
    {
        if (stamina.Critical || _mobs.IsIncapacitated(uid) || _water.Supported(uid))
            return;

        if (WGSwimming.Reserve(stamina) > 0f)
            SpendEffort(uid, stamina, WGSwimming.EffortPerSecond);
        else
            HoldRecovery(uid, stamina);
    }

    /// <summary>Apply swimming modifiers and leave enough stamina to avoid combat paralysis.</summary>
    internal void SpendEffort(EntityUid uid, StaminaComponent stamina, float cost)
    {
        _stamina.TakeStaminaDamage(uid, Math.Min(WGSwimming.Reserve(stamina), cost * _water.SwimmingModifiers(uid).Effort),
            stamina, visual: false, immediate: false);
    }

    /// <summary>Dilute every live patch once per second. Only drift and its obstruction checks are time-sliced.</summary>
    public void Step()
    {
        // Detach the entire batch so a downstream neighbour cannot carry the same sample twice.
        _moving.Clear();
        var count = _pending.Count;
        for (var i = 0; i < count; i++)
        {
            var (key, patch) = _pending.Dequeue();
            if (_patches.GetValueOrDefault(key) != patch)
                continue;
            var loss = FixedPoint2.Min(DilutionPerSecond, patch.Volume);
            patch.RemoveSolution(loss);
            Diluted += loss.Float();
            if (patch.Volume > 0 && _moving.Count >= DriftBudget)
            {
                _pending.Enqueue((key, patch));
                continue;
            }

            _patches.Remove(key);
            if (patch.Volume > 0)
                _moving.Add((key, patch));
            if (TryComp<WGLiquidSurfaceComponent>(key.Grid, out var surface) &&
                surface.Columns.TryGetValue(key.At, out var column) && column.Infinite &&
                TryComp<MapGridComponent>(key.Grid, out var grid))
                _water.SetColumn((key.Grid, grid), key.At, default);
        }

        foreach (var (key, patch) in _moving)
        {
            var uid = key.Grid;
            if (!TryComp<MapGridComponent>(uid, out var grid))
                continue;
            if (!_map.TryGetTile(grid, key.At, out var tile) || Depth(_turf.GetContentTileDefinition(tile)) <= 0)
            {
                Diluted += patch.Volume.Float();
                continue;
            }

            var def = _turf.GetContentTileDefinition(tile);
            var to = key.At + Drift(uid, key.At, Depth(def));
            if (to != key.At && _map.TryGetTile(grid, to, out var next) &&
                Depth(_turf.GetContentTileDefinition(next)) >= 1 &&
                !_air.IsTileAirBlocked(uid, key.At, mapGridComp: grid) && !_air.IsTileAirBlocked(uid, to, mapGridComp: grid))
                Deposit(new Cell(uid, to), grid, _turf.GetContentTileDefinition(next), patch);
            else
                Deposit(key, grid, def, patch);
        }
        _moving.Clear();
    }
}
