using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Input;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Popups;
using Content.Shared.Tag;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.Input.Binding;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Weapons;

/// <summary>
/// A keybind for lowering and raising the sight of the wielded gun in the active hand. It has no default key.
/// </summary>
public sealed partial class GunAimToggleSystem : EntitySystem
{
    [Dependency] private ActionBlockerSystem _actionBlocker = default!;
    [Dependency] private SharedContentEyeSystem _eye = default!;
    [Dependency] private SharedGunSystem _gun = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private TagSystem _tag = default!;
    [Dependency] private SharedWieldableSystem _wield = default!;

    private static readonly ProtoId<TagPrototype> OpticTag = "MonoOptic";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<GunAimToggleComponent, ItemUnwieldedEvent>(OnUnwielded);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ToggleAim, InputCmdHandler.FromDelegate(OnToggleAim, handle: false, outsidePrediction: false))
            .Register<GunAimToggleSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();

        CommandBinds.Unregister<GunAimToggleSystem>();
    }

    public bool IsSightLowered(EntityUid gun)
    {
        return TryComp<GunAimToggleComponent>(gun, out var aim) && aim.Lowered;
    }

    /// <summary>
    /// Whether an attachment of the gun is an optic whose wielded bonus is off because the sight is lowered.
    /// </summary>
    public bool IsOpticLowered(EntityUid gun, EntityUid attachment)
    {
        return IsSightLowered(gun) && _tag.HasTag(attachment, OpticTag);
    }

    private void OnToggleAim(ICommonSession? session)
    {
        if (session?.AttachedEntity is not { } user
            || !_hands.TryGetActiveItem(user, out var held)
            || !_actionBlocker.CanUseHeldEntity(user, held.Value))
            return;

        var gun = held.Value;
        if (!HasComp<CursorOffsetRequiresWieldComponent>(gun)
            || !TryComp<WieldableComponent>(gun, out var wieldable)
            || !wieldable.Wielded)
            return;

        var aim = EnsureComp<GunAimToggleComponent>(gun);
        aim.Lowered = !aim.Lowered;
        Dirty(gun, aim);

        _popup.PopupClient(Loc.GetString(aim.Lowered ? "gun-aim-lowered" : "gun-aim-raised"), user, user);
        Refresh(gun, user);
    }

    private void OnUnwielded(Entity<GunAimToggleComponent> ent, ref ItemUnwieldedEvent args)
    {
        if (!ent.Comp.Lowered)
            return;

        ent.Comp.Lowered = false;
        Dirty(ent);
        Refresh(ent, args.User);
    }

    private void Refresh(EntityUid gun, EntityUid user)
    {
        _wield.RefreshModifiers(gun);
        _gun.RefreshModifiers(gun);

        if (_net.IsServer)
            _eye.UpdatePvsScale(user);
    }
}
