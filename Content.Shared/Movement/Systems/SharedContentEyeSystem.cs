using System.Numerics;
using Content.Shared.Administration;
using Content.Shared.Administration.Managers;
using Content.Shared.Camera;
using Content.Shared.Shuttles.Components; // LuaM
using Content.Shared._LuaM.Shuttles; // LuaM
using Content.Shared.Ghost;
using Content.Shared.Input;
using Content.Shared.Movement.Components;
using Robust.Shared.Input.Binding;
using Robust.Shared.Player;
using Robust.Shared.Serialization;

namespace Content.Shared.Movement.Systems;

/// <summary>
/// Lets specific sessions scroll and set their zoom directly.
/// </summary>
public abstract partial class SharedContentEyeSystem : EntitySystem
{
    [Dependency] private ISharedAdminManager _admin = default!;

    // Admin flags required to ignore normal eye restrictions.
    public const AdminFlags EyeFlag = AdminFlags.Debug;

    public const float ZoomMod = 1.5f;
    public static readonly Vector2 DefaultZoom = Vector2.One;
    public static readonly Vector2 MinZoom = DefaultZoom * (float)Math.Pow(ZoomMod, -3);

    [Dependency] private SharedEyeSystem _eye = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ContentEyeComponent, ComponentStartup>(OnContentEyeStartup);
        SubscribeAllEvent<RequestTargetZoomEvent>(OnContentZoomRequest);
        SubscribeAllEvent<RequestPvsScaleEvent>(OnPvsScale);
        SubscribeAllEvent<RequestEyeEvent>(OnRequestEye);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ZoomIn, InputCmdHandler.FromDelegate(ZoomIn, handle:false))
            .Bind(ContentKeyFunctions.ZoomOut, InputCmdHandler.FromDelegate(ZoomOut, handle:false))
            .Bind(ContentKeyFunctions.ResetZoom, InputCmdHandler.FromDelegate(ResetZoom, handle:false))
            .Register<SharedContentEyeSystem>();

        Log.Level = LogLevel.Info;
        UpdatesOutsidePrediction = true;
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<SharedContentEyeSystem>();
    }

    private void ResetZoom(ICommonSession? session)
    {
        if (TryComp(session?.AttachedEntity, out ContentEyeComponent? eye))
            ResetZoom(session.AttachedEntity.Value, eye);
    }

    private void ZoomOut(ICommonSession? session)
    {
        if (TryComp(session?.AttachedEntity, out ContentEyeComponent? eye))
            SetZoom(session.AttachedEntity.Value, eye.TargetZoom * ZoomMod, eye: eye);
    }

    private void ZoomIn(ICommonSession? session)
    {
        if (TryComp(session?.AttachedEntity, out ContentEyeComponent? eye))
            SetZoom(session.AttachedEntity.Value, eye.TargetZoom / ZoomMod, eye: eye);
    }

    // LuaM-start: use the same temporary limit for the wheel, keybinds and equipment updates.
    private bool IsPiloting(EntityUid uid) => TryComp<PilotComponent>(uid, out var pilot) && pilot.Console != null;

    private float PilotZoomLimit(EntityUid uid)
        => TryComp<ShuttleCameraComponent>(uid, out var feed) && feed.View == ShuttleCameraView.External
            ? feed.ZoomLimit
            : ShuttleCameraComponent.MaxZoom;

    private Vector2 Clamp(EntityUid uid, Vector2 zoom, ContentEyeComponent component, bool piloting)
    {
        var max = piloting
            ? Vector2.Max(component.MaxZoom, new Vector2(PilotZoomLimit(uid)))
            : component.MaxZoom;
        return Vector2.Clamp(zoom, MinZoom, max);
    }
    // LuaM-end

    /// <summary>
    /// Sets the target zoom, optionally ignoring normal zoom limits.
    /// </summary>
    public void SetZoom(EntityUid uid, Vector2 zoom, bool ignoreLimits = false, ContentEyeComponent? eye = null)
    {
        if (!Resolve(uid, ref eye, false))
            return;

        // LuaM-start
        if (!float.IsFinite(zoom.X) || !float.IsFinite(zoom.Y))
            return;

        var piloting = IsPiloting(uid);
        eye.TargetZoom = ignoreLimits ? zoom : Clamp(uid, zoom, eye, piloting);
        if (piloting)
            UpdatePvsScale(uid, eye);
        // LuaM-end
        Dirty(uid, eye);
    }

    private void OnContentZoomRequest(RequestTargetZoomEvent msg, EntitySessionEventArgs args)
    {
        var ignoreLimit = msg.IgnoreLimit && _admin.HasAdminFlag(args.SenderSession, EyeFlag);

        if (TryComp<ContentEyeComponent>(args.SenderSession.AttachedEntity, out var content))
            SetZoom(args.SenderSession.AttachedEntity.Value, msg.TargetZoom, ignoreLimit, eye: content);
    }

    private void OnPvsScale(RequestPvsScaleEvent ev, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is {} uid && _admin.HasAdminFlag(args.SenderSession, EyeFlag))
            _eye.SetPvsScale(uid, ev.Scale);
    }

    private void OnRequestEye(RequestEyeEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity is not { } player)
            return;

        if (!HasComp<GhostComponent>(player) && !_admin.IsAdmin(player))
            return;

        if (TryComp<EyeComponent>(player, out var eyeComp))
        {
            _eye.SetDrawFov(player, msg.DrawFov, eyeComp);
            _eye.SetDrawLight((player, eyeComp), msg.DrawLight);
        }
    }

    private void OnContentEyeStartup(EntityUid uid, ContentEyeComponent component, ComponentStartup args)
    {
        if (!TryComp<EyeComponent>(uid, out var eyeComp))
            return;

        _eye.SetZoom(uid, component.TargetZoom, eyeComp);
        Dirty(uid, component);
    }

    public void ResetZoom(EntityUid uid, ContentEyeComponent? component = null)
    {
        SetZoom(uid, DefaultZoom, eye: component);
        // LuaM-start
        // Сброс масштаба камеры не должен отключать активные модификаторы видимости.
        if (Resolve(uid, ref component, false) && TryComp<EyeComponent>(uid, out var eye))
            UpdatePvsScale(uid, component, eye);
        else
            _eye.SetPvsScale(uid, 1);
        // LuaM-end
    }

    public void SetMaxZoom(EntityUid uid, Vector2 value, ContentEyeComponent? component = null)
    {
        if (!Resolve(uid, ref component))
            return;

        component.MaxZoom = value;
        // LuaM-start
        var piloting = IsPiloting(uid);
        component.TargetZoom = Clamp(uid, component.TargetZoom, component, piloting);
        if (piloting)
            UpdatePvsScale(uid, component);
        // LuaM-end
        Dirty(uid, component);
    }

    public void UpdateEyeOffset(Entity<EyeComponent> eye)
    {
        var ev = new GetEyeOffsetEvent();
        RaiseLocalEvent(eye, ref ev);

        var evRelayed = new GetEyeOffsetRelayedEvent();
        RaiseLocalEvent(eye, ref evRelayed);

        _eye.SetOffset(eye, ev.Offset + evRelayed.Offset, eye);
    }

    public void UpdatePvsScale(EntityUid uid, ContentEyeComponent? contentEye = null, EyeComponent? eye = null)
    {
        if (!Resolve(uid, ref contentEye) || !Resolve(uid, ref eye))
            return;

        var ev = new GetEyePvsScaleEvent();
        RaiseLocalEvent(uid, ref ev);

        var evRelayed = new GetEyePvsScaleRelayedEvent();
        RaiseLocalEvent(uid, ref evRelayed);

        // LuaM-start: extend visibility only around the eye actually being used.
        var scale = 1 + ev.Scale + evRelayed.Scale;
        if (IsPiloting(uid))
        {
            var distance = Math.Clamp(Math.Max(contentEye.TargetZoom.X, contentEye.TargetZoom.Y), 1f, PilotZoomLimit(uid));
            if (TryComp<ShuttleCameraComponent>(uid, out var feed) &&
                feed.Camera is { } camera && eye.Target == camera && !TerminatingOrDeleted(camera))
                _eye.SetPvsScale(camera, distance);
            else
                scale = Math.Max(scale, distance);
        }

        _eye.SetPvsScale((uid, eye), scale);
        // LuaM-end
    }

    /// <summary>
    /// Sendable from client to server to request a target zoom.
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class RequestTargetZoomEvent : EntityEventArgs
    {
        public Vector2 TargetZoom;
        public bool IgnoreLimit;
    }

    /// <summary>
    /// Client->Server request for new PVS scale.
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class RequestPvsScaleEvent(float scale) : EntityEventArgs
    {
        public float Scale = scale;
    }

    /// <summary>
    /// Sendable from client to server to request changing fov.
    /// </summary>
    [Serializable, NetSerializable]
    public sealed class RequestEyeEvent : EntityEventArgs
    {
        public readonly bool DrawFov;
        public readonly bool DrawLight;

        public RequestEyeEvent(bool drawFov, bool drawLight)
        {
            DrawFov = drawFov;
            DrawLight = drawLight;
        }
    }
}
