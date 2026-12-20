/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server.Anomaly.Components;
using Content.Shared.Anomaly.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class AnomalyPulseTests
{
    [Test]
    public async Task PulseWithoutNearbyEntitiesCompletes()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var uid = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            entities.AddComponent<ProjectileAnomalyComponent>(uid);
            var pulse = new AnomalyPulseEvent(uid, 1f, 1f, 1f);
            entities.EventBus.RaiseLocalEvent(uid, ref pulse);
            entities.DeleteEntity(uid);
        });
        await pair.CleanReturnAsync();
    }
}
