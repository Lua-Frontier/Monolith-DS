/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._CE.ZLevels.Core.Components;
using Robust.Server.GameStates;
using Robust.Shared.GameObjects;
using Robust.Shared.Map.Components;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
[TestOf(typeof(CEZLevelsSystem))]
public sealed class TransitPvsTest
{
    // -- Корабль между слоями не рассылается всем с содержимым, а сам корпус остаётся виден всем и во время перехода, и после него
    [Test]
    public async Task OnlyTheHullOfAShipInTransitGoesToEveryone()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var pvs = server.System<PvsOverrideSystem>();

        await EnableFeature(pair);
        var layers = await BuildStandalone(pair);
        var hull = await BuildHull(pair, entMan.GetComponent<MapComponent>(layers[^1]).MapId, new Vector2(40f, 40f));

        await server.WaitAssertion(() =>
        {
            var grid = new Entity<MapGridComponent>(hull, entMan.GetComponent<MapGridComponent>(hull));
            Assert.That(levels.TryEnterTransit(grid, 0.5f), "The hull did not leave its level.");
            Assert.That(entMan.HasComponent<CEZTransitMapComponent>(entMan.GetComponent<TransformComponent>(hull).MapUid));
            Assert.Multiple(() =>
            {
                Assert.That(Overrides(pvs, "GlobalOverride"), Does.Not.Contain(hull), "Everything aboard goes to every player.");
                Assert.That(Overrides(pvs, "ForceSend"), Does.Contain(hull), "The hull is gone from the radars of the rest.");
            });

            Assert.That(levels.TryExitTransit(grid), "The hull did not arrive.");
            Assert.That(Overrides(pvs, "ForceSend"), Does.Contain(hull), "The hull is gone from radars after the transit.");
        });

        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }

    private static HashSet<EntityUid> Overrides(PvsOverrideSystem pvs, string name)
    {
        return (HashSet<EntityUid>) typeof(PvsOverrideSystem)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(pvs)!;
    }
}
