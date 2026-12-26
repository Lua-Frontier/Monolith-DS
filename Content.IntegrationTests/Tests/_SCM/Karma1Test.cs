using System.Numerics;
using Content.Server.Power.Components; // SCM
using Content.Server.PowerCell; // SCM
using Content.Server.Power.EntitySystems; // SCM
using Content.Shared.PowerCell; // SCM
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Content.Shared.Wieldable;
using Content.Shared.Wieldable.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class Karma1Test
{
    [Test]
    public async Task ThreeMagazinesPerCellAndCooldownAcrossSwaps() // SCM
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        var guns = server.System<SharedGunSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var cells = server.System<PowerCellSystem>(); // SCM
        var actor = EntityUid.Invalid;
        var rifle = EntityUid.Invalid;
        var charger = EntityUid.Invalid; // SCM
        var target = map.GridCoords.Offset(Vector2.UnitX * 4);

        int Ammo(EntityUid uid)
        {
            var ev = new GetAmmoCountEvent();
            entities.EventBus.RaiseLocalEvent(uid, ref ev);
            return ev.Count;
        }

        await server.WaitAssertion(() =>
        {
            actor = entities.SpawnEntity("MobHuman", map.GridCoords);
            rifle = entities.SpawnEntity("WeaponAMRKarma1", map.GridCoords);
            var mag = slots.GetItemOrNull(rifle, "gun_magazine")!.Value;
            Assert.That(entities.GetComponent<MetaDataComponent>(mag).EntityPrototype!.ID, Is.EqualTo("MagazineKarma1"));
            Assert.That(Ammo(mag), Is.EqualTo(2));
            Assert.That(slots.GetItemOrNull(rifle, "gun_chamber"), Is.Null);
            var wrongRound = entities.SpawnEntity("CartridgeShenzhen", map.GridCoords);
            Assert.That(slots.TryInsert(rifle, "gun_chamber", wrongRound, null), Is.False);
            Assert.That(server.System<SharedHandsSystem>().TryPickup(actor, rifle));
            guns.SetBoltClosed(rifle, entities.GetComponent<ChamberMagazineAmmoProviderComponent>(rifle), true, actor);
            var round = slots.GetItemOrNull(rifle, "gun_chamber")!.Value;
            Assert.That(entities.GetComponent<MetaDataComponent>(round).EntityPrototype!.ID, Is.EqualTo("CartridgeKarma1"));
            // SCM-start
            var damage = entities.GetComponent<HitscanBasicDamageComponent>(round);
            Assert.That(damage.Damage.DamageDict["Piercing"].Float(), Is.EqualTo(100));
            Assert.That(damage.ArmorPenetration, Is.EqualTo(0.6f));
            // SCM-end
            Assert.That(server.System<SharedWieldableSystem>().TryWield(rifle, entities.GetComponent<WieldableComponent>(rifle), actor));
        });

        await server.WaitRunTicks(pair.SecondsToTicks(2));
        await server.WaitAssertion(() =>
        {
            var gun = entities.GetComponent<GunComponent>(rifle);
            Assert.That(guns.CanShoot(gun));
            Assert.That(Ammo(rifle), Is.EqualTo(2));
            // SCM-start
            Assert.That(slots.TryEject(rifle, "cell_slot", null, out var cell));
            Assert.That(entities.GetComponent<MetaDataComponent>(cell!.Value).EntityPrototype!.ID, Is.EqualTo("PowerCellKarma1"));
            Assert.That(slots.TryInsert(rifle, "cell_slot", entities.SpawnEntity("PowerCellMedium", map.GridCoords), null), Is.False);
            guns.AttemptShoot(actor, rifle, gun, target);
            Assert.That(Ammo(rifle), Is.EqualTo(2));
            Assert.That(guns.CanShoot(gun));
            Assert.That(slots.TryInsert(rifle, "cell_slot", cell.Value, null));
            Assert.That(cells.HasCharge(rifle, 2160));
            var battery = server.System<BatterySystem>();
            battery.SetCharge(cell.Value, 359);
            guns.AttemptShoot(actor, rifle, gun, target);
            Assert.That(Ammo(rifle), Is.EqualTo(2));
            Assert.That(guns.CanShoot(gun));
            battery.SetCharge(cell.Value, 2160);
            // SCM-end
            guns.AttemptShoot(actor, rifle, gun, target);
            Assert.That(Ammo(rifle), Is.EqualTo(1));
            Assert.That(gun.NextFire - server.Timing.CurTime, Is.EqualTo(TimeSpan.FromSeconds(5)));
            Assert.That(slots.TryEject(rifle, "gun_magazine", null, out var mag));
            var wrongMag = entities.SpawnEntity("MagazineShenzhen", map.GridCoords);
            Assert.That(slots.TryInsert(rifle, "gun_magazine", wrongMag, null), Is.False);
            var replacement = entities.SpawnEntity("MagazineKarma1", map.GridCoords);
            Assert.That(slots.TryInsert(rifle, "gun_magazine", replacement, null));
            Assert.That(slots.TryEject(rifle, "gun_magazine", null, out _));
            Assert.That(slots.TryInsert(rifle, "gun_magazine", mag!.Value, null));
            guns.AttemptShoot(actor, rifle, gun, target);
            Assert.That(Ammo(rifle), Is.EqualTo(1));
            Assert.That(guns.CanShoot(gun), Is.False);
            // SCM-start
            Assert.That(cells.HasCharge(rifle, 1800));
            Assert.That(cells.HasCharge(rifle, 1801), Is.False);
            Assert.That(entities.GetComponent<PowerCellDrawComponent>(rifle).CanUse);
        });

        for (var shot = 2; shot <= 6; shot++)
        {
            await server.WaitRunTicks(pair.SecondsToTicks(5) + 1);
            await server.WaitAssertion(() =>
            {
                if (shot % 2 == 1)
                {
                    Assert.That(slots.TryEject(rifle, "gun_magazine", null, out _));
                    var full = entities.SpawnEntity("MagazineKarma1", map.GridCoords);
                    Assert.That(slots.TryInsert(rifle, "gun_magazine", full, null));
                    guns.SetBoltClosed(rifle, entities.GetComponent<ChamberMagazineAmmoProviderComponent>(rifle), true, actor);
                }

                guns.AttemptShoot(actor, rifle, entities.GetComponent<GunComponent>(rifle), target);
                Assert.That(Ammo(rifle), Is.EqualTo(shot % 2), $"Shot {shot}");
                Assert.That(entities.GetComponent<PowerCellDrawComponent>(rifle).CanUse, Is.EqualTo(shot < 6));
            });
        }

        await server.WaitAssertion(() =>
        {
            var gun = entities.GetComponent<GunComponent>(rifle);
            Assert.That(cells.HasCharge(rifle, 1), Is.False);
            Assert.That(slots.TryEject(rifle, "cell_slot", null, out var spent));
            charger = entities.SpawnEntity("PowerCellRecharger", map.GridCoords);
            var receiver = entities.GetComponent<ApcPowerReceiverComponent>(charger);
            receiver.NeedsPower = false;
            receiver.Powered = true;
            Assert.That(slots.TryInsert(charger, "charger_slot", spent!.Value, null));
            var spare = entities.SpawnEntity("PowerCellKarma1", map.GridCoords);
            Assert.That(slots.TryInsert(rifle, "cell_slot", spare, null));
            Assert.That(guns.CanShoot(gun), Is.False);
        });
        await server.WaitRunTicks(pair.SecondsToTicks(5) + 1);
        await server.WaitAssertion(() =>
        {
            guns.AttemptShoot(actor, rifle, entities.GetComponent<GunComponent>(rifle), target);
            Assert.That(cells.HasCharge(rifle, 2160), "Dry firing spent charge");
            Assert.That(cells.HasCharge(charger, 1), "The recharger did not charge the spent cell");
            // SCM-end
        });
        await pair.CleanReturnAsync();
    }
}
