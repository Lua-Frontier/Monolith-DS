/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Generic;
using System.Linq;
using Content.Server.Body.Components;
using Content.Shared._LuaM.Performance;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
[TestOf(typeof(TickSpread))]
public sealed class TickSpreadTests
{
    // -- Мобы, появившиеся в одном тике, не дышат потом все в одном тике; и первый вдох не позже, чем был
    [Test]
    public async Task CreaturesOfOneTickBreatheOnDifferentTicks()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var now = server.Resolve<IGameTiming>().CurTime;
            var due = new List<TimeSpan>();
            for (var i = 0; i < 20; i++)
            {
                var breath = entMan.GetComponent<RespiratorComponent>(entMan.SpawnEntity("MobHuman", map.GridCoords));
                Assert.That(breath.NextUpdate - now, Is.GreaterThan(TimeSpan.Zero).And.LessThanOrEqualTo(breath.UpdateInterval));
                due.Add(breath.NextUpdate);
            }

            // 60 ticks in the interval, 20 mobs: never more than a few on one of them.
            var busiest = due.GroupBy(t => (int) (t.TotalSeconds * 30)).Max(g => g.Count());
            Assert.That(busiest, Is.LessThanOrEqualTo(5));
        });

        await pair.CleanReturnAsync();
    }
}
