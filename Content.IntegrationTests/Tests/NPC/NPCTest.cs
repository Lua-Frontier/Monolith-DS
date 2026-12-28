using System.Collections.Generic;
using Content.Server.NPC.Components; // SCM
using Content.Server.NPC.HTN;
// SCM-start
using System.Numerics;
using System.Linq;
using Content.Server._Mono.NPC.HTN;
using Content.Server._Mono.NPC.HTN.Operators;
using Content.Server.NPC;
using Content.Server.NPC.HTN.Preconditions;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators;
using Content.Server.NPC.HTN.PrimitiveTasks.Operators.Interactions;
using Content.Server.Shuttles.Components;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Server.Nutrition.EntitySystems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.NPC;
using Content.Shared.Nutrition.AnimalHusbandry;
using Content.Shared.Physics;
using Content.Shared.Timing;
using Content.Shared.Weapons.Melee;
// SCM-end
using Robust.Shared.GameObjects;
// SCM-start
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;
// SCM-end
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.NPC;

[TestFixture]
public sealed class NPCTest
{
    // SCM-start
    [Test]
    public async Task ShipOperatorsKeepFlightsAndTargetsIndependent()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var move = new ShipMoveToOperator();
            var fire = new ShipFireGunsOperator();
            move.Initialize(em.EntitySysManager);
            fire.Initialize(em.EntitySysManager);
            em.EnsureComponent<ShuttleComponent>(map.Grid);
            var target = em.SpawnEntity(null, new EntityCoordinates(map.MapUid, 60, 0));
            NPCBlackboard Start(EntityCoordinates at)
            {
                var board = new NPCBlackboard();
                board.SetValue(NPCBlackboard.Owner, em.SpawnEntity(null, map.GridCoords));
                board.SetValue(move.TargetKey, at);
                move.Startup(board);
                fire.Startup(board);
                return board;
            }

            var first = Start(new EntityCoordinates(target, Vector2.Zero));
            var second = Start(new EntityCoordinates(map.MapUid, 0, 60));
            Assert.That(fire.Update(first, 0), Is.EqualTo(HTNOperatorStatus.Continuing));
            Assert.That(fire.Update(second, 0), Is.EqualTo(HTNOperatorStatus.Continuing));
            second.SetValue(fire.TargetKey, new EntityCoordinates(map.MapUid, 0, 70));
            Assert.That(fire.Update(second, 0), Is.EqualTo(HTNOperatorStatus.Finished));
            Assert.That(fire.Update(first, 0), Is.EqualTo(HTNOperatorStatus.Continuing));

            em.DeleteEntity(target);
            Assert.That(fire.Update(first, 0), Is.EqualTo(HTNOperatorStatus.Failed));
            Assert.That(move.Update(first, 0), Is.EqualTo(HTNOperatorStatus.Failed));
            var pilot = second.GetValue<EntityUid>(NPCBlackboard.Owner);
            em.GetComponent<ShipSteererComponent>(pilot).Status = ShipSteeringStatus.InRange;
            Assert.That(move.Update(second, 0), Is.EqualTo(HTNOperatorStatus.Finished));
            move.ConditionalShutdown(first);
            move.PlanShutdown(first);
            Assert.That(second.GetValue<ShipMoveStopReason>("ShipMoveStopReason"), Is.EqualTo(ShipMoveStopReason.Arrived));
            move.ConditionalShutdown(second);
            Assert.That(second.ContainsKey("ShipMoveStopReason"), Is.False);
            fire.PlanShutdown(first);
            fire.PlanShutdown(second);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task InteractionDoesNotWaitForDeletedTargetDuringCooldown()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var user = em.SpawnEntity(null, map.GridCoords);
            var target = em.SpawnEntity(null, map.GridCoords);
            var board = new NPCBlackboard();
            var op = new InteractWithOperator { TargetKey = "Target" };
            op.Initialize(em.EntitySysManager);
            board.SetValue(NPCBlackboard.Owner, user);
            board.SetValue(op.TargetKey, target);
            var delay = server.System<UseDelaySystem>();
            delay.SetLength(user, TimeSpan.FromSeconds(5));
            delay.TryResetDelay(user);
            Assert.That(op.Update(board, 0), Is.EqualTo(HTNOperatorStatus.Continuing));
            em.DeleteEntity(target);
            Assert.That(op.Update(board, 0), Is.EqualTo(HTNOperatorStatus.Failed));
            board.Remove<EntityUid>(op.TargetKey);
            Assert.That(op.Update(board, 0), Is.EqualTo(HTNOperatorStatus.Failed));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task MovementUsesDockPortalAndRejectsLostTarget()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        var em = server.EntMan;
        var move = new MoveToOperator();
        var board = new NPCBlackboard();
        var check = new CoordinatesNotInRangePrecondition { TargetKey = move.TargetKey, RangeKey = move.RangeKey };
        var paths = server.System<PathfindingSystem>();
        EntityUid other = default;
        var portal = -1;
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            var grid = maps.CreateGridEntity(map.MapId);
            other = grid.Owner;
            server.System<SharedTransformSystem>().SetWorldPosition(grid, new Vector2(5, 0));
            for (var i = 0; i < 5; i++)
            {
                maps.SetTile(map.Grid, new Vector2i(i, 0), map.Tile.Tile);
                maps.SetTile(grid, new Vector2i(i, 0), map.Tile.Tile);
            }
            move.Initialize(em.EntitySysManager);
            check.Initialize(em.EntitySysManager);
            board.SetValue(NPCBlackboard.Owner, em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.5f, 0.5f)));
            board.SetValue(move.RangeKey, 0.2f);
            board.SetValue(move.TargetKey, new EntityCoordinates(other, 3.5f, 0.5f));
            Assert.That(paths.TryCreatePortal(new EntityCoordinates(map.Grid, 4.5f, 0.5f),
                new EntityCoordinates(other, 0.5f, 0.5f), out portal), Is.True);
        });
        await server.WaitRunTicks(35);
        Task<(bool Valid, Dictionary<string, object> Effects)> plan = null;
        await server.WaitPost(() => { plan = move.Plan(board, default); });
        await server.WaitRunTicks(8);
        var result = await plan.WaitAsync(TimeSpan.FromSeconds(5));
        await server.WaitAssertion(() =>
        {
            Assert.That(result.Valid, Is.True);
            Assert.That(result.Effects.ContainsKey(move.DirectMoveTargetKey), Is.False);
            var route = (PathResultEvent) result.Effects[move.PathfindKey];
            Assert.That(route.Path.Any(node => node.GraphUid == other), Is.True);
            Assert.That(paths.RemovePortal(portal), Is.True);
            Assert.That(check.IsMet(board), Is.True);
            em.DeleteEntity(other);
            Assert.That(check.IsMet(board), Is.False);
            move.Startup(board);
            Assert.That(move.Update(board, 0), Is.EqualTo(HTNOperatorStatus.Failed));
            move.ConditionalShutdown(board);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NewlySpawnedAnimalStartsBreedingScheduleAtSpawn()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            var now = server.Timing.CurTime;
            var uid = server.EntMan.SpawnEntity("MobCow", map.GridCoords);
            var animal = server.EntMan.GetComponent<ReproductiveComponent>(uid);
            // Use an interval shorter than the elapsed round time without simulating a long round.
            var interval = TimeSpan.FromTicks(1);
            animal.MinBreedAttemptInterval = animal.MaxBreedAttemptInterval = interval;
            var system = server.System<AnimalHusbandrySystem>();
            system.Update(0f);
            Assert.That(animal.NextBreedAttempt, Is.EqualTo(now + interval));
            system.Update(0f);
            Assert.That(animal.NextBreedAttempt, Is.EqualTo(now + interval));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SteeringAvoidsWallsAndSeparatesOnlyFromMovingAllies()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            var em = server.EntMan;
            var physics = server.System<SharedPhysicsSystem>();
            var steering = server.System<NPCSteeringSystem>();
            server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, new Vector2i(-1, 0), map.Tile.Tile);
            em.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, -0.5f, 0.5f));
            var npc = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.25f, 0.5f));
            var ally = em.SpawnEntity("MobHuman", new EntityCoordinates(map.Grid, 0.75f, 0.5f));
            // Humans normally pass through each other. Give the ally a blocking fixture.
            var fixture = em.GetComponent<FixturesComponent>(ally).Fixtures["fix1"];
            physics.AddCollisionLayer(ally, "fix1", fixture, (int) CollisionGroup.Impassable);
            em.EnsureComponent<ActiveNPCComponent>(npc);
            var route = steering.Register(npc, new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            route.DirectMove = true;
            physics.SetLinearVelocity(npc, Vector2.UnitX);
            physics.SetLinearVelocity(ally, Vector2.UnitX);

            steering.Update(0.1f);
            Assert.That(route.Danger[0], Is.EqualTo(0.25f).Within(0.001f));
            Assert.That(route.Danger[route.Danger.Length / 2], Is.Positive);

            physics.SetLinearVelocity(ally, -Vector2.UnitX);
            steering.Update(0.1f);
            Assert.That(route.Danger[0], Is.Zero);
            Assert.That(route.Danger[route.Danger.Length / 2], Is.Positive);
        });
        await pair.CleanReturnAsync();
    }

    [TestCase(false, false)]
    [TestCase(true, true)]
    public async Task SmashObstacle(bool armed, bool inCombat)
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var map = await pair.CreateTestMap();
        await server.WaitAssertion(() =>
        {
            server.System<SharedMapSystem>().SetTile(map.Grid, map.Grid.Comp, new Vector2i(1, 0), map.Tile.Tile);
            var window = em.SpawnEntity("Window", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            var damage = em.GetComponent<DamageableComponent>(window);
            var origin = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var npc = em.SpawnEntity("MobHuman", origin);
            em.EnsureComponent<ActiveNPCComponent>(npc);
            var weaponUid = npc;
            if (armed)
            {
                weaponUid = em.SpawnEntity("Crowbar", origin);
                Assert.That(server.System<SharedHandsSystem>().TryPickupAnyHand(npc, weaponUid), Is.True);
            }

            var weapon = em.GetComponent<MeleeWeaponComponent>(weaponUid);
            weapon.NextAttack = default; // Skip the cooldown from picking up the weapon.
            var combat = server.System<SharedCombatModeSystem>();
            combat.SetInCombatMode(npc, inCombat);

            // Supply a blocked path node so the pathfinder cannot route around the window.
            var steering = server.System<NPCSteeringSystem>();
            var route = steering.Register(npc, new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            route.Flags = PathFlags.Smashing;
            var (layer, mask) = server.System<SharedPhysicsSystem>().GetHardCollision(window);
            var data = new PathfindingData(PathfindingBreadcrumbFlag.None, layer, mask, 50f);
            route.CurrentPath.Enqueue(new PathPoly(map.Grid, Vector2i.Zero, 1, new Box2(1, 0, 2, 1), data));

            steering.Update(1f / 30f);
            var firstHit = damage.TotalDamage;
            Assert.That(firstHit.Float(), Is.Positive);
            Assert.That(weapon.Attacking, Is.True);
            Assert.That(combat.IsInCombatMode(npc), Is.EqualTo(inCombat));

            steering.Update(1f / 30f);
            Assert.That(damage.TotalDamage, Is.EqualTo(firstHit));
            Assert.That(route.Status, Is.EqualTo(SteeringStatus.Moving));
            Assert.That(route.CurrentPath, Has.Count.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task CompoundRecursion()
    {
        var pool = await PoolManager.GetServerClient();
        var server = pool.Server;

        await server.WaitIdleAsync();

        var htnSystem = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<HTNSystem>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();

        await server.WaitAssertion(() =>
        {
            var counts = new Dictionary<string, int>();

            foreach (var compound in protoManager.EnumeratePrototypes<HTNCompoundPrototype>())
            {
                Count(compound, counts, htnSystem, protoManager);
                counts.Clear();
            }
        });

        await pool.CleanReturnAsync();
    }

    private static void Count(HTNCompoundPrototype compound, Dictionary<string, int> counts, HTNSystem htnSystem, IPrototypeManager protoManager)
    {
        foreach (var branch in compound.Branches)
        {
            foreach (var task in branch.Tasks)
            {
                if (task is HTNCompoundTask compoundTask)
                {
                    var count = counts.GetOrNew(compound.ID);
                    count++;

                    // Compound tasks marked with AllowRecursion are only evaluated once
                    if (counts.ContainsKey(compound.ID) && compound.AllowRecursion)
                        continue;

                    Assert.That(count, Is.LessThan(50));
                    counts[compound.ID] = count;
                    Count(protoManager.Index<HTNCompoundPrototype>(compoundTask.Task), counts, htnSystem, protoManager);
                }
            }
        }
    }
}
