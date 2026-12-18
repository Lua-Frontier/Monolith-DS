/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Generic;
using Content.Server._Lua.SpaceHazards;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class NebulaWeatherTest
{
    [TestPrototypes]
    private const string Prototypes = """
        - type: entity
          id: LuaMTestHullAnchor
          components:
          - type: Transform
            anchored: true
          - type: Damageable

        - type: entity
          parent: LuaMTestHullAnchor
          id: LuaMTestSpawningAnchor
          components:
          - type: Destructible
            thresholds:
            - trigger: !type:DamageTrigger
                damage: 1
              behaviors:
              - !type:SpawnEntitiesBehavior
                offset: 0
                spawn:
                  LuaMTestHullAnchor:
                    min: 1
                    max: 1
        """;

    [Test]
    public async Task DamageOnlyOriginalAnchorsWhenHitSpawnsAnotherAnchor()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var maps = server.System<SharedMapSystem>();
            var tile = map.Tile.GridIndices;
            var pos = maps.GridTileToLocal(map.Grid.Owner, map.Grid.Comp, tile);
            var first = entities.SpawnEntity("LuaMTestSpawningAnchor", pos);
            var second = entities.SpawnEntity("LuaMTestHullAnchor", pos);
            var damage = new DamageSpecifier();
            damage.DamageDict["Blunt"] = 5;
            Assert.That(server.System<NebulaWeatherSystem>().TryDamageTile(map.Grid.Owner, map.Grid.Comp, tile, damage));

            var anchors = new List<EntityUid>();
            maps.GetAnchoredEntities(map.Grid, tile, anchors);
            Assert.That(anchors.Remove(first) && anchors.Remove(second));
            Assert.That(anchors, Has.Count.EqualTo(1));
            Assert.That(entities.GetComponent<DamageableComponent>(first).TotalDamage.Int(), Is.EqualTo(5));
            Assert.That(entities.GetComponent<DamageableComponent>(second).TotalDamage.Int(), Is.EqualTo(5));
            Assert.That(entities.GetComponent<DamageableComponent>(anchors[0]).TotalDamage.Int(), Is.Zero);
        });
        await pair.CleanReturnAsync();
    }
}
