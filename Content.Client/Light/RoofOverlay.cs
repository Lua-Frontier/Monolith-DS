using System.Numerics;
using Content.Client._SCM.Planets; // SCM
using Content.Shared._WG.Caverns; // SCM
using Content.Shared._WG.Planets; // SCM
using Content.Client._WG.Roofs; // WOLFGATE(Roofs)
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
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
    [Dependency] private IOverlayManager _overlay = default!;
    private readonly SCMDaylightSystem _daylight; // SCM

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
        _daylight = _entManager.System<SCMDaylightSystem>(); // SCM
        _xformSystem = _entManager.System<SharedTransformSystem>();

        ZIndex = ContentZIndex;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye == null || !_entManager.TryGetComponent(args.MapUid, out MapLightComponent? mapLight)) // SCM
            return;

        // WOLFGATE(Roofs) START: a ghost sees no roof shade over buildings and ships, only underground.
        var wgRoofs = _entManager.System<WGRoofSystem>();
        var wgGhost = !wgRoofs.Enabled;
        // WOLFGATE END

        var viewport = args.Viewport;
        var eye = args.Viewport.Eye;
        var scmMap = args.MapUid; // SCM
        var ambient = mapLight.AmbientLightColor; // SCM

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
                    var daylight = _daylight.Applies(scmMap, grid.Owner); // SCM

                    while (tileEnumerator.MoveNext(out var tileRef))
                    {
                        // WOLFGATE(Planets) START: open grating is no roof.
                        // Lattice is a space tile laid on hulls that keep their implicit roof; painted over, it
                        // blacked out the world below whenever the eye crossed it.
                        if (!_daylight.ImplicitlyCovered(tileRef.Tile)) // SCM
                            continue;
                        // WOLFGATE END
                        if (wgGhost) // WOLFGATE(Roofs): a ghost sees ships unshaded
                            continue; // WOLFGATE(Roofs)

                        var local = _lookup.GetLocalBounds(tileRef, grid.Comp.TileSize);
                        // SCM-start
                        worldHandle.DrawRect(local, daylight
                            ? _daylight.Shade((grid.Owner, grid.Comp, null), tileRef.GridIndices, color, ambient)
                            : color);
                        // SCM-end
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

                    var planet = _entManager.HasComponent<WGPlanetLayerComponent>(scmMap)
                        || _entManager.HasComponent<WGCavernLayerComponent>(scmMap); // SCM
                    var tileEnumerator = _mapSystem.GetTilesIntersecting(grid.Owner, grid, bounds, ignoreEmpty: !planet); // SCM
                    var roofEnt = (grid.Owner, grid.Comp, roof);
                    var daylight = _daylight.Applies(scmMap, grid.Owner); // SCM

                    // Due to stencilling we essentially draw on unrooved tiles
                    while (tileEnumerator.MoveNext(out var tileRef))
                    {
                        // SCM-start
                        // -- Пустая клетка под потолком (лестничный проём) тоже в тени, иначе её дневной свет растекается по комнате
                        var color = tileRef.Tile.IsEmpty
                            ? WGRoofSystem.IsRoofed(roof, tileRef.GridIndices) ? roof.Color : null
                            : _roof.GetColor(roofEnt, tileRef.GridIndices);
                        // SCM-end

                        if (color == null)
                        {
                            continue;
                        }

                        if (daylight)
                            color = _daylight.Shade(roofEnt, tileRef.GridIndices, color.Value, ambient); // SCM

                        var local = _lookup.GetLocalBounds(tileRef, grid.Comp.TileSize);
                        worldHandle.DrawRect(local, color.Value);
                    }
                }
            }, null);

        worldHandle.SetTransform(Matrix3x2.Identity);
    }
}
