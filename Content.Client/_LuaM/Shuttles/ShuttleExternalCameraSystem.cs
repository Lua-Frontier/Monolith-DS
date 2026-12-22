/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._LuaM.Shuttles;
using Robust.Client.GameObjects;
using Content.Client.Viewport;
using Content.Shared.Verbs;
using Robust.Shared.Graphics;
using Robust.Client.Graphics;
using Robust.Client.Player;

namespace Content.Client._LuaM.Shuttles;

public sealed partial class ShuttleExternalCameraSystem : EntitySystem
{
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    private EyeComponent? _active;
    public EntityUid? ExternalGrid { get; private set; }

    public override void Initialize()
    {
        base.Initialize();
        UpdatesAfter.Add(typeof(EyeSystem));
        _overlays.AddOverlay(new ShuttlePlatingOverlay());
        SubscribeLocalEvent<ShuttleCameraComponent, MenuVisibilityEvent>(FilterMenu);
    }

    private void FilterMenu(Entity<ShuttleCameraComponent> pilot, ref MenuVisibilityEvent args)
    {
        if (pilot.Comp.View == ShuttleCameraView.External)
            args.Visibility &= ~MenuVisibility.NoFov;
    }

    public override void FrameUpdate(float frameTime)
    {
        var player = _players.LocalEntity;
        if (!TryComp<ShuttleCameraComponent>(player, out var view) || view.View != ShuttleCameraView.External ||
            view.Camera is not { } camera || !TryComp<EyeComponent>(player, out var eye) ||
            eye.Target != camera || !TryComp(camera, out TransformComponent? xform) || xform.MapUid == null)
        {
            Restore();
            return;
        }

        if (_active != eye)
            Restore();

        _active = eye;
        ExternalGrid = xform.GridUid;
        var renderEye = eye.Eye;
        renderEye.DrawFov = false;
    }

    public bool IsExternal(IEye? eye)
    {
        if (_active == null)
            return false;

        return eye == _active.Eye || eye is ScalingViewport.ZEye { Primary: true } &&
               eye.Position == _active.Eye.Position;
    }

    private void Restore()
    {
        if (_active == null)
            return;

        var renderEye = _active.Eye;
        renderEye.DrawFov = _active.DrawFov;
        _active = null;
        ExternalGrid = null;
    }

    public override void Shutdown()
    {
        Restore();
        _overlays.RemoveOverlay<ShuttlePlatingOverlay>();
        base.Shutdown();
    }
}
