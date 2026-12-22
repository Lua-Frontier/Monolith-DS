using Content.Shared.DoAfter;
using Content.Shared.MagicMirror; // LuaM
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Reflection;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.DoAfter
{
    [TestFixture]
    [TestOf(typeof(DoAfterComponent))]
    public sealed partial class DoAfterServerTest
    {
        [TestPrototypes]
        private const string Prototypes = @"
- type: entity
  name: DoAfterDummy
  id: DoAfterDummy
  components:
  - type: DoAfter
";

        [Serializable, NetSerializable]
        private sealed partial class TestDoAfterEvent : DoAfterEvent
        {
            public override DoAfterEvent Clone()
            {
                return this;
            }
        };

        [Test]
        public async Task TestSerializable()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            await server.WaitIdleAsync();
            var refMan = server.ResolveDependency<IReflectionManager>();

            await server.WaitPost(() =>
            {
                Assert.Multiple(() =>
                {
                    foreach (var type in refMan.GetAllChildren<DoAfterEvent>(true))
                    {
                        if (type.IsAbstract || type == typeof(TestDoAfterEvent))
                            continue;

                        Assert.That(type.HasCustomAttribute<NetSerializableAttribute>()
                                    && type.HasCustomAttribute<SerializableAttribute>(),
                            $"{nameof(DoAfterEvent)} is not NetSerializable. Event: {type.Name}");
                    }
                });
            });

            await pair.CleanReturnAsync();
        }

        // LuaM-start
        [TestCase(0f, false)]
        [TestCase(5f, true)]
        public async Task AwaitInstantDoAfter(float delay, bool tagged)
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            Task<DoAfterStatus> task = null;
            await server.WaitAssertion(() =>
            {
                var mob = server.EntMan.SpawnEntity("DoAfterDummy", MapCoordinates.Nullspace);
                if (tagged)
                    server.System<Content.Shared.Tag.TagSystem>().AddTag(mob, "InstantDoAfters");

                var args = new DoAfterArgs(server.EntMan, mob, delay, new TestDoAfterEvent(), null) { Broadcast = true };
#pragma warning disable CS0618
                task = server.System<SharedDoAfterSystem>().WaitDoAfter(args);
#pragma warning restore CS0618
                Assert.That(task.IsCompletedSuccessfully, Is.True);
            });
            Assert.That(await task, Is.EqualTo(DoAfterStatus.Finished));
            await pair.CleanReturnAsync();
        }
        // LuaM-end

        [Test]
        public async Task TestFinished()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            await server.WaitIdleAsync();

            var entityManager = server.ResolveDependency<IEntityManager>();
            var timing = server.ResolveDependency<IGameTiming>();
            var doAfterSystem = entityManager.EntitySysManager.GetEntitySystem<SharedDoAfterSystem>();
            var ev = new TestDoAfterEvent();

            // That it finishes successfully
            await server.WaitPost(() =>
            {
                var tickTime = 1.0f / timing.TickRate;
                var mob = entityManager.SpawnEntity("DoAfterDummy", MapCoordinates.Nullspace);
                var args = new DoAfterArgs(entityManager, mob, tickTime / 2, ev, null) { Broadcast = true };
#pragma warning disable NUnit2045 // Interdependent assertions.
                Assert.That(doAfterSystem.TryStartDoAfter(args));
                Assert.That(ev.Cancelled, Is.False);
#pragma warning restore NUnit2045
            });

            await server.WaitRunTicks(1);
            Assert.That(ev.Cancelled, Is.False);

            await pair.CleanReturnAsync();
        }

        // LuaM-start
        [Test]
        public async Task MirrorOnlyKeepsPendingChanges()
        {
            await using var pair = await PoolManager.GetServerClient();
            var map = await pair.CreateTestMap();
            var server = pair.Server;
            await server.WaitAssertion(() =>
            {
                var entities = server.EntMan;
                var user = entities.SpawnEntity("MobHuman", map.MapCoords);
                var scissors = entities.SpawnEntity("BarberScissors", map.MapCoords);
                var mirror = entities.GetComponent<MagicMirrorComponent>(scissors);
                mirror.Target = user;
                void Change() => entities.EventBus.RaiseLocalEvent(scissors,
                    (object) new MagicMirrorChangeColorMessage(MagicMirrorCategory.Hair, new(), 0)
                    { Actor = user, UiKey = MagicMirrorUiKey.Key });

                Change();
                var pending = mirror.DoAfter;
                Assert.That(pending, Is.Not.Null);
                mirror.ChangeSlotTime = TimeSpan.Zero;
                Change();
                Assert.That(server.System<SharedDoAfterSystem>().GetStatus(pending), Is.EqualTo(DoAfterStatus.Cancelled));
                Assert.That(mirror.DoAfter, Is.Null);
                Change();
                Assert.That(mirror.DoAfter, Is.Null);
            });
            await pair.CleanReturnAsync();
        }
        // LuaM-end

        [Test]
        public async Task TestCancelled()
        {
            await using var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            var entityManager = server.ResolveDependency<IEntityManager>();
            var timing = server.ResolveDependency<IGameTiming>();
            var doAfterSystem = entityManager.EntitySysManager.GetEntitySystem<SharedDoAfterSystem>();
            var ev = new TestDoAfterEvent();

            await server.WaitPost(() =>
            {
                var tickTime = 1.0f / timing.TickRate;

                var mob = entityManager.SpawnEntity("DoAfterDummy", MapCoordinates.Nullspace);
                var args = new DoAfterArgs(entityManager, mob, tickTime * 2, ev, null) { Broadcast = true };

                if (!doAfterSystem.TryStartDoAfter(args, out var id))
                {
                    Assert.Fail();
                    return;
                }

                Assert.That(!ev.Cancelled);
                doAfterSystem.Cancel(id);
                Assert.That(ev.Cancelled);

            });

            await server.WaitRunTicks(3);
            Assert.That(ev.Cancelled);

            await pair.CleanReturnAsync();
        }
    }
}
