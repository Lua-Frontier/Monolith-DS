/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server._SCM.Nebula;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.NodeGroups;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared.Interaction;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class NebulaYieldTest
{
    [Test]
    public async Task FlatpacksAnchorOnFloor()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();

        await server.WaitAssertion(() =>
        {
            var user = em.SpawnEntity("MobHuman", map.GridCoords);
            var tool = em.SpawnEntity("Multitool", map.GridCoords);
            var x = 0;
            foreach (var suffix in new[] { "", "MMC" })
            foreach (var role in new[] { "Intake", "Compressor", "Analyzer", "Console" })
            {
                var tile = new Vector2i(++x, 0);
                maps.SetTile(map.Grid, map.Grid.Comp, tile, map.Tile.Tile);
                var coords = maps.GridTileToLocal(map.Grid, map.Grid.Comp, tile);
                var proto = $"Nebula{role}Flatpack{suffix}";
                var pack = em.SpawnEntity(proto, coords);
                var use = new InteractUsingEvent(user, tool, pack, coords);
                em.EventBus.RaiseLocalEvent(pack, use);
                Assert.That(use.Handled, Is.True, proto);

                var found = false;
                foreach (var id in maps.GetAnchoredEntities(map.Grid, map.Grid.Comp, tile))
                {
                    if (em.GetComponent<MetaDataComponent>(id).EntityPrototype?.ID == $"Nebula{role}{suffix}")
                        found = true;
                }

                Assert.That(found, Is.True, proto);
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CompareFirstPipeBatch()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var transform = server.System<SharedTransformSystem>();
        var nodes = server.System<NodeContainerSystem>();

        async Task<float> Measure(string suffix, int count)
        {
            var map = await pair.CreateTestMap();
            EntityUid compressor = default;
            await server.WaitAssertion(() =>
            {
                var field = em.SpawnEntity(null, map.MapCoords);
                em.AddComponent<AmbientSpaceFieldComponent>(field).Seed = 42;

                EntityUid Place(string proto, int x, int y)
                {
                    maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
                    var id = em.SpawnEntity(proto, new EntityCoordinates(map.Grid, x + 0.5f, y + 0.5f));
                    var xf = em.GetComponent<TransformComponent>(id);
                    if (!xf.Anchored)
                        transform.AnchorEntity((id, xf));
                    Assert.That(xf.Anchored);
                    if (em.TryGetComponent<ApcPowerReceiverComponent>(id, out var power))
                        power.NeedsPower = false;
                    return id;
                }

                compressor = Place("NebulaCompressor" + suffix, 0, 0);
                Place("GasPipeStraight", 0, -1);
                for (var i = 1; i <= count; i++)
                    Place("NebulaIntake" + suffix, i, 0);
            });

            await server.WaitRunTicks(20);
            PipeNet net = default!;
            await server.WaitAssertion(() =>
            {
                Assert.That(nodes.TryGetNode(compressor, "outlet", out PipeNode port)); // SCM
                net = (PipeNet) port!.NodeGroup!;
                Assert.That(net.NodeCount, Is.GreaterThan(1));
                Assert.That(net.Air.TotalMoles, Is.Zero);
                em.GetComponent<NebulaMiningComponent>(compressor).Enabled = true;
            });

            var amount = 0f;
            for (var tick = 0; tick < 120 && amount == 0; tick += 5)
            {
                await server.WaitRunTicks(5);
                await server.WaitAssertion(() => amount = net.Air.TotalMoles);
            }

            Assert.That(amount, Is.Positive);
            return amount;
        }

        foreach (var count in new[] { 1, 6 })
        {
            var civilian = await Measure("", count);
            var mmc = await Measure("MMC", count);
            TestContext.Out.WriteLine($"{count} intakes: {civilian} vs {mmc} mol/s");
            Assert.That(mmc / civilian, Is.EqualTo(1.33f).Within(0.0001f));
            if (count == 6)
                Assert.That(civilian, Is.EqualTo(40f).Within(0.001f));
        }

        await pair.CleanReturnAsync();
    }
}
