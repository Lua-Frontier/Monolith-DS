/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Linq;
// LuaM-start
using System.Collections.Generic;
using Moq;
using Robust.Shared.Network;
using Robust.Shared.Player;
// LuaM-end
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Content.Server._LuaM.Guidebook;
using Content.Client._LuaM.Guidebook;
using Content.Shared._NF.Shipyard.Prototypes;
using Content.Shared.Guidebook;
using Content.Shared._LuaM.Guidebook;
using Content.Client.Guidebook;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class GuidebookCatalogTests
{
    [Test]
    public async Task StartingStationAppearsAlongsidePois()
    {
        await using var pair = await PoolManager.GetServerClient();
        await pair.Server.WaitAssertion(() =>
        {
            var configuration = pair.Server.ResolveDependency<IConfigurationManager>();
            var previous = configuration.GetCVar(CCVars.GameMap);
            var entities = pair.Server.ResolveDependency<IEntityManager>();
            var before = entities.EntityCount;
            try
            {
                // Select the real station metadata without loading its entities.
                configuration.SetCVar(CCVars.GameMap, "Frontier");
                var catalog = entities.System<GuidebookCatalogSystem>().BuildSnapshot();
                var station = catalog.Sites.Single(s => s.MapPath == "/Maps/_LuaM/Outpost/colossus_central.yml");
                Assert.That(station.Facilities, Is.Not.Empty);
                Assert.That(entities.EntityCount, Is.EqualTo(before));
            }
            finally { configuration.SetCVar(CCVars.GameMap, previous); }
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task CatalogIncludesResolvedVesselsWithoutSpawningMaps()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        await server.WaitPost(() =>
        {
            var entities = server.ResolveDependency<IEntityManager>();
            var prototypes = server.ResolveDependency<IPrototypeManager>();
            var countBefore = entities.EntityCount;
            var catalog = entities.System<GuidebookCatalogSystem>().BuildSnapshot();
            Assert.That(catalog.Sites, Is.Not.Empty, "Local Sandbox must show the standard sector's reference objects.");
            Assert.That(catalog.Shipyards.All(y => y.Locations.Count > 0), Is.True, "Unmapped admin consoles must not create extra catalogues.");
            Assert.That(catalog.StoreListings.Keys, Is.EquivalentTo(new[] { "VendingMachinePDVUplink", "VendingMachineTSFMCUplink", "VendingMachineMMCUplink", "VendingMachineSyndieContrabandPOI" }));
            Assert.That(catalog.Acquisitions.SelectMany(e => e.Offers).Select(o => o.Faction).Distinct(),
                Is.SubsetOf(new[] { "Авангард", "ТСФ", "СССП", "ЧВК Вайпер", "Колосс Централ", "ММС", "МЦ", "Наёмники" }));
            foreach (var group in catalog.Acquisitions.GroupBy(e => e.IdentityKey))
            {
                var offers = group.SelectMany(e => e.Offers).ToList();
                if (offers.Any(o => o.Faction == "Наёмники" && o.Method is "fabricator" or "vendor" or "loadout"))
                    Assert.That(offers.All(o => o.Faction == "Наёмники"), Is.True, group.First().PrototypeId);
            }
            Assert.That(catalog.Acquisitions.Where(e => e.PrototypeId == "ClothingOuterHardsuitScaf")
                .SelectMany(e => e.Offers).Select(o => o.Faction).Distinct(), Is.EquivalentTo(new[] { "Наёмники" }));
            var armed = catalog.Acquisitions.Where(e => e.Kind == "weapon" && e.Stats.Any(s => s.Label == "Темп")).ToList();
            Assert.That(armed.Any(e => e.Stats.Any(s => s.Label == "Штатный выстрел")), Is.True);
            Assert.That(armed.All(e => e.Stats.Any(s => s.Label == "Разброс")), Is.True);
            Assert.That(catalog.Acquisitions.Single(e => e.PrototypeId == "ClothingOuterHardsuitSecurityRed")
                .Offers.Any(o => o.Faction == "Колосс Централ"), Is.True, "The representative's selectable suit must not be missed.");
            Assert.That(catalog.Acquisitions.Single(e => e.PrototypeId == "ClothingOuterHardsuitMieyoCombat")
                .Offers.Any(o => o.SourceId.StartsWith("role:MMC") && o.Faction == "Колосс Централ"), Is.False,
                "MMC security role IDs must not match the CSEC prefix.");
            TestContext.Out.WriteLine("COLOSS: " + string.Join(", ", catalog.Acquisitions.Where(e => e.Offers.Any(o => o.Faction == "Колосс Централ")).Select(e => e.PrototypeId)));
            Assert.That(catalog.Vessels.Select(v => v.Id), Is.EquivalentTo(
                prototypes.EnumeratePrototypes<VesselPrototype>().Select(v => v.ID)));
            Assert.That(catalog.Vessels.Single(v => v.Id == "QJ270").Group, Is.EqualTo("Shipyard"));
            Assert.That(catalog.Vessels.Single(v => v.Id == "Snakelet").Purchasable, Is.False);
            Assert.That(catalog.Vessels.Single(v => v.Id == "Snakelet").Vouchers, Is.Not.Empty);
            TestContext.Out.WriteLine($"CATALOG: {catalog.Vessels.Count} vessels; {catalog.Equipment.Count} equipment variants; {catalog.MapNames.Count} maps.");
            Assert.That(catalog.Equipment, Is.Not.Empty);
            Assert.That(catalog.Shipyards, Is.Not.Empty);
            Assert.That(catalog.Vouchers.Single(v => v.PrototypeId == "ShipVoucherBalor").ConsoleType, Is.EqualTo("Custom"));
            Assert.That(catalog.Shipyards.Single(y => y.PrototypeId == "BalorCarrierComputer").ConsoleType, Is.EqualTo("Custom"));
            Assert.That(catalog.Shipyards.SelectMany(y => y.Vessels).Distinct(), Is.EquivalentTo(catalog.Vessels.Select(v => v.Id)),
                "Every current vessel must be reachable through its actual console, including carrier listings.");
            foreach (var yard in catalog.Shipyards)
                Assert.That(yard.Name, Is.EqualTo(prototypes.Index<EntityPrototype>(yard.PrototypeId).Name));
            Assert.That(catalog.Shipyards.Single(y => y.PrototypeId == "PDVMotleyAnneCarrierComputer").Vessels,
                Is.EquivalentTo(new[] { "Snakelet", "Inertia", "Mock" }));
            Assert.That(entities.EntityCount, Is.EqualTo(countBefore));
        });
        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [Test]
    public async Task CatalogQueuePreservesRecipientsAndCacheAfterFailedDelivery()
    {
        await using var pair = await PoolManager.GetServerClient();
        var system = pair.Server.System<GuidebookCatalogSystem>();

        static ICommonSession Session()
        {
            var session = new Mock<ICommonSession>();
            session.SetupGet(s => s.UserId).Returns(new NetUserId(Guid.NewGuid()));
            session.SetupGet(s => s.Channel).Returns(Mock.Of<INetChannel>(c => c.IsConnected));
            return session.Object;
        }

        var first = Session();
        var disconnected = Session();
        var last = Session();
        var failing = Session();
        var sent = new List<ICommonSession>();
        var attempts = new List<ICommonSession>();
        var failures = new List<(ICommonSession Session, Exception Error)>();
        var error = new InvalidOperationException("Simulated guidebook send failure");
        var snapshots = new List<GuidebookCatalog>();
        var failOnce = true;

        void Send(UpdateGuidebookCatalogEvent message, ICommonSession session)
        {
            attempts.Add(session);
            snapshots.Add(message.Data);
            if (session == failing && failOnce)
            {
                failOnce = false;
                throw error;
            }

            sent.Add(session);
        }

        void Process() => system.ProcessCatalog(Send, (session, ex) => failures.Add((session, ex)));

        await pair.Server.WaitAssertion(() =>
        {
            system.RequestCatalog(first);
            system.RequestCatalog(disconnected);
            system.RequestCatalog(last);
            system.InvalidateResources();
            // The reset clears the cooldown. The repeated request must retain its original place.
            system.RequestCatalog(first);
            Mock.Get(disconnected.Channel).SetupGet(c => c.IsConnected).Returns(false);

            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            while (attempts.Count == 0 && DateTime.UtcNow < deadline)
            {
                Process();
                System.Threading.Thread.Sleep(1);
            }

            // Allow one update per recipient even when serialization consumes the whole budget.
            for (var i = 0; i < 4; i++)
                Process();

            Assert.That(failures, Is.Empty);
            Assert.That(sent, Is.EqualTo(new[] { first, last }));
            Assert.That(snapshots[0].Vessels, Is.Not.Empty);
        });

        await pair.RunTicksSync(pair.Server.Timing.TickRate + 1);
        await pair.Server.WaitAssertion(() =>
        {
            sent.Clear();
            attempts.Clear();
            system.RequestCatalog(first);
            system.RequestCatalog(failing);
            system.RequestCatalog(last);
            Assert.That(attempts, Is.Empty);

            for (var i = 0; i < 4; i++)
                Process();

            Assert.That(attempts, Is.EqualTo(new[] { first, failing, last }));
            Assert.That(failures, Has.Count.EqualTo(1));
            Assert.That(failures[0].Session, Is.SameAs(failing));
            Assert.That(failures[0].Error, Is.SameAs(error));
            Assert.That(sent, Is.EqualTo(new[] { first, last }));
        });

        await pair.RunTicksSync(pair.Server.Timing.TickRate + 1);
        await pair.Server.WaitAssertion(() =>
        {
            system.RequestCatalog(failing);
            Process();
            Assert.That(sent, Is.EqualTo(new[] { first, last, failing }));
            Assert.That(snapshots, Is.All.SameAs(snapshots[0]));
            Assert.That(failures, Has.Count.EqualTo(1));
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task CatalogIsDeliveredToTheConnectedClient()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var system = pair.Client.ResolveDependency<IEntityManager>().System<GuidebookCatalogClientSystem>();
        await pair.Client.WaitPost(system.Request);
        // A snapshot is built across ticks, rather than blocking a player request.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
        while (system.Catalog == null && DateTime.UtcNow < deadline) await pair.RunTicksSync(5);
        await pair.Client.WaitAssertion(() =>
        {
            Assert.That(system.Catalog, Is.Not.Null);
            Assert.That(system.Catalog!.Vessels.Select(v => v.Id), Is.EquivalentTo(
                pair.Client.ResolveDependency<IPrototypeManager>().EnumeratePrototypes<VesselPrototype>().Select(v => v.ID)),
                "The catalogue follows current vessel prototypes, including newly added ships.");
            Assert.That(system.Catalog.Equipment.Any(e => e.Kind == "server"), Is.True);
            Assert.That(system.Catalog.Ammunition, Is.Not.Empty);
            Assert.That(system.Catalog.Ammunition, Does.Not.Contain("CartridgePistol"));
            Assert.That(system.Catalog.Drones, Is.Not.Empty);
            Assert.That(system.Catalog.Drones.SelectMany(d => d.Loot.Keys).Distinct(),
                Is.EquivalentTo(new[] { "ClothingBackpackDroneLootT1", "ClothingBackpackDroneLootT21", "ClothingBackpackDroneLootT22" }));
            Assert.That(system.Catalog.OreTables, Is.Not.Empty);
            Assert.That(system.Catalog.OreTables.Any(t => t.Id == "NFScrapMineralSoft"), Is.True,
                "The configured scrap asteroid family contains mineable ore and must not be dropped by name.");
            Assert.That(system.Catalog.OreTables.All(t => t.Probabilities.Values.Sum() <= 1.0001), Is.True);
            Assert.That(system.Catalog.Generators, Is.Not.Empty);
            Assert.That(system.Catalog.Hydroponics, Is.Not.Empty);
            var prototypes = pair.Client.ResolveDependency<IPrototypeManager>();
            var parser = pair.Client.ResolveDependency<DocumentParsingManager>();
            var entities = pair.Client.ResolveDependency<IEntityManager>();
            var before = entities.EntityCount;
            using (var ammo = new GuideAutoCatalogue())
            {
                Assert.That(ammo.TryParseTag(new() { ["Kind"] = "ammo" }, out _), Is.True);
                var caliber = ammo.Children.OfType<OptionButton>().Single();
                Assert.That(caliber.Visible, Is.True);
                Assert.That(caliber.ItemCount, Is.GreaterThan(2), "Reachable ammunition supplies the caliber filter without a manual ID list.");
            }
            foreach (var id in prototypes.Index(new ProtoId<GuideEntryPrototype>("ColossusCatalogue")).Children
                .Concat(new ProtoId<GuideEntryPrototype>[] { "ColossusBotany", "ColossusSurgery", "ColossusPower", "MechsBase", "ColossusArtifacts", "ColossusAnomalies", "ColossusMedicalFaction", "ColossusHandheldWeapons", "ColossusPersonalAmmo" }))
            {
                using var page = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical };
                Assert.That(parser.TryAddMarkup(page, id), Is.True, id.Id);
                page.Measure(new System.Numerics.Vector2(380, 100000));
                page.Arrange(new Robust.Shared.Maths.UIBox2(0, 0, 380, page.DesiredSize.Y));
            }
            Assert.That(entities.EntityCount, Is.EqualTo(before), "Closing catalogue pages releases their selected item sprites.");
        });
        GuidebookCatalog previous = null;
        // LuaM-start
        var deliveries = 0;
        void ObserveRefresh()
        {
            if (system.Catalog != null)
                deliveries++;
        }
        // LuaM-end
        await pair.Client.WaitPost(() =>
        {
            previous = system.Catalog;
            system.Updated += ObserveRefresh;
        });
        try
        {
            // LuaM-start
            var catalog = pair.Server.System<GuidebookCatalogSystem>();
            await pair.Server.WaitPost(catalog.InvalidateResources);
            await pair.RunTicksSync(3);
            // Cancel an unfinished rebuild with a client already waiting for it.
            await pair.Server.WaitPost(catalog.InvalidateResources);
            // LuaM-end
            var refreshDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(90);
            while ((system.Catalog == null || ReferenceEquals(system.Catalog, previous)) && DateTime.UtcNow < refreshDeadline)
                await pair.RunTicksSync(5);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(system.Catalog, Is.Not.Null);
                Assert.That(system.Catalog, Is.Not.SameAs(previous),
                    "An open catalogue must refresh after a server-side resource invalidation.");
                // LuaM-start
                Assert.That(deliveries, Is.EqualTo(1));
                Assert.That(system.Catalog.Equipment.Select(e => e.Id), Is.EqualTo(previous.Equipment.Select(e => e.Id)));
                Assert.That(system.Catalog.Acquisitions.Select(e => (e.PrototypeId, e.IdentityKey, e.Offers.Count)),
                    Is.EqualTo(previous.Acquisitions.Select(e => (e.PrototypeId, e.IdentityKey, e.Offers.Count))));
                Assert.That(system.Catalog.Drones.Select(d => d.MapPath), Is.EqualTo(previous.Drones.Select(d => d.MapPath)));
                // LuaM-end
            });

            // LuaM-start
            // A forced request after the cooldown must also drain the queue when no builder is active.
            await pair.RunTicksSync((int) Math.Ceiling(pair.Client.Timing.TickRate * 1.1) + 1);
            await pair.Client.WaitPost(() =>
            {
                previous = system.Catalog;
                system.Request(force: true);
            });
            await pair.RunTicksSync(10);
            await pair.Client.WaitAssertion(() =>
            {
                Assert.That(deliveries, Is.EqualTo(2));
                Assert.That(system.Catalog, Is.Not.Null.And.Not.SameAs(previous));
                Assert.That(system.Catalog.Vessels.Select(v => v.Id), Is.EqualTo(previous.Vessels.Select(v => v.Id)));
            });
            // LuaM-end
        }
        finally
        {
            await pair.Client.WaitPost(() => system.Updated -= ObserveRefresh);
        }
        await pair.CleanReturnAsync();
    }
}
