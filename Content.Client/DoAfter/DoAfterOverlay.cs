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
    private static void DrawExchange(DrawingHandleWorld handle, Vector2 start, Vector2 end, float progress)
    {
        var delta = end - start;
        if (delta.LengthSquared() < 0.01f)
            return;

        var normal = Vector2.Normalize(new Vector2(-delta.Y, delta.X));
        var fade = MathF.Min(1f, 10f * MathF.Min(progress, 1f - progress));
        var phase = progress * 4f;
        handle.DrawLine(start, end, Color.Cyan.WithAlpha(0.35f * fade));

        // Counter-flowing streams of incoming and recovered parts.
        for (var side = -1; side <= 1; side += 2)
        {
            var color = side > 0 ? Color.Cyan : Color.FromHex("#9885FF");
            for (var i = 0; i < 3; i++)
            {
                var t = (phase + i / 3f) % 1f;
                var point = Vector2.Lerp(start, end, side > 0 ? t : 1f - t)
                    + normal * (side * 0.14f * MathF.Sin(MathF.PI * t));
                handle.DrawCircle(point, 0.1f, color.WithAlpha(0.24f * fade));
                handle.DrawCircle(point, 0.045f, color.WithAlpha(fade));
            }
        }

        var pulse = phase % 1f;
        handle.DrawCircle(end, 0.18f + 0.4f * pulse, Color.Cyan.WithAlpha((1f - pulse) * fade), false);
    }
    // LuaM-end

    public Color GetProgressColor(float progress, float alpha = 1f)
    {
        return _progressColor.GetProgressColor(progress).WithAlpha(alpha);
    }
}
