/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Numerics;
using Content.Client.Viewport;
using Content.IntegrationTests.Pair;
using Content.Server._CE.ZLevels.Core;
using Content.Shared._SCM.Throwing;
using Content.Shared._WG.PlanetCities;
using Content.Shared._WG.Planets;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Systems;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class ZLevelInteractionTests
{
    private static (EntityUid Lower, EntityUid Upper, Tile Floor) Floors(TestPair pair)
    {
        var server = pair.Server;
        var entities = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var maps = server.System<SharedMapSystem>();
        var lower = maps.CreateMap(out _);
        var upper = maps.CreateMap(out _);
        var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
        Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [lower] = 0, [upper] = 1 }), Is.True);
        foreach (var map in new[] { lower, upper })
        {
            entities.EnsureComponent<WGPlanetLayerComponent>(map);
            var grid = entities.EnsureComponent<MapGridComponent>(map);
            grid.CanSplit = false;
            for (var x = -2; x <= 2; x++)
            for (var y = -2; y <= 2; y++)
                maps.SetTile(map, grid, new Vector2i(x, y), floor);
        }

        entities.EnsureComponent<WGPlanetCityGridComponent>(upper).City = "WGCityVerdansk"; // SCM
        return (lower, upper, floor);
    }

    [TestCase(true, false)]
    [TestCase(false, false)]
    [TestCase(true, true)]
    public async Task PullFollowsOnlyThroughAnOpenCityStair(bool up, bool closeOpening)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var pulling = server.System<PullingSystem>();
        EntityUid actor = default, patient = default, from = default, to = default;
        await server.WaitAssertion(() =>
        {
            var (lower, upper, floor) = Floors(pair);
            var grid = entities.GetComponent<MapGridComponent>(upper);
            maps.SetTile(upper, grid, Vector2i.Zero, Tile.Empty);
            entities.SpawnEntity("MonoCEZLevelLadderRMCFull", new EntityCoordinates(lower, new Vector2(0.5f)));
            from = up ? lower : upper;
            to = up ? upper : lower;
            actor = entities.SpawnEntity(ViewerProto, new EntityCoordinates(from, new Vector2(0.5f, up ? 0.75f : 0.25f)));
            patient = entities.SpawnEntity(ViewerProto, new EntityCoordinates(from, new Vector2(-0.4f, 0.5f)));
            if (up)
                server.System<MobStateSystem>().ChangeMobState(patient, MobState.Critical);
            Assert.That(pulling.TryStartPull(actor, patient), Is.True);
            Assert.That(levels.TryMove(actor, up ? 1 : -1), Is.True);
            if (closeOpening)
                maps.SetTile(upper, grid, Vector2i.Zero, floor);
        });

        await server.WaitRunTicks(4);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<TransformComponent>(actor).MapUid, Is.EqualTo(to));
            Assert.That(entities.GetComponent<TransformComponent>(patient).MapUid, Is.EqualTo(closeOpening ? from : to));
            Assert.That(entities.GetComponent<PullerComponent>(actor).Pulling, Is.EqualTo(closeOpening ? (EntityUid?) null : patient));
            Assert.That(entities.GetComponent<PullableComponent>(patient).Puller, Is.EqualTo(closeOpening ? (EntityUid?) null : actor));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task PickupDropAndShotsUseTheCurrentFloorAfterReturn()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var levels = server.System<CEZLevelsSystem>();
        var hands = server.System<SharedHandsSystem>();
        var interactions = server.System<SharedInteractionSystem>();
        var guns = server.System<SharedGunSystem>();
        EntityUid actor = default, weapon = default;
        EntityCoordinates here = default, above = default;
        await server.WaitAssertion(() =>
        {
            var (lower, upper, _) = Floors(pair);
            here = new EntityCoordinates(lower, new Vector2(0.5f));
            above = new EntityCoordinates(upper, new Vector2(0.5f));
            actor = entities.SpawnEntity(ViewerProto, here);
            var item = entities.SpawnEntity("Crowbar", above.Offset(Vector2.UnitX));
            Assert.That(hands.TryPickupAnyHand(actor, item), Is.False);
            interactions.UserInteraction(actor, here, item);
            Assert.That(hands.IsHolding(actor, item), Is.False);
            Assert.That(levels.TryMoveUp(actor), Is.True);
            interactions.UserInteraction(actor, above.Offset(Vector2.UnitX), item);
            Assert.That(hands.IsHolding(actor, item), Is.True);
            Assert.That(hands.TryDrop(actor, item, here), Is.False);
            Assert.That(server.System<PredictedThrowSystem>().ThrowHeldItem(actor, here.Offset(Vector2.UnitX)), Is.False);
            Assert.That(hands.IsHolding(actor, item), Is.True);
            Assert.That(hands.TryDrop(actor, item, above.Offset(Vector2.UnitX)), Is.True);

            weapon = entities.SpawnEntity("WeaponPistolViper", above);
            Assert.That(hands.TryPickup(actor, weapon), Is.True);
            guns.SetBoltClosed(weapon, entities.GetComponent<ChamberMagazineAmmoProviderComponent>(weapon), true, actor);
        });

        // The Viper's melee cooldown also vetoes shots after equipping it.
        await server.WaitRunTicks(pair.SecondsToTicks(1.5f));
        await server.WaitAssertion(() =>
        {
            var gun = entities.GetComponent<GunComponent>(weapon);
            Assert.That(gun.NextFire, Is.LessThanOrEqualTo(server.Timing.CurTime));
            Assert.That(entities.GetComponent<MeleeWeaponComponent>(weapon).NextAttack,
                Is.LessThanOrEqualTo(server.Timing.CurTime));
            var target = entities.SpawnEntity(ViewerProto, here.Offset(Vector2.UnitX * 2f));
            int Ammo()
            {
                var count = new GetAmmoCountEvent();
                entities.EventBus.RaiseLocalEvent(weapon, ref count);
                return count.Count;
            }

            var ammo = Ammo();
            Assert.That(ammo, Is.Positive);
            guns.AttemptShoot(actor, weapon, gun, here.Offset(Vector2.UnitX * 2f));
            guns.AttemptShoot(actor, weapon, gun, above.Offset(Vector2.UnitX * 2f), target);
            Assert.That(Ammo(), Is.EqualTo(ammo));
            Assert.That(gun.NextFire, Is.LessThanOrEqualTo(server.Timing.CurTime));
            Assert.That(levels.TryMoveDown(actor), Is.True);
            Assert.That(hands.IsHolding(actor, weapon), Is.True);
            guns.AttemptShoot(actor, weapon, gun, here.Offset(Vector2.UnitX * 2f), target);
            Assert.That(Ammo(), Is.LessThan(ammo));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RotatedDeckAndSparseCityDoNotHideLowerPasses()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();
        await server.WaitAssertion(() =>
        {
            var map = maps.CreateMap(out var id);
            entities.EnsureComponent<WGPlanetLayerComponent>(map);
            var city = entities.EnsureComponent<MapGridComponent>(map);
            var floor = new Tile(tiles[FloorTile].TileId);
            var view = new Box2(-1.8f, -1.8f, 1.8f, 1.8f);
            maps.SetTile(map, city, new Vector2i(12, 12), floor);
            Assert.That(ScalingViewport.WgNothingInView(entities, map, view), Is.True);
            maps.SetTile(map, city, new Vector2i(1, 0), floor);
            Assert.That(ScalingViewport.WgNothingInView(entities, map, view), Is.False);
            maps.SetTile(map, city, new Vector2i(1, 0), Tile.Empty);
            var loose = entities.SpawnEntity("Crowbar", new EntityCoordinates(map, Vector2.Zero));
            Assert.That(ScalingViewport.WgNothingInView(entities, map, view), Is.False);
            entities.DeleteEntity(loose);
            Assert.That(ScalingViewport.WgNothingInView(entities, map, view), Is.True);

            var deck = maps.CreateGridEntity(id);
            deck.Comp.CanSplit = false;
            for (var x = -4; x <= 4; x++)
            for (var y = -4; y <= 4; y++)
                maps.SetTile(deck, deck.Comp, new Vector2i(x, y), floor);
            Assert.That(ScalingViewport.WgNothingInView(entities, map, view), Is.False);
            foreach (var degrees in new[] { 0, 90, 180, 45 })
            {
                server.System<SharedTransformSystem>().SetLocalRotation(deck.Owner, Angle.FromDegrees(degrees));
                var cell = new Vector2i(1, 0);
                Assert.That(ScalingViewport.HasViewOpening(maps, tiles, map, view), Is.False);
                maps.SetTile(deck, deck.Comp, cell, new Tile(tiles["Lattice"].TileId));
                Assert.That(ScalingViewport.HasViewOpening(maps, tiles, map, view), Is.True);
                maps.SetTile(deck, deck.Comp, cell, Tile.Empty);
                Assert.That(ScalingViewport.HasViewOpening(maps, tiles, map, view), Is.True);
                maps.SetTile(deck, deck.Comp, cell, floor);
                Assert.That(ScalingViewport.HasViewOpening(maps, tiles, map, view.Enlarged(5f)), Is.True);
            }
        });
        await pair.CleanReturnAsync();
    }
}
