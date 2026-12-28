/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._Goobstation.Sandevistan;
using Content.Shared._SCM.Mibosi; // SCM
using Content.Shared.Stealth.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Cyberware;

public sealed partial class SandevistanTrailOverlay : Overlay
{
    private const int Size = 64;
    private const int Capacity = 16;
    private const float Interval = 0.07f;
    private const float Lifetime = Capacity * Interval;
    private static readonly Vector2 HalfSize = new(Size / (2f * EyeManager.PixelsPerMeter));

    [Dependency] private Robust.Client.Player.IPlayerManager _viewer = default!; // SCM
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly SharedTransformSystem _transform;
    private readonly Dictionary<EntityUid, Trail> _trails = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public SandevistanTrailOverlay()
    {
        IoCManager.InjectDependencies(this);
        _transform = _entities.System<SharedTransformSystem>();
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.BelowMobs;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { } eye || eye != _eye.CurrentEye)
            return;

        // SCM-start
        DrawTrails<SandevistanGlitchComponent>(args, eye, false);
        DrawTrails<MibosiRageComponent>(args, eye, true);
    }

    private void DrawTrails<T>(in OverlayDrawArgs args, IEye eye, bool rage) where T : IComponent
    {
        var now = _timing.RealTime;
        var world = args.WorldHandle;
        var query = _entities.EntityQueryEnumerator<T, SpriteComponent, TransformComponent>();
        // SCM-end
        while (query.MoveNext(out var uid, out _, out var sprite, out var xform))
        {
            // SCM-start
            if (!rage && _entities.HasComponent<MibosiRageComponent>(uid))
                continue;
            // SCM-end
            // SCM-start: cached colour copies bypass sprite post shaders.
            if (Content.Shared.IdentityManagement.Identity.HiddenByFrenzy(uid, _entities, _viewer.LocalEntity))
                continue;
            // SCM-end
            if (xform.MapID != args.MapId || !sprite.AddToTree || sprite.Color.A <= 0f ||
                _entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled)
                continue;

            var (position, rotation) = _transform.GetWorldPositionRotation(xform);
            // SCM-start
            if (rage && args.WorldAABB.Contains(position))
            {
                var time = (float) (now.TotalSeconds % 10);
                for (var i = 0; i < 10; i++)
                {
                    var phase = (time + i * 0.31f) % 1f;
                    var offset = new Vector2(0.42f * MathF.Sin(i * 5 + phase * 2), phase * 1.15f - 0.45f);
                    var color = new Color(1f, 0.08f + phase * 0.23f, 0.045f, MathF.Sin(phase * MathF.PI));
                    world.DrawRect(Box2.CenteredAround(position + offset, new Vector2(0.035f)), color);
                }
            }
            // SCM-end
            if (!_trails.TryGetValue(uid, out var trail))
                _trails.Add(uid, trail = new Trail());

            // Store coordinates relative to the deck, so moving ships carry their own echoes.
            var coords = xform.Coordinates;
            if (now >= trail.Next && args.WorldAABB.Contains(position) &&
                (coords.EntityId != trail.Last.EntityId ||
                 Vector2.DistanceSquared(coords.Position, trail.Last.Position) >= 0.01f))
            {
                var screen = args.RenderHandle.DrawingHandleScreen;
                var target = trail.Frames.Count == Capacity
                    ? trail.Frames.Dequeue().Target
                    : _clyde.CreateRenderTarget(new Vector2i(Size, Size),
                        new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
                        new TextureSampleParameters { Filter = false }, "sandevistan-frame");

                screen.RenderInRenderTarget(target, () =>
                {
                    screen.SetTransform(Matrix3x2.Identity);
                    screen.DrawEntity(uid, new Vector2(Size / 2f), Vector2.One, rotation,
                        eye.Rotation, null, sprite, xform, _transform);
                }, Color.Transparent);

                trail.Frames.Enqueue(new Frame(target, coords, now));
                trail.Last = coords;
                trail.Next = now + TimeSpan.FromSeconds(Interval);
            }

            foreach (var frame in trail.Frames)
            {
                var age = (float) (now - frame.Time).TotalSeconds / Lifetime;
                if (age >= 1f || !_entities.TryGetComponent(frame.Coords.EntityId, out TransformComponent? parent)
                    || parent.MapID != args.MapId)
                    continue;

                var point = _transform.ToWorldPosition(frame.Coords);
                if (!args.WorldAABB.Contains(point) || Vector2.DistanceSquared(point, position) < 0.01f)
                    continue;

                // SCM-start
                var tint = rage
                    ? new Color(1f, 0.08f, 0.05f, 0.65f * (1f - age))
                    : Color.FromHsv(new Vector4(0.44f + 0.42f * age, 0.8f, 1f, 0.58f * (1f - age)));
                // SCM-end
                world.DrawTexture(frame.Target.Texture, point - HalfSize, -eye.Rotation, tint);
            }
        }
    }

    public void Remove(EntityUid uid)
    {
        if (_trails.Remove(uid, out var trail))
            trail.Dispose();
    }

    protected override void DisposeBehavior()
    {
        foreach (var trail in _trails.Values)
            trail.Dispose();
        _trails.Clear();
        base.DisposeBehavior();
    }

    private sealed class Trail : IDisposable
    {
        public readonly Queue<Frame> Frames = new(Capacity);
        public EntityCoordinates Last;
        public TimeSpan Next;

        public void Dispose()
        {
            foreach (var frame in Frames)
                frame.Target.Dispose();
        }
    }

    private readonly record struct Frame(IRenderTexture Target, EntityCoordinates Coords, TimeSpan Time);
}
