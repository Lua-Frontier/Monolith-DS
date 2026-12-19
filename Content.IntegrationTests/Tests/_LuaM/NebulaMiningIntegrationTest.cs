/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server._LuaM.Nebula;
using Content.Shared._LuaM.Nebula;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class NebulaMiningIntegrationTest
{
    [Test]
    public async Task IntakeFeedsPipeOnlyInsideCloudWithSpaceAccess()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var transform = server.System<SharedTransformSystem>();
        var nodes = server.System<NodeContainerSystem>();
        EntityUid compressor = default;
        EntityUid intake = default;
        EntityUid console = default;
        EntityUid analyzer = default;
        var appearance = server.System<SharedAppearanceSystem>();

        void AssertActive(EntityUid uid, bool expected)
        {
            Assert.That(appearance.TryGetData<bool>(uid, NebulaMiningVisuals.Active, out var value), Is.True);
            Assert.That(value, Is.EqualTo(expected));
        }

        PipeNode outlet = null!;

        EntityUid Install(string prototype, int x, int y)
        {
            maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), map.Tile.Tile);
            var uid = em.SpawnEntity(prototype, new EntityCoordinates(map.Grid, x + 0.5f, y + 0.5f));
            var xform = em.GetComponent<TransformComponent>(uid);
            if (!xform.Anchored)
                transform.AnchorEntity((uid, xform));
            if (em.TryGetComponent(uid, out ApcPowerReceiverComponent power))
                power.NeedsPower = false;
            return uid;
        }

        await server.WaitPost(() =>
        {
            intake = Install("NebulaIntake", 0, 0);
            compressor = Install("NebulaCompressor", 1, 0);
            Install("GasPipeStraight", 1, -1);
            console = Install("NebulaConsole", 2, 0);
            analyzer = Install("NebulaAnalyzer", 3, 0);
            em.GetComponent<NebulaMiningComponent>(compressor).Enabled = true;
        });

        await pair.RunTicksSync(90);
        await server.WaitAssertion(() =>
        {
            Assert.That(nodes.TryGetNode(compressor, "outlet", out outlet), Is.True);
            Assert.That(outlet.Air.TotalMoles, Is.Zero);
            em.SpawnEntity("AmbientSpaceFieldNebula", new EntityCoordinates(map.MapUid, 0, 0));
        });

        await pair.RunTicksSync(90);
        await server.WaitAssertion(() =>
        {
            Assert.That(outlet.Air.TotalMoles, Is.Positive);
            foreach (var uid in new[] { intake, compressor, console, analyzer })
                AssertActive(uid, true);
            outlet.Air.Clear();
            foreach (var side in new[] { Vector2i.Left, Vector2i.Up, Vector2i.Down })
                maps.SetTile(map.Grid, map.Grid.Comp, side, map.Tile.Tile);
        });

        await pair.RunTicksSync(90);
        await server.WaitAssertion(() =>
        {
            Assert.That(outlet.Air.TotalMoles, Is.Zero);
            foreach (var uid in new[] { intake, compressor, console })
                AssertActive(uid, false);
            AssertActive(analyzer, true);
        });
        await pair.CleanReturnAsync();
    }
}
