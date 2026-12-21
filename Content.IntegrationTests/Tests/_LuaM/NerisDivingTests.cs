/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Collections.Generic;
using System.Numerics;
using Content.Server._WG.Liquids;
using Content.Server._WG.Planets;
using Content.Server.Body.Systems;
using Content.Server.Parallax;
using Content.Shared._LuaM.CCVar;
using Content.Shared._WG.Liquids;
using Content.Shared._WG.Planets;
using Content.Shared.Actions;
using Content.Shared.Atmos;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Inventory;
using Content.Shared.Maps;
using Content.Shared.Parallax.Biomes;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using static Content.IntegrationTests.Tests._WG.Planets.PlanetFixture;

namespace Content.IntegrationTests.Tests._LuaM;

// Adapted from Wolfgate's OceanTest for Monolith-DS.
[TestFixture]
public sealed class NerisDivingTests
{
    private static readonly ProtoId<WGPlanetSurfacePrototype> Neris = "WGSurfaceNeris";

    [TestCase("MobHuman", false)]
    [TestCase("MobHuman", true)]
    [TestCase("MobFeroxi", false)]
    public async Task SubmergedBreathing(string species, bool useTank)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var grid = (await pair.CreateTestMap()).Grid;
        var maps = server.System<SharedMapSystem>();
        var tiles = server.ResolveDependency<ITileDefinitionManager>();
        var diver = EntityUid.Invalid;
        var holdsBreath = species == "MobHuman" && !useTank;
        float OxygenDamage() => entities.GetComponent<DamageableComponent>(diver).Damage.DamageDict
            .GetValueOrDefault("Asphyxiation").Float();

        await server.WaitAssertion(() =>
        {
            entities.EnsureComponent<WGSwimBelowComponent>(grid);
            maps.SetTile(grid, Vector2i.Zero, new Tile(tiles["WGChannelBed"].TileId));
            var coords = maps.GridTileToLocal(grid, grid.Comp, Vector2i.Zero);
            diver = entities.SpawnEntity(species, coords);
            if (species == "MobFeroxi")
                Assert.That(server.System<WGLiquidSystem>().SwimmingModifiers(diver), Is.EqualTo((1.15f, 0.5f)));
            if (!useTank)
                return;

            var inventory = server.System<InventorySystem>();
            var mask = entities.SpawnEntity("ClothingMaskBreath", coords);
            var tank = entities.SpawnEntity("EmergencyOxygenTankFilled", coords);
            Assert.That(inventory.TryEquip(diver, mask, "mask", silent: true, force: true), Is.True);
            Assert.That(inventory.TryEquip(diver, tank, "belt", silent: true, force: true), Is.True);
            Assert.That(server.System<InternalsSystem>().ToggleInternals(diver, diver, force: true), Is.True);
        });

        await RunWorldSeconds(pair, 10f);
        var stamina = entities.GetComponent<StaminaComponent>(diver);
        Assert.That(OxygenDamage(), Is.Zero);
        Assert.That(stamina.StaminaDamage, Is.EqualTo(holdsBreath ? 50f : 0f).Within(0.1f));

        await RunWorldSeconds(pair, 10f);
        Assert.That(OxygenDamage(), Is.Zero);
        Assert.That(WGSwimming.Reserve(stamina) <= 0f, Is.EqualTo(holdsBreath));

        await RunWorldSeconds(pair, 10f);
        Assert.That(stamina.Critical, Is.False);
        if (holdsBreath)
        {
            Assert.That(WGSwimming.Reserve(stamina), Is.Zero);
            Assert.That(OxygenDamage(), Is.Positive);
        }
        else
        {
            Assert.That(stamina.StaminaDamage, Is.Zero);
            Assert.That(OxygenDamage(), Is.Zero);
        }

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SwimActionCrossesOnlyOpenWater()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var biomes = server.System<BiomeSystem>();
        var ocean = server.System<WGOceanSystem>();
        var water = server.System<WGLiquidSystem>();
        var turf = server.System<TurfSystem>();
        var maps = server.System<SharedMapSystem>();
        var actions = server.System<SharedActionsSystem>();
        var timing = server.ResolveDependency<IGameTiming>();
        var layers = new List<EntityUid>();
        var diver = EntityUid.Invalid;
        var below = EntityUid.Invalid;
        var action = EntityUid.Invalid;

        void Swim(bool ascending)
        {
            var swim = entities.GetComponent<InstantActionComponent>(action);
            Assert.That(swim.AttachedEntity, Is.EqualTo(diver));
            Assert.That(swim.Toggled, Is.EqualTo(ascending));
            actions.PerformAction(diver, null, action, swim, swim.BaseEvent, timing.CurTime, false);
            Assert.That(swim.Toggled, Is.EqualTo(ascending), "Swim must finish its stroke before crossing.");
        }

        await EnableFeature(pair);
        await server.WaitAssertion(() =>
        {
            server.CfgMan.SetCVar(LuaMCVars.PlanetNeris, true);
            var proto = server.ResolveDependency<IPrototypeManager>().Index(Neris);
            var built = server.System<WGPlanetNetworkSystem>().BuildNetwork(proto, Vector2.Zero, "Neris", null);
            Assert.That(built, Is.Not.Null);
            var network = entities.GetComponent<WGPlanetNetworkComponent>(built!.Value);
            layers.AddRange(network.Layers);
            Assert.That(network.LowerLayers, Has.Count.EqualTo(1));
            below = network.LowerLayers[0];
            var ground = layers[0];
            var biome = entities.GetComponent<BiomeComponent>(ground);
            var grid = entities.GetComponent<MapGridComponent>(ground);
            var index = Vector2i.Zero;
            for (var x = -96; x <= 96 && index == Vector2i.Zero; x += 4)
            for (var y = -96; y <= 96; y += 4)
            {
                var cell = new Vector2i(x, y);
                if (biomes.TryGetBiomeTile(ground, grid, cell, out var tile) &&
                    turf.GetContentTileDefinition(tile.Value).WGLiquidDepth >= WGSwimming.MinimumDepth)
                {
                    index = cell;
                    break;
                }
            }

            Assert.That(index, Is.Not.EqualTo(Vector2i.Zero), "No deep water found on Neris.");
            biomes.WgLoadStairsLanding((ground, biome, grid), index);
            var coords = maps.GridTileToLocal(ground, grid, index);
            var bridge = entities.SpawnEntity("Catwalk", coords);
            diver = entities.SpawnEntity("MobHuman", coords);
            server.PlayerMan.SetAttachedEntity(pair.Player!, diver);
            ocean.Update(0f);
            Assert.That(ocean.TryCross(diver, false), Is.False);
            Assert.That(entities.HasComponent<WGSwimmerActionComponent>(diver), Is.False);
            entities.DeleteEntity(bridge);
            water.Refresh(diver);
            water.Update(0f);
            ocean.Update(0f);
            action = entities.GetComponent<WGSwimmerActionComponent>(diver).Action!.Value;

            var bed = entities.GetComponent<MapGridComponent>(below);
            biomes.WgLoadStairsLanding((below, entities.GetComponent<BiomeComponent>(below), bed), index);
            var wall = entities.SpawnEntity("WallReinforced", maps.GridTileToLocal(below, bed, index));
            Assert.That(ocean.TryCross(diver, false), Is.False);
            entities.DeleteEntity(wall);
            Swim(false);
        });

        await RunWorldSeconds(pair, 2f);
        await server.WaitAssertion(() =>
        {
            var xform = entities.GetComponent<TransformComponent>(diver);
            Assert.That(xform.MapUid, Is.EqualTo(below));
            var breath = new InhaleLocationEvent();
            entities.EventBus.RaiseLocalEvent(diver, ref breath);
            Assert.That(breath.Gas?.GetMoles(Gas.WaterVapor), Is.Positive);
            Assert.That(breath.Gas?.GetMoles(Gas.Oxygen), Is.Zero);
            var supplied = new GasMixture(0.5f);
            var gear = new InhaleLocationEvent(supplied);
            entities.EventBus.RaiseLocalEvent(diver, ref gear);
            Assert.That(gear.Gas, Is.SameAs(supplied));

            var wall = entities.SpawnEntity("WallReinforced", new EntityCoordinates(layers[0], xform.LocalPosition));
            Assert.That(ocean.TryCross(diver, true), Is.False);
            entities.DeleteEntity(wall);
            Swim(true);
        });

        await RunWorldSeconds(pair, 2f);
        Assert.That(entities.GetComponent<TransformComponent>(diver).MapUid, Is.EqualTo(layers[0]));
        Assert.That(entities.GetComponent<InstantActionComponent>(action).Toggled, Is.False);
        await Teardown(pair, layers);
        await pair.CleanReturnAsync();
    }
}
