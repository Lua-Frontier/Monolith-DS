using Content.Server._WF.SafetyDepositBox; // SCM
using Content.Shared._SCM.SafetyDepositBox;
using Content.Shared._WF.SafetyDepositBox.Components;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class SafetyDepositBlockTest
{
    // SCM-start
    [Test]
    public async Task UnsavableItemAbortsTheWholeDeposit()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.ResolveDependency<IEntityManager>();
        var deposits = server.System<SafetyDepositBoxSystem>();
        var storage = server.System<SharedStorageSystem>();

        await server.WaitAssertion(() =>
        {
            var box = entities.SpawnEntity("SafetyDepositBoxLarge", map.GridCoords);
            var crowbar = entities.SpawnEntity("Crowbar", map.GridCoords);
            var artifact = entities.SpawnEntity("ComplexXenoArtifactItem", map.GridCoords);
            var items = entities.GetComponent<StorageComponent>(box).Container.ContainedEntities;

            Assert.That(storage.Insert(box, crowbar, out _, playSound: false), Is.True);
            Assert.That(deposits.TrySerializeItems(items, out var saved, out _), Is.True);
            Assert.That(saved, Has.Count.EqualTo(1));
            Assert.That(saved![0], Does.Contain("Crowbar"));

            Assert.That(storage.Insert(box, artifact, out _, playSound: false), Is.True);
            Assert.That(deposits.TrySerializeItems(items, out var partial, out var failed), Is.False);
            Assert.That(partial, Is.Null);
            Assert.That(failed, Is.EqualTo(artifact));
            Assert.That(items, Is.EqualTo(new[] { crowbar, artifact }));
            Assert.That(deposits.TrySerializeItems([box], out _, out _), Is.False);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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
