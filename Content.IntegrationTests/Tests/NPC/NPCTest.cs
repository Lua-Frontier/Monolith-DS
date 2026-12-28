using System.Collections.Generic;
using Content.Server.NPC.Components; // SCM
using Content.Server.NPC.HTN;
// SCM-start
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared.CombatMode;
using Content.Shared.Damage;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.NPC;
using Content.Shared.Weapons.Melee;
// SCM-end
using Robust.Shared.GameObjects;
// SCM-start
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics.Systems;
// SCM-end
using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.IntegrationTests.Tests.NPC;

[TestFixture]
public sealed class NPCTest
{
    // SCM-start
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
