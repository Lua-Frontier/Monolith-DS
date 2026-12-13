using Content.Shared._LuaM.SafetyDepositBox;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class SafetyDepositBlockTest
{
    [Test]
    public async Task AdminBlockOverridesExceptionForOneItem()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var rules = server.System<SafetyDepositRulesSystem>();
        var storage = server.System<SharedStorageSystem>();

        await server.WaitAssertion(() =>
        {
            var box = entities.SpawnEntity("SafetyDepositBoxLarge", map.GridCoords);
            var first = entities.SpawnEntity("EnergySword", map.GridCoords);
            var second = entities.SpawnEntity("EnergySword", map.GridCoords);
            var deposit = entities.GetComponent<SafetyDepositBoxComponent>(box);
            var blacklist = entities.GetComponent<StorageComponent>(box).Blacklist;

            Assert.That(deposit.BlacklistExceptions.Contains("EnergySword"), Is.True);
            entities.AddComponent<SafetyDepositBlockedComponent>(first);
            Assert.That(rules.CanStore(deposit, blacklist, first), Is.False);
            Assert.That(storage.CanInsert(box, first, out _), Is.False);
            Assert.That(rules.CanStore(deposit, blacklist, second), Is.True);

            entities.RemoveComponent<SafetyDepositBlockedComponent>(first);
            Assert.That(storage.Insert(box, first, out _), Is.True);
            Assert.That(rules.IsManuallyBlocked(box), Is.False);
            entities.AddComponent<SafetyDepositBlockedComponent>(first);
            Assert.That(rules.IsManuallyBlocked(box), Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
