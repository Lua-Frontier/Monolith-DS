#nullable enable
using System.Linq;
using System.Numerics;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Content.Shared.Verbs;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class TurretMagazineDelayTest
{
    [Test]
    [TestCase("WeaponTurretAsmgtHostileUniversallyDeployed", "MagazineAsmgtUniversal9x19mm")]
    [TestCase("WeaponTurretAsmgtNtDeployed", "MagazineAsmgtUniversal9x19mm")]
    [TestCase("WeaponTurretMk290", "Magazine762x39mmFMJ")]
    public async Task MagazineChangeTakesTime(string turretId, string magazineId)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        var slots = entMan.System<ItemSlotsSystem>();
        var hands = entMan.System<SharedHandsSystem>();
        var locks = entMan.System<LockSystem>();
        var verbs = entMan.System<SharedVerbSystem>();

        EntityUid turret = default;
        EntityUid user = default;
        EntityUid first = default;
        EntityUid second = default;

        await server.WaitAssertion(() =>
        {
            turret = entMan.SpawnEntity(turretId, map.GridCoords);
            locks.Unlock(turret, null);
            user = entMan.SpawnEntity("MobHuman", map.GridCoords.Offset(new Vector2(0.7f, 0)));
            first = entMan.SpawnEntity(magazineId, map.GridCoords);
            second = entMan.SpawnEntity(magazineId, map.GridCoords);
        });
        await pair.RunTicksSync(5);

        await Use(first);
        await pair.RunSeconds(2);
        await Check(null, first);
        await pair.RunSeconds(1.5f);
        await Check(first, null);

        await Use(second);
        await pair.RunSeconds(2);
        await Check(first, second);
        await pair.RunSeconds(1.5f);
        await Check(second, first);

        await server.WaitAssertion(() => Assert.That(hands.TryDrop(user, first, checkActionBlocker: false)));
        await Eject();
        await pair.RunSeconds(2);
        await Check(second, null);
        await server.WaitPost(() => locks.Lock(turret, null));
        await pair.RunSeconds(1.5f);
        await Check(second, null);

        await server.WaitPost(() => locks.Unlock(turret, null));
        await Eject();
        await pair.RunSeconds(3.5f);
        await Check(null, second);

        await pair.CleanReturnAsync();
        return;

        async Task Use(EntityUid magazine)
        {
            await server.WaitAssertion(() =>
            {
                if (!hands.IsHolding(user, magazine))
                    Assert.That(hands.TryPickupAnyHand(user, magazine, checkActionBlocker: false));

                var ev = new InteractUsingEvent(user, magazine, turret, map.GridCoords);
                entMan.EventBus.RaiseLocalEvent(turret, ev);
                Assert.That(ev.Handled);
            });
        }

        async Task Eject()
        {
            await server.WaitAssertion(() =>
            {
                var eject = verbs.GetLocalVerbs(turret, user, typeof(AlternativeVerb))
                    .Single(v => v.Category == VerbCategory.Eject);
                eject.Act!.Invoke();
            });
        }

        async Task Check(EntityUid? loaded, EntityUid? held)
        {
            await server.WaitAssertion(() =>
            {
                Assert.That(slots.GetItemOrNull(turret, "gun_magazine"), Is.EqualTo(loaded));
                if (held != null)
                    Assert.That(hands.IsHolding(user, held.Value));
            });
        }
    }
}
