/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Events;
using Content.Shared._LuaM.Shuttles;
using Content.Shared.Shuttles.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Movement.Components; // LuaM
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Shuttles;

public sealed partial class ShuttleCameraSystem : EntitySystem
{
    [Dependency] private SharedContentEyeSystem _zoom = default!;
    [Dependency] private SharedEyeSystem _eyes = default!;
    [Dependency] private SharedTransformSystem _transforms = default!;
    [Dependency] private IGameTiming _clock = default!;

    private TimeSpan _refresh;

    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<ShuttleConsoleComponent>(ShuttleConsoleUiKey.Key,
            ui => ui.Event<ShuttleCameraSetMessage>(SelectView));
        SubscribeLocalEvent<ShuttleCameraComponent, PlayerDetachedEvent>(Disconnect);
        SubscribeLocalEvent<ShuttleCameraComponent, ComponentShutdown>(Release);
    }

    private EntityUid? ResolveVessel(EntityUid console)
    {
        var request = new ConsoleShuttleEvent { Console = console };
        RaiseLocalEvent(console, ref request);
        return TryComp<TransformComponent>(request.Console, out var source) ? source.GridUid : null;
    }

    // LuaM-start
    public bool SupportsCameras(EntityUid vessel)
        => !HasComp<MapComponent>(vessel) && !HasComp<Content.Server._NF.Shuttles.Components.ForceAnchorComponent>(vessel);
    // LuaM-end

    private bool CanUse(EntityUid vessel, MapGridComponent grid, ShuttleCameraView mode)
    {
        return SupportsCameras(vessel) && grid.LocalAABB.Width > 0 && grid.LocalAABB.Height > 0 && // LuaM
               (mode != ShuttleCameraView.External || !HasComp<MapGridComponent>(Transform(vessel).MapUid));
    }

    private void SelectView(Entity<ShuttleConsoleComponent> console, ref ShuttleCameraSetMessage message)
        => SetView(console, message.Actor, message.Selected);

    internal void SetView(Entity<ShuttleConsoleComponent> console, EntityUid user, ShuttleCameraView mode)
    {
        if (!TryComp<PilotComponent>(user, out var pilot) || pilot.Console != console.Owner ||
            !TryComp<EyeComponent>(user, out var eye) || mode > ShuttleCameraView.External)
            return;

        if (mode == ShuttleCameraView.Helm)
        {
            RemComp<ShuttleCameraComponent>(user);
            return;
        }

        if (ResolveVessel(console) is not { } vessel || !TryComp<MapGridComponent>(vessel, out var grid) ||
            !CanUse(vessel, grid, mode))
            return;

        var position = ShuttleCameraComponent.Position(grid.LocalAABB, mode, grid.TileSize);
        var destination = new EntityCoordinates(vessel, position);
        var feed = EnsureComp<ShuttleCameraComponent>(user);
        if (feed.Camera is { } anchor)
        {
            if (eye.Target != anchor || TerminatingOrDeleted(anchor))
            {
                RemComp<ShuttleCameraComponent>(user);
                return;
            }

            _transforms.SetCoordinates(anchor, destination);
        }
        else
        {
            feed.ReturnTo = eye.Target;
            var marker = Spawn("LuaMShuttleCamera", destination);
            feed.Camera = marker;
            // SetTarget owns the session's view subscription.
            _eyes.SetTarget(user, marker, eye);
            _zoom.UpdatePvsScale(user);
        }

        feed.Vessel = vessel;
        feed.View = mode;
        UpdateZoomLimit(user, feed, grid); // LuaM
        Dirty(user, feed);
    }

    // LuaM-start
    private void UpdateZoomLimit(EntityUid user, ShuttleCameraComponent feed, MapGridComponent grid)
    {
        var limit = feed.View == ShuttleCameraView.External
            ? ShuttleCameraComponent.ExternalZoomLimit(grid.LocalAABB)
            : ShuttleCameraComponent.MaxZoom;
        if (feed.ZoomLimit == limit)
            return;

        feed.ZoomLimit = limit;
        Dirty(user, feed);
        if (TryComp<ContentEyeComponent>(user, out var eye))
            _zoom.SetZoom(user, eye.TargetZoom, eye: eye);
    }
    // LuaM-end

    // Only active feeds need work. Bounds are already maintained by the grid.
    public override void Update(float frameTime)
    {
        if (_clock.CurTime < _refresh)
            return;

        _refresh = _clock.CurTime + TimeSpan.FromMilliseconds(250);
        var feeds = EntityQueryEnumerator<ShuttleCameraComponent>();
        while (feeds.MoveNext(out var user, out var feed))
        {
            if (!TryComp<PilotComponent>(user, out var pilot) || pilot.Console is not { } console ||
                feed.Camera is not { } anchor || !TryComp<EyeComponent>(user, out var eye) ||
                eye.Target != anchor || !TryComp(anchor, out TransformComponent? pose) ||
                pose.ParentUid != feed.Vessel || ResolveVessel(console) != feed.Vessel ||
                !TryComp<MapGridComponent>(feed.Vessel, out var grid) || !CanUse(feed.Vessel, grid, feed.View))
            {
                RemCompDeferred<ShuttleCameraComponent>(user);
                continue;
            }

            UpdateZoomLimit(user, feed, grid); // LuaM
            var point = ShuttleCameraComponent.Position(grid.LocalAABB, feed.View, grid.TileSize);
            if (pose.LocalPosition != point)
                _transforms.SetLocalPosition(anchor, point);
        }
    }

    private void Disconnect(Entity<ShuttleCameraComponent> pilot, ref PlayerDetachedEvent args)
        => RemComp<ShuttleCameraComponent>(pilot.Owner);

    private void Release(Entity<ShuttleCameraComponent> pilot, ref ComponentShutdown args)
    {
        if (pilot.Comp.Camera is not { } marker)
            return;

        // LuaM-start
        if (pilot.Comp.ZoomLimit > ShuttleCameraComponent.MaxZoom && !TerminatingOrDeleted(pilot.Owner) &&
            TryComp<ContentEyeComponent>(pilot.Owner, out var contentEye))
        {
            pilot.Comp.ZoomLimit = ShuttleCameraComponent.MaxZoom;
            _zoom.SetZoom(pilot.Owner, contentEye.TargetZoom, eye: contentEye);
        }
        // LuaM-end

        if (TryComp<EyeComponent>(pilot.Owner, out var eye) && eye.Target == marker)
        {
            var restore = pilot.Comp.ReturnTo;
            _eyes.SetTarget(pilot.Owner, TerminatingOrDeleted(restore) ? null : restore, eye);
            if (!TerminatingOrDeleted(pilot.Owner))
                _zoom.UpdatePvsScale(pilot.Owner);
        }

        if (!TerminatingOrDeleted(marker))
            QueueDel(marker);
    }
}
