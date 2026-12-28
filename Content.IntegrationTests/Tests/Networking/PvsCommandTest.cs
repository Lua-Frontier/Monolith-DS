// SCM-start
using System.Collections.Generic;
using System.Numerics;
using Content.Client._SCM.Console;
using Robust.Client.GameStates;
using Robust.Shared.GameStates;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Timing;
// SCM-end
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Networking;

[TestFixture]
public sealed class PvsCommandTest
{
    private static readonly EntProtoId TestEnt = "MobHuman";

    // SCM-start
    [TestCase(true)]
    [TestCase(false)]
    public async Task ImplicitMergeDistinguishesCascadeFromServerDeletion(bool cascade)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        EntityUid parent = default;
        await server.WaitPost(() => parent = server.EntMan.SpawnEntity("Wrench", map.GridCoords));
        await pair.RunTicksSync(6);
        var parentUid = pair.ToClientUid(parent);
        var tick = client.Timing.CurTick;
        EntityState child = default!;
        await server.WaitAssertion(() =>
        {
            // Isolate the delta introducing a single child under an already known parent.
            var entities = server.EntMan;
            var uid = entities.SpawnEntity("Crowbar", new EntityCoordinates(parent, Vector2.Zero));
            ComponentChange State<T>() where T : Component, new()
            {
                var id = entities.ComponentFactory.GetRegistration<T>().NetID!.Value;
                var state = entities.GetComponentState(entities.EventBus, entities.GetComponent<T>(uid), null, GameTick.Zero);
                return new ComponentChange(id, state, tick);
            }

            child = new EntityState(entities.GetNetEntity(uid),
                new[] { State<MetaDataComponent>(), State<TransformComponent>() }, tick);
        });

        await client.WaitAssertion(() =>
        {
            var entities = client.EntMan;
            var parentNet = entities.GetNetEntity(parentUid);
            var states = client.ResolveDependency<IClientGameStateManager>();
            var errors = client.System<ConsoleErrorBufferSystem>();
            var delta = new GameState(tick - 1, tick, 0, new[] { child }, Array.Empty<SessionState>(),
                cascade ? Array.Empty<NetEntity>() : new[] { parentNet });

            // Reproduce cleanup of a broken parent after applying the child but before the implicit merge.
            void DeleteParent(GameStateAppliedArgs args)
            {
                Assert.That(entities.GetComponent<TransformComponent>(entities.GetEntity(child.NetEntity)).ParentUid, Is.EqualTo(parentUid));
                entities.DeleteEntity(parentUid);
            }

            if (cascade)
                states.GameStateApplied += DeleteParent;
            try
            {
                Assert.That(states.ApplyGameState(delta, null), Does.Contain(child.NetEntity));
            }
            finally
            {
                states.GameStateApplied -= DeleteParent;
            }

            Assert.That(entities.EntityExists(parentUid), Is.False);
            if (!cascade)
            {
                // A normal server deletion detaches children before removing their parent.
                Assert.That(entities.TryGetEntity(child.NetEntity, out _), Is.True);
                return;
            }

            Assert.That(entities.TryGetEntity(child.NetEntity, out _), Is.False);
            var level = pair.ClientLogHandler.FailureLevel;
            try
            {
                pair.ClientLogHandler.FailureLevel = LogLevel.Fatal;
                states.MergeImplicitData();
            }
            catch (KeyNotFoundException)
            {
                // DebugOpt throws after logging the same error that release clients recover from.
            }
            finally
            {
                pair.ClientLogHandler.FailureLevel = level;
            }

            Assert.That(errors.GetLast(1), Has.Count.EqualTo(1));
            Assert.That(errors.GetLast(1)[0], Does.Contain($"merging implicit data! NetEntity: {child.NetEntity}")
                .And.Contain($"to={tick.Value} serverDelete=False")
                .And.Contain($"proto=Crowbar parent={parentNet} root={parentNet} rootProto=Wrench rootServerDelete=False"));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task TestPvsCommands()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        await pair.RunTicksSync(5);

        // Spawn a complex entity.
        EntityUid entity = default;
        await server.WaitPost(() => entity = server.EntMan.Spawn(TestEnt));
        await pair.RunTicksSync(5);

        // Check that the client has a variety pf entities.
        Assert.That(client.EntMan.EntityCount, Is.GreaterThan(0));
        Assert.That(client.EntMan.Count<MapComponent>, Is.GreaterThan(0));
        Assert.That(client.EntMan.Count<MapGridComponent>, Is.GreaterThan(0));

        var meta = client.MetaData(pair.ToClientUid(entity));
        var lastApplied = meta.LastStateApplied;

        // Dirty all entities
        await server.ExecuteCommand("dirty");
        await pair.RunTicksSync(5);
        Assert.That(meta.LastStateApplied, Is.GreaterThan(lastApplied));
        await pair.RunTicksSync(5);

        // Do a client-side full state reset
        await client.ExecuteCommand("resetallents");
        await pair.RunTicksSync(5);

        // Request a full server state.
        lastApplied = meta.LastStateApplied;
        await client.ExecuteCommand("fullstatereset");
        await pair.RunTicksSync(10);
        Assert.That(meta.LastStateApplied, Is.GreaterThan(lastApplied));

        await server.WaitPost(() => server.EntMan.DeleteEntity(entity));
        await pair.CleanReturnAsync();
    }
}
