using Content.Server.Worldgen.Components;
using Robust.Server.GameObjects;
using Content.Server._NF.Worldgen.Components.Debris; // Frontier
using Content.Shared.Humanoid; // Frontier
using Content.Shared.Mobs.Components; // Frontier
using System.Numerics;
using Content.Server._Mono.Worldgen.Components; // Frontier
using Robust.Shared.Map; // Frontier
using Content.Server._NF.Salvage; // Frontier

using EntityPosition = (Robust.Shared.GameObjects.EntityUid Entity, Robust.Shared.Map.EntityCoordinates Coordinates);
using Content.Server.StationEvents.Events; // Frontier
using Content.Shared._LuaM.Performance; // LuaM

namespace Content.Server.Worldgen.Systems;

/// <summary>
///     This handles loading in objects based on distance from player, using some metadata on chunks.
/// </summary>
public sealed partial class LocalityLoaderSystem : BaseWorldSystem
{
    [Dependency] private TransformSystem _xformSys = default!;
    [Dependency] private LinkedLifecycleGridSystem _linkedLifecycleGrid = default!;
    [Dependency] private Robust.Shared.Profiling.ProfManager _prof = default!; // LuaM
    private EntityQuery<LoadedChunkComponent> _loadedQuery;
    private EntityQuery<WorldControllerComponent> _controllerQuery;
    private EntityQuery<ChunkLoaderComponent> _chunkLoaderQuery;

    public override void Initialize()
    {
        SubscribeLocalEvent<SpaceDebrisComponent, EntityTerminatingEvent>(OnDebrisDespawn);

        _loadedQuery = GetEntityQuery<LoadedChunkComponent>(); // Mono: Cached Queries
        _controllerQuery = GetEntityQuery<WorldControllerComponent>(); // Mono
        _chunkLoaderQuery = GetEntityQuery<ChunkLoaderComponent>(); // Mono
        TransformQuery = GetEntityQuery<TransformComponent>(); // Mono
    }
    // Frontier

    /// <inheritdoc />
    public override void Update(float frameTime)
    {
        var e = EntityQueryEnumerator<LocalityLoaderComponent, TransformComponent>();
        // LuaM-start
        var period = TickSpread.Period(_timing, 0.5f);
        var tick = _timing.CurTick;
        var misses = 0;
        // LuaM-end

        while (e.MoveNext(out var uid, out var loadable, out var xform))
        {
            if (!TickSpread.Due(uid, tick, period)) // LuaM
                continue; // LuaM

            if (!_controllerQuery.TryComp(xform.MapUid, out var controller)) // Mono
            {
                RaiseLocalEvent(uid, new LocalStructureLoadedEvent());
                RemCompDeferred<LocalityLoaderComponent>(uid);
                continue;
            }

            var worldPos = _xformSys.GetWorldPosition(xform);
            var coords = WorldGen.WorldToChunkCoords(worldPos).Floored(); // LuaM
            var done = false;
            for (var i = -1; i < 2 && !done; i++)
            {
                for (var j = -1; j < 2 && !done; j++)
                {
                    // LuaM-start
                    if (!WorldControllerSystem.TryGetChunk(controller, coords + (i, j), out var chunk))
                    {
                        misses++;
                        continue;
                    }
                    if (!_loadedQuery.TryGetComponent(chunk, out var loaded) || loaded.Loaders is null)
                        continue;
                    // LuaM-end

                    foreach (var loader in loaded.Loaders)
                    {
                        // Mono edit start
                        var distance = loadable.LoadingDistance;

                        if (_chunkLoaderQuery.TryComp(loader, out var cLoad)) // Mono
                            distance = cLoad.LoadingDistance;

                        if (!TransformQuery.TryComp(loader, out var loaderXform)) // Mono
                            continue;

                        if ((_xformSys.GetWorldPosition(loaderXform) - worldPos).LengthSquared() > distance * distance) // Mono - use LengthSquared
                            continue;
                        // Mono edit end
                        RaiseLocalEvent(uid, new LocalStructureLoadedEvent());
                        RemCompDeferred<LocalityLoaderComponent>(uid);
                        done = true;
                        break;
                    }
                }
            }
        }

        if (misses > 0) // LuaM
            _prof.WriteValue("Locality missing chunk probes", misses); // LuaM
    }

    // Frontier
    private void OnDebrisDespawn(EntityUid entity, SpaceDebrisComponent component, EntityTerminatingEvent e)
    {
        if (entity.IsValid())
        {
            // LuaM-start
            DespawnRestrictions(entity);

            if (MayHoldPlayers(entity))
                _linkedLifecycleGrid.UnparentPlayersFromGrid(grid: entity, deleteGrid: false, ignoreLifeStage: true);
            // LuaM-end
        }
    }
    // Frontier
}

/// <summary>
///     A directed fired on a loadable entity when a local loader enters it's vicinity.
/// </summary>
public record struct LocalStructureLoadedEvent;
