using System.Numerics;
using Content.Client.Gameplay;
using Content.Client.Hands.Systems;
using Content.Shared._Goobstation.Weapons.SmartGun;
using Content.Shared.CombatMode;
using Content.Shared.Hands.Components;
using Content.Shared.Wieldable.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Input;
using Robust.Client.Player;
using Robust.Client.State;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.Client._Goobstation.Weapons.LaserPointer;

public sealed partial class LaserPointerSystem : SharedLaserPointerSystem
{
    [Dependency] private IOverlayManager _overlay = default!;
    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IInputManager _input = default!;
    [Dependency] private IStateManager _state = default!;
    [Dependency] private TransformSystem _transform = default!;
    [Dependency] private HandsSystem _hands = default!;

    public override void Initialize()
    {
        base.Initialize();

        _overlay.AddOverlay(new LaserPointerOverlay(EntityManager, _prototype));
    }

    public override void Shutdown()
    {
        base.Shutdown();

        _overlay.RemoveOverlay<LaserPointerOverlay>();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!Timing.IsFirstTimePredicted)
            return;

        if (!TryComp(_player.LocalEntity, out HandsComponent? hands) ||
            !TryComp(_player.LocalEntity.Value, out TransformComponent? xform))
            return;

        var player = _player.LocalEntity.Value;

        // SCM-start
        NetEntity? hovered = null;
        Vector2? dir = null;
        var aimChecked = false;
        foreach (var held in _hands.EnumerateHeld(player, hands))
        {
            if (!HasComp<LaserPointerComponent>(held) ||
                !TryComp(held, out WieldableComponent? wieldable) || !wieldable.Wielded)
                continue;

            if (!aimChecked && _state.CurrentState is GameplayStateBase screen &&
                TryComp(player, out CombatModeComponent? combat) && combat.IsInCombatMode)
            {
                var mousePos = _eye.PixelToMap(_input.MouseScreenPosition);
                if (mousePos.MapId != MapId.Nullspace)
                {
                    hovered = GetNetEntity(screen.GetDamageableClickedEntity(mousePos));
                    dir = mousePos.Position - _transform.GetWorldPosition(xform);
                }
            }
            aimChecked = true;

            RaisePredictiveEvent(new LaserPointerEntityHoveredEvent(hovered, dir, GetNetEntity(held)));
        }
        // SCM-end
    }
}
