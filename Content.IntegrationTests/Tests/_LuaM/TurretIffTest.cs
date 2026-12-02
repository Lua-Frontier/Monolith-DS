#nullable enable
using System.Numerics;
using Content.Server._LuaM.Turrets;
using Content.Server.Construction;
using Content.Server.NPC.HTN;
using Content.Server.NPC.Systems;
using Content.Shared._LuaM.Turrets;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Construction.Components;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Emag.Systems;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class TurretIffTest
{
    [Test]
    [TestCase("WeaponTurretAsmgtHostileUniversallyPacked", "WeaponTurretAsmgtHostileUniversallyDeployed", true)]
    [TestCase("WeaponTurretAsmgtNtPacked", "WeaponTurretAsmgtNtDeployed", false)]
    [TestCase("WeaponTurretMk290Packed", "WeaponTurretMk290", false)]
    public async Task DeployedTurretKnowsItsOwn(string packedId, string deployedId, bool hostileToHumans)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        var iff = entMan.System<TurretIffSystem>();
        var locks = entMan.System<LockSystem>();
        var slots = entMan.System<ItemSlotsSystem>();
        var emags = entMan.System<EmagSystem>();
        var utility = entMan.System<NPCUtilitySystem>();

        EntityUid installer = default;
        EntityUid colleague = default;
        EntityUid stranger = default;
        EntityUid strangerCard = default;
        var grid = map.Grid.Owner;

        (EntityUid Mob, EntityUid Card) SpawnHuman(Vector2 offset, string company)
        {
            var mob = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(offset));
            var card = entMan.SpawnEntity("PassengerIDCard", map.GridCoords.Offset(offset));
            entMan.System<SharedIdCardSystem>().TryChangeCompanyName(card, company);
            Assert.That(entMan.System<SharedHandsSystem>().TryPickupAnyHand(mob, card, checkActionBlocker: false));
            return (mob, card);
        }

        await server.WaitAssertion(() =>
        {
#pragma warning disable RA0002
            entMan.EnsureComponent<ShuttleDeedComponent>(grid).ShuttleUid = grid;
            (installer, var card) = SpawnHuman(new Vector2(1, 0), "DrakeIndustries");
            entMan.EnsureComponent<ShuttleDeedComponent>(card).ShuttleUid = grid;
#pragma warning restore RA0002

            var packed = entMan.SpawnEntity(packedId, map.GridCoords);
            var ev = new AfterInteractEvent(installer, packed, null, map.GridCoords, true);
            entMan.EventBus.RaiseLocalEvent(packed, ev);
        });

        await pair.RunSeconds(6);

        EntityUid turret = default;
        await server.WaitAssertion(() =>
        {
            var query = entMan.EntityQueryEnumerator<TurretIffComponent, MetaDataComponent>();
            while (query.MoveNext(out var uid, out _, out var meta))
            {
                if (meta.EntityPrototype?.ID == deployedId)
                    turret = uid;
            }

            Assert.That(turret.IsValid(), "The turret was not deployed");
            (colleague, _) = SpawnHuman(new Vector2(4, 0), "DrakeIndustries");
            (stranger, strangerCard) = SpawnHuman(new Vector2(0, 4), "None");
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            var comp = entMan.GetComponent<TurretIffComponent>(turret);
            var ent = new Entity<TurretIffComponent>(turret, comp);
            var htn = entMan.GetComponent<HTNComponent>(turret);
            Assert.That(slots.TryGetSlot(turret, "gun_magazine", out var slot));
            entMan.EnsureComponent<AnchorableComponent>(turret);

            Assert.Multiple(() =>
            {
                Assert.That(comp.Ship, Is.EqualTo(grid));
                Assert.That(comp.Company?.Id, Is.EqualTo("DrakeIndustries"));
                Assert.That(locks.IsLocked(turret));
                Assert.That(slot!.Locked);
                Assert.That(iff.IsFriendly(ent, installer));
                Assert.That(iff.IsFriendly(ent, colleague));
                Assert.That(iff.IsFriendly(ent, stranger), Is.False);
            });

            Assert.Multiple(() =>
            {
                Assert.That(ToolSeconds(stranger), Is.EqualTo(28));
                Assert.That(ToolSeconds(colleague), Is.EqualTo(14));
                Assert.That(UnanchorDelay(stranger), Is.EqualTo(1f));
                Assert.That(UnanchorDelay(colleague), Is.EqualTo(0f));
            });

            if (hostileToHumans)
            {
                var targets = utility.GetEntities(htn.Blackboard, "NearbyGunTargets", false).Entities;
                Assert.That(targets.Keys, Does.Contain(stranger));
                Assert.That(targets.Keys, Does.Not.Contain(colleague));
                Assert.That(targets.Keys, Does.Not.Contain(installer));
            }

            Assert.That(locks.TryUnlock(turret, stranger), Is.False);
            Assert.That(slot!.Locked);

            entMan.EnsureComponent<ShipGuestAccessComponent>(grid).GuestIdCards.Add(strangerCard);
            Assert.That(iff.IsFriendly(ent, stranger));
            if (hostileToHumans)
                Assert.That(utility.GetEntities(htn.Blackboard, "NearbyGunTargets", false).Entities.Keys, Does.Not.Contain(stranger));

            var swipe = new InteractUsingEvent(stranger, strangerCard, turret, map.GridCoords);
            entMan.EventBus.RaiseLocalEvent(turret, swipe);
            Assert.That(swipe.Handled);
            Assert.That(locks.IsLocked(turret), Is.False);
            Assert.That(slot.Locked, Is.False);

            entMan.GetComponent<ShipGuestAccessComponent>(grid).GuestIdCards.Clear();
            Assert.That(locks.TryLock(turret, stranger), Is.False);
            Assert.That(ToolSeconds(stranger), Is.EqualTo(14));
            Assert.That(locks.TryLock(turret, colleague));
            Assert.That(slot.Locked);

            var breaker = entMan.SpawnEntity("AccessBreakerUnlimited", map.GridCoords);
            Assert.That(emags.TryEmagEffect(breaker, stranger, turret));
            Assert.That(locks.IsLocked(turret), Is.False);
            Assert.That(htn.Enabled);

            var emag = entMan.SpawnEntity("EmagUnlimited", map.GridCoords);
            Assert.That(emags.TryEmagEffect(emag, stranger, turret));
            Assert.That(htn.Enabled, Is.False);
            Assert.That(emags.TryEmagEffect(emag, stranger, turret), Is.False);

            var demag = entMan.SpawnEntity("DemagUnlimited", map.GridCoords);
            Assert.That(emags.TryUnemagEffect(demag, installer, turret));
            Assert.That(htn.Enabled);
        });

        await pair.CleanReturnAsync();
        return;

        double ToolSeconds(EntityUid user)
        {
            var ev = new GetConstructionToolUseDurationEvent(user, default, default!, default!, TimeSpan.FromSeconds(14));
            entMan.EventBus.RaiseLocalEvent(turret, ref ev);
            return ev.Duration.TotalSeconds;
        }

        float UnanchorDelay(EntityUid user)
        {
            var ev = new UnanchorAttemptEvent(user, default);
            entMan.EventBus.RaiseLocalEvent(turret, ev);
            return ev.Delay;
        }
    }
}
