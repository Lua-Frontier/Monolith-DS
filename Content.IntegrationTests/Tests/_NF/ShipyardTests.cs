using System.Linq;
using Content.Server.Cargo.Systems;
// SCM-start
using Content.Server._Mono.AlertLevel;
using Content.Server._NF.SectorServices;
using Content.Server._NF.Shipyard.Systems;
using Content.Server.Hands.Systems;
using Content.Server.Shuttles.Systems;
using Content.Shared.Interaction;
using Content.Shared.Shuttles.Components;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared._Mono.Ships.Components;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard;
using Content.Shared._SCM.Shipyard;
// SCM-end
using Content.Shared._NF.Shipyard.Prototypes;
using Robust.Server.GameObjects;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._NF;

[TestFixture]
public sealed class ShipyardTest
{
    // SCM-start
    [Test]
    public async Task FactionVouchersAndProgression()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            var yard = entities.System<ShipyardSystem>();
            var tiers = entities.System<VesselTierSystem>();
            foreach (var proto in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
                if (proto.Abstract || !proto.TryComp<ShipyardVoucherComponent>(out var card, entities.ComponentFactory)
                    || card.CompanyName is not ("TSF" or "PDV"))
                    continue;

                Assert.That(card.RedemptionsLeft, Is.EqualTo(1), proto.ID);
                Assert.That(card.DestroyOnEmpty, Is.False, proto.ID);
                Assert.That(card.Cooldown, Is.EqualTo(TimeSpan.Zero), proto.ID);
            }
            var host = entities.SpawnEntity(null, MapCoordinates.Nullspace);
            var sector = entities.System<SectorServiceSystem>();
            if (!sector.GetServiceEntity().IsValid())
                entities.EnsureComponent<StationSectorServiceHostComponent>(host);
            var war = entities.GetComponent<WarLevelComponent>(sector.GetServiceEntity());

            AttemptShipyardShuttlePurchaseEvent Attempt(string id)
            {
                var ev = new AttemptShipyardShuttlePurchaseEvent(host, prototypes.Index<VesselPrototype>(id));
                entities.EventBus.RaiseEvent(EventSource.Local, ref ev);
                return ev;
            }

            void CheckVoucher(string id, ShipyardConsoleUiKey key, params string[] vessels)
            {
                var voucher = entities.SpawnEntity(id, MapCoordinates.Nullspace);
                Assert.That(yard.GetAvailableShuttles(host, key, targetId: voucher).available, Is.EquivalentTo(vessels));
                foreach (var vessel in vessels)
                {
                    Assert.That(tiers.TryGetTierLimit(vessel, out var tier), Is.True);
                    Assert.That(tier.Limit, Is.EqualTo(2));
                    Assert.That(Attempt(vessel).UnlockIn, Is.GreaterThan(TimeSpan.Zero));
                }
            }

            CheckVoucher("ShipVoucherTsfT3", ShipyardConsoleUiKey.Security, "TSFNPolaris", "TSFMCRising");
            CheckVoucher("ShipVoucherPdvT3", ShipyardConsoleUiKey.BlackMarket, "Europa", "KortikR");
            foreach (var id in new[] { "VSKFracture", "VSKFracture", "Dagger" })
            {
                Assert.That(Attempt(id).Cancelled, Is.False);
                var uid = entities.SpawnEntity(null, MapCoordinates.Nullspace);
                entities.EnsureComponent<VesselComponent>(uid).VesselId = id;
            }

            Assert.That(Attempt("Banshee").Cancelled, Is.True);
            Assert.That(Attempt("Layak").Cancelled, Is.False);
            Assert.That(Attempt("Centipede").Cancelled, Is.False);
            Assert.That(Attempt("Luda").Cancelled, Is.True);
            war.Pending = true;
            Assert.That(Attempt("Luda").Cancelled, Is.False);
            Assert.That(Attempt("Saturn").Cancelled, Is.False);
            war.Pending = false;
            war.PostWar = true;
            Assert.That(Attempt("Saturn").Cancelled, Is.False);
            war.PostWar = false;
            war.White = true;
            Assert.That(Attempt("Luda").Cancelled, Is.True);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task SpentVoucherStillTogglesHelm()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var grid = map.Grid.Owner;
            var user = entities.SpawnEntity("MobHuman", map.GridCoords);
            var key = entities.SpawnEntity("ShipVoucherTsfT0", map.GridCoords);
            entities.GetComponent<ShipyardVoucherComponent>(key).RedemptionsLeft = 0;
            Assert.That(entities.System<HandsSystem>().TryPickupAnyHand(user, key), Is.True);

            var deed = entities.EnsureComponent<ShuttleDeedComponent>(grid);
#pragma warning disable RA0002 // SCM: reproduce the deed created by the shipyard on purchase.
            deed.ShuttleUid = grid;
            deed.PurchasedWithVoucher = true;
            deed.PurchaseVoucherUid = key.ToString();
#pragma warning restore RA0002
            var console = entities.SpawnEntity(null, map.GridCoords);
            var component = entities.EnsureComponent<ShuttleConsoleLockComponent>(console);
            var locks = entities.System<ShuttleConsoleLockSystem>();
            locks.SetShuttleId(console, grid.ToString(), component);
            Assert.That(locks.GetEffectiveLockState(console, component), Is.True);
            foreach (var locked in new[] { false, true })
            {
                entities.EventBus.RaiseLocalEvent(console, new AfterInteractUsingEvent(user, key, console, map.GridCoords, true));
                Assert.That(locks.GetEffectiveLockState(console, component), Is.EqualTo(locked));
            }
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task CheckAllShuttleGrids()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entManager = server.ResolveDependency<IEntityManager>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var mapLoader = entManager.System<MapLoaderSystem>();
        var map = entManager.System<MapSystem>();

        await server.WaitPost(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var vessel in protoManager.EnumeratePrototypes<VesselPrototype>())
                {
                    map.CreateMap(out var mapId);

                    try
                    {
                        Assert.That(mapLoader.TryLoadGrid(mapId, vessel.ShuttlePath, out var shuttle));
                        Assert.That(shuttle.HasValue, Is.True);
                        Assert.That(entManager.HasComponent<MapGridComponent>(shuttle.Value), Is.True);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"Failed to load shuttle {vessel.ShuttlePath}", ex);
                    }

                    try
                    {
                        map.DeleteMap(mapId);
                    }
                    catch (Exception ex)
                    {
                        throw new Exception($"Failed to delete map {vessel.ShuttlePath}", ex);
                    }
                }
            });
        });
        await server.WaitRunTicks(1);
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task NoShipyardShipArbitrage()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        var entManager = server.ResolveDependency<IEntityManager>();
        var mapLoader = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<MapLoaderSystem>();
        var map = entManager.System<MapSystem>();
        var protoManager = server.ResolveDependency<IPrototypeManager>();
        var pricing = server.ResolveDependency<IEntitySystemManager>().GetEntitySystem<PricingSystem>();

        await server.WaitAssertion(() =>
        {
            Assert.Multiple(() =>
            {
                foreach (var vessel in protoManager.EnumeratePrototypes<VesselPrototype>())
                {
                    map.CreateMap(out var mapId);
                    double appraisePrice = 0;

                    Assert.That(mapLoader.TryLoadGrid(mapId, vessel.ShuttlePath, out var shuttle));
                    Assert.That(entManager.HasComponent<MapGridComponent>(shuttle.Value), Is.True);

                    pricing.AppraiseGrid(shuttle.Value, null, (uid, price) =>
                    {
                        appraisePrice += price;
                    });

                    var idealMinPrice = appraisePrice * vessel.MinPriceMarkup;

                    Assert.That(vessel.Price, Is.AtLeast(idealMinPrice),
                        $"Arbitrage possible on {vessel.ID}. Minimal price should be {idealMinPrice}, {(vessel.MinPriceMarkup - 1.0f) * 100}% over the appraise price ({appraisePrice}).");
                    
                    map.DeleteMap(mapId);
                }
            });
        });

        await pair.CleanReturnAsync();
    }
}
