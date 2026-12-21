/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;

namespace Content.Client._LuaM.Shuttles;

public sealed partial class ShuttlePlatingOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IResourceCache _assets = default!;

    private readonly Texture _plate;
    private readonly List<Entity<MapGridComponent>> _visible = new();
    private static readonly Color Steel = Color.FromHex("#83A2C0");

    public ShuttlePlatingOverlay()
    {
        IoCManager.InjectDependencies(this);
        _plate = _assets.GetResource<TextureResource>("/Textures/Tiles/dark.png").Texture;
    }

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    protected override bool BeforeDraw(in OverlayDrawArgs args)
        => _entities.System<ShuttleExternalCameraSystem>().IsExternal(args.Viewport.Eye);

    protected override void Draw(in OverlayDrawArgs args)
    {
        var maps = _entities.System<SharedMapSystem>();
        var transforms = _entities.System<SharedTransformSystem>();
        var hull = _entities.System<ShuttleHullSystem>();
        var handle = args.WorldHandle;
        _visible.Clear();
        var grids = _visible;
        maps.FindGridsIntersecting(args.MapId, args.WorldAABB, ref grids, approx: true);
        foreach (var grid in grids)
        {
            if (grid.Owner == args.MapUid)
                continue;

            handle.SetTransform(transforms.GetWorldMatrix(grid));
            var span = new Vector2(grid.Comp.TileSize);
            var cells = maps.GetTilesIntersecting(grid, grid.Comp, args.WorldAABB, ignoreEmpty: true);
            while (cells.MoveNext(out var cell))
            {
                if (!hull.CachedPlate(grid, cell.GridIndices))
                    continue;

                var corner = (Vector2) cell.GridIndices * grid.Comp.TileSize;
                // dark.png is a strip of four tile variants.
                handle.DrawTextureRectRegion(_plate, new Box2(corner, corner + span), Steel,
                    new UIBox2(0, 0, _plate.Height, _plate.Height));
            }
        }

        handle.SetTransform(Matrix3x2.Identity);
    }
}
