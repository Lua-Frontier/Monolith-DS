/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1207 (810f086f60), Happyowl93 and pepe.
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Shared._WG.Liquids;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Liquids;

/// <summary>Grid-relative arcs over the crew and fading specks below them. No droplet entities.</summary>
public sealed partial class WGSplashOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _time = default!;
    private readonly SharedTransformSystem _transform;
    private readonly Queue<(EntityUid Grid, WGPlumeEvent Puff, TimeSpan Born)> _plumes = new();
    private const int Lobes = 13;
    private const int Sides = 10;
    private readonly DrawVertexUV2DColor[] _cloud = new DrawVertexUV2DColor[Lobes * Sides * 3];
    private static readonly Vector2[] Rim = MakeRim();

    /// <summary>Recent dispersal effects in grid space.</summary>
    public IEnumerable<(EntityUid Grid, WGPlumeEvent Puff, TimeSpan Born)> Plumes => _plumes;

    private readonly Queue<(EntityUid Grid, WGSplashEvent Spray, TimeSpan Born)> _bursts = new();
    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV | OverlaySpace.WorldSpaceBelowEntities;

    public WGSplashOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transform = _entities.System<SharedTransformSystem>();
    }

    /// <summary>Keep a fixed upper bound on busy scenes.</summary>
    public void Add(EntityUid grid, WGSplashEvent spray)
    {
        if (_bursts.Count >= 64)
            _bursts.Dequeue();
        _bursts.Enqueue((grid, spray, _time.RealTime));
    }

    /// <summary>Cap simultaneous blooms independently of sprays and drips.</summary>
    public void Add(EntityUid grid, WGPlumeEvent puff)
    {
        if (_plumes.Count >= 32)
            _plumes.Dequeue();
        _plumes.Enqueue((grid, puff, _time.CurTime));
    }

    private static Vector2[] MakeRim()
    {
        var rim = new Vector2[Sides + 1];
        for (var i = 0; i < Sides; i++)
            rim[i] = new Vector2(MathF.Cos(MathF.Tau * i / Sides), MathF.Sin(MathF.Tau * i / Sides));
        rim[Sides] = rim[0];
        return rim;
    }

    private void DrawPlumes(in OverlayDrawArgs args)
    {
        while (_plumes.TryPeek(out var head) && (_time.CurTime - head.Born).TotalSeconds >= 5)
            _plumes.Dequeue();
        foreach (var (grid, puff, born) in _plumes)
        {
            if (!_entities.TryGetComponent<TransformComponent>(grid, out var xf) || xf.MapID != args.MapId)
                continue;
            var t = (float) (_time.CurTime - born).TotalSeconds / 5f;
            var pos = Vector2.Transform(puff.Origin + puff.Flow * (t * 1.9f), _transform.GetWorldMatrix(xf));
            if (!args.WorldAABB.Enlarged(2f).Contains(pos))
                continue;
            var spread = (0.12f + MathF.Sqrt(Math.Max(0f, t)) * 0.95f) * puff.Strength;
            // Fade each lobe out to its rim and submit the entire cloud together.
            var tint = Color.FromSrgb(puff.Tint).WithAlpha(0.34f * (1f - t) * (1f - t));
            var clear = tint.WithAlpha(0f);
            var count = 0;
            for (var i = 0; i < Lobes; i++)
            {
                var phase = i * 2.4f + t * (i % 3 - 1);
                var delta = new Vector2(MathF.Cos(phase), MathF.Sin(phase)) * (spread * i / 12f);
                var radius = spread * (0.84f - i * 0.04f);
                var center = pos + delta;
                var edge = new DrawVertexUV2DColor(center + Rim[0] * radius, clear);
                for (var j = 1; j <= Sides; j++)
                {
                    _cloud[count++] = new DrawVertexUV2DColor(center, tint);
                    _cloud[count++] = edge;
                    edge = new DrawVertexUV2DColor(center + Rim[j] * radius, clear);
                    _cloud[count++] = edge;
                }
            }
            args.WorldHandle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, Texture.White, _cloud);
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var now = _time.RealTime;
        var floor = args.Space == OverlaySpace.WorldSpaceBelowEntities;
        if (!floor)
            DrawPlumes(args);
        while (_bursts.TryPeek(out var first) && (now - first.Born).TotalSeconds > 12)
            _bursts.Dequeue();

        foreach (var (grid, spray, born) in _bursts)
        {
            var age = (float) (now - born).TotalSeconds;
            if (age > (floor && spray.Mist ? 12f : 0.6f) ||
                !_entities.TryGetComponent<TransformComponent>(grid, out var xform) || xform.MapID != args.MapId)
                continue;
            var matrix = _transform.GetWorldMatrix(grid);
            var origin = Vector2.Transform(spray.Origin, matrix);
            if (!args.WorldAABB.Enlarged(7f).Contains(origin))
                continue;
            var count = spray.Ends.Length == 1 ? 18 : 6;
            for (var ray = 0; ray < spray.Ends.Length; ray++)
            {
                var delta = Vector2.Transform(spray.Ends[ray], matrix) - origin;
                for (var i = 0; i < count; i++)
                {
                    var n = ray * count + i;
                    var progress = age / (0.32f + 0.04f * (n % 5));
                    if (floor != (progress >= 1f))
                        continue;
                    var t = Math.Min(1f, progress);
                    var lateral = new Vector2(MathF.Sin(n * 4.1f), MathF.Cos(n * 2.4f)) * (0.05f + 0.025f * (n % 4));
                    var point = origin + (delta * (0.4f + 0.6f * (i + 1) / count) + lateral) * t;
                    point.Y += (1f - t) * (0.22f + t * (spray.Mist ? 0.5f : 1.5f));
                    var size = (n % 3 == 0 ? 2f : 1f) / 32f;
                    var alpha = floor ? 0.5f * (1f - age / (spray.Mist ? 12f : 0.6f)) : 0.9f;
                    var color = Color.InterpolateBetween(spray.Tint, Color.White, n % 4 == 0 ? 0.42f : 0.04f);
                    args.WorldHandle.DrawRect(Box2.CenteredAround(point, new Vector2(size)), color.WithAlpha(alpha));
                }
            }
        }
    }
}
