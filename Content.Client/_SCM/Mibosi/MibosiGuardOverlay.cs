using System.Numerics;
using Content.Shared._SCM.Mibosi;
using Content.Shared.IdentityManagement;
using Content.Shared.Stealth.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Mibosi;

public sealed partial class MibosiGuardVisualSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    private MibosiGuardOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlays.AddOverlay(_overlay = new MibosiGuardOverlay());
        SubscribeNetworkEvent<MibosiClashEvent>(OnClash);
    }

    private void OnClash(MibosiClashEvent ev)
    {
        if (TryGetEntity(ev.User, out var uid))
            _overlay.AddClash(uid.Value, ev.Incoming, ev.Returned);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_overlay);
        base.Shutdown();
    }
}

public sealed partial class MibosiGuardOverlay : Overlay
{
    private const float Radius = 0.7f;
    private const int Segments = 24;
    private static readonly ProtoId<ShaderPrototype> Unshaded = "unshaded";
    private static readonly Color Red = Color.FromHex("#FF1838");
    private static readonly Color Hot = Color.FromHex("#FFEDD2");

    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IPlayerManager _player = default!;

    private readonly ShaderInstance _shader;
    private readonly SharedTransformSystem _transform;
    private readonly Vector2[] _arc = new Vector2[Segments + 1];
    private readonly Vector2[] _strip = new Vector2[2 * (Segments + 1)];
    private readonly List<Clash> _clashes = new();

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public MibosiGuardOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(Unshaded).Instance();
        _transform = _entities.System<SharedTransformSystem>();
        for (var i = 0; i <= Segments; i++)
            _arc[i] = new Angle(MibosiParrySystem.HalfAngle * (2f * i / Segments - 1f)).ToWorldVec();
    }

    public void AddClash(EntityUid user, Vector2 incoming, bool returned)
    {
        if (_clashes.Count >= 48)
            _clashes.RemoveAt(0);

        _clashes.Add(new Clash(user, -incoming, returned, _timing.CurTime));
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _clashes.Count != 0 || _entities.Count<MibosiGuardComponent>() != 0;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var now = _timing.CurTime;
        var bounds = args.WorldAABB.Enlarged(1.5f);
        handle.UseShader(_shader);
        var query = _entities.EntityQueryEnumerator<MibosiGuardComponent, SpriteComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var guard, out var sprite, out var xform))
        {
            if (guard.EndTime <= now || xform.MapID != args.MapId || !Visible(uid, sprite))
                continue;

            var (position, rotation) = _transform.GetWorldPositionRotation(xform);
            if (!bounds.Contains(position))
                continue;

            handle.SetTransform(Matrix3x2.CreateRotation((float) rotation.Theta) * Matrix3x2.CreateTranslation(position));
            Band(handle, 0.15f, Radius, Red.WithAlpha(0.13f));
            Band(handle, Radius - 0.14f, Radius + 0.07f, Red.WithAlpha(0.28f));
            Band(handle, Radius - 0.06f, Radius + 0.03f, Red);
            Band(handle, Radius - 0.02f, Radius + 0.01f, Hot);
        }

        handle.SetTransform(Matrix3x2.Identity);
        for (var i = _clashes.Count - 1; i >= 0; i--)
        {
            var hit = _clashes[i];
            var age = (float) (now - hit.Start).TotalSeconds / 0.24f;
            if (age >= 1f || age < 0f || !_entities.TryGetComponent(hit.User, out TransformComponent? xform))
            {
                _clashes.RemoveAt(i);
                continue;
            }

            if (xform.MapID != args.MapId || !_entities.TryGetComponent(hit.User, out SpriteComponent? sprite) ||
                !Visible(hit.User, sprite))
                continue;

            var origin = _transform.GetWorldPosition(xform) + hit.Outward * Radius;
            if (!bounds.Contains(origin))
                continue;

            var fade = 1f - age;
            handle.DrawCircle(origin, 0.17f * fade, Red.WithAlpha(0.65f * fade));
            handle.DrawCircle(origin, 0.09f * fade, Hot);
            for (var k = -2; k <= 2; k++)
            {
                var direction = new Angle(k * 0.58f).RotateVec(hit.Outward);
                var length = k == 0 && hit.Returned ? 0.8f : 0.26f + 0.08f * Math.Abs(k);
                var point = origin + direction * (length * (1f - fade * fade));
                var color = k == 0 && hit.Returned ? Hot : Red;
                handle.DrawLine(point, point - direction * (0.13f * fade), color.WithAlpha(fade));
            }
        }

        handle.UseShader(null);
    }

    private bool Visible(EntityUid uid, SpriteComponent sprite)
    {
        return sprite.AddToTree && sprite.Color.A > 0f &&
               !Identity.HiddenByFrenzy(uid, _entities, _player.LocalEntity) &&
               !(_entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled);
    }

    private void Band(DrawingHandleWorld handle, float inner, float outer, Color color)
    {
        for (var i = 0; i <= Segments; i++)
        {
            _strip[i * 2] = _arc[i] * inner;
            _strip[i * 2 + 1] = _arc[i] * outer;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleStrip, _strip, color);
    }

    private readonly record struct Clash(EntityUid User, Vector2 Outward, bool Returned, TimeSpan Start);
}
