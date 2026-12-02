using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.Input.Binding;
using Robust.Shared.Player;

namespace Content.Shared._LuaM.Weapons;

/// <summary>
/// A keybind of its own for racking the gun in the active hand, so a wielded gun is racked without being unwielded.
/// It has no default key: players bind it themselves.
/// </summary>
public sealed partial class GunRackKeybindSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    public override void Initialize()
    {
        base.Initialize();

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.RackGun, InputCmdHandler.FromDelegate(OnRackGun, handle: false, outsidePrediction: false))
            .Register<GunRackKeybindSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();

        CommandBinds.Unregister<GunRackKeybindSystem>();
    }

    private void OnRackGun(ICommonSession? session)
    {
        if (session?.AttachedEntity is not { } user
            || !_hands.TryGetActiveItem(user, out var gun)
            || !_actionBlocker.CanUseHeldEntity(user, gun.Value))
            return;

        _gun.TryRack(gun.Value, user);
    }
}
