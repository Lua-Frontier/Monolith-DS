/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.Wagging;
using Content.Shared.Humanoid;
using Content.Shared.Preferences;
using Content.Shared.Wagging;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class FelineTailTests
{
    [TestCase("Felinid", "FelinidTailBasic-basic_tail_tip", "FelinidTailBasicAnimated-basic_tail_tip")]
    [TestCase("Tajaran", "TajaranTailRetro-tail", "TajaranTailRetroAnimated-tail_anim")]
    public async Task DefaultTailCanStartAndStop(string species, string resting, string moving)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var (server, client) = pair;
        var map = await pair.CreateTestMap();
        EntityUid mob = default;
        await server.WaitAssertion(() =>
        {
            mob = server.EntMan.SpawnEntity($"Mob{species}", map.GridCoords);
            server.System<SharedHumanoidAppearanceSystem>().LoadProfile(mob, HumanoidCharacterProfile.DefaultWithSpecies(species));
            server.PlayerMan.SetAttachedEntity(pair.Player!, mob);
            Assert.That(server.EntMan.GetComponent<WaggingComponent>(mob).ActionEntity, Is.Not.Null);
        });

        for (var step = 0; step < 3; step++)
        {
            var active = step == 1;
            if (step > 0)
                await server.WaitAssertion(() => Assert.That(server.System<WaggingSystem>().TryToggleWagging(mob)));

            await pair.RunTicksSync(10);
            await client.WaitAssertion(() =>
            {
                var uid = client.EntMan.GetEntity(server.EntMan.GetNetEntity(mob));
                var sprite = client.EntMan.GetComponent<SpriteComponent>(uid);
                var tail = sprite[active ? moving : resting];
                Assert.That(tail.Visible, Is.True);
                Assert.That(tail.AutoAnimated, Is.EqualTo(active));
                Assert.That(client.System<SpriteSystem>().LayerMapTryGet((uid, sprite), active ? resting : moving,
                    out _, false), Is.False);
            });
        }

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }
}
