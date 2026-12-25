using Content.Shared._Mono.ArmorPlate;
using Content.Shared._Mono.PersonalShield;
using Content.Shared.Alert;
using Content.Shared.Damage;
using Content.Shared.Inventory;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.ProtectiveEquipment;

/// <summary>
/// Shows durability alerts for protective equipment worn by a player.
/// </summary>
public sealed partial class ProtectiveEquipmentAlertsSystem : EntitySystem
{
    [Dependency] private AlertsSystem _alerts = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static readonly ProtoId<AlertPrototype> ShieldAlert = "ProtectiveShieldDurability";
    private static readonly ProtoId<AlertPrototype> PlateAlert = "ProtectivePlateDurability";
    private TimeSpan _nextUpdate;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_timing.CurTime < _nextUpdate)
            return;

        _nextUpdate = _timing.CurTime + TimeSpan.FromSeconds(0.5);

        var query = EntityQueryEnumerator<ActorComponent, AlertsComponent>();
        while (query.MoveNext(out var uid, out _, out _))
        {
            if (!TryComp<InventoryComponent>(uid, out var inventory))
            {
                _alerts.ClearAlert(uid, ShieldAlert);
                _alerts.ClearAlert(uid, PlateAlert);
                continue;
            }

            PersonalShieldComponent? shield = null;
            ArmorPlateHolderComponent? plateHolder = null;
            var plateUid = EntityUid.Invalid;

            var slots = _inventory.GetSlotEnumerator((uid, inventory), SlotFlags.OUTERCLOTHING);
            while (slots.NextItem(out var item))
            {
                if (TryComp<PersonalShieldComponent>(item, out var itemShield))
                    shield = itemShield;

                if (TryComp<ArmorPlateHolderComponent>(item, out var holder) && holder.ActivePlate is { } activePlate)
                {
                    plateHolder = holder;
                    plateUid = activePlate;
                }
            }

            if (shield == null)
                _alerts.ClearAlert(uid, ShieldAlert);
            else
                _alerts.ShowAlert(uid, ShieldAlert, GetShieldAlertValue(shield));

            if (plateHolder == null || plateUid == EntityUid.Invalid ||
                !TryComp<ArmorPlateItemComponent>(plateUid, out var plate) || plate.MaxDurability <= 0 ||
                !TryComp<DamageableComponent>(plateUid, out var damageable))
            {
                _alerts.ClearAlert(uid, PlateAlert);
                continue;
            }

            var remaining = Math.Clamp(plate.MaxDurability - damageable.TotalDamage.Float(), 0f, plate.MaxDurability);
            _alerts.ShowAlert(uid, PlateAlert, GetDurabilityValue(remaining));
        }
    }

    private static short GetDurabilityValue(float current)
    {
        return (short)Math.Clamp((int)MathF.Round(current), 0, short.MaxValue);
    }

    private static short GetShieldAlertValue(PersonalShieldComponent shield)
    {
        if (shield.Runtime.Offline > 0f || shield.Runtime.Shatter > 0f)
            return (short)Math.Clamp((int)MathF.Ceiling(shield.Runtime.Offline), 0, short.MaxValue);

        return GetDurabilityValue(shield.Runtime.Charge);
    }
}
