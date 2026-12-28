#nullable enable
using System.Linq;
using Content.Server.GameTicking;
// SCM-start
using Content.Shared._CorvaxNext.Silicons.Borgs;
using Content.Server.Power.Components;
using Content.Server.Roles;
using Content.Shared._CorvaxNext.Silicons.Borgs.Components;
using Content.Shared._Mono.CorticalBorer;
using Content.Shared.Objectives.Systems;
using Content.Shared.Power;
using Content.Shared.Roles;
using Content.Shared.Silicons.StationAi;
using Robust.Shared.Containers;
// SCM-end
using Content.Shared.Ghost;
using Content.Shared.Mind;
using Content.Shared.Players;
using Robust.Server.Console;
using Robust.Server.GameObjects;
using Robust.Server.Player;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests.Minds;

// Tests various scenarios where an entity that is associated with a player's mind is deleted.
public sealed partial class MindTests
{
    // SCM-start
    [Test]
    public async Task EscapeObjectiveAfterBodyDeletion()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var mind = server.System<SharedMindSystem>().CreateMind(null);
            var objective = entities.SpawnEntity("EscapeShuttleObjective", MapCoordinates.Nullspace);
            var info = server.System<SharedObjectivesSystem>().GetInfo(objective, mind.Owner, mind.Comp);
            Assert.That(info?.Progress, Is.EqualTo(0f));
            entities.DeleteEntity(objective);
            entities.DeleteEntity(mind.Owner);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task DeleteInfestingBorer()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var entities = server.EntMan;
        EntityUid host = default;
        await server.WaitAssertion(() =>
        {
            host = entities.SpawnEntity(null, map.GridCoords);
            var borer = entities.SpawnEntity("MobCorticalBorer", map.GridCoords);
            var minds = server.System<SharedMindSystem>();
            minds.TransferTo(minds.CreateMind(null), borer);
            server.System<SharedCorticalBorerSystem>().InfestTarget(
                (borer, entities.GetComponent<CorticalBorerComponent>(borer)), host);
            Assert.That(entities.HasComponent<CorticalBorerInfestedComponent>(host), Is.True);
            entities.DeleteEntity(borer);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(entities.HasComponent<CorticalBorerInfestedComponent>(host), Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PositronicBrainLeavesSubvertedBorg()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var minds = server.System<SharedMindSystem>();
            var roles = server.System<SharedRoleSystem>();
            var brain = entities.SpawnEntity("PositronicBrain", map.GridCoords);
            var borg = entities.SpawnEntity("BorgChassisSyndicateAssault", map.GridCoords);
            var mind = minds.CreateMind(null);
            minds.TransferTo(mind, brain);
            roles.MindAddRole(mind, "MindRoleGhostRoleSilicon");

            minds.TransferTo(mind, borg);
            Assert.That(roles.MindHasRole<SubvertedSiliconRoleComponent>(mind.Owner), Is.True);
            Assert.That(mind.Comp.RoleType.Id, Is.EqualTo("SiliconAntagonist"));

            minds.TransferTo(mind, brain);
            Assert.That(mind.Comp.OwnedEntity, Is.EqualTo(brain));
            Assert.That(roles.MindHasRole<SubvertedSiliconRoleComponent>(mind.Owner), Is.False);
            Assert.That(mind.Comp.RoleType.Id, Is.EqualTo("Silicon"));
            entities.DeleteEntity(mind.Owner);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task StationAiSkipsDeletedEyeAndControllerHolder(bool powerLoss)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var ai = server.System<SharedStationAiSystem>();
            var containers = server.System<SharedContainerSystem>();
            var core = entities.SpawnEntity(null, map.GridCoords);
            var slot = containers.EnsureContainer<ContainerSlot>(core, StationAiCoreComponent.Container);
            var receiver = entities.AddComponent<ApcPowerReceiverComponent>(core);
            receiver.Powered = true;
            var coreComp = entities.AddComponent<StationAiCoreComponent>(core);
            var brain = entities.SpawnEntity(null, map.GridCoords);
            entities.AddComponent<StationAiHeldComponent>(brain);
            Assert.That(containers.Insert(brain, slot));
            Assert.That(ai.TryGetCore(brain, out _));

            var device = entities.SpawnEntity(null, map.GridCoords);
            var remote = entities.AddComponent<AiRemoteControllerComponent>(device);
            remote.AiHolder = brain;
            var minds = server.System<SharedMindSystem>();
            var mind = minds.CreateMind(null);
            minds.TransferTo(mind, device);
            remote.LinkedMind = mind.Owner;
            ai.SwitchRemoteEntityMode((core, coreComp), false);
            Assert.That(coreComp.Remote, Is.False);
            Assert.That(coreComp.RemoteEntity, Is.Not.Null);

            if (powerLoss)
            {
                receiver.Powered = false;
                var lost = new PowerChangedEvent(false, 0);
                entities.EventBus.RaiseLocalEvent(core, ref lost);
            }
            else
                entities.DeleteEntity(coreComp.RemoteEntity!.Value);

            Assert.That(coreComp.RemoteEntity, Is.Null);
            Assert.That(ai.TryGetCore(brain, out _), Is.False);
            server.System<SharedAiRemoteControlSystem>().ReturnMindIntoAi(device);
            Assert.That(mind.Comp.OwnedEntity, Is.EqualTo(brain));
            Assert.That(coreComp.Remote, Is.True);
            Assert.That(remote.AiHolder, Is.Null);
            Assert.That(remote.LinkedMind, Is.Null);
            if (powerLoss)
            {
                Assert.That(coreComp.RemoteEntity, Is.Null);
                entities.EventBus.RaiseLocalEvent(brain, new JumpToCoreEvent { Performer = brain });
                receiver.Powered = true;
                var restored = new PowerChangedEvent(true, receiver.Load);
                entities.EventBus.RaiseLocalEvent(core, ref restored);
            }

            Assert.That(ai.TryGetCore(brain, out _), Is.True);
            var eye = entities.GetComponent<MetaDataComponent>(coreComp.RemoteEntity!.Value);
            Assert.That(eye.EntityPrototype?.ID, Is.EqualTo("StationAiHolo"));

            remote.AiHolder = brain;
            entities.DeleteEntity(brain);
            Assert.That(ai.TryGetCore(brain, out _), Is.False);
            entities.DeleteEntity(device);
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    // This test will do the following:
    // - spawn a  player
    // - visit some entity
    // - delete the entity being visited
    // - assert that player returns to original entity
    [Test]
    public async Task TestDeleteVisiting()
    {
        await using var pair = await SetupPair();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IServerEntityManager>();
        var playerMan = server.ResolveDependency<IPlayerManager>();

        var mindSystem = entMan.EntitySysManager.GetEntitySystem<SharedMindSystem>();

        EntityUid playerEnt = default;
        EntityUid visitEnt = default;
        EntityUid mindId = default!;
        MindComponent mind = default!;
        await server.WaitAssertion(() =>
        {
            var player = playerMan.Sessions.Single();

            playerEnt = entMan.SpawnEntity(null, MapCoordinates.Nullspace);
            visitEnt = entMan.SpawnEntity(null, MapCoordinates.Nullspace);

            mindId = mindSystem.CreateMind(player.UserId);
            mind = entMan.GetComponent<MindComponent>(mindId);
            mindSystem.TransferTo(mindId, playerEnt);
            mindSystem.Visit(mindId, visitEnt);

            Assert.Multiple(() =>
            {
                Assert.That(player.AttachedEntity, Is.EqualTo(visitEnt));
                Assert.That(mind.VisitingEntity, Is.EqualTo(visitEnt));
            });
        });

        await pair.RunTicksSync(5);
        await server.WaitPost(() => entMan.DeleteEntity(visitEnt));
        await pair.RunTicksSync(5);

#pragma warning disable NUnit2045 // Interdependent assertions.
        Assert.That(mind.VisitingEntity, Is.Null);
        Assert.That(entMan.EntityExists(mind.OwnedEntity));
        Assert.That(mind.OwnedEntity, Is.EqualTo(playerEnt));
#pragma warning restore NUnit2045

        // This used to throw so make sure it doesn't.
        await server.WaitPost(() => entMan.DeleteEntity(mind.OwnedEntity!.Value));
        await pair.RunTicksSync(5);

        await pair.CleanReturnAsync();
    }

    // this is a variant of TestGhostOnDelete that just deletes the whole map.
    [Test]
    public async Task TestGhostOnDeleteMap()
    {
        await using var pair = await SetupPair(dirty: true);
        var server = pair.Server;
        var testMap = await pair.CreateTestMap();
        var testMap2 = await pair.CreateTestMap();

        var entMan = server.ResolveDependency<IServerEntityManager>();
        var mapSystem = server.System<SharedMapSystem>();
        var playerMan = server.ResolveDependency<IPlayerManager>();
        var player = playerMan.Sessions.Single();

        var mindSystem = entMan.EntitySysManager.GetEntitySystem<SharedMindSystem>();

        EntityUid playerEnt = default;
        EntityUid mindId = default!;
        MindComponent mind = default!;
        await server.WaitAssertion(() =>
        {
            playerEnt = entMan.SpawnEntity(null, testMap.GridCoords);
            mindId = player.ContentData()!.Mind!.Value;
            mind = entMan.GetComponent<MindComponent>(mindId);
            mindSystem.TransferTo(mindId, playerEnt);

            Assert.That(mind.CurrentEntity, Is.EqualTo(playerEnt));
        });

        await pair.RunTicksSync(5);
        await server.WaitAssertion(() => mapSystem.DeleteMap(testMap.MapId));
        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
#pragma warning disable NUnit2045 // Interdependent assertions.
            // Spawn ghost on the second map
            var attachedEntity = player.AttachedEntity;
            Assert.That(entMan.EntityExists(attachedEntity), Is.True);
            Assert.That(attachedEntity, Is.Not.EqualTo(playerEnt));
            Assert.That(entMan.HasComponent<GhostComponent>(attachedEntity));
            var transform = entMan.GetComponent<TransformComponent>(attachedEntity.Value);
            Assert.That(transform.MapID, Is.Not.EqualTo(MapId.Nullspace));
            Assert.That(transform.MapID, Is.Not.EqualTo(testMap.MapId));
#pragma warning restore NUnit2045
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Test that a ghost gets created when the player entity is deleted.
    /// 1. Delete mob
    /// 2. Assert is ghost
    /// </summary>
    [Test]
    public async Task TestGhostOnDelete()
    {
        // Client is needed to spawn session
        await using var pair = await SetupPair(dirty: true);
        var server = pair.Server;

        var entMan = server.ResolveDependency<IServerEntityManager>();
        var playerMan = server.ResolveDependency<IPlayerManager>();

        var player = playerMan.Sessions.Single();

        Assert.That(!entMan.HasComponent<GhostComponent>(player.AttachedEntity), "Player was initially a ghost?");

        // Delete entity
        await server.WaitPost(() => entMan.DeleteEntity(player.AttachedEntity!.Value));
        await pair.RunTicksSync(5);

        Assert.That(entMan.HasComponent<GhostComponent>(player.AttachedEntity), "Player did not become a ghost");

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Test that when the original mob gets deleted, the visited ghost does not get deleted.
    /// And that the visited ghost becomes the main mob.
    /// 1. Visit ghost
    /// 2. Delete original mob
    /// 3. Assert is ghost
    /// 4. Assert was not deleted
    /// 5. Assert is main mob
    /// </summary>
    [Test]
    public async Task TestOriginalDeletedWhileGhostingKeepsGhost()
    {
        // Client is needed to spawn session
        await using var pair = await SetupPair();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IServerEntityManager>();
        var playerMan = server.ResolveDependency<IPlayerManager>();
        var mindSystem = entMan.EntitySysManager.GetEntitySystem<SharedMindSystem>();
        var mind = GetMind(pair);

        var player = playerMan.Sessions.Single();
#pragma warning disable NUnit2045 // Interdependent assertions.
        Assert.That(player.AttachedEntity, Is.Not.Null);
        Assert.That(entMan.EntityExists(player.AttachedEntity));
#pragma warning restore NUnit2045
        var originalEntity = player.AttachedEntity.Value;

        EntityUid ghost = default!;
        await server.WaitAssertion(() =>
        {
            ghost = entMan.SpawnEntity(GameTicker.ObserverPrototypeName, MapCoordinates.Nullspace);
            mindSystem.Visit(mind.Id, ghost);
        });

        Assert.Multiple(() =>
        {
            Assert.That(player.AttachedEntity, Is.EqualTo(ghost));
            Assert.That(entMan.HasComponent<GhostComponent>(player.AttachedEntity), "player is not a ghost");
            Assert.That(mind.Comp.VisitingEntity, Is.EqualTo(player.AttachedEntity));
            Assert.That(mind.Comp.OwnedEntity, Is.EqualTo(originalEntity));
        });

        await pair.RunTicksSync(5);
        await server.WaitAssertion(() => entMan.DeleteEntity(originalEntity));
        await pair.RunTicksSync(5);
        Assert.That(entMan.Deleted(originalEntity));

        // Check that the player is still in control of the ghost
        mind = GetMind(pair);
        Assert.That(!entMan.Deleted(ghost), "ghost has been deleted");
        Assert.Multiple(() =>
        {
            Assert.That(player.AttachedEntity, Is.EqualTo(ghost));
            Assert.That(entMan.HasComponent<GhostComponent>(player.AttachedEntity));
            Assert.That(mind.Comp.VisitingEntity, Is.Null);
            Assert.That(mind.Comp.OwnedEntity, Is.EqualTo(ghost));
        });

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Test that ghosts can become admin ghosts without issue
    /// 1. Become a ghost
    /// 2. visit an admin ghost
    /// 3. original ghost is deleted, player is an admin ghost.
    /// </summary>
    [Test]
    public async Task TestGhostToAghost()
    {
        await using var pair = await SetupPair();
        var server = pair.Server;
        var entMan = server.ResolveDependency<IServerEntityManager>();
        var playerMan = server.ResolveDependency<IPlayerManager>();
        var serverConsole = server.ResolveDependency<IServerConsoleHost>();

        var player = playerMan.Sessions.Single();

        var ghost = await BecomeGhost(pair);

        // Player is a normal ghost (not admin ghost).
        Assert.That(entMan.GetComponent<MetaDataComponent>(player.AttachedEntity!.Value).EntityPrototype?.ID, Is.Not.EqualTo(GameTicker.AdminObserverPrototypeName));

        // Try to become an admin ghost
        await server.WaitAssertion(() => serverConsole.ExecuteCommand(player, "aghost"));
        await pair.RunTicksSync(5);

        Assert.That(entMan.Deleted(ghost), "old ghost was not deleted");
        Assert.Multiple(() =>
        {
            Assert.That(player.AttachedEntity, Is.Not.EqualTo(ghost), "Player is still attached to the old ghost");
            Assert.That(entMan.HasComponent<GhostComponent>(player.AttachedEntity), "Player did not become a new ghost");
            Assert.That(entMan.GetComponent<MetaDataComponent>(player.AttachedEntity!.Value).EntityPrototype?.ID, Is.EqualTo(GameTicker.AdminObserverPrototypeName));
        });

        var mindId = player.ContentData()?.Mind;
        Assert.That(mindId, Is.Not.Null);

        var mind = entMan.GetComponent<MindComponent>(mindId.Value);
        Assert.That(mind.VisitingEntity, Is.Null);

        await pair.CleanReturnAsync();
    }

    /// <summary>
    /// Test ghost getting deleted while player is connected spawns another ghost
    /// 1. become ghost
    /// 2. delete ghost
    /// 3. new ghost is spawned
    /// </summary>
    [Test]
    public async Task TestGhostDeletedSpawnsNewGhost()
    {
        // Client is needed to spawn session
        await using var pair = await SetupPair();
        var server = pair.Server;

        var entMan = server.ResolveDependency<IServerEntityManager>();
        var playerMan = server.ResolveDependency<IPlayerManager>();
        var serverConsole = server.ResolveDependency<IServerConsoleHost>();

        var player = playerMan.Sessions.Single();

        EntityUid ghost = default!;

        await server.WaitAssertion(() =>
        {
            Assert.That(player.AttachedEntity, Is.Not.EqualTo(null));
            entMan.DeleteEntity(player.AttachedEntity!.Value);
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            // Is player a ghost?
            Assert.That(player.AttachedEntity, Is.Not.EqualTo(null));
            ghost = player.AttachedEntity!.Value;
            Assert.That(entMan.HasComponent<GhostComponent>(ghost));
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
            serverConsole.ExecuteCommand(player, "aghost");
        });

        await pair.RunTicksSync(5);

        await server.WaitAssertion(() =>
        {
#pragma warning disable NUnit2045 // Interdependent assertions.
            Assert.That(entMan.Deleted(ghost));
            Assert.That(player.AttachedEntity, Is.Not.EqualTo(ghost));
            Assert.That(entMan.HasComponent<GhostComponent>(player.AttachedEntity!.Value));
#pragma warning restore NUnit2045
        });

        await pair.CleanReturnAsync();
    }
}
