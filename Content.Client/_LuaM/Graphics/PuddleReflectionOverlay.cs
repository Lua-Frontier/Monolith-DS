/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared.Fluids.Components;
using Content.Shared.Interaction;
using Content.Shared.Mobs.Components;
using Content.Shared.Standing;
using Content.Shared.Stealth.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Graphics;

public sealed partial class PuddleReflectionOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> ReflectionShader = "LuaMPuddleReflection"; // LuaM

    private const int Columns = 4;
    private const int Cell = 64;
    private const int AtlasSize = Columns * Cell;
    private const float Ppm = EyeManager.PixelsPerMeter;
    private const float Compression = 0.85f;
    private static readonly Box2 Tile = Box2.CenteredAround(Vector2.Zero, Vector2.One);

    [Dependency] private Robust.Client.Player.IPlayerManager _viewer = default!; // LuaM
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly EntityLookupSystem _lookup;
    private readonly SharedTransformSystem _transforms;
    private readonly SpriteSystem _sprites;
    private readonly SharedInteractionSystem _interaction;
    private readonly HashSet<Entity<MobStateComponent>> _mobs = new();
    private readonly List<Reflection> _reflections = new();
    private readonly List<ShaderInstance> _shaders = new();
    private IRenderTexture? _atlas;
    private readonly HashSet<Entity<PuddleComponent>> _puddles = new();
    private readonly List<(Texture Mask, Matrix3x2 Matrix)> _visible = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public PuddleReflectionOverlay()
    {
        IoCManager.InjectDependencies(this);
        _lookup = _entities.System<EntityLookupSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        _sprites = _entities.System<SpriteSystem>();
        _interaction = _entities.System<SharedInteractionSystem>();
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.Puddles + 2; // LuaM: above wet shadows
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        _visible.Clear();
        if (args.Viewport.Eye == null || args.Viewport.Eye != _eye.CurrentEye)
            return false;

        _puddles.Clear();
        _lookup.GetEntitiesIntersecting(args.MapId, args.WorldAABB, _puddles, LookupFlags.Uncontained);
        foreach (var puddle in _puddles)
        {
            var uid = puddle.Owner;
            if (GetMask(uid, _entities, _sprites) is { } mask)
                _visible.Add((mask, _transforms.GetWorldMatrix(uid)));
        }

        return _visible.Count != 0;
    }

    // LuaM-start: reflections and shadows follow the same smoothed spill outline.
    internal static Texture? GetMask(EntityUid uid, IEntityManager entities, SpriteSystem sprites)
    {
        if (!entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.AddToTree ||
            sprite.Color.A <= 0f || !sprites.TryGetLayer((uid, sprite), 0, out var layer, false) ||
            !layer.Visible || layer.ActualState is not { } state)
            return null;

        return state.GetFrame(RsiDirection.South, layer.AnimationFrame);
    }
    // LuaM-end

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { } eye)
            return;

        var view = args.Viewport.GetWorldToLocalMatrix();
        var scale = Vector2.TransformNormal(Vector2.UnitX, view).Length();
        if (scale <= 0f)
            return;

        var up = new Vector2(-view.M12, -view.M22) / scale;
        var right = new Vector2(up.Y, -up.X);
        _reflections.Clear();
        _mobs.Clear();
        _lookup.GetEntitiesIntersecting(args.MapId, args.WorldAABB, _mobs, LookupFlags.Uncontained);
        foreach (var mob in _mobs)
        {
            var uid = mob.Owner;
            // LuaM-start: this atlas contains the original sprite, including clothing.
            if (Content.Shared.IdentityManagement.Identity.HiddenByFrenzy(uid, _entities, _viewer.LocalEntity))
                continue;
            // LuaM-end
            if (!_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.AddToTree ||
                sprite.Color.A <= 0f || Math.Abs(sprite.Rotation.Reduced().Theta) > 0.15f ||
                _entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled ||
                _entities.TryGetComponent(uid, out StandingStateComponent? standing) && !standing.Standing)
                continue;

            var xform = _entities.GetComponent<TransformComponent>(uid);
            var position = _transforms.GetWorldPosition(xform);
            var bounds = _sprites.GetLocalBounds((uid, sprite)).Translated(sprite.Offset);
            var offset = EntityShadowOverlay.FootOffset(sprite, bounds); // LuaM
            var feet = position - up * offset;
            var height = Math.Clamp(bounds.Top + offset, 0.3f, 1.9f);
            var center = feet - up * (height * Compression * 0.5f);
            var halfWidth = Math.Clamp(MathF.Max(-bounds.Left, bounds.Right), 0.1f, 1f);
            var halfHeight = height * Compression * 0.5f;
            var extent = Vector2.Abs(right) * halfWidth + Vector2.Abs(up) * halfHeight;
            var area = Box2.CenteredAround(center, extent * 2f).Enlarged(0.71f);
            if (!TouchesSpill(area))
                continue;

            // FOV clips the destination later. Check the source too, especially around corners.
            if (eye.DrawFov && !_interaction.InRangeUnobstructed(eye.Position, new MapCoordinates(position, args.MapId), 0f))
                continue;

            _reflections.Add(new Reflection(uid, sprite, xform, feet, offset, height, area,
                Vector2.DistanceSquared(position, eye.Position.Position)));
        }

        if (_reflections.Count == 0)
            return;

        _reflections.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));
        var count = Math.Min(_reflections.Count, Columns * Columns);
        _atlas ??= _clyde.CreateRenderTarget(new Vector2i(AtlasSize, AtlasSize),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
            new TextureSampleParameters { Filter = false }, "luam-puddle-atlas");

        var handle = args.RenderHandle;
        var screen = handle.DrawingHandleScreen;
        var rotation = eye.Rotation;
        screen.RenderInRenderTarget(_atlas, () =>
        {
            screen.SetTransform(Matrix3x2.Identity);
            try
            {
                for (var i = 0; i < count; i++)
                {
                    var item = _reflections[i];
                    var x = i % Columns * Cell;
                    var y = i / Columns * Cell;
                    handle.SetScissor(new UIBox2i(x, y, x + Cell, y + Cell));
                    screen.DrawEntity(item.Uid, new Vector2(x + Cell / 2, y + Cell / 2), Vector2.One,
                        _transforms.GetWorldRotation(item.Transform), rotation, null, item.Sprite, item.Transform, _transforms);
                }
            }
            finally
            {
                handle.SetScissor(null);
            }
        }, Color.Transparent);

        var world = args.WorldHandle;
        for (var i = 0; i < count; i++)
        {
            var item = _reflections[i];
            // Clyde queues draws, so every projection needs its own parameters until the batch flushes.
            if (i == _shaders.Count)
                _shaders.Add(_prototypes.Index<ShaderPrototype>(ReflectionShader).InstanceUnique());

            var shader = _shaders[i];
            var feet = Vector2.Transform(item.Feet, view);
            feet.Y = args.Viewport.Size.Y - feet.Y;
            var cellCenter = new Vector2(i % Columns + 0.5f, Columns - i / Columns - 0.5f) * Cell;
            shader.SetParameter("atlasTexture", _atlas.Texture);
            shader.SetParameter("atlasCenter", cellCenter / AtlasSize);
            shader.SetParameter("atlasScale", Ppm / AtlasSize);
            shader.SetParameter("feet", feet);
            shader.SetParameter("metersPerPixel", new Vector2(1f / scale, -1f / (scale * Compression)));
            shader.SetParameter("footOffset", item.Offset);
            shader.SetParameter("height", item.Height);
            world.UseShader(shader);
            foreach (var (mask, matrix) in _visible)
            {
                if (!item.Area.Contains(matrix.Translation))
                    continue;

                world.SetTransform(matrix);
                world.DrawTextureRect(mask, Tile, Color.White);
            }
        }

        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    private bool TouchesSpill(Box2 area)
    {
        foreach (var (_, matrix) in _visible)
        {
            if (area.Contains(matrix.Translation))
                return true;
        }

        return false;
    }

    protected override void DisposeBehavior()
    {
        foreach (var shader in _shaders)
            shader.Dispose();
        _atlas?.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Reflection(EntityUid Uid, SpriteComponent Sprite, TransformComponent Transform,
        Vector2 Feet, float Offset, float Height, Box2 Area, float Distance);
}
