/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using System.Collections.Generic;
using Content.Server._LuaM.Nebula;
using Content.Server.Atmos.Piping.Binary.Components;
using Content.Server.Atmos.Piping.Trinary.Components;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.Nodes;
using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared.Atmos;
using Content.Server.Power.Components;
using Content.Shared._LuaM.Nebula;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Atmos.Piping.Unary.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class NimbusShipyardTest
{
    [Test]
    public async Task NimbusFillsItsFourCanistersOnShipPower()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var em = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var units = new List<EntityUid>();
        var tanks = new List<GasCanisterComponent>();
        EntityUid ship = default;
        MapId map = default;

        await server.WaitAssertion(() =>
        {
            var vessel = server.ProtoMan.Index<VesselPrototype>("Nimbus");
            var root = maps.CreateMap(out map);
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(map, vessel.ShuttlePath, out var loaded), Is.True);
            ship = loaded.Value.Owner;

            var query = em.EntityQueryEnumerator<NebulaMiningComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var device, out var transform))
            {
                if (transform.GridUid != ship)
                    continue;

                Assert.That(transform.Anchored, Is.True);
                units.Add(uid);
                if (device.Role == NebulaMachine.Compressor)
                    device.Enabled = true;
            }

            Assert.That(units.Count, Is.EqualTo(9));
            var canisters = em.EntityQueryEnumerator<GasCanisterComponent, TransformComponent>();
            while (canisters.MoveNext(out var uid, out var tank, out var transform))
            {
                if (transform.GridUid == ship && transform.Anchored &&
                    em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID == "StorageCanister")
                {
                    Assert.That(tank.Air.TotalMoles, Is.Zero);
                    tanks.Add(tank);
                }
            }

            Assert.That(tanks.Count, Is.EqualTo(4));
            // Four intakes only exceed one compressor's capacity in a hazardous cloud.
            var cloud = em.SpawnEntity("AmbientSpaceFieldNebula", new EntityCoordinates(root, 0, 0));
            em.GetComponent<AmbientSpaceFieldComponent>(cloud).Weathers.Add("NebulaVeil");
        });

        await pair.RunTicksSync(450);
        await server.WaitAssertion(() =>
        {
            var appearance = server.System<SharedAppearanceSystem>();
            Assert.Multiple(() =>
            {
                foreach (var uid in units)
                {
                    var name = em.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID;
                    Assert.That(em.GetComponent<ApcPowerReceiverComponent>(uid).Powered, Is.True, $"{name} has no power");
                    appearance.TryGetData<bool>(uid, NebulaMiningVisuals.Active, out var active);
                    Assert.That(active, Is.True, $"{name} is idle");
                }

                foreach (var tank in tanks)
                    Assert.That(tank.Air.TotalMoles, Is.Positive);
            });
            var nodes = server.System<NodeContainerSystem>();
            PipeNode Port(EntityUid id, string name)
            {
                Assert.That(nodes.TryGetNode(id, name, out PipeNode port), Is.True);
                return port;
            }

            var compressor = units.Find(uid => em.GetComponent<NebulaMiningComponent>(uid).Role == NebulaMachine.Compressor);
            var manifold = Port(compressor, "outlet").NodeGroup;
            var filters = em.EntityQueryEnumerator<GasFilterComponent, TransformComponent>();
            EntityUid oxygen = default;
            while (filters.MoveNext(out var uid, out var filter, out var transform))
            {
                if (transform.GridUid == ship && filter.FilteredGas == Gas.Oxygen)
                    oxygen = uid;
            }

            var inlet = Port(oxygen, "inlet").NodeGroup;
            Assert.That(inlet, Is.Not.SameAs(manifold));
            var valves = em.EntityQueryEnumerator<GasValveComponent, TransformComponent>();
            var connected = false;
            while (valves.MoveNext(out var uid, out var valve, out var transform))
            {
                if (transform.GridUid == ship && !valve.Open &&
                    Port(uid, "outlet").NodeGroup == manifold && Port(uid, "inlet").NodeGroup == inlet)
                    connected = true;
            }

            Assert.That(connected, Is.True, "The closed bypass must connect the filling rack to the filter bank.");
            maps.DeleteMap(map);
        });
        await pair.CleanReturnAsync();
    }
}
