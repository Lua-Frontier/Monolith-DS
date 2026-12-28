/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
// SCM-start
using System.Numerics;
using Content.Server.Decals;
using Content.Shared.Decals;
using Content.Shared.Paper;
// SCM-end
using Content.Server._DV.Planet;
using Content.Server._WG.Planets;
using Content.Server._WG.Planets.Atmosphere;
using Content.Server._WG.Planets.Bounds; // SCM
using Content.Server.Atmos.EntitySystems;
using Content.Server.Parallax;
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
using Content.Shared.Light.Components;
using Content.Shared.Parallax;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Liquids;

/// <summary>Links a surface and streamed seabed on the same planet network.</summary>
[RegisterComponent]
public sealed partial class WGOceanLayerComponent : Component
{
    /// <summary>The other end of a dive or ascent.</summary>
    public EntityUid Other;

    /// <summary>Whether this layer lies below the ocean surface.</summary>
    public bool Submerged;

    /// <summary>Mirror surface edits on the linked natural bottom.</summary>
    public WGPlanetSurfacePrototype? AutoTerrain;

    /// <summary>Radius reserved for visiting hulls.</summary>
    public float LandingRadius;

    /// <summary>Shoreline extensions and offshore islands from the surface recipe.</summary>
    public System.Numerics.Vector2[] IslandOffsets = Array.Empty<System.Numerics.Vector2>();

    /// <summary>Local centre of the landing site on both maps.</summary>
    public System.Numerics.Vector2 LandingCentre;

    /// <summary>Named encounter grids on both layers.</summary>
    public readonly Dictionary<string, EntityUid> Sites = new();
    public bool LandingPlaced; // SCM
}

/// <summary>Builds the underwater level through the planet network's lower-layer event.</summary>
public sealed partial class WGOceanSystem : EntitySystem
{
    [Dependency] private PlanetSystem _planet = default!;
    [Dependency] private BiomeSystem _biome = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private DecalSystem _landingDecals = default!; // SCM

    public override void Initialize()
    {
        base.Initialize();
        InitializeDiving();
        InitializeSalvage();
        InitializeSinking();
        SubscribeLocalEvent<WGOceanLayerComponent, MapInitEvent>(OnOceanInit, after: new[] { typeof(BiomeSystem) });
        InitializeSites(); // SCM
        SubscribeLocalEvent<WGTerrainOpenTilesEvent>(OnOpenTiles);
        SubscribeLocalEvent<WGPlanetLowerLayersEvent>(OnLayers);
        // SCM-start
        SubscribeLocalEvent<WGPlanetNetworkBuiltEvent>(OnBuilt, before: new[] { typeof(WGTerrainAtmosphereSystem) },
            after: new[] { typeof(WGPlanetPreloadSystem), typeof(WGPlanetBoundsSystem) });
        // SCM-end
        SubscribeLocalEvent<WGOceanLayerComponent, TileChangedEvent>(OnOceanPaint);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        UpdateSinking();
        RegrowBeds();
        UpdateSwimActions();
    }

    /// <summary>Ocean and seabed tiles share the surrounding terrain's atmosphere.</summary>
    private void OnOpenTiles(ref WGTerrainOpenTilesEvent args)
    {
        if (!HasComp<WGOceanLayerComponent>(args.Map))
            return;

        foreach (var id in new[] { "FloorPlanetGrass", "WGFloorVerdaMeadowGrass", "FloorPlanetGrassVerdansk", // SCM
                     "FloorGrass", "WGBeachSand", "WGSeaShallows", "WGSeaReef", "WGSea", "WGSeaTrench",
                     "WGSandBed", "WGReefBed", "WGChannelBed", "WGTrenchBed", "WGIslandBase" })
            args.Tiles.Add(id);
    }

    private void OnLayers(ref WGPlanetLowerLayersEvent args)
    {
        if (args.Surface.Seabed is not { } seabed)
            return;
        var below = _planet.SpawnPlanet(seabed, runMapInit: false);
        _biome.SetSeed(below, Comp<BiomeComponent>(below), args.Surface.Seed ?? 0);
        EnsureComp<Content.Shared._WG.Liquids.WGSwimBelowComponent>(below);
        // Streamed terrain has no hull bounds. Index only player-built floors as they change.
        var flood = EnsureComp<WGFloodComponent>(below);
        flood.Seabed = true;
        flood.Reindex = false;
        EnsureComp<WGSwimSurfaceComponent>(args.Ground);
        var ocean = EnsureComp<WGOceanLayerComponent>(args.Ground);
        ocean.Other = below;
        var floor = EnsureComp<WGOceanLayerComponent>(below);
        if (args.Surface.AutomaticSeabed)
            ocean.AutoTerrain = floor.AutoTerrain = args.Surface;
        ocean.LandingCentre = floor.LandingCentre = args.Centre;
        ocean.LandingRadius = floor.LandingRadius = args.Surface.LandingIsland;
        ocean.IslandOffsets = floor.IslandOffsets = args.Surface.IslandOffsets;
        floor.Other = args.Ground;
        floor.Submerged = true;
        args.Lower.Add(below);
    }

    /// <summary>Biome map init rebuilds the template before orbit copies it for radar.</summary>
    private void OnOceanInit(Entity<WGOceanLayerComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.Submerged && ent.Comp.AutoTerrain != null)
            return;
        _biome.WgLandingIsland(ent.Owner, ent.Comp.LandingCentre, ent.Comp.LandingRadius, ent.Comp.Submerged, ent.Comp.IslandOffsets);
    }

    /// <summary>Mirror brush strokes on existing terrain without loading a chunk or overwriting a custom floor.</summary>
    private void OnOceanPaint(Entity<WGOceanLayerComponent> ent, ref TileChangedEvent args)
    {
        if (ent.Comp.Submerged)
            return;

        foreach (var change in args.Changes)
        {
            if (change.OldTile.IsEmpty || change.NewTile.IsEmpty)
                continue;

            var previous = _turf.GetContentTileDefinition(change.OldTile);
            var surface = _turf.GetContentTileDefinition(change.NewTile);
            if (previous.WGLiquidDepth < WGSwimming.MinimumDepth && surface.WGLiquidDepth >= WGSwimming.MinimumDepth)
                QueueUnsupported(_map.GridTileToLocal(ent, args.Entity.Comp, change.GridIndices), ent);

            var below = ent.Comp.Other;
            if (ent.Comp.AutoTerrain == null || !TryComp<MapGridComponent>(below, out var grid))
                continue;
            var oldBed = previous.WGSeabedTile;
            var newBed = surface.WGSeabedTile;
            // Only the island brushes build foundations. Decks and other construction leave the column intact.
            if (newBed == null && surface.ID != "FloorGrass" && !IsIslandSoil(surface.ID)) // SCM
                continue;

            var at = change.GridIndices;
            if (_map.TryGetTile(grid, at, out var current) && !current.IsEmpty)
            {
                var existing = _turf.GetContentTileDefinition(current);
                if (oldBed is { } expected ? existing.ID != expected.Id :
                    existing.ID != "WGIslandBase" && existing.WGBedDepth <= 0f)
                    continue;
            }

            var bed = _proto.Index(newBed ?? "WGIslandBase");
            _map.SetTile(below, grid, at, new Tile(bed.TileId, variant: (byte) (change.NewTile.Variant % bed.Variants)));
        }
    }

    // SCM-start
    private static bool IsIslandSoil(string tile) =>
        tile is "WGBeachSand" or "FloorPlanetGrass" or "WGFloorVerdaMeadowGrass" or "FloorPlanetGrassVerdansk";

    private static Vector2i BeaconPosition(WGOceanLayerComponent sea, Vector2i centre)
    {
        foreach (var offset in sea.IslandOffsets)
        {
            if (offset.X > 0 && offset.Y < 0)
                return centre + offset.Floored();
        }
        return centre;
    }

    private bool PlaceLanding(EntityUid ground, WGOceanLayerComponent sea, Vector2i centre,
        Vector2i dock, Vector2i shelter)
    {
        if (sea.LandingPlaced)
            return true;

        var grid = Comp<MapGridComponent>(ground);
        var radius = (int) sea.LandingRadius;
        var beacon = BeaconPosition(sea, centre);
        var pier = centre + new Vector2i(radius + 4, 0);
        if (radius < 8 || beacon == centre || !Loaded(beacon, 3) || !Loaded(centre, radius + 11) ||
            !Loaded(pier + new Vector2i(8, 0), 8))
            return false;

        GrowIslandFlora(ground, grid, centre, radius);

        // A three-wide catwalk over the original water, widening to a five-wide rescue platform.
        for (var x = 0; x < 16; x++)
        {
            var side = x < 11 ? 1 : 2;
            for (var y = -side; y <= side; y++)
            {
                var edge = Math.Abs(y) == side;
                var tile = pier + new Vector2i(x, y);
                var panel = (x, y) switch
                {
                    (3 or 8, -1) or (5 or 9, 1) or (13, -2 or 2) => "SCMNerisPierFender",
                    _ when edge => "SCMNerisPierEdge",
                    (0 or 4 or 9 or 15, 0) or (11, 1) or (14, -1) => "SCMNerisPierPatched",
                    (2 or 7 or 13, 0) or (12 or 13, -1) => "SCMNerisPierStained",
                    (3 or 11, 0) or (13, 1) => "SCMNerisPierLitter",
                    _ => "SCMNerisPier",
                };
                var deck = Put(panel, tile);
                if (y == side)
                    _transform.SetLocalRotation(deck, Angle.FromDegrees(180));
                else if (!edge)
                    _transform.SetLocalRotation(deck, Angle.FromDegrees((x + y) % 4 * 90));
                if (edge && x is 1 or 6 or 11 or 15)
                    Put("SCMNerisMarker", tile);
                if (y == -1 && x is 4 or 5 or 9 or 10)
                    Put("AuroraRopeRailing", tile);
                if (y == 1 && x is 3 or 4 or 7 or 8)
                    _transform.SetLocalRotation(Put("AuroraRopeRailing", tile), Angle.FromDegrees(180));
            }
        }
        Put("DarkPackBollardDual", pier + new Vector2i(2, -1));
        Put("DarkPackBollardDualGrey", pier + new Vector2i(14, -2));
        Put("N14DecorFloorPallet", pier + new Vector2i(3, 1));
        Put("N14DecorBarrels", pier + new Vector2i(7, -1));
        var cache = pier + new Vector2i(12, 1);
        Put("SCMNerisRescueCache", cache);
        Put("RMCBarrelBlue", pier + new Vector2i(12, -1));
        Put("RMCBarrelRed", pier + new Vector2i(13, -1));
        Put("CrateWood", pier + new Vector2i(2, 1));
        Put("FishingRod", pier + new Vector2i(14, 1));
        WritePierNote(Put("Paper", pier + new Vector2i(13, 1)), dock - cache, shelter - cache);

        for (var x = -2; x <= 2; x++)
        for (var y = -2; y <= 2; y++)
        {
            var tile = beacon + new Vector2i(x, y);
            Put("SCMNerisPier", tile);
            if (Math.Abs(x) == 2 && Math.Abs(y) == 2)
                Put("SCMNerisMarker", tile);
        }
        Put("SCMNerisBeacon", beacon);
        Put("SCMNerisRescueCache", beacon + new Vector2i(-1, -1));
        Put("ToolboxEmergencyFilled", beacon + new Vector2i(1, 1));
        sea.LandingPlaced = true;
        return true;

        bool Loaded(Vector2i at, int half)
        {
            for (var x = -half; x <= half; x++)
            for (var y = -half; y <= half; y++)
            {
                if (!_map.TryGetTile(grid, at + new Vector2i(x, y), out var tile) || tile.IsEmpty)
                    return false;
            }
            return true;
        }

        EntityUid Put(EntProtoId prototype, Vector2i at) =>
            SpawnAttachedTo(prototype, _map.GridTileToLocal(ground, grid, at));
    }

    private void WritePierNote(EntityUid note, Vector2i dock, Vector2i shelter)
    {
        _meta.SetEntityName(note, Loc.GetString("wg-liquids-pier-note"));
        _paper.SetContent((note, Comp<PaperComponent>(note)), Loc.GetString("wg-liquids-pier-note-content",
            ("pontoonBearing", Bearing(dock)), ("pontoonRange", (int) MathF.Round(dock.Length)),
            ("shelterBearing", Bearing(shelter)), ("shelterRange", (int) MathF.Round(shelter.Length))));

        static int Bearing(Vector2 offset) =>
            ((int) MathF.Round(MathF.Atan2(offset.X, offset.Y) * 180f / MathF.PI) + 360) % 360;
    }

    private void GrowIslandFlora(EntityUid ground, MapGridComponent grid, Vector2i centre, int radius)
    {
        var biome = Comp<BiomeComponent>(ground);
        var extent = radius + 11;
        var planted = new List<Vector2i>();
        var palms = new List<Vector2i>();
        EnsureComp<DecalGridComponent>(ground);
        for (var x = -extent; x <= extent; x++)
        for (var y = -extent; y <= extent; y++)
        {
            // Keep the arrival point, east beach path, north path and relay yard bare.
            var offset = new Vector2i(x, y);
            if (offset.LengthSquared <= 36 || x >= 0 && Math.Abs(y) <= 5 || y >= 0 && Math.Abs(x) <= 5 ||
                y >= radius - 4 && Math.Abs(x) <= 13)
                continue;

            var roll = unchecked((uint) BiomeSystem.WgTileSeed(biome.Seed, 0x4E4552, offset));
            var patch = MathF.Sin(.52f * x + .22f * y) + MathF.Sin(.46f * y - .18f * x) + MathF.Sin(.19f * x - .35f * y);
            var tree = patch > 0 && roll % 100 < 24 && RoomForPalm(offset);
            var grass = (roll >> 8) % 100;
            var at = centre + offset;
            if (!tree && grass >= (patch > .6f ? 22 : 2) || !_map.TryGetTile(grid, at, out var tile) || tile.IsEmpty)
                continue;

            var soil = _turf.GetContentTileDefinition(tile).ID;
            if (!IsIslandSoil(soil) || !tree && soil == "WGBeachSand" && grass >= 10 ||
                _map.GetAnchoredEntities(ground, grid, at).MoveNext(out _) ||
                _map.TryFindGridAt(ground, _map.GridTileToWorldPos(ground, grid, at), out var support, out _) && support != ground)
                continue;

            if (tree)
            {
                var id = ((roll >> 16) & 3) switch
                {
                    0 => "ChompTreeDesertPlanetMpalmtree",
                    1 => "ChompTreeDesertPlanetMpalmtreeb1",
                    2 => "ChompTreeDesertPlanetPalmtree1",
                    _ => "ChompTreeDesertPlanetSpalmtree",
                };
                var palm = SpawnAttachedTo(id, _map.GridTileToLocal(ground, grid, at));
                var xform = Transform(palm);
                if (!xform.Anchored && !_transform.AnchorEntity((palm, xform), (ground, grid), at))
                {
                    Del(palm);
                    continue;
                }
                palms.Add(offset);
            }
            else
            {
                var decal = ((roll >> 16) & 15) switch
                {
                    0 => "SCMNerisBloom",
                    1 or 2 => "SCMNerisShrub",
                    3 or 4 => "SCMNerisThicket",
                    5 => "SCMFloraChompFloraDesertPlanetShrub",
                    var n => n % 2 == 0 ? "SCMNerisGrass" : "SCMNerisGrassDense",
                };
                if (!_landingDecals.TryAddDecal(decal, new EntityCoordinates(ground, at), out _))
                    continue;
            }
            planted.Add(at);
        }

        // These decorations are laid once, outside the biome's per-chunk generation.
        _biome.WgPinTiles((ground, biome), planted);

        bool RoomForPalm(Vector2i offset)
        {
            if (offset.X >= 0 && offset.Y is >= -10 and <= 6)
                return false;

            // Entire 160 px sprite, including its offset and the fractional part of the landing centre.
            var dx = Math.Max(0, Math.Max(offset.X - 3, -offset.X - 4));
            var dy = Math.Max(0, Math.Max(offset.Y - 1, -offset.Y - 5));
            if (dx * dx + dy * dy <= radius * radius)
                return false;

            foreach (var other in palms)
            {
                if ((other - offset).LengthSquared < 6)
                    return false;
            }
            return true;
        }
    }
    // SCM-end

    private void OnBuilt(ref WGPlanetNetworkBuiltEvent args)
    {
        if (args.Surface.Seabed is not { } seabed || !TryComp<WGOceanLayerComponent>(args.Ground, out var surface))
            return;
        var level = surface.Other;
        if (args.Surface.AutomaticSeabed)
            _biome.WgDeriveSeabed((level, Comp<BiomeComponent>(level)), Comp<BiomeComponent>(args.Ground));
        _atmos.SetMapAtmosphere(level, false, _proto.Index(seabed).Atmosphere);
        RemComp<LightCycleComponent>(level);
        RemComp<SunShadowComponent>(level);
        RemComp<SunShadowCycleComponent>(level);
        RemComp<ParallaxComponent>(level);
        var roof = EnsureComp<RoofComponent>(level);
        roof.Color = Color.FromHex("#628CA4");
        Dirty(level, roof);
        PlaceStreamedSites(args); // SCM
    }
}
