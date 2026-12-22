/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * Adapted from Wolfgate #1191, ExplosionWallCoverTest.
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server.Damage.Systems;
using Content.Server.Explosion.EntitySystems;
using Content.Shared._LuaM.Performance;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
[TestOf(typeof(ExplosionSystem))]
public sealed class ExplosionWallCoverTest
{
    private const string Wall = "LuaMTestBlastWall";
    private const string WeakWall = "LuaMTestBlastWallWeak";
    private const string Body = "LuaMTestBlastBody";
    private const string Airlock = "LuaMTestBlastAirlock";
    private const string Type = "Default";

    private static readonly Vector2 WallPos = new(0.5f, 0.5f);

    /// <summary>East of the wall and just into its tile, its middle on the next one.</summary>
    private static readonly Vector2 Behind = new(1.34f, 0.5f);

    /// <summary>West of the wall and just into its tile.</summary>
    private static readonly Vector2 InFront = new(-0.34f, 0.5f);

    // Nothing resists, so the damage taken is the blast that arrived. The body is static, so no blast moves it.
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: LuaMTestBlastBody
  components:
  - type: Physics
    bodyType: Static
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.35,-0.35,0.35,0.35""
        layer:
        - MidImpassable
  - type: Damageable
    damageContainer: StructuralInorganic

- type: entity
  parent: LuaMTestBlastWall
  id: LuaMTestBlastAirlock
  components:
  - type: Door
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.49,-0.49,0.49,0.49""
        mask:
        - FullTileMask
        layer:
        - AirlockLayer

- type: entity
  id: LuaMTestBlastWall
  components:
  - type: Transform
    anchored: true
  - type: Physics
    bodyType: Static
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.5,-0.5,0.5,0.5""
        mask:
        - FullTileMask
        layer:
        - WallLayer
  - type: Airtight
  - type: Damageable
    damageContainer: StructuralInorganic

- type: entity
  parent: LuaMTestBlastWall
  id: LuaMTestBlastWallWeak
  components:
  - type: Destructible
    thresholds:
    - trigger:
        !type:DamageTrigger
        damage: 1
      behaviors:
      - !type:DoActsBehavior
        acts: [ ""Destruction"" ]
";

    [TestCase(Wall, 60f, -0.5f, 0.1f, 0.1f)]
    [TestCase(Wall, 60f, -0.5f, 1f, 1f)]
    [TestCase(WeakWall, 60f, -0.5f, 0.1f, 1f)]
    [TestCase(Wall, 1500f, -0.5f, 0.1f, 1f)] // The blast can go around the wall.
    [TestCase(Airlock, 5f, -0.5f, 0.1f, 0.1f)]
    [TestCase(Wall, 5f, 0.05f, 0.1f, 0.1f)] // A shell burst on the near face.
    public async Task CoverDependsOnSurvivingBarrierAndBlastReach(
        string blocker, float total, float x, float share, float expected)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var grid = map.Grid.Owner;
        var previous = server.CfgMan.GetCVar(PerformanceCVars.ExplosionWallShare);
        try
        {
            await PlanetFixture.LayTiles(pair, grid, new Vector2i(-4, -4), new Vector2i(4, 4));
            EntityUid front = default, behind = default;
            await server.WaitPost(() =>
            {
                server.CfgMan.SetCVar(PerformanceCVars.ExplosionWallShare, share);
                em.SpawnEntity(blocker, new EntityCoordinates(grid, WallPos));
                front = em.SpawnEntity(Body, new EntityCoordinates(grid, InFront));
                behind = em.SpawnEntity(Body, new EntityCoordinates(grid, Behind));
                var bomb = em.SpawnEntity(null, new EntityCoordinates(grid, x, 0.5f));
                var intensity = total == 5f ? 1f : 10f;
                em.System<ExplosionSystem>().QueueExplosion(bomb, Type, total, intensity, intensity, tileBreakScale: 0f);
                em.DeleteEntity(bomb);
            });
            await pair.RunTicksSync(30);
            await server.WaitAssertion(() =>
            {
                var exposed = em.GetComponent<DamageableComponent>(front).TotalDamage.Float();
                var covered = em.GetComponent<DamageableComponent>(behind).TotalDamage.Float();
                Assert.That(exposed, Is.Positive);
                Assert.That(covered, Is.EqualTo(exposed * expected).Within(0.2f));
            });
        }
        finally
        {
            await server.WaitPost(() =>
            {
                server.CfgMan.SetCVar(PerformanceCVars.ExplosionWallShare, previous);
                server.System<SharedMapSystem>().DeleteMap(map.MapId);
            });
        }

        await pair.CleanReturnAsync();
    }

    [TestCase(Wall, false)]
    [TestCase("AtmosDeviceFanTiny", true)]
    [TestCase("Godmode", false)]
    [TestCase("GodmodeRemoved", true)]
    public async Task OnlyAnUnbrokenBarrierKeepsTheCellSealed(string other, bool enters)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        var grid = map.Grid.Owner;
        await PlanetFixture.LayTiles(pair, grid, new Vector2i(-4, -4), new Vector2i(4, 4));
        EntityUid inside = default;
        await server.WaitPost(() =>
        {
            for (var x = 0; x <= 2; x++)
            for (var y = -1; y <= 1; y++)
            {
                if ((x, y) is not ((0, 0) or (1, 0)))
                    em.SpawnEntity(Wall, new EntityCoordinates(grid, x + 0.5f, y + 0.5f));
            }

            var entrance = new EntityCoordinates(grid, WallPos);
            if (other == Wall)
                em.SpawnEntity(other, entrance);
            var barrier = em.SpawnEntity(WeakWall, entrance);
            if (other == "AtmosDeviceFanTiny")
                em.SpawnEntity(other, entrance);
            if (other is "Godmode" or "GodmodeRemoved")
            {
                em.System<GodmodeSystem>().EnableGodmode(barrier);
                if (other == "GodmodeRemoved")
                    em.System<GodmodeSystem>().DisableGodmode(barrier);
            }

            inside = em.SpawnEntity(Body, new EntityCoordinates(grid, 1.5f, 0.5f));
            em.System<ExplosionSystem>().QueueExplosion(new EntityCoordinates(grid, -0.5f, 0.5f),
                Type, 1500f, 10f, 10f, null, tileBreakScale: 0f);
        });
        await pair.RunTicksSync(60);
        await server.WaitAssertion(() =>
        {
            Assert.That(em.GetComponent<DamageableComponent>(inside).TotalDamage > 0, Is.EqualTo(enters));
            server.System<SharedMapSystem>().DeleteMap(map.MapId);
        });
        await pair.CleanReturnAsync();
    }
}
