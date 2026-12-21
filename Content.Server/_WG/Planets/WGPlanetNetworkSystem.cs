using System.Linq;
using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server._DV.Planet;
using Content.Server.Atmos.EntitySystems;
using Content.Server.Parallax;
using Content.Server.Shuttles.Events;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.CCVar;
using Content.Shared._WG.Planets;
using Content.Shared.Atmos;
using Content.Shared.Parallax.Biomes;
using Robust.Server.GameObjects;
using Robust.Shared.Configuration;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._WG.Planets;

/// <summary>Builds and tears down planet z-map networks: ground, air, cloud and orbit layers.</summary>
public sealed partial class WGPlanetNetworkSystem : EntitySystem
{
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private BiomeSystem _biome = default!;
    [Dependency] private CEZLevelsSystem _zLevels = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private MapLoaderSystem _mapLoader = default!;
    [Dependency] private MapSystem _map = default!;
    [Dependency] private MetaDataSystem _meta = default!;
    [Dependency] private PlanetSystem _planet = default!;
    [Dependency] private TransformSystem _transform = default!;

    // Marks the planet centre on the orbit layer.
    private const string OrbitMarkerProto = "WGOrbitBeacon";

    private readonly List<(Vector2i Index, Tile Tile)> _reservedTiles = new();

    /// <inheritdoc/>
    public override void Initialize()
    {
        base.Initialize();

        // Broadcast, not directed: legal alongside the force-anchor, salvage and nukeops handlers.
        SubscribeLocalEvent<ConsoleFTLAttemptEvent>(OnConsoleFTLAttempt);
    }

    /// <summary>Refuses console FTL while a hull is riding a transit map between layers.</summary>
    private void OnConsoleFTLAttempt(ref ConsoleFTLAttemptEvent args)
    {
        if (args.Cancelled)
            return;

        if (Transform(args.Uid).MapUid is not { } mapUid || !HasComp<CEZTransitMapComponent>(mapUid))
            return;

        args.Cancelled = true;
        args.Reason = Loc.GetString("wg-shuttle-console-in-transit");
    }

    /// <summary>Builds the network for a registered sector body and records it on the body.</summary>
    public bool TryBuildNetwork(Entity<WGSectorPlanetComponent> planet, out EntityUid network)
    {
        network = EntityUid.Invalid;

        if (!PlanetCVars.NetworksEnabled(_cfg) || planet.Comp.Surface is not { } surfaceId) // LuaM
            return false;

        if (!_proto.TryIndex(surfaceId, out var surface))
        {
            Log.Error($"Sector body {ToPrettyString(planet.Owner)} names unknown surface \"{surfaceId}\".");
            return false;
        }

        if (!PlanetCVars.SurfaceEnabled(_cfg, surface)) // LuaM: also gate adoption after a switch change
            return false;

        if (planet.Comp.Network is { } already && TryGetEntity(already, out _))
        {
            Log.Warning($"Sector body {ToPrettyString(planet.Owner)} already has a planet network.");
            return false;
        }

        // World frame: SpawnAtPosition may have parented the body to a grid.
        var centre = _transform.GetWorldPosition(planet.Owner);
        var displayName = MetaData(planet.Owner).EntityName;

        // A network prebuilt in the lobby for this spot is taken over; otherwise one is built now.
        if (!TryAdopt(planet.Owner, surface, centre, displayName, out var built))
        {
            if (BuildNetwork(surface, centre, displayName, planet.Owner) is not { } fresh)
                return false;

            built = fresh;
        }

        network = built;
        planet.Comp.Network = GetNetEntity(built);
        // LuaM-start: the orbit also receives drifting hulls through the gravity well.
        var stack = Comp<WGPlanetNetworkComponent>(built);
        planet.Comp.OrbitMap = stack.GenerationState == WGPlanetGenerationState.Ready ? GetNetEntity(stack.OrbitMap) : null;
        // LuaM-end
        Dirty(planet);
        return true;
    }

    /// <summary>Builds a planet z-stack at a world position; returns its network, or null on failure.</summary>
    public EntityUid? BuildNetwork(WGPlanetSurfacePrototype surface, Vector2 centre, string displayName, EntityUid? planetEntity)
    {
        // LuaM-start
        // Standalone tools can explicitly build unlisted worlds such as Carcinoma.
        var enabled = surface.LuaMSwitch == LuaMPlanetSwitch.None
            ? PlanetCVars.NetworksEnabled(_cfg)
            : PlanetCVars.SurfaceEnabled(_cfg, surface);
        if (!enabled)
        {
            Log.Warning($"Refused to build a planet network for \"{surface.ID}\": surface or luam.zlevels_grid_networks is off.");
            return null;
        }
        // LuaM-end

        // LuaM-start: synchronous setup also runs for streamed worlds that have no preload queue.
        var layers = new List<EntityUid>();
        var lower = new List<EntityUid>();
        EntityUid? network = null;
        try
        {
            return BuildLayers(surface, centre, displayName, planetEntity, layers, lower, ref network);
        }
        catch (Exception error)
        {
            if (TryComp<WGPlanetNetworkComponent>(network, out var failed))
                failed.GenerationState = WGPlanetGenerationState.Failed;

            UnwindBuild(network, layers, lower);
            Log.Error($"Failed to build planet surface {surface.ID}. {error}");
            return null;
        }
    }

    private EntityUid? BuildLayers(WGPlanetSurfacePrototype surface, Vector2 centre, string displayName,
        EntityUid? planetEntity, List<EntityUid> layers, List<EntityUid> lower, ref EntityUid? pendingNetwork)
    {
        // LuaM-end

        // Every map stays uninitialised until InitializeZNetwork, so the network registry lands on all of them at once.
        var ground = _planet.SpawnPlanet(surface.Ground, runMapInit: false);
        layers.Add(ground); // LuaM

        // Set the seed before any chunk loads; EnsurePlanet otherwise rolls a random one.
        if (surface.Seed is { } biomeSeed && TryComp<BiomeComponent>(ground, out var groundBiome))
            _biome.SetSeed(ground, groundBiome, biomeSeed);

        // Before the ground grid or any chunk loads, so marker layers other modules add keep a stable order.
        var spawned = new WGPlanetGroundSpawnedEvent(ground, surface);
        RaiseLocalEvent(ref spawned);

        if (surface.GroundGrid is { } gridPath)
        {
            var groundMapId = Comp<MapComponent>(ground).MapId;

            if (!_mapLoader.TryLoadGrid(groundMapId, gridPath, out var grid, offset: centre))
            {
                Log.Error($"Failed to load ground grid {gridPath} for planet surface \"{surface.ID}\".");
                Del(ground);
                return null;
            }

            // Don't let the biome plant rocks inside the hand-made base.
            _reservedTiles.Clear();
            var aabb = Comp<MapGridComponent>(grid.Value.Owner).LocalAABB.Translated(centre);
            _biome.ReserveTiles(ground, aabb.Enlarged(0.2f), _reservedTiles);
        }

        for (var i = 0; i < surface.AirLayers; i++)
        {
            layers.Add(_map.CreateMap(out _, runMapInit: false));
        }

        var cloud = EntityUid.Invalid;
        if (surface.CloudLayer)
        {
            cloud = _map.CreateMap(out _, runMapInit: false);
            layers.Add(cloud);
        }

        var orbit = _map.CreateMap(out _, runMapInit: false);
        layers.Add(orbit);

        var lowerEv = new WGPlanetLowerLayersEvent(ground, surface, centre, lower);
        RaiseLocalEvent(ref lowerEv);

        var network = _zLevels.CreateMapNetwork(surface.NetworkComponents);
        pendingNetwork = network.Owner; // LuaM
        _meta.SetEntityName(network, Loc.GetString("wg-planet-network-name", ("planet", displayName)));

        for (var depth = 0; depth < layers.Count; depth++)
        {
            if (_zLevels.TryAddMapsIntoNetwork(network, new Dictionary<EntityUid, int> { { layers[depth], depth } }))
                continue;

            Log.Error($"Failed to add depth {depth} to the planet network for \"{surface.ID}\"; unwinding.");
            UnwindBuild(network, layers, lower);
            return null;
        }

        for (var i = 0; i < lower.Count; i++)
        {
            var depth = -(i + 1);
            if (_zLevels.TryAddMapsIntoNetwork(network, new Dictionary<EntityUid, int> { { lower[i], depth } }))
                continue;

            Log.Error($"Failed to add depth {depth} to the planet network for \"{surface.ID}\"; unwinding.");
            UnwindBuild(network, layers, lower);
            return null;
        }

        _zLevels.InitializeZNetwork(network);

        // MapInit overwrote every layer with the network registry, so per-layer components go on after it.
        var networkNet = GetNetEntity(network);

        foreach (var layer in layers.Concat(lower))
        {
            var marker = EnsureComp<WGPlanetLayerComponent>(layer);
            marker.Network = networkNet;
            marker.Gravity = surface.Gravity;
            marker.MaxSpeed = surface.AirMaxSpeed;
            marker.LinearDamping = surface.AirDamping;
            Dirty(layer, marker);
        }

        WGPlanetAmbiencePrototype? ambience = null;
        foreach (var candidate in _proto.EnumeratePrototypes<WGPlanetAmbiencePrototype>())
        {
            if (candidate.PlanetType != surface.PlanetType)
                continue;

            ambience = candidate;
            break;
        }

        if (ambience != null)
        {
            var orbitDepth = layers.Count - 1;
            for (var depth = 0; depth < layers.Count; depth++)
            {
                var layerAmbience = EnsureComp<WGPlanetAmbienceComponent>(layers[depth]);
                layerAmbience.Profile = ambience.ID;
                layerAmbience.VolumeOffset = WGPlanetAmbience.LayerVolumeOffset(depth, orbitDepth);
                Dirty(layers[depth], layerAmbience);
            }
        }

        // LuaM-start: every layer under the sky starts on the same standard air, whatever the planet; players change it from there
        var luamAir = LuaMStandardAir();
        foreach (var layer in layers.Concat(lower))
        {
            if (layer != orbit)
                _atmos.SetMapAtmosphere(layer, false, luamAir);
        }
        // LuaM-end

        if (surface.GroundComponents is { } groundComponents)
            EntityManager.AddComponents(ground, groundComponents, removeExisting: false);

        if (surface.AirComponents is { } airComponents)
        {
            for (var depth = 1; depth <= surface.AirLayers; depth++)
            {
                EntityManager.AddComponents(layers[depth], airComponents, removeExisting: false);
            }
        }

        if (surface.CloudLayer)
        {
            if (surface.CloudComponents is { } cloudComponents)
                EntityManager.AddComponents(cloud, cloudComponents, removeExisting: false);

            EnsureComp<CEZCloudLayerComponent>(cloud);
        }

        _atmos.SetMapAtmosphere(orbit, true, GasMixture.SpaceGas);
        RemComp<MapLightComponent>(orbit);

        if (surface.OrbitComponents is { } orbitComponents)
            EntityManager.AddComponents(orbit, orbitComponents, removeExisting: false);

        var orbitLayer = EnsureComp<WGOrbitLayerComponent>(orbit);
        orbitLayer.Planet = planetEntity is { } planetUid ? GetNetEntity(planetUid) : null;
        orbitLayer.Range = surface.OrbitRange;
        orbitLayer.MaxSpeed = surface.OrbitMaxSpeed;
        orbitLayer.LinearDamping = surface.OrbitDamping;
        orbitLayer.Network = networkNet;
        orbitLayer.RadarGround = GetNetEntity(ground);
        if (TryComp<BiomeComponent>(ground, out var radarBiome))
        {
            orbitLayer.RadarLayers = new(radarBiome.Layers);
            orbitLayer.RadarSeed = radarBiome.Seed;
        }
        Dirty(orbit, orbitLayer);

        _meta.SetEntityName(orbit, Loc.GetString(surface.OrbitMapName, ("planet", displayName)));

        // Not an FTL destination; orbit is entered from the console button. The marker is a warp point and radar label.
        var orbitMarker = SpawnAtPosition(OrbitMarkerProto, new EntityCoordinates(orbit, centre));
        _meta.SetEntityName(orbitMarker, Loc.GetString(surface.OrbitMarkerName, ("planet", displayName)));

        // A mapgrid on the orbit layer disables every arriving hull and blocks climbs into it.
        if (HasComp<MapGridComponent>(orbit))
            Log.Error($"The orbit layer of \"{surface.ID}\" has a MapGridComponent; arriving shuttles will be disabled and climbs will be blocked.");

        var comp = EnsureComp<WGPlanetNetworkComponent>(network);
        comp.Planet = planetEntity;
        comp.GroundMap = ground;
        comp.OrbitMap = orbit;
        comp.Layers = layers;
        comp.LowerLayers = lower;
        comp.Surface = surface.ID;
        comp.Centre = centre;
        EntityManager.System<WGPlanetWeatherSystem>().Configure(network, surface, displayName);

        var built = new WGPlanetNetworkBuiltEvent(network, ground, surface, lower);
        RaiseLocalEvent(ref built);

        return network.Owner;
    }

    /// <summary>Deletes a half-built network and every map spawned for it.</summary>
    private void UnwindBuild(EntityUid? network, List<EntityUid> layers, List<EntityUid> lower)
    {
        // LuaM-start
        if (network is { } uid && !TerminatingOrDeleted(uid))
            _zLevels.DeleteMapNetwork(uid);
        // LuaM-end

        foreach (var layer in layers.Concat(lower))
        {
            QueueDel(layer);
        }
    }

    /// <summary>Deletes a network, its layers and the transit maps between them; clears the body's record.</summary>
    public void DeleteNetwork(EntityUid network)
    {
        if (TryComp<WGPlanetNetworkComponent>(network, out var comp))
        {
            if (comp.Planet is { } planetUid && TryComp<WGSectorPlanetComponent>(planetUid, out var sector))
            {
                sector.Network = null;
                sector.OrbitMap = null;

                if (!TerminatingOrDeleted(planetUid))
                    Dirty(planetUid, sector);
            }

            // CE only deletes the layers, so a hull caught mid-fall would outlive the planet on its transit map.
            var transits = EntityQueryEnumerator<CEZTransitMapComponent>();
            while (transits.MoveNext(out var uid, out var transit))
            {
                if (transit.LowerMap is { } lower && (comp.Layers.Contains(lower) || comp.LowerLayers.Contains(lower))
                    || transit.UpperMap is { } upper && (comp.Layers.Contains(upper) || comp.LowerLayers.Contains(upper)))
                {
                    QueueDel(uid);
                }
            }
        }

        _zLevels.DeleteMapNetwork(network);
    }

    // LuaM-start
    /// <summary>Station air at 101.325 kPa and 20 C, what fixgridatmos fills a grid with.</summary>
    public static GasMixture LuaMStandardAir()
    {
        var air = new GasMixture(Atmospherics.CellVolume) { Temperature = Atmospherics.T20C };
        air.AdjustMoles(Gas.Oxygen, Atmospherics.OxygenMolesStandard);
        air.AdjustMoles(Gas.Nitrogen, Atmospherics.NitrogenMolesStandard);
        air.MarkImmutable();
        return air;
    }
    // LuaM-end
}
