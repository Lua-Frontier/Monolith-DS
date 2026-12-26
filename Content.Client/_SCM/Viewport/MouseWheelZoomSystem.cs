using System.Numerics;
using Content.Shared._SCM.CCVar;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.Player;
using Robust.Shared.Configuration;

namespace Content.Client._SCM.Viewport;

public sealed partial class MouseWheelZoomSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPlayerManager _player = default!;

    private const float StepsPerZoomLevel = 2f;

    private bool _enabled;

    public override void Initialize()
    {
        base.Initialize();

        Subs.CVar(_cfg, SCMCVars.MouseWheelZoom, value => _enabled = value, true);
    }

    public bool TryZoom(float delta)
    {
        if (!_enabled || _player.LocalEntity is not { } player || !TryComp<ContentEyeComponent>(player, out var eye))
            return false;

        var factor = MathF.Pow(SharedContentEyeSystem.ZoomMod, -delta / StepsPerZoomLevel);
        RaisePredictiveEvent(new SharedContentEyeSystem.RequestTargetZoomEvent
        {
            TargetZoom = eye.TargetZoom * factor,
        });
        return true;
    }
}
