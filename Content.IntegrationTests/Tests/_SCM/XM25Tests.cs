using Content.Shared.Containers.ItemSlots;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class XM25Tests
{
    [Test]
    public async Task OnlyXM25FeedsTheNextGrenadeWithoutRacking()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var guns = server.System<SharedGunSystem>();
            var slots = server.System<ItemSlotsSystem>();
            var xm25 = entities.SpawnEntity("WeaponLauncherXM25", map.GridCoords);
            var anubis = entities.SpawnEntity("WeaponLauncherTSFAnubis", map.GridCoords);
            foreach (var weapon in new[] { xm25, anubis })
                guns.SetBoltClosed(weapon, entities.GetComponent<ChamberMagazineAmmoProviderComponent>(weapon), true);

            EntityUid? TakeGrenade(EntityUid weapon)
            {
                var shot = new TakeAmmoEvent(1, [], map.GridCoords, null, willBeFired: true);
                entities.EventBus.RaiseLocalEvent(weapon, shot);
                Assert.That(shot.Ammo, Has.Count.EqualTo(1));
                Assert.That(shot.Ammo[0].Entity, Is.Not.Null);
                return shot.Ammo[0].Entity;
            }

            var first = TakeGrenade(xm25);
            var next = slots.GetItemOrNull(xm25, "gun_chamber");
            Assert.That(next, Is.Not.Null.And.Not.EqualTo(first));
            Assert.That(TakeGrenade(xm25), Is.EqualTo(next));

            var manual = TakeGrenade(anubis);
            Assert.That(slots.GetItemOrNull(anubis, "gun_chamber"), Is.EqualTo(manual));
        });
        await pair.CleanReturnAsync();
    }
}
