using System.Collections.Generic;
using Content.Server.DeviceLinking.Components;
using Content.Shared.Access;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems;
using Content.Shared.Interaction;
using Content.Shared.Lock;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

/// <summary>
/// A locked button is pressed only by those its access reader lets through, and pressing it doesn't unlock it.
/// </summary>
[TestFixture]
public sealed class LockableButtonAccessTest
{
    [Test]
    public async Task LockedButtonNeedsAccess()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var access = entities.System<SharedAccessSystem>();
            var locks = entities.System<LockSystem>();

            var button = entities.SpawnEntity("LockableButtonCaptain", map.GridCoords);
            var lockComp = entities.GetComponent<LockComponent>(button);
            var signal = entities.GetComponent<SignalSwitchComponent>(button);

            var stranger = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            var captain = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            entities.EnsureComponent<AccessComponent>(captain);
            access.TrySetTags(captain, new HashSet<ProtoId<AccessLevelPrototype>> { "Captain" });

            bool Press(EntityUid user)
            {
                var before = signal.State;
                entities.EventBus.RaiseLocalEvent(button, new ActivateInWorldEvent(user, button, true));
                return signal.State != before;
            }

            Assert.Multiple(() =>
            {
                Assert.That(lockComp.Locked, "the button should start locked");
                Assert.That(Press(stranger), Is.False, "a locked button was pressed without access");
                Assert.That(lockComp.Locked, "a click without access unlocked the button");

                Assert.That(Press(captain), "a locked button wasn't pressed with access");
                Assert.That(lockComp.Locked, "pressing the button with access unlocked it");

                locks.Unlock(button, null, lockComp);
                Assert.That(Press(stranger), "an unlocked button wasn't pressed without access");
            });
        });

        await pair.CleanReturnAsync();
    }
}
