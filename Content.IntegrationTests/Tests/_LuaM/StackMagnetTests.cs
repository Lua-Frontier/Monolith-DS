/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Generic;
using System.Linq;
using Content.Shared.Stacks;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class StackMagnetTests
{
    [Test]
    public async Task SameUnitsGatherAndDifferentOnesStayApart()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var stacks = server.System<SharedStackSystem>();
        var meta = server.System<MetaDataSystem>();
        var map = await pair.CreateTestMap();
        var same = new List<EntityUid>();
        var different = new List<EntityUid>();

        await server.WaitPost(() =>
        {
            for (var i = 0; i < 40; i++)
            {
                same.Add(entMan.SpawnEntity("WheatBushel", map.GridCoords));
                var odd = entMan.SpawnEntity("WheatBushel", map.GridCoords);
                meta.SetEntityName(odd, $"odd wheat {i}");
                different.Add(odd);
            }
        });

        // Half a second to settle, then a few dozen stacks a tick.
        await pair.RunTicksSync(90);

        await server.WaitAssertion(() =>
        {
            var left = same.Where(uid => entMan.EntityExists(uid)).ToList();
            var perPile = stacks.GetMaxCount(left[0]);
            Assert.Multiple(() =>
            {
                Assert.That(left, Has.Count.EqualTo((40 + perPile - 1) / perPile), "Equal units did not gather into as few piles as they fit in.");
                Assert.That(left.Sum(uid => entMan.GetComponent<StackComponent>(uid).Count), Is.EqualTo(40), "Units were lost or made while merging.");
                Assert.That(different.Count(uid => entMan.EntityExists(uid)), Is.EqualTo(40), "Units that differ merged.");
            });
        });

        await pair.CleanReturnAsync();
    }

    // -- Порядок слияния прежний: маленькая куча уходит в большую, а не наоборот
    [Test]
    public async Task SmallPileJoinsTheBigOne()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entMan = server.EntMan;
        var stacks = server.System<SharedStackSystem>();
        var map = await pair.CreateTestMap();
        EntityUid small = default, big = default;

        await server.WaitPost(() =>
        {
            // The small one is older, so it gets its turn first.
            small = entMan.SpawnEntity("SheetSteel1", map.GridCoords);
            big = entMan.SpawnEntity("SheetSteel1", map.GridCoords);
            stacks.SetCount(small, 2);
            stacks.SetCount(big, 10);
        });

        await pair.RunTicksSync(60);

        await server.WaitAssertion(() => Assert.Multiple(() =>
        {
            Assert.That(entMan.EntityExists(small), Is.False, "The small pile is still there.");
            Assert.That(entMan.GetComponent<StackComponent>(big).Count, Is.EqualTo(12));
        }));

        await pair.CleanReturnAsync();
    }
}
