using System.Numerics;
// LuaM-start
using Content.Client.Overlays;
using Content.Shared.StatusIcon.Components;
// LuaM-end
using Content.Shared.DoAfter;
using Content.Client.UserInterface.Systems;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Client.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using Robust.Shared.Containers;

namespace Content.Client.DoAfter;

public sealed class DoAfterOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> UnshadedShader = "unshaded";

    private readonly IEntityManager _entManager;
    private readonly IGameTiming _timing;
    private readonly IPlayerManager _player;
    private readonly SharedTransformSystem _transform;
    private readonly MetaDataSystem _meta;
    private readonly ProgressColorSystem _progressColor;
    private readonly SharedContainerSystem _container;
    private readonly SpriteSystem _sprite;
    private readonly IOverlayManager _overlays; // LuaM

    private readonly Texture _barTexture;
    private readonly SpriteSpecifier _cogTexture; // Europa
    private readonly ShaderInstance _unshadedShader;

    /// <summary>
    ///     Flash time for cancelled DoAfters
    /// </summary>
    private const float FlashTime = 0.125f;

    // Hardcoded width of the progress bar because it doesn't match the texture.
    private const float StartX = 2;
    private const float EndX = 22f;

    // Time after which the doafter will lerp to max alpha.
    private static readonly TimeSpan MaxAlphaTime = TimeSpan.FromSeconds(0.3f);

    // After finishing, how long it takes to fade out to 0 alpha
    private static readonly TimeSpan FadeoutAlphaTime = TimeSpan.FromSeconds(0.2f);

    // Time after which the doafter will lerp to its final y offset.
    private static readonly TimeSpan MaxYPosTime = TimeSpan.FromSeconds(0.5f);

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public DoAfterOverlay(IEntityManager entManager, IPrototypeManager protoManager, IGameTiming timing, IPlayerManager player, IOverlayManager overlays) // LuaM
    {
        _entManager = entManager;
        _timing = timing;
        _player = player;
        _overlays = overlays; // LuaM
        _transform = _entManager.EntitySysManager.GetEntitySystem<SharedTransformSystem>();
        _meta = _entManager.EntitySysManager.GetEntitySystem<MetaDataSystem>();
        _container = _entManager.EntitySysManager.GetEntitySystem<SharedContainerSystem>();
        _progressColor = _entManager.System<ProgressColorSystem>();
        _sprite = _entManager.System<SpriteSystem>();
        var sprite = new SpriteSpecifier.Rsi(new("/Textures/Interface/Misc/progress_bar.rsi"), "icon");
        _barTexture = _entManager.EntitySysManager.GetEntitySystem<SpriteSystem>().Frame0(sprite);
        _cogTexture = new SpriteSpecifier.Rsi(new("/Textures/Backmen/Interface/Misc/progress_cog.rsi"), "cog"); // Europa

        _unshadedShader = protoManager.Index(UnshadedShader).Instance();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        _overlays.TryGetOverlay<EntityHealthBarOverlay>(out var bars); // LuaM
        var rotation = args.Viewport.Eye?.Rotation ?? Angle.Zero;
        var xformQuery = _entManager.GetEntityQuery<TransformComponent>();

        // If you use the display UI scale then need to set max(1f, displayscale) because 0 is valid.
        const float scale = 1f;
        var scaleMatrix = Matrix3Helpers.CreateScale(new Vector2(scale, scale));
        var rotationMatrix = Matrix3Helpers.CreateRotation(-rotation);

        var curTime = _timing.CurTime;

        var bounds = args.WorldAABB.Enlarged(5f);
        var localEnt = _player.LocalSession?.AttachedEntity;

        var metaQuery = _entManager.GetEntityQuery<MetaDataComponent>();
        var enumerator = _entManager.AllEntityQueryEnumerator<ActiveDoAfterComponent, DoAfterComponent, SpriteComponent, TransformComponent>();
        while (enumerator.MoveNext(out var uid, out _, out var comp, out var sprite, out var xform))
        {
            if (xform.MapID != args.MapId)
                continue;

            if (comp.DoAfters.Count == 0)
                continue;

            var worldPosition = _transform.GetWorldPosition(xform, xformQuery);
            if (!bounds.Contains(worldPosition))
                continue;

            // shades the do-after bar if the do-after bar belongs to other players
            // does not shade do-afters belonging to the local player
            if (uid != localEnt)
                handle.UseShader(null);
            else
                handle.UseShader(_unshadedShader);

            // If the entity is paused, we will draw the do-after as it was when the entity got paused.
            var meta = metaQuery.GetComponent(uid);
            var time = meta.EntityPaused
                ? curTime - _meta.GetPauseTime(uid, meta)
                : curTime;

            var worldMatrix = Matrix3Helpers.CreateTranslation(worldPosition);
            var scaledWorld = Matrix3x2.Multiply(scaleMatrix, worldMatrix);
            var matty = Matrix3x2.Multiply(rotationMatrix, scaledWorld);
            handle.SetTransform(matty);

            // LuaM-start
            var spriteBounds = _sprite.GetLocalBounds((uid, sprite));
            var yFinished = spriteBounds.Height / 2f + 0.05f;
            var yStart = yFinished / 6f;
            if (bars != null && bars.ShowsBar(uid, meta, out var heightAboveCenter))
            {
                var fixedBounds = _entManager.GetComponentOrNull<StatusIconComponent>(uid)?.Bounds;
                // Leave one pixel above the visible health bar.
                var minY = (EntityHealthBarOverlay.BarCenterY(fixedBounds, spriteBounds) + heightAboveCenter + 1f) / EyeManager.PixelsPerMeter;
                yStart = MathF.Max(yStart, minY);
                yFinished = MathF.Max(yFinished, minY);
            }
            // LuaM-end

            var offset = 0f;

            var isInContainer = _container.IsEntityOrParentInContainer(uid, meta, xform);

            foreach (var doAfter in comp.DoAfters.Values)
            {
                // Hide some DoAfters from other players for stealthy actions (ie: thieving gloves)
                var maxAlpha = 1f;
                if (doAfter.Args.Hidden || isInContainer)
                {
                    if (uid != localEnt)
                        continue;

                    // Hints to the local player that this do-after is not visible to other players.
                    maxAlpha = 0.5f;
                }

                var elapsed = time - doAfter.StartTime;

                // LuaM-start
                if (doAfter.Args.Event is Content.Shared.Exchanger.ExchangerDoAfterEvent &&
                    doAfter.Args.DistanceThreshold != null && doAfter.CancelledTime == null &&
                    elapsed > TimeSpan.Zero && elapsed < doAfter.Args.Delay &&
                    doAfter.Args.Target is { } target && xformQuery.TryGetComponent(target, out var machine) &&
                    machine.MapID == args.MapId)
                {
                    handle.SetTransform(Matrix3x2.Identity);
                    handle.UseShader(_unshadedShader);
                    DrawExchange(handle, worldPosition, _transform.GetWorldPosition(machine, xformQuery),
                        (float)(elapsed / doAfter.Args.Delay));
                    handle.SetTransform(matty);
                    if (uid != localEnt)
                        handle.UseShader(null);
                }
                // LuaM-end

                var alpha = MathHelper.Lerp(0f, maxAlpha, (float)Math.Clamp(elapsed / MaxAlphaTime, 0.0, 1.0));
                // fade out if doafter finished
                if (elapsed >= doAfter.Args.Delay)
                    alpha = MathHelper.Lerp(maxAlpha, 0f, (float)Math.Clamp((elapsed - doAfter.Args.Delay) / FadeoutAlphaTime, 0.0, 1.0));

                var yOffset = MathHelper.Lerp(yStart, yFinished, Easings.OutSine((float)Math.Clamp(elapsed / MaxYPosTime, 0.0, 1.0)));

                // Position above the entity (we've already applied the matrix transform to the entity itself)
                // Offset by the texture size for every do_after we have.
                var position = new Vector2(-_barTexture.Width / 2f / EyeManager.PixelsPerMeter,
                    yOffset / scale + offset / EyeManager.PixelsPerMeter * scale);

                // LuaM-start
                // The cog artwork starts 9 pixels from the left and 1 from the bottom of its frame.
                var cogPos = position + new Vector2(_barTexture.Width + 1 - 9, -1) / EyeManager.PixelsPerMeter;
                var cogTexture = _sprite.GetFrame(_cogTexture, curTime);
                // LuaM-end

                // Draw the underlying bar texture
                handle.DrawTexture(_barTexture, position, Color.White.WithAlpha(alpha));
                handle.DrawTexture(cogTexture, cogPos, Color.White.WithAlpha(alpha)); // Europa

                Color color;
                float elapsedRatio;

                // if we're cancelled then flick red / off.
                if (doAfter.CancelledTime != null)
                {
                    elapsed = doAfter.CancelledTime.Value - doAfter.StartTime;
                    elapsedRatio = (float)Math.Min(1, elapsed.TotalSeconds / doAfter.Args.Delay.TotalSeconds);
                    var cancelElapsed = (time - doAfter.CancelledTime.Value).TotalSeconds;
                    var flash = Math.Floor(cancelElapsed / FlashTime) % 2 == 0;
                    color = GetProgressColor(0, flash ? alpha : 0);
                }
                else
                {
                    elapsedRatio = (float)Math.Min(1, elapsed.TotalSeconds / doAfter.Args.Delay.TotalSeconds);
                    color = GetProgressColor(elapsedRatio, alpha);
                }

                var xProgress = (EndX - StartX) * elapsedRatio + StartX;
                var box = new Box2(new Vector2(StartX, 3f) / EyeManager.PixelsPerMeter, new Vector2(xProgress, 4f) / EyeManager.PixelsPerMeter);
                box = box.Translated(position);
                handle.DrawRect(box, color);
                offset += _barTexture.Height / scale;
            }
        }

        handle.UseShader(null);
        handle.SetTransform(Matrix3x2.Identity);
    }

    // LuaM-start
    private static readonly Color ExchangeViolet = Color.FromHex("#B08AFF");

    private static void DrawExchange(DrawingHandleWorld handle, Vector2 start, Vector2 end, float progress)
    {
        var delta = end - start;
        var length = delta.Length();
        if (length < 0.1f)
            return;

        var axis = delta / length;
        var normal = new Vector2(-axis.Y, axis.X);
        var open = Math.Clamp(progress * 8f, 0f, 1f);
        var finish = Math.Clamp((progress - 0.86f) / 0.14f, 0f, 1f);
        var power = open * (1f - finish);
        var phase = progress * MathF.Tau;
        var source = start + axis * MathF.Min(0.35f, length * 0.25f);
        var span = end - source;

        // A rotating aperture at the tool and a larger one around the machine.
        DrawAperture(handle, source, 0.22f, -phase, power, ExchangeViolet);
        DrawAperture(handle, end, 0.54f, phase, power, Color.Cyan);

        // Each strand carries three parts, with the old parts travelling back.
        var width = MathF.Min(0.24f, length * 0.1f) * power;
        for (var side = -1; side <= 1; side += 2)
        {
            var color = side > 0 ? Color.Cyan : ExchangeViolet;
            Vector2 Strand(float t) => source + span * t + normal *
                (side * width * MathF.Sin(MathF.PI * t) * MathF.Cos(MathF.Tau * t - phase * 2f));

            var previous = source;
            for (var i = 1; i <= 24; i++)
            {
                var point = Strand(open * i / 24f);
                handle.DrawLine(previous, point, color.WithAlpha(0.48f * power));
                previous = point;
            }

            for (var i = 0; i < 3; i++)
            {
                var travel = (progress * 2f + i / 3f) % 1f;
                var t = side > 0 ? travel : 1f - travel;
                var alpha = power * MathF.Min(1f, 6f * MathF.Min(travel, 1f - travel));
                if (t > open || alpha <= 0f)
                    continue;

                var head = Strand(t);
                for (var j = 1; j <= 5; j++)
                {
                    var tail = Strand(Math.Clamp(t - side * j * 0.022f, 0f, 1f));
                    handle.DrawCircle(tail, 0.075f - j * 0.01f, color.WithAlpha(alpha * (6 - j) * 0.12f));
                }

                handle.DrawCircle(head, 0.14f, color.WithAlpha(0.2f * alpha));
                handle.DrawCircle(head, 0.075f, color.WithAlpha(alpha));
                handle.DrawCircle(head, 0.04f, Color.White.WithAlpha(alpha));
            }
        }

        if (finish <= 0f)
            return;

        // The aperture collapses into a flash and an expanding shockwave.
        var flash = MathF.Sin(MathF.PI * finish);
        handle.DrawCircle(end, 0.25f + 0.65f * finish, Color.Cyan.WithAlpha(0.75f * flash), false);
        handle.DrawCircle(end, 0.32f * flash, Color.Cyan.WithAlpha(0.35f * flash));
        for (var i = 0; i < 8; i++)
        {
            var angle = i * MathF.PI / 4f;
            var ray = new Vector2(MathF.Cos(angle), MathF.Sin(angle));
            var reach = i % 2 == 0 ? 0.72f : 0.42f;
            handle.DrawLine(end, end + ray * (reach * flash), Color.White.WithAlpha(flash));
        }
    }

    private static void DrawAperture(DrawingHandleWorld handle, Vector2 center, float radius, float angle,
        float power, Color color)
    {
        radius *= power;
        handle.DrawCircle(center, radius, color.WithAlpha(0.1f * power));
        handle.DrawCircle(center, radius * 0.84f, color.WithAlpha(0.55f * power), false);
        for (var i = 0; i < 6; i++)
        {
            var a = angle + i * MathF.Tau / 6f;
            var radial = new Vector2(MathF.Cos(a), MathF.Sin(a));
            var tangent = new Vector2(-radial.Y, radial.X);
            var point = center + radial * radius;
            var edge = tangent * (0.32f * radius);
            handle.DrawLine(point - edge, point + edge, color.WithAlpha(power));
            handle.DrawLine(point, point + radial * (0.18f * radius), Color.White.WithAlpha(power));
        }
    }
    // LuaM-end

    public Color GetProgressColor(float progress, float alpha = 1f)
    {
        return _progressColor.GetProgressColor(progress).WithAlpha(alpha);
    }
}
