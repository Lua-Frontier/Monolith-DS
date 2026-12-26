using System.Numerics;
// SCM-start
using Content.Client._Mono.Radar;
using Content.Shared._SCM.Shuttles;
using Content.Shared._Mono.Detection;
using Content.Shared.Shuttles.Components;
using Content.Shared.Shuttles.Systems;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;
// SCM-end
using Content.Shared._SCM.Vehicles.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;

namespace Content.Client._SCM.Vehicles;

public sealed class VehicleHeadingOverlay : Overlay
{
    private static readonly Color ArrowColor = Color.White.WithAlpha(0.2f);
    private const float StemStart = 0.62f;
    private const float HeadStart = 0.8f;
    private const float Tip = 1.08f;
    private const float StemHalfWidth = 0.05f;
    private const float HeadHalfWidth = 0.19f;

    private readonly IEntityManager _entMan;
    private readonly IPlayerManager _player;
    private readonly SharedTransformSystem _transform;
    private readonly Vector2[] _vertices = new Vector2[9];
    private EntityUid _vehicle;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    public VehicleHeadingOverlay(IEntityManager entMan, IPlayerManager player)
    {
        _entMan = entMan;
        _player = player;
        _transform = entMan.System<SharedTransformSystem>();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (_player.LocalEntity is not { } local ||
            !_entMan.TryGetComponent(local, out VehicleOccupantComponent? occupant) ||
            occupant.Role != VehicleSeatRole.Driver ||
            !_entMan.TryGetComponent(occupant.Vehicle, out SpriteComponent? sprite) ||
            !sprite.NoRotation ||
            !_entMan.TryGetComponent(occupant.Vehicle, out TransformComponent? xform) ||
            xform.MapID != args.MapId)
        {
            return false;
        }

        _vehicle = occupant.Vehicle;
        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var (pos, rot) = _transform.GetWorldPositionRotation(_vehicle);
        // SCM-start
        if (_player.LocalEntity is { } driver &&
            _entMan.TryGetComponent(driver, out VehicleStartHeadingComponent? start))
            rot += Angle.FromDegrees(start.OffsetDegrees);
        // SCM-end
        var forward = rot.ToWorldVec();
        var side = new Vector2(-forward.Y, forward.X);

        var stemBack = pos + forward * StemStart;
        var stemFront = pos + forward * HeadStart;
        _vertices[0] = stemBack + side * StemHalfWidth;
        _vertices[1] = stemBack - side * StemHalfWidth;
        _vertices[2] = stemFront + side * StemHalfWidth;
        _vertices[3] = stemFront + side * StemHalfWidth;
        _vertices[4] = stemBack - side * StemHalfWidth;
        _vertices[5] = stemFront - side * StemHalfWidth;
        _vertices[6] = stemFront + side * HeadHalfWidth;
        _vertices[7] = stemFront - side * HeadHalfWidth;
        _vertices[8] = pos + forward * Tip;

        var handle = args.WorldHandle;
        handle.SetTransform(Matrix3x2.Identity);
        handle.DrawPrimitives(DrawPrimitiveTopology.TriangleList, _vertices, ArrowColor);
    }
}

public sealed partial class VehicleHeadingSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;

    // SCM-start
    [Dependency] private IGameTiming _timing = default!;
    private FlightContactsOverlay _contacts = default!;
    // SCM-end

    private VehicleHeadingOverlay? _overlay;

    public override void Initialize()
    {
        base.Initialize();
        _overlay = new VehicleHeadingOverlay(EntityManager, _player);
        _overlays.AddOverlay(_overlay);
        // SCM-start
        _contacts = new FlightContactsOverlay(EntityManager, _timing);
        _overlays.AddOverlay(_contacts);
        // SCM-end
    }

    // SCM-start
    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        EntityUid? vehicle = null;
        if (_player.LocalEntity is { } pilot &&
            TryComp<VehicleOccupantComponent>(pilot, out var rider) &&
            TryComp<VehicleSeatsComponent>(rider.Vehicle, out var seats) &&
            seats.FlightControls && seats.Driver == pilot)
            vehicle = rider.Vehicle;

        _contacts.UpdateContacts(vehicle);
    }
    // SCM-end

    public override void Shutdown()
    {
        base.Shutdown();
        _overlays.RemoveOverlay(_contacts); // SCM
        if (_overlay != null)
            _overlays.RemoveOverlay(_overlay);
    }
}

// SCM-start
internal sealed class FlightContactsOverlay(IEntityManager entities, IGameTiming timing) : Overlay
{
    private const float Range = 2000f;
    private readonly SharedTransformSystem _transform = entities.System<SharedTransformSystem>();
    private readonly RadarBlipsSystem _radar = entities.System<RadarBlipsSystem>();
    private List<Entity<MapGridComponent>> _grids = new();
    private readonly List<EntityUid> _visible = new();
    private EntityUid? _vehicle;
    private TimeSpan _refresh;

    public override OverlaySpace Space => OverlaySpace.ScreenSpace;

    public void UpdateContacts(EntityUid? vehicle)
    {
        if (_vehicle != vehicle)
        {
            _vehicle = vehicle;
            _visible.Clear();
            _refresh = TimeSpan.Zero;
        }

        if (vehicle is not { } pod || timing.CurTime < _refresh)
            return;

        _refresh = timing.CurTime + TimeSpan.FromSeconds(0.2);
        _visible.Clear();
        _radar.RequestBlips(pod);
        var origin = _transform.GetMapCoordinates(pod);
        var ownGrid = entities.GetComponent<TransformComponent>(pod).GridUid;
        _grids.Clear();
        entities.System<SharedMapSystem>().FindGridsIntersecting(origin.MapId,
            Box2.CenteredAround(origin.Position, new Vector2(Range * 2)), ref _grids, approx: true, includeMap: false);
        foreach (var (uid, _) in _grids)
        {
            if (uid == ownGrid || !entities.TryGetComponent<PhysicsComponent>(uid, out var body) ||
                !entities.HasComponent<FixturesComponent>(uid))
                continue;

            entities.TryGetComponent<IFFComponent>(uid, out var iff);
            if (!entities.System<SharedShuttleSystem>().CanDraw(uid, body, iff) ||
                entities.System<RadarStealthFieldSystem>().IsHiddenFromLocalPlayer(uid, origin))
                continue;

            if (iff != null && (iff.Flags & IFFFlags.HideLabel) != 0 &&
                !entities.System<FriendlyIffSystem>().IsFriendlyToLocalPlayer(uid) &&
                entities.System<DetectionSystem>().IsGridDetected(uid, pod) == DetectionLevel.Undetected)
                continue;

            _visible.Add(uid);
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (_vehicle is not { } pod || !entities.TryGetComponent<TransformComponent>(pod, out var xf) ||
            xf.MapID != args.MapId)
            return;

        // The scaled world can extend past the viewport and the window.
        if (args.ViewportControl is not Content.Client.Viewport.ScalingViewport viewport ||
            viewport.Root is not { } root ||
            args.ViewportBounds.Intersection(viewport.GlobalPixelRect) is not { } area ||
            area.Intersection(root.GlobalPixelRect) is not { } bounds ||
            bounds.Width <= 32 || bounds.Height <= 32)
            return;

        var half = new Vector2(bounds.Width, bounds.Height) * 0.5f;
        var center = new Vector2(bounds.Left, bounds.Top) + half;
        var inset = Vector2.Max(new Vector2(16), half * new Vector2(0.1f, 0.2f));
        var limit = half - inset;
        var origin = _transform.GetWorldPosition(pod);
        foreach (var uid in _visible)
        {
            if (entities.TryGetComponent<PhysicsComponent>(uid, out var body) &&
                entities.TryGetComponent<TransformComponent>(uid, out var grid) && grid.MapID == args.MapId)
                Mark(args, origin, Vector2.Transform(body.LocalCenter, _transform.GetWorldMatrix(uid)), center, limit, false);
        }

        var self = entities.GetNetEntity(pod);
        foreach (var blip in _radar.GetCurrentBlips())
        {
            if (blip.Config.Fighter && blip.NetUid != self && blip.GridUid == null &&
                entities.TryGetComponent<TransformComponent>(blip.Position.EntityId, out var parent) &&
                parent.MapID == args.MapId)
                Mark(args, origin, blip.MapPosition, center, limit, true);
        }
    }

    private static void Mark(in OverlayDrawArgs args, Vector2 origin, Vector2 target,
        Vector2 center, Vector2 limit, bool fighter)
    {
        if (Vector2.DistanceSquared(origin, target) > Range * Range)
            return;

        var delta = args.ViewportControl!.WorldToScreen(target) - center;
        var ratio = MathF.Max(MathF.Abs(delta.X) / limit.X, MathF.Abs(delta.Y) / limit.Y);
        var pos = center + delta / MathF.Max(1f, ratio);
        var handle = args.ScreenHandle;
        var color = fighter ? Color.White : Color.FromHex("#79DCFF");
        var top = pos - Vector2.UnitY * 7;
        var left = pos + new Vector2(-7, fighter ? 6 : 0);
        var right = pos + new Vector2(7, fighter ? 6 : 0);
        var bottom = pos + Vector2.UnitY * (fighter ? 6 : 7);
        Line(top, left);
        Line(left, bottom);
        Line(bottom, right);
        Line(right, top);
        if (ratio > 1)
        {
            var dir = Vector2.Normalize(delta);
            var side = new Vector2(-dir.Y, dir.X) * 4;
            Line(pos + dir * 10 + side, pos + dir * 14);
            Line(pos + dir * 10 - side, pos + dir * 14);
        }

        void Line(Vector2 a, Vector2 b)
        {
            handle.DrawLine(a + Vector2.One, b + Vector2.One, Color.Black);
            handle.DrawLine(a, b, color);
        }
    }
}
// SCM-end
