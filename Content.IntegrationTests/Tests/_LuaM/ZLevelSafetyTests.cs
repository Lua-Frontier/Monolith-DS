/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System;
using System.Numerics;
using Content.Server._CE.ZLevels.Core;
using Content.Server._CE.ZLevels.Core.Components;
using Content.Server._LuaM.Planets;
using Content.Server.Shuttles.Components;
using Content.Server.Shuttles.Systems;
using Content.Shared._CE.ZLevels.Core.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class ZLevelSafetyTests
{
    [Test]
    public async Task RejectedBatchLeavesBothNetworksIntact()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        await server.WaitAssertion(() =>
        {
            var network = levels.CreateMapNetwork();
            var other = levels.CreateMapNetwork();
            var lower = maps.CreateMap(out _);
            var upper = maps.CreateMap(out _);
            var middle = maps.CreateMap(out _, runMapInit: false);
            var foreign = maps.CreateMap(out _);
            var spare = maps.CreateMap(out _);
            Assert.That(levels.TryAddMapsIntoNetwork(network, new() { [lower] = -1, [upper] = 1 }), Is.True);
            Assert.That(levels.TryAddMapsIntoNetwork(other, new() { [foreign] = 0 }), Is.True);

            Assert.That(levels.TryAddMapsIntoNetwork(network, new() { [middle] = 0, [foreign] = 2 }), Is.False);
            Assert.That(levels.TryAddMapsIntoNetwork(network, new() { [middle] = 0, [spare] = 1 }), Is.False);
            Assert.That(levels.TryAddMapsIntoNetwork(network, new() { [middle] = 0, [spare] = 0 }), Is.False);
            Assert.That(levels.TryGetMapAtDepth(network.Owner, 0, out _), Is.False);
            Assert.That(entities.HasComponent<CEZMapComponent>(middle), Is.False);
            Assert.That(maps.IsInitialized(middle), Is.False);
            Assert.That(levels.TryGetMapNetwork(foreign, out var owner) && owner.Owner == other.Owner, Is.True);
            Assert.That(levels.TryGetMapAtDepth(other.Owner, 0, out var retained) && retained == foreign, Is.True);

            var bottom = entities.GetComponent<CEZMapComponent>(lower);
            var top = entities.GetComponent<CEZMapComponent>(upper);
            Assert.That(levels.GetAllMapsAbove((lower, bottom)), Is.EqualTo(new[] { upper }));
            Assert.That(levels.TryAddMapsIntoNetwork(network, new() { [middle] = 0 }), Is.True);
            Assert.That(maps.IsInitialized(middle), Is.True);
            Assert.That(bottom.MapAbove, Is.EqualTo(middle));
            Assert.That(top.MapBelow, Is.EqualTo(middle));
            Assert.That(levels.GetAllMapsBelow((upper, top)), Is.EqualTo(new[] { middle, lower }));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SecondHullContinuesFallingAfterLosingPrimary()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var docks = server.System<DockingSystem>();
        EntityUid gap = default, lead = default, survivor = default, passenger = default;
        Entity<DockingComponent> port = default;
        float progress = 0;
        await server.WaitAssertion(() =>
        {
            var lower = maps.CreateMap(out _);
            var upper = maps.CreateMap(out var upperId);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [lower] = 0, [upper] = 1 }), Is.True);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            var first = maps.CreateGridEntity(upperId);
            var second = maps.CreateGridEntity(upperId);
            lead = first.Owner;
            survivor = second.Owner;
            maps.SetTile(first, first.Comp, Vector2i.Zero, floor);
            maps.SetTile(second, second.Comp, new Vector2i(0, -1), floor);
            entities.EnsureComponent<ShuttleComponent>(lead);
            entities.EnsureComponent<ShuttleComponent>(survivor);
            var a = entities.SpawnEntity(null, new EntityCoordinates(lead, new Vector2(0.5f)));
            var coords = new EntityCoordinates(survivor, new Vector2(0.5f, -0.5f));
            var b = entities.SpawnEntity(null, coords);
            server.System<SharedTransformSystem>().SetLocalRotation(b, Angle.FromDegrees(180));
            port = (a, entities.AddComponent<DockingComponent>(a));
            docks.Dock(port, (b, entities.AddComponent<DockingComponent>(b)), noEvent: true);
            passenger = entities.SpawnEntity(ViewerProto, coords);
            Assert.That(levels.TryEnterTransit(first, startProgress: 0.7f), Is.True);
            gap = entities.GetComponent<TransformComponent>(lead).MapUid!.Value;
            Assert.That(entities.GetComponent<TransformComponent>(survivor).MapUid, Is.EqualTo(gap));
            var faller = entities.GetComponent<CEZGridFallerComponent>(lead);
            faller.GravityTime = TimeSpan.Zero;
            faller.Velocity = 0.15f;
        });

        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            progress = entities.GetComponent<CEZPhysicsComponent>(survivor).LocalPosition;
            Assert.That(progress, Is.InRange(0.5f, 0.7f));
            docks.Undock(port);
            entities.DeleteEntity(lead);
        });

        await server.WaitRunTicks(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.GetComponent<CEZTransitMapComponent>(gap).PrimaryGrid, Is.EqualTo(survivor));
            Assert.That(entities.GetComponent<TransformComponent>(passenger).GridUid, Is.EqualTo(survivor));
            Assert.That(entities.GetComponent<CEZPhysicsComponent>(survivor).LocalPosition, Is.GreaterThan(0.5f).And.LessThan(progress));
            Assert.That(entities.GetComponent<CEZGridFallerComponent>(survivor).Velocity, Is.GreaterThanOrEqualTo(0.15f));
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SmallDebrisBreaksOnlyWithoutPassengers()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        await EnableFeature(pair);
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var levels = server.System<CEZLevelsSystem>();
        var containers = server.System<SharedContainerSystem>();
        await server.WaitAssertion(() =>
        {
            var lower = maps.CreateMap(out _);
            var upper = maps.CreateMap(out var upperId);
            Assert.That(levels.TryAddMapsIntoNetwork(levels.CreateMapNetwork(), new() { [lower] = 0, [upper] = 1 }), Is.True);
            var ground = entities.EnsureComponent<MapGridComponent>(lower);
            var floor = new Tile(server.ResolveDependency<ITileDefinitionManager>()[FloorTile].TileId);
            for (var i = 0; i < 3; i++)
            {
                var cell = new Vector2i(i * 5, 0);
                maps.SetTile(lower, ground, cell, floor);
                var fragment = maps.CreateGridEntity(upperId);
                maps.SetTile(fragment, fragment.Comp, cell, floor);
                entities.AddComponent<LuaMFallingGridFragmentComponent>(fragment);
                var coords = new EntityCoordinates(fragment, (Vector2) cell + new Vector2(0.5f));
                if (i != 0)
                {
                    var passenger = entities.SpawnEntity(ViewerProto, coords);
                    if (i == 2)
                    {
                        var locker = entities.SpawnEntity(null, coords);
                        var container = containers.EnsureContainer<Container>(locker, "locker");
                        Assert.That(containers.Insert(passenger, container), Is.True);
                        Assert.That(entities.GetComponent<TransformComponent>(passenger).ParentUid, Is.EqualTo(locker));
                    }
                }

                Assert.That(levels.TryEnterTransit(fragment, startProgress: 0.1f), Is.True);
                Assert.That(levels.SetTransitAltitude(fragment, -0.1f), Is.True);
                Assert.That(entities.IsQueuedForDeletion(fragment), Is.EqualTo(i == 0));
            }
        });
        await pair.CleanReturnAsync();
    }
}
