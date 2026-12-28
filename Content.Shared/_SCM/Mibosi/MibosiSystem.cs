using Content.Shared.Humanoid;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Weapons.Melee.Events;
using Content.Shared.Wieldable;
using Robust.Shared.Containers;
using Robust.Shared.GameStates;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Content.Shared._SCM.Mibosi;

[RegisterComponent, NetworkedComponent]
public sealed partial class MibosiItemComponent : Component;

public sealed partial class MibosiSystem : EntitySystem
{
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;

    private const SlotFlags SuitSlots = SlotFlags.HEAD | SlotFlags.MASK | SlotFlags.OUTERCLOTHING | SlotFlags.FEET;
    private TimeSpan _nextCheck;

    public static bool IsOni(IEntityManager entMan, EntityUid user)
    {
        return entMan.TryGetComponent<HumanoidAppearanceComponent>(user, out var body) && body.Species == "Oni";
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<MibosiItemComponent, BeingEquippedAttemptEvent>(OnEquip);
        SubscribeLocalEvent<MibosiItemComponent, ContainerGettingInsertedAttemptEvent>(OnInsert);
        SubscribeLocalEvent<MibosiItemComponent, ItemToggleActivateAttemptEvent>(OnActivate);
        SubscribeLocalEvent<MibosiItemComponent, WieldAttemptEvent>(OnWield);
        SubscribeLocalEvent<MibosiItemComponent, AttemptMeleeEvent>(OnMelee);
    }

    private void OnEquip(Entity<MibosiItemComponent> ent, ref BeingEquippedAttemptEvent args)
    {
        if ((args.SlotFlags & SuitSlots) == 0 || IsOni(EntityManager, args.EquipTarget))
            return;

        args.Reason = "mibosi-oni-only";
        args.Cancel();
    }

    // Forced outfits bypass CanEquip, but still insert into the actual inventory slot.
    private void OnInsert(Entity<MibosiItemComponent> ent, ref ContainerGettingInsertedAttemptEvent args)
    {
        var owner = args.Container.Owner;
        if (_inventory.TryGetSlot(owner, args.Container.ID, out var slot) &&
            (slot.SlotFlags & SuitSlots) != 0 && !IsOni(EntityManager, owner))
            args.Cancel();
    }

    private void OnActivate(Entity<MibosiItemComponent> ent, ref ItemToggleActivateAttemptEvent args)
    {
        if (_inventory.TryGetContainingEntity(ent.Owner, out var wearer) && IsOni(EntityManager, wearer.Value))
            return;

        args.Cancelled = true;
        args.Popup = Loc.GetString("mibosi-oni-only");
    }

    private void OnWield(Entity<MibosiItemComponent> ent, ref WieldAttemptEvent args)
    {
        if (!IsOni(EntityManager, args.User))
            args.Cancel();
    }

    private void OnMelee(Entity<MibosiItemComponent> ent, ref AttemptMeleeEvent args)
    {
        if (IsOni(EntityManager, args.User))
            return;

        args.Cancelled = true;
        args.Message = Loc.GetString("mibosi-oni-only");
    }

    // A species change on the same body does not raise an equipment event.
    public override void Update(float frameTime)
    {
        if (_net.IsClient || _timing.CurTime < _nextCheck)
            return;

        _nextCheck = _timing.CurTime + TimeSpan.FromSeconds(1);
        var items = EntityQueryEnumerator<MibosiItemComponent>();
        while (items.MoveNext(out var uid, out _))
        {
            if (_inventory.TryGetContainingSlot(uid, out var slot) && (slot.SlotFlags & SuitSlots) != 0 &&
                _inventory.TryGetContainingEntity(uid, out var wearer) && !IsOni(EntityManager, wearer.Value))
                _inventory.TryUnequip(wearer.Value, slot.Name, silent: true, force: true);
        }
    }
}
