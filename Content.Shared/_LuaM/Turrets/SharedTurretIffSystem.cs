using Content.Shared.Access.Systems;
using Content.Shared.Construction.Components;
using Content.Shared.Emag.Systems;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Content.Shared.Popups;
using Robust.Shared.Network;

namespace Content.Shared._LuaM.Turrets;

public abstract partial class SharedTurretIffSystem : EntitySystem
{
    [Dependency] private EmagSystem _emag = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private LockSystem _lock = default!;
    [Dependency] private SharedIdCardSystem _idCard = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<TurretIffComponent, InteractUsingEvent>(OnInteractUsing);
        SubscribeLocalEvent<TurretIffComponent, LockToggleAttemptEvent>(OnLockToggleAttempt);
        SubscribeLocalEvent<TurretIffComponent, UnanchorAttemptEvent>(OnUnanchorAttempt);
        SubscribeLocalEvent<TurretIffComponent, GotEmaggedEvent>(OnEmagged);
        SubscribeLocalEvent<TurretIffComponent, GotUnEmaggedEvent>(OnUnEmagged);
    }

    public abstract bool IsFriendly(Entity<TurretIffComponent> ent, EntityUid target);

    protected abstract void SetFiringEnabled(Entity<TurretIffComponent> ent, bool enabled);

    protected float GetDelayMultiplier(Entity<TurretIffComponent> ent, EntityUid user)
    {
        return _lock.IsLocked(ent.Owner) && !IsFriendly(ent, user) ? ent.Comp.HostileDelayMultiplier : 1f;
    }

    private void OnInteractUsing(Entity<TurretIffComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !_idCard.TryGetIdCard(args.Used, out _))
            return;

        args.Handled = true;

        if (_lock.IsLocked(ent.Owner))
            _lock.TryUnlock(ent, args.User);
        else
            _lock.TryLock(ent, args.User);
    }

    private void OnLockToggleAttempt(Entity<TurretIffComponent> ent, ref LockToggleAttemptEvent args)
    {
        if (args.Cancelled || IsFriendly(ent, args.User))
            return;

        args.Cancelled = true;

        if (!args.Silent && _net.IsServer)
            _popup.PopupEntity(Loc.GetString("lock-comp-has-user-access-fail"), ent, args.User);
    }

    private void OnUnanchorAttempt(Entity<TurretIffComponent> ent, ref UnanchorAttemptEvent args)
    {
        if (TryComp<AnchorableComponent>(ent, out var anchorable))
            args.Delay += anchorable.Delay * (GetDelayMultiplier(ent, args.User) - 1f);
    }

    private void OnEmagged(Entity<TurretIffComponent> ent, ref GotEmaggedEvent args)
    {
        if (!_emag.CompareFlag(args.Type, EmagType.Interaction) || _emag.CheckFlag(ent, EmagType.Interaction))
            return;

        SetFiringEnabled(ent, false);
        args.Handled = true;
    }

    private void OnUnEmagged(Entity<TurretIffComponent> ent, ref GotUnEmaggedEvent args)
    {
        if (!_emag.CompareFlag(args.Type, EmagType.Interaction) || !_emag.CheckFlag(ent, EmagType.Interaction))
            return;

        SetFiringEnabled(ent, true);
        args.Handled = true;
    }
}
