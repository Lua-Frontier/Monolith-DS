#nullable enable
using System;
using System.Numerics;
using Content.IntegrationTests.Pair;
using Content.Server.Shuttles.Systems;
using Content.Shared._LuaM.Performance;
using Content.Shared.Damage;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;

namespace Content.IntegrationTests.Tests._LuaM;

/// <summary>Rams one grid into another and checks what the impact does to the hull and to what stands behind it.</summary>
[TestFixture]
[TestOf(typeof(ShuttleSystem))]
public sealed class ShuttleImpactTest
{
    private const string Wall = "LuaMTestImpactWall";
    private const string WeakWall = "LuaMTestImpactWallWeak";
    private const string Airlock = "LuaMTestImpactAirlock";
    private const string ThinWindow = "LuaMTestImpactWindowThin";
    private const string Conveyor = "LuaMTestImpactConveyor";
    private const string Body = "LuaMTestImpactBody";
    private const string Floor = "FloorSteel";

    // Big enough for one contact not to stop the rammer.
    private const int Size = 20;
    private const float Speed = 25f;

    // Nothing resists or breaks, so the damage taken is the impact that arrived.
    // Immune to cleanup, or what gets torn off may be gone before it is looked at.
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: LuaMTestImpactBody
  components:
  - type: CleanupImmune
  - type: Transform
    anchored: true
  - type: Physics
    bodyType: Static
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.35,-0.35,0.35,0.35""
        layer:
        - MachineLayer
  - type: Damageable
    damageContainer: StructuralInorganic

- type: entity
  id: LuaMTestImpactWall
  components:
  - type: CleanupImmune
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
        layer:
        - WallLayer
  - type: Damageable
    damageContainer: StructuralInorganic

- type: entity
  parent: LuaMTestImpactWall
  id: LuaMTestImpactWallWeak
  components:
  - type: Destructible
    thresholds:
    - trigger:
        !type:DamageTrigger
        damage: 1
      behaviors:
      - !type:DoActsBehavior
        acts: [ ""Destruction"" ]

- type: entity
  parent: LuaMTestImpactWall
  id: LuaMTestImpactAirlock
  components:
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.49,-0.49,0.49,0.49""
        layer:
        - AirlockLayer

- type: entity
  parent: LuaMTestImpactWall
  id: LuaMTestImpactWindowThin
  components:
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.5,-0.5,0.5,-0.28125""
        layer:
        - GlassLayer

- type: entity
  parent: LuaMTestImpactWall
  id: LuaMTestImpactConveyor
  components:
  - type: Fixtures
    fixtures:
      fix1:
        hard: false
        shape:
          !type:PhysShapeAabb
          bounds: ""-0.5,-0.5,0.5,0.5""
        layer:
        - WallLayer
";

    private readonly record struct Outcome(float Wall, float Behind, bool Held, string Tile, float Speed, float Deep, int Stuck, bool Passed, float Moved);

    [TestCase(Wall, 0.1f)]
    [TestCase(Airlock, 0.1f)]
    [TestCase(WeakWall, 1f)]
    [TestCase(ThinWindow, 1f)]
    [TestCase(Conveyor, 1f)]
    public async Task OnlySurvivingHullCoversWhatIsBehind(string blocker, float expected)
    {
        await using var pair = await PoolManager.GetServerClient();
        var open = await Ram(pair, Speed, share: 1f, delay: 0.5f, layers: true, blocker);
        var covered = await Ram(pair, Speed, share: 0.1f, delay: 0.5f, layers: true, blocker);

        Assert.Multiple(() =>
        {
            Assert.That(open.Behind, Is.Positive);
            // The speed at the moment of contact differs a little between rams.
            Assert.That(covered.Wall, Is.EqualTo(open.Wall).Within(15).Percent, "Cover must not change what the hull takes.");
            Assert.That(covered.Behind, Is.EqualTo(open.Behind * expected).Within(25).Percent);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task OneCollisionDamagesASpotOnce()
    {
        await using var pair = await PoolManager.GetServerClient();
        var repeated = await Ram(pair, Speed, share: 1f, delay: 0f, layers: true);
        var merged = await Ram(pair, Speed, share: 1f, delay: 0.5f, layers: true);

        Assert.Multiple(() =>
        {
            Assert.That(merged.Wall, Is.Positive);
            Assert.That(merged.Wall, Is.LessThan(repeated.Wall * 0.75f));
            Assert.That(merged.Speed, Is.LessThan(Speed * 0.75f), "The rammer must still be slowed down.");
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false, false, "Space")]
    [TestCase(true, true, "Plating")]
    public async Task FloorBreaksLayerByLayer(bool layers, bool held, string tile)
    {
        await using var pair = await PoolManager.GetServerClient();
        // Slow enough to break the covering of the floor but not the plating below it.
        var outcome = await Ram(pair, 21f, share: 1f, delay: 0.5f, layers: layers);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Tile, Is.EqualTo(tile));
            Assert.That(outcome.Held, Is.EqualTo(held), "Whether the machine is still anchored to its ship.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task HardImpactStillPunchesThroughABrokenHull()
    {
        await using var pair = await PoolManager.GetServerClient();
        var outcome = await Ram(pair, 60f, share: 0.1f, delay: 0.5f, layers: true, WeakWall);

        Assert.Multiple(() =>
        {
            Assert.That(outcome.Tile, Is.EqualTo("Space"));
            Assert.That(outcome.Held, Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(WeakWall, true)]
    [TestCase(Wall, false)]
    public async Task ExtraHitsGoDeeperOnlyThroughABreach(string blocker, bool deeper)
    {
        await using var pair = await PoolManager.GetServerClient();
        // Slow enough to touch the wall and not what is behind it, with hits left once every place the ships touch has had one.
        var one = await Ram(pair, 110f, share: 0.1f, delay: 0.5f, layers: true, blocker, speedPerHit: 0f);
        var all = await Ram(pair, 110f, share: 0.1f, delay: 0.5f, layers: true, blocker, speedPerHit: 10f);

        Assert.Multiple(() =>
        {
            Assert.That(one.Deep, Is.Zero, "The far machine must be out of reach of a single hit.");
            Assert.That(all.Deep, deeper ? Is.Positive : Is.Zero);
            if (!deeper)
                Assert.That(all.Wall, Is.GreaterThan(one.Wall * 1.5f), "Hits that can't get through land on the wall.");
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ShipsThatPartedAreNotHitDeeper()
    {
        await using var pair = await PoolManager.GetServerClient();
        var outcome = await Ram(pair, 110f, share: 0.1f, delay: 0.5f, layers: true, WeakWall, speedPerHit: 10f, after: new Vector2(-Size, 0.25f), leave: -10f);

        Assert.That(outcome.Deep, Is.Zero);
        await pair.CleanReturnAsync();
    }

    [TestCase(0, true)]
    [TestCase(1, false)]
    public async Task OnlyATightlyWedgedShipIsPulledOut(int room, bool pulled)
    {
        await using var pair = await PoolManager.GetServerClient();
        // Slow enough to leave the floors in place. The prow is then put into a notch that is as wide as it or has room to spare.
        var outcome = await Ram(pair, 21f, share: 1f, delay: 0.5f, layers: true, after: new Vector2(-Size, 0f), notch: room);

        Assert.That(outcome.Moved, pulled ? Is.LessThan(-0.9f) : Is.EqualTo(0f).Within(0.1f));
        await pair.CleanReturnAsync();
    }

    [TestCase(Size, 320f)]
    [TestCase(6, 150f)] // Any faster and physics misses a ship this thin.
    public async Task RammedShipsComeApart(int size, float speed)
    {
        await using var pair = await PoolManager.GetServerClient();
        for (var gap = 3f; gap < 9f; gap += 1.1f)
        {
            var outcome = await Ram(pair, speed, share: 0.1f, delay: 0.5f, layers: true, gap: gap, size: size);
            Assert.That(outcome.Stuck, Is.Zero, $"Started {gap} tiles apart.");
            Assert.That(outcome.Passed, Is.False, $"Started {gap} tiles apart, got through to the other side.");
        }
        await pair.CleanReturnAsync();
    }

    private static async Task<Outcome> Ram(TestPair pair, float speed, float share, float delay, bool layers, string blocker = Wall,
        float speedPerHit = 0f, float gap = 3f, int size = Size, Vector2? after = null, int notch = -1, float leave = 0f)
    {
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var physics = server.System<SharedPhysicsSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();
        var cfg = server.CfgMan;
        EntityUid map = default, rammer = default, wall = default, behind = default, deep = default;
        Entity<MapGridComponent> target = default;
        var behindTile = new Vector2i(1, size / 2);

        try
        {
            await server.WaitPost(() =>
            {
                cfg.SetCVar(PerformanceCVars.ImpactWallShare, share);
                cfg.SetCVar(PerformanceCVars.ImpactRepeatDelay, delay);
                cfg.SetCVar(PerformanceCVars.ImpactTileLayers, layers);
                cfg.SetCVar(PerformanceCVars.ImpactSpeedPerHit, speedPerHit);

                map = maps.CreateMap(out var mapId);
                target = BuildGrid(mapId, Vector2.Zero);
                rammer = BuildGrid(mapId, new Vector2(-size - gap, 0.25f));
                // A flat side touches with its corners, so hit the middle with a one tile wide prow.
                // The shift keeps those corners inside tiles instead of on their border.
                maps.SetTile(rammer, em.GetComponent<MapGridComponent>(rammer), new Vector2i(size, behindTile.Y), new Tile(tiles[Floor].TileId));

                for (var y = 0; y < size; y++)
                {
                    var uid = em.SpawnEntity(blocker, new EntityCoordinates(target, 0.5f, y + 0.5f));
                    if (y == behindTile.Y)
                        wall = uid;
                }

                behind = em.SpawnEntity(Body, new EntityCoordinates(target, behindTile.X + 0.5f, behindTile.Y + 0.5f));
                deep = em.SpawnEntity(Body, new EntityCoordinates(target, Math.Min(5.5f, size - 0.5f), behindTile.Y + 0.5f));
            });
            await pair.RunTicksSync(5);
            await server.WaitPost(() => physics.SetLinearVelocity(rammer, new Vector2(speed, 0f)));
            if (after is { } place)
                await PutAfterImpact(place);
            await pair.RunTicksSync(30);

            Outcome outcome = default;
            await server.WaitPost(() =>
            {
                var tile = maps.GetTileRef(target, target.Comp!, behindTile).Tile;
                outcome = new Outcome(
                    em.Deleted(wall) ? 0f : em.GetComponent<DamageableComponent>(wall).TotalDamage.Float(),
                    em.GetComponent<DamageableComponent>(behind).TotalDamage.Float(),
                    em.GetComponent<TransformComponent>(behind) is { Anchored: true } xform && xform.ParentUid == target.Owner,
                    tiles[tile.TypeId].ID,
                    em.Deleted(rammer) ? 0f : physics.GetMapLinearVelocity(rammer).X,
                    em.GetComponent<DamageableComponent>(deep).TotalDamage.Float(),
                    CountOverlap(),
                    !em.Deleted(rammer) && server.System<SharedTransformSystem>().GetWorldPosition(rammer).X > server.System<SharedTransformSystem>().GetWorldPosition(target).X,
                    after is { } put && !em.Deleted(rammer) ? server.System<SharedTransformSystem>().GetWorldPosition(rammer).X - server.System<SharedTransformSystem>().GetWorldPosition(target).X - put.X : 0f);
            });
            TestContext.Out.WriteLine($"{blocker}: speed {speed}, share {share}, delay {delay}, layers {layers}: {outcome}");
            return outcome;
        }
        finally
        {
            await server.WaitPost(() =>
            {
                cfg.SetCVar(PerformanceCVars.ImpactWallShare, PerformanceCVars.ImpactWallShare.DefaultValue);
                cfg.SetCVar(PerformanceCVars.ImpactRepeatDelay, PerformanceCVars.ImpactRepeatDelay.DefaultValue);
                cfg.SetCVar(PerformanceCVars.ImpactTileLayers, PerformanceCVars.ImpactTileLayers.DefaultValue);
                cfg.SetCVar(PerformanceCVars.ImpactSpeedPerHit, PerformanceCVars.ImpactSpeedPerHit.DefaultValue);
                em.DeleteEntity(map);
            });
        }

        // Waits for the first hit, then puts the rammer at the given place and stops it or sends it back, before any other can land.
        async Task PutAfterImpact(Vector2 place)
        {
            var hit = false;
            for (var i = 0; i < 20 && !hit; i++)
            {
                await pair.RunTicksSync(1);
                await server.WaitPost(() =>
                {
                    hit = em.Deleted(wall) || em.GetComponent<DamageableComponent>(wall).TotalDamage > 0;
                    if (!hit)
                        return;

                    if (notch >= 0)
                    {
                        for (var y = -notch; y <= notch; y++)
                        for (var x = 0; x < 3; x++)
                            maps.SetTile(target, target.Comp!, new Vector2i(x, behindTile.Y + y), Tile.Empty);
                    }

                    foreach (var uid in new[] { rammer, target.Owner })
                    {
                        physics.SetLinearVelocity(uid, uid == rammer ? new Vector2(leave, 0f) : Vector2.Zero);
                        physics.SetAngularVelocity(uid, 0f);
                        server.System<SharedTransformSystem>().SetWorldPositionRotation(uid, uid == rammer ? place : Vector2.Zero, Angle.Zero);
                    }
                });
            }

            Assert.That(hit, "The ships never met.");
        }

        int CountOverlap()
        {
            if (!em.TryGetComponent(rammer, out MapGridComponent? grid))
                return 0;

            var count = 0;
            var all = maps.GetAllTiles(rammer, grid);
            while (all.MoveNext(out var tile))
            {
                var position = maps.GridTileToWorldPos(rammer, grid, tile.Value.GridIndices);
                if (maps.TryGetTileRef(target, target.Comp!, maps.WorldToTile(target, target.Comp!, position), out var other) && !other.Tile.IsEmpty)
                    count++;
            }

            return count;
        }

        Entity<MapGridComponent> BuildGrid(MapId mapId, Vector2 position)
        {
            var grid = maps.CreateGridEntity(mapId);
            var floor = new Tile(tiles[Floor].TileId);
            for (var x = 0; x < size; x++)
            for (var y = 0; y < size; y++)
                maps.SetTile(grid, grid.Comp, new Vector2i(x, y), floor);
            server.System<SharedTransformSystem>().SetWorldPosition(grid, position);
            return grid;
        }
    }
}
