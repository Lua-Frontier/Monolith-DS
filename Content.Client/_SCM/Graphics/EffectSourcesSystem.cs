using System.Numerics;
using Content.Client.Shuttles;
using Content.Shared.Fluids;
using Content.Shared.Fluids.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Graphics.RSI;
using Robust.Shared.Map;

namespace Content.Client._SCM.Graphics;

// По одному ленивому обходу на кадр для связанных эффектов основной камеры.
public sealed partial class EffectSourcesSystem : EntitySystem
{
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedTransformSystem _transforms = default!;
    [Dependency] private SpriteSystem _sprites = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SCMGyroscopeSystem _gyroscopes = default!;

    private static readonly Enum ReflectivityKey = PuddleVisuals.Reflectivity;
    internal static readonly Enum ThrusterPlumeKey = ThrusterVisualLayers.ThrustingUnshaded; // SCM
    private readonly HashSet<Entity<PuddleComponent>> _puddles = new();
    private readonly List<(Texture Mask, Matrix3x2 Matrix, Color Tint, Matrix3x2 GridMatrix)> _visible = new(); // SCM
    private readonly List<(EntityUid Uid, TransformComponent Transform)> _thrusters = new();
    private MapId? _thrusterMap;
    private MapId? _puddleMap;
    private IClydeViewport? _puddleViewport; // SCM
    private Box2 _bounds;

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        _thrusterMap = null;
        _puddleMap = null;
        _puddleViewport = null; // SCM
        _thrusters.Clear();
        _visible.Clear();
    }

    internal List<(EntityUid Uid, TransformComponent Transform)> Thrusters(MapId mapId)
    {
        if (_thrusterMap == mapId)
            return _thrusters;

        _thrusterMap = mapId;
        _thrusters.Clear();
        var query = EntityQueryEnumerator<ThrusterComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out _, out var transform))
        {
            if (transform.MapID == mapId && !_gyroscopes.Is(uid))
                _thrusters.Add((uid, transform));
        }

        return _thrusters;
    }

    internal List<(Texture Mask, Matrix3x2 Matrix, Color Tint, Matrix3x2 GridMatrix)> Puddles(in OverlayDrawArgs args) // SCM
    {
        // SCM-start
        if (_puddleMap == args.MapId && _bounds == args.WorldAABB && _puddleViewport == args.Viewport)
            return _visible;

        _puddleViewport = args.Viewport;
        var lastGrid = EntityUid.Invalid;
        var snap = Vector2.Zero;
        // SCM-end
        _puddleMap = args.MapId;
        _bounds = args.WorldAABB;
        _visible.Clear();
        _lookup.GetEntitiesIntersecting(args.MapId, _bounds, _puddles, LookupFlags.Uncontained);
        foreach (var puddle in _puddles)
        {
            var uid = puddle.Owner;
            if (!TryComp(uid, out SpriteComponent? sprite) || !sprite.AddToTree || sprite.Color.A <= 0f ||
                !_sprites.TryGetLayer((uid, sprite), 0, out var layer, false) || !layer.Visible ||
                layer.ActualState is not { } state)
                continue;

            // SCM-start
            // Skip matte spills before searching for mobs or filling the reflection atlas.
            if (!TryComp(uid, out AppearanceComponent? appearance) ||
                !_appearance.TryGetData<byte>(uid, ReflectivityKey, out var strength, appearance) || strength == 0)
                continue;

            var mask = state.GetFrame(RsiDirection.South, layer.AnimationFrame);
            var xform = Transform(uid);
            var matrix = _transforms.GetWorldMatrix(xform);
            if (xform.GridUid is { } grid && args.Viewport.Eye is { } eye)
            {
                // Как в DecalOverlay, округляем начало грида. Координаты ряби остаются локальными.
                if (lastGrid != grid)
                {
                    lastGrid = grid;
                    var scale = eye.Scale * args.Viewport.RenderScale *
                        new Vector2(EyeManager.PixelsPerMeter, -EyeManager.PixelsPerMeter);
                    var relative = _transforms.GetWorldPosition(grid) - (eye.Position.Position + eye.Offset);
                    var pixel = eye.Rotation.RotateVec(relative) * scale + args.Viewport.Size / 2f;
                    snap = (-eye.Rotation).RotateVec((pixel.Rounded() - pixel) / scale);
                }

                matrix.Translation += snap;
            }

            _visible.Add((mask, matrix, Color.White.WithAlpha(strength / 255f), xform.LocalMatrix));
            // SCM-end
        }

        _puddles.Clear();
        return _visible;
    }
}
