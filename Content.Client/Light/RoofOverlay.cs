using System.Numerics;
using Content.Client._LuaM.Planets; // LuaM
using Content.Shared._WG.Caverns; // LuaM
using Content.Shared._WG.Planets; // LuaM
using Content.Client._WG.Roofs; // WOLFGATE(Roofs)
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Maps;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Map.Enumerators;
using Robust.Shared.Physics;

namespace Content.Client.Light;

public sealed partial class RoofOverlay : Overlay
{
    private readonly IEntityManager _entManager;
    [Dependency] private IEntityManager _entManagerForMaps = default!;
    private SharedMapSystem _mapManager => _entManagerForMaps.System<SharedMapSystem>();
    [Dependency] private ITileDefinitionManager _tileDefs = default!; // WOLFGATE(Planets): the open-grating check below reads tile definitions.
    [Dependency] private IOverlayManager _overlay = default!;
    private readonly LuaMDaylightSystem _daylight; // LuaM

    private readonly EntityLookupSystem _lookup;
    private readonly SharedMapSystem _mapSystem;
    private readonly SharedRoofSystem _roof = default!;
    private readonly SharedTransformSystem _xformSystem;

    private List<Entity<MapGridComponent>> _grids = new();

    public override OverlaySpace Space => OverlaySpace.BeforeLighting;

    public const int ContentZIndex = BeforeLightTargetOverlay.ContentZIndex + 1;

    public RoofOverlay(IEntityManager entManager)
    {
        _entManager = entManager;
        IoCManager.InjectDependencies(this);

        _lookup = _entManager.System<EntityLookupSystem>();
        _mapSystem = _entManager.System<SharedMapSystem>();
        _roof = _entManager.System<SharedRoofSystem>();
        _daylight = _entManager.System<LuaMDaylightSystem>(); // LuaM
        _xformSystem = _entManager.System<SharedTransformSystem>();

        ZIndex = ContentZIndex;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye == null || !_entManager.TryGetComponent(args.MapUid, out MapLightComponent? mapLight)) // LuaM
            return;

        // WOLFGATE(Roofs) START: a ghost sees no roof shade over buildings and ships, only underground.
        var wgRoofs = _entManager.System<WGRoofSystem>();
        var wgGhost = !wgRoofs.Enabled;
        // WOLFGATE END

        var viewport = args.Viewport;
        var eye = args.Viewport.Eye;
        var luamMap = args.MapUid; // LuaM

        var worldHandle = args.WorldHandle;
        var lightoverlay = _overlay.GetOverlay<BeforeLightTargetOverlay>();
        var bounds = lightoverlay.EnlargedBounds;
        var target = lightoverlay.GetCachedForViewport(viewport).EnlargedLightTarget;

        _grids.Clear();
        _mapManager.FindGridsIntersecting(args.MapId, bounds, ref _grids, approx: true, includeMap: true);
        var lightScale = viewport.LightRenderTarget.Size / (Vector2) viewport.Size;
        var scale = viewport.RenderScale / (Vector2.One / lightScale);

        var invMatrix = target.GetWorldToLocalMatrix(eye, scale);

        worldHandle.RenderInRenderTarget(target,
            () =>
            {
                for (var i = 0; i < _grids.Count; i++)
                {
                    var grid = _grids[i];

                    if (!_entManager.TryGetComponent(grid.Owner, out ImplicitRoofComponent? roof))
                        continue;

                    var gridMatrix = _xformSystem.GetWorldMatrix(grid.Owner);
                    var matty = Matrix3x2.Multiply(gridMatrix, invMatrix);

                    worldHandle.SetTransform(matty);

                    var tileEnumerator = _mapSystem.GetTilesIntersecting(grid.Owner, grid, bounds);
                    var color = roof.Color;

                    while (tileEnumerator.MoveNext(out var tileRef))
                    {
                        // WOLFGATE(Planets) START: open grating is no roof.
                        // Lattice is a space tile laid on hulls that keep their implicit roof; painted over, it
                        // blacked out the world below whenever the eye crossed it.
                        if (_tileDefs[tileRef.Tile.TypeId] is ContentTileDefinition { MapAtmosphere: true })
                            continue;
                        // WOLFGATE END
                        if (wgGhost) // WOLFGATE(Roofs): a ghost sees ships unshaded
                            continue; // WOLFGATE(Roofs)

                        var local = _lookup.GetLocalBounds(tileRef, grid.Comp.TileSize);
                        worldHandle.DrawRect(local, color);
                    }

                    // Don't need it for the next stage.
                    _grids.RemoveAt(i);
                    i--;
                }
            }, null);

        worldHandle.RenderInRenderTarget(target,
            () =>
            {
                foreach (var grid in _grids)
                {
                    if (!_entManager.TryGetComponent(grid.Owner, out RoofComponent? roof))
                        continue;
                    if (wgGhost && !wgRoofs.Underground(grid.Owner)) // WOLFGATE(Roofs): a ghost sees buildings unshaded
                        continue; // WOLFGATE(Roofs)

                    var gridMatrix = _xformSystem.GetWorldMatrix(grid.Owner);
                    var matty = Matrix3x2.Multiply(gridMatrix, invMatrix);

                    worldHandle.SetTransform(matty);

                    var planet = _entManager.HasComponent<WGPlanetLayerComponent>(luamMap)
                        || _entManager.HasComponent<WGCavernLayerComponent>(luamMap); // LuaM
                    var tileEnumerator = _mapSystem.GetTilesIntersecting(grid.Owner, grid, bounds, ignoreEmpty: !planet); // LuaM
                    var roofEnt = (grid.Owner, grid.Comp, roof);
                    // LuaM-start
                    var daylight = grid.Owner == luamMap && _entManager.HasComponent<WGPlanetLayerComponent>(luamMap)
                        && !wgRoofs.Underground(luamMap);
                    var ambient = mapLight.AmbientLightColor;
                    // LuaM-end

                    // Due to stencilling we essentially draw on unrooved tiles
                    while (tileEnumerator.MoveNext(out var tileRef))
                    {
                        // LuaM-start
                        // -- Пустая клетка под потолком (лестничный проём) тоже в тени, иначе её дневной свет растекается по комнате
                        var color = tileRef.Tile.IsEmpty
                            ? WGRoofSystem.IsRoofed(roof, tileRef.GridIndices) ? roof.Color : null
                            : _roof.GetColor(roofEnt, tileRef.GridIndices);
                        // LuaM-end

                        if (color == null)
                        {
                            continue;
                        }

                        // LuaM-start
                        if (daylight)
                        {
                            var share = _daylight.Exposure(roofEnt, tileRef.GridIndices);
                            color = new Color(MathF.Max(color.Value.R, ambient.R * share),
                                MathF.Max(color.Value.G, ambient.G * share),
                                MathF.Max(color.Value.B, ambient.B * share), color.Value.A);
                        }
                        // LuaM-end

                        var local = _lookup.GetLocalBounds(tileRef, grid.Comp.TileSize);
                        worldHandle.DrawRect(local, color.Value);
                    }
                }
            }, null);

        worldHandle.SetTransform(Matrix3x2.Identity);
    }
}
