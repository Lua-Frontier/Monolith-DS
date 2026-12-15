using Content.Client.Overlays; // LuaM
using Content.Shared.StatusIcon;
using Content.Shared.StatusIcon.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using System.Numerics;

namespace Content.Client.StatusIcon;

public sealed partial class StatusIconOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> UnshadedShader = "unshaded";

    [Dependency] private IEntityManager _entity = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IGameTiming _timing = default!;

    [Dependency] private IOverlayManager _overlays = default!; // LuaM

    private readonly List<StatusIconData> _icons = new(); // LuaM
    private readonly SpriteSystem _sprite;
    private readonly TransformSystem _transform;
    private readonly StatusIconSystem _statusIcon;
    private readonly ShaderInstance _unshadedShader;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    internal StatusIconOverlay()
    {
        IoCManager.InjectDependencies(this);

        _sprite = _entity.System<SpriteSystem>();
        _transform = _entity.System<TransformSystem>();
        _statusIcon = _entity.System<StatusIconSystem>();
        _unshadedShader = _prototype.Index<ShaderPrototype>(UnshadedShader).Instance();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var hideLeft = _entity.System<ShowHealthIconsSystem>().MedicalHudActive; // LuaM
        _overlays.TryGetOverlay<EntityHealthBarOverlay>(out var bars); // LuaM

        var eyeRot = args.Viewport.Eye?.Rotation ?? default;

        var xformQuery = _entity.GetEntityQuery<TransformComponent>();
        var curTime = _timing.RealTime; // LuaM
        var rotationMatrix = Matrix3Helpers.CreateRotation(-eyeRot);

        var query = _entity.AllEntityQueryEnumerator<StatusIconComponent, SpriteComponent, TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var comp, out var sprite, out var xform, out var meta))
        {
            if (xform.MapID != args.MapId || !sprite.Visible)
                continue;

            var spriteBounds = _sprite.GetLocalBounds((uid, sprite));
            var bounds = comp.Bounds ?? spriteBounds;

            var worldPos = _transform.GetWorldPosition(xform, xformQuery);

            if (!bounds.Translated(worldPos).Intersects(args.WorldAABB))
                continue;

            var icons = _statusIcon.GetStatusIcons(uid, meta, _icons); // LuaM
            if (icons.Count == 0)
                continue;

            handle.SetTransform(rotationMatrix * Matrix3x2.CreateTranslation(worldPos)); // LuaM

            var countL = 0;
            var countR = 0;
            var accOffsetL = 8; // Frontier: 0<8 - do not overlap the speech bubble
            var accOffsetR = 0;
            Vector2? jobPosition = null; // LuaM
            icons.Sort();

            foreach (var proto in icons)
            {
                // LuaM-start: skip hidden icons before visibility checks and texture lookups.
                var left = proto.LocationPreference == StatusIconLocationPreference.Left ||
                           proto.LocationPreference == StatusIconLocationPreference.None && countL <= countR;
                if ((left && hideLeft) || !_statusIcon.IsVisible((uid, meta), proto))
                    continue;

                var texture = _sprite.GetFrame(proto.Icon, curTime);
                float yOffset;
                float xOffset;
                if (left)
                {
                    // LuaM-end
                    if (accOffsetL + texture.Height > spriteBounds.Height * EyeManager.PixelsPerMeter)
                        break;
                    if (proto.Layer == StatusIconLayer.Base)
                    {
                        accOffsetL += texture.Height;
                        countL++;
                    }
                    yOffset = (bounds.Height + sprite.Offset.Y) / 2f - (float) (accOffsetL - proto.Offset) / EyeManager.PixelsPerMeter;
                    xOffset = -(bounds.Width + sprite.Offset.X) / 2f;

                }
                else
                {
                    if (accOffsetR + texture.Height > spriteBounds.Height * EyeManager.PixelsPerMeter)
                        break;
                    if (proto.Layer == StatusIconLayer.Base)
                    {
                        accOffsetR += texture.Height;
                        countR++;
                    }
                    yOffset = (bounds.Height + sprite.Offset.Y) / 2f - (float) (accOffsetR - proto.Offset) / EyeManager.PixelsPerMeter;
                    xOffset = (bounds.Width + sprite.Offset.X) / 2f - (float) texture.Width / EyeManager.PixelsPerMeter;

                }

                // LuaM-start
                var position = new Vector2(xOffset, yOffset);
                if (proto is JobIconPrototype && bars != null && bars.ShowsBar(uid, meta))
                {
                    position = new Vector2(bars.JobIconLeft,
                        EntityHealthBarOverlay.BarCenterY(comp.Bounds, bounds) - texture.Height / 2f)
                        / EyeManager.PixelsPerMeter;
                    jobPosition = position;
                }
                else if (proto is SecurityIconPrototype { Layer: StatusIconLayer.Mod } && jobPosition is { } job)
                {
                    // The mind shield frames the job icon even when the medical HUD moves it.
                    position = job;
                }
                // LuaM-end

                if (proto.IsShaded)
                    handle.UseShader(null);
                else
                    handle.UseShader(_unshadedShader);

                handle.DrawTexture(texture, position);
            }

            handle.UseShader(null);
        }
    }
}
