using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;

namespace Content.Shared._LuaM.Turrets;

public sealed partial class TurretMagazineDelaySystem : EntitySystem
{
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedHandsSystem _hands = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<TurretMagazineDelayComponent, ItemSlotUserChangeEvent>(OnUserChange);
        SubscribeLocalEvent<TurretMagazineDelayComponent, TurretMagazineDoAfterEvent>(OnDoAfter);
    }

    private void OnUserChange(Entity<TurretMagazineDelayComponent> ent, ref ItemSlotUserChangeEvent args)
    {
        if (args.Handled || args.Slot.ID != ent.Comp.Slot)
            return;

        args.Handled = true;

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, ent.Comp.Delay, new TurretMagazineDoAfterEvent(), ent, ent, args.Inserted)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        });
    }

    private void OnDoAfter(Entity<TurretMagazineDelayComponent> ent, ref TurretMagazineDoAfterEvent args)
    {
        if (args.Cancelled || args.Handled || !_slots.TryGetSlot(ent, ent.Comp.Slot, out var slot))
            return;

        args.Handled = true;

        if (args.Used is not { } magazine)
        {
            _slots.TryEjectToHands(ent, slot, args.User, true);
            return;
        }

        if (!_slots.CanInsert(ent, magazine, args.User, slot, slot.Swap) || !_hands.CanDrop(args.User, magazine))
            return;

        EntityUid? old = null;
        if (slot.HasItem && !_slots.TryEject(ent, slot, args.User, out old, true))
            return;

        _slots.TryInsertFromHand(ent, slot, args.User, excludeUserAudio: true);

        if (old != null)
            _hands.PickupOrDrop(args.User, old.Value);
    }
}
