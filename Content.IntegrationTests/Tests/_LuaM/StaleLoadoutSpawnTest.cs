using System.Collections.Generic;
using Content.Server.Station.Systems;
using Content.Shared.Inventory;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

/// <summary>
/// A saved loadout can still hold a group the role dropped or an item taken out of a group;
/// the character must spawn without them, so items moved to a shop can't be had from an old profile.
/// </summary>
[TestFixture]
public sealed class StaleLoadoutSpawnTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: playTimeTracker
  id: PlayTimeStaleLoadoutTester

- type: loadout
  id: StaleTestJumpsuit
  equipment:
    jumpsuit: ClothingUniformJumpsuitColorGrey

- type: loadout
  id: StaleTestShoes
  equipment:
    shoes: ClothingShoesColorBlack

- type: loadout
  id: StaleTestGlasses
  equipment:
    eyes: ClothingEyesGlassesSunglasses

- type: loadoutGroup
  id: StaleTesterJumpsuit
  name: generic-unknown
  loadouts:
  - StaleTestJumpsuit

- type: loadoutGroup
  id: StaleTesterGlasses
  name: generic-unknown
  loadouts:
  - StaleTestGlasses

- type: roleLoadout
  id: JobStaleLoadoutTester
  groups:
  - StaleTesterJumpsuit

- type: job
  id: StaleLoadoutTester
  playTimeTracker: PlayTimeStaleLoadoutTester
";

    [Test]
    public async Task StaleLoadoutItemsDoNotSpawn()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var spawning = entities.System<StationSpawningSystem>();
        var inventory = entities.System<InventorySystem>();
        var map = await pair.CreateTestMap();

        await server.WaitAssertion(() =>
        {
            var loadout = new RoleLoadout("JobStaleLoadoutTester");
            // the shoes were taken out of the jumpsuit group, the glasses group was dropped from the role
            loadout.SelectedLoadouts["StaleTesterJumpsuit"] = new List<Loadout>
            {
                new() { Prototype = "StaleTestJumpsuit" },
                new() { Prototype = "StaleTestShoes" },
            };
            loadout.SelectedLoadouts["StaleTesterGlasses"] = new List<Loadout>
            {
                new() { Prototype = "StaleTestGlasses" },
            };

            var profile = new HumanoidCharacterProfile();
            profile.SetLoadout(loadout);

            var tester = spawning.SpawnPlayerMob(map.GridCoords, job: "StaleLoadoutTester", profile, station: null);

            var spawned = new Dictionary<string, string>();
            var slots = inventory.GetSlotEnumerator(tester);
            while (slots.NextItem(out var item, out var slot))
            {
                spawned[slot.Name] = entities.GetComponent<MetaDataComponent>(item).EntityPrototype!.ID;
            }

            Assert.Multiple(() =>
            {
                Assert.That(spawned.GetValueOrDefault("jumpsuit"), Is.EqualTo("ClothingUniformJumpsuitColorGrey"), "the valid loadout item didn't spawn");
                Assert.That(spawned.ContainsKey("shoes"), Is.False, "an item taken out of its group still spawned");
                Assert.That(spawned.ContainsKey("eyes"), Is.False, "an item from a group the role dropped still spawned");
            });

            entities.DeleteEntity(tester);
        });

        await pair.CleanReturnAsync();
    }
}
