/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Shuttles;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;

namespace Content.Client._LuaM.Shuttles;

public sealed partial class ShuttlePlatingOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;

    private readonly List<Entity<MapGridComponent>> _visible = new();

    // DrawPrimitives takes linear colors. Keep the whole silhouette opaque.
    private static readonly Color Shadow = Color.FromSrgb(Color.FromHex("#303943"));
    private static readonly Color Steel = Color.FromSrgb(Color.FromHex("#515B65"));
    private static readonly Color Lip = Color.FromSrgb(Color.FromHex("#697681"));
    private static readonly Color Recess = Color.FromSrgb(Color.FromHex("#232B34"));
    private readonly DrawVertexUV2DColor[] _vertices = new DrawVertexUV2DColor[6 * 512];

    public ShuttlePlatingOverlay()
    {
        IoCManager.InjectDependencies(this);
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
        var ownGrid = _entities.System<ShuttleExternalCameraSystem>().ExternalGrid;
        _visible.Clear();
        var grids = _visible;
        maps.FindGridsIntersecting(args.MapId, args.WorldAABB, ref grids, approx: true);
        foreach (var grid in grids)
        {
            if (grid.Owner == args.MapUid || grid.Owner == ownGrid)
                continue;

            handle.SetTransform(transforms.GetWorldMatrix(grid));
            var bounds = grid.Comp.LocalAABB;
            var size = grid.Comp.TileSize;
            var count = 0;
            var cells = maps.GetTilesIntersecting(grid, grid.Comp, args.WorldAABB, ignoreEmpty: true);
            while (cells.MoveNext(out var cell))
            {
                if (!hull.CachedPlate(grid, cell.GridIndices))
                    continue;

                var tile = cell.GridIndices;
                var bl = Vertex(tile);
                var br = Vertex(tile + Vector2i.Right);
                var tl = Vertex(tile + Vector2i.Up);
                var tr = Vertex(tile + new Vector2i(1, 1));
                _vertices[count++] = bl;
                _vertices[count++] = br;
                _vertices[count++] = tr;
                _vertices[count++] = bl;
                _vertices[count++] = tr;
                _vertices[count++] = tl;

                if (count == _vertices.Length)
                {
                    handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, _vertices.AsSpan());
                    count = 0;
                }
            }

            if (count > 0)
                handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, _vertices.AsSpan(0, count));

            // A broad reflection follows the ship as it rotates. Bevel only the mask boundary.
            DrawVertexUV2DColor Vertex(Vector2i at)
            {
                // All tiles sharing a corner must use the same shade, including concave edges.
                var point = (Vector2) at * size;
                var lit = !hull.CachedPlate(grid, at + Vector2i.Left);
                var shaded = !hull.CachedPlate(grid, at + Vector2i.Down);
                var x = (point.X - bounds.Left) / bounds.Width;
                var y = (point.Y - bounds.Bottom) / bounds.Height;
                var reflection = 1f - MathF.Abs(1.3f * x - 0.3f * y - 0.4f);
                var color = Color.InterpolateBetween(Shadow, Steel, reflection);
                if (lit != shaded)
                    color = lit ? Lip : Recess;

                return new DrawVertexUV2DColor(point, Vector2.Zero, color);
            }
        }

        handle.SetTransform(Matrix3x2.Identity);
    }
}
