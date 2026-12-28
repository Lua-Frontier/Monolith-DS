using System.Collections.Generic;
// SCM-start
using Content.Server._WG.PlanetPois;
using Content.Server.GameTicking;
using Robust.Shared.GameObjects;
// SCM-end
using Content.Server.Procedural;
using Content.Shared.Procedural;
using Content.Shared.Procedural.DungeonGenerators; // SCM
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests.Procedural;

[TestOf(typeof(DungeonSystem))]
public sealed class DungeonTests
{
    // SCM-start
    private const string ScienceRoom = "NFScience17x5b";
    private const string ResearchSite = "WGPoiVerdaResearch";

    [Test]
    public async Task VerdaAtlasSurvivesRoundStart()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Dirty = true });
        var server = pair.Server;
        var em = server.EntMan;
        var ticker = server.System<GameTicker>();
        var dungeons = server.System<DungeonSystem>();
        var maps = server.System<SharedMapSystem>();
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var room = prototypes.Index<DungeonRoomPrototype>(ScienceRoom);
        var loading = Task.CompletedTask;
        await server.WaitPost(() =>
        {
            loading = server.System<WGPlanetPoiSystem>().WarmAtlasesAsync(
                prototypes.Index<DungeonConfigPrototype>(ResearchSite));
        });
        for (var i = 0; i < 400 && !loading.IsCompleted; i++)
            await server.WaitRunTicks(5);
        Assert.That(loading.IsCompleted, Is.True);
        await loading;

        var atlas = EntityUid.Invalid;
        await server.WaitAssertion(() =>
        {
            var query = em.AllEntityQueryEnumerator<DungeonAtlasTemplateComponent>();
            while (query.MoveNext(out var uid, out var template))
            {
                if (template.Path == room.AtlasPath)
                    atlas = uid;
            }

            Assert.That(atlas, Is.Not.EqualTo(EntityUid.Invalid));
            Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.PreRoundLobby));
            ticker.StartRound(true);
            Assert.That(ticker.RunLevel, Is.EqualTo(GameRunLevel.InRound));
            Assert.That(em.IsQueuedForDeletion(atlas), Is.False, "The lobby atlas is still needed in the round.");
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            Assert.That(maps.GetMap(dungeons.GetOrCreateTemplate(room)), Is.EqualTo(atlas));
            ticker.RestartRound();
            Assert.That(em.EntityExists(atlas), Is.False);
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task ReplacingQueuedAtlasInSameTick()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var dungeons = server.System<DungeonSystem>();
        var maps = server.System<SharedMapSystem>();
        var room = server.ResolveDependency<IPrototypeManager>().Index<DungeonRoomPrototype>(ScienceRoom);
        await server.WaitAssertion(() =>
        {
            var old = maps.GetMap(dungeons.GetOrCreateTemplate(room));
            server.EntMan.QueueDeleteEntity(old);
            var replacement = maps.GetMap(dungeons.GetOrCreateTemplate(room));
            Assert.That(replacement, Is.Not.EqualTo(old));
            Assert.That(maps.GetMap(dungeons.GetOrCreateTemplate(room)), Is.EqualTo(replacement));
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

    [Test]
    public async Task TestDungeonRoomPackBounds()
    {
        await using var pair = await PoolManager.GetServerClient();
        var protoManager = pair.Server.ResolveDependency<IPrototypeManager>();

        await pair.Server.WaitAssertion(() =>
        {
            var sizes = new HashSet<Vector2i>();

            foreach (var proto in protoManager.EnumeratePrototypes<DungeonRoomPrototype>())
            {
                sizes.Add(proto.Size);
                sizes.Add(new Vector2i(proto.Size.Y, proto.Size.X));
            }

            foreach (var pack in protoManager.EnumeratePrototypes<DungeonRoomPackPrototype>())
            {
                var rooms = new List<Box2>();

                for (var i = 0; i < pack.Rooms.Count; i++)
                {
                    var room = pack.Rooms[i];
                    var bounds = (Box2) room;

                    for (var j = 0; j < rooms.Count; j++)
                    {
                        var existing = rooms[j];
                        Assert.That(!existing.Intersects(bounds), $"Found overlapping rooms {i} and {j} in DungeonRoomPack {pack.ID}");
                    }

                    rooms.Add(bounds);

                    // Inclusive of upper bounds as it's the edge
                    Assert.That(room.Left >= 0 &&
                                room.Bottom >= 0 &&
                                room.Right <= pack.Size.X &&
                                room.Top <= pack.Size.Y, $"Found invalid room {room} on DungeonRoomPack {pack.ID}");

                    // Assert that anything exists at this size
                    var rotated = new Vector2i(room.Size.Y, room.Size.X);

                    Assert.That(sizes.Contains(room.Size) || sizes.Contains(rotated), $"Didn't find any dungeon room prototypes for {room.Size} on {pack.ID} index {i}");
                }
            }
        });

        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task TestDungeonPresets()
    {
        await using var pair = await PoolManager.GetServerClient();
        var protoManager = pair.Server.ResolveDependency<IPrototypeManager>();

        await pair.Server.WaitAssertion(() =>
        {
            var sizes = new HashSet<Vector2i>();

            foreach (var pack in protoManager.EnumeratePrototypes<DungeonRoomPackPrototype>())
            {
                sizes.Add(pack.Size);
                sizes.Add(new Vector2i(pack.Size.Y, pack.Size.X));
            }

            // SCM-start
            var expeditionPresets = new HashSet<ProtoId<DungeonPresetPrototype>>();
            foreach (var configId in new[] { "NFPlanetBase", "NFHaunted" })
            {
                var config = protoManager.Index<DungeonConfigPrototype>(configId);
                foreach (var layer in config.Layers)
                {
                    if (layer is PrefabDunGen prefab)
                        expeditionPresets.UnionWith(prefab.Presets);
                }
            }

            Assert.That(expeditionPresets, Is.Not.Empty);
            foreach (var preset in protoManager.EnumeratePrototypes<DungeonPresetPrototype>())
            {
                if (expeditionPresets.Contains(preset.ID))
                {
                    Assert.That(preset.ExpeditionRoomPack, Is.Not.Null, preset.ID);
                    var extra = preset.ExpeditionRoomPack.GetValueOrDefault();
                    Assert.That(extra.Bottom, Is.GreaterThanOrEqualTo(0), preset.ID);
                    Assert.That(sizes, Does.Contain(extra.Size), preset.ID);

                    var floor = preset.ExpeditionFloorPacks!;
                    Assert.That(floor, Has.Count.EqualTo(3), preset.ID);
                    Assert.That(floor[0], Is.EqualTo(new Box2i(-8, -8, 9, 9)), preset.ID);
                    for (var i = 1; i < floor.Count; i++)
                    {
                        var wing = floor[i];
                        Assert.That(wing.Size, Is.EqualTo(extra.Size), preset.ID);
                        // Keep both 5x7 stair pads clear through all four rotations.
                        Assert.That(wing.Right <= -17 || wing.Left >= 18 || wing.Top <= -17 || wing.Bottom >= 18,
                            $"Wing {wing} obstructs the ring in {preset.ID}");
                        for (var j = 0; j < i; j++)
                        {
                            var other = floor[j];
                            Assert.That(wing.Right + 3 <= other.Left || other.Right + 3 <= wing.Left ||
                                        wing.Top + 3 <= other.Bottom || other.Top + 3 <= wing.Bottom,
                                $"Insufficient corridor space between {wing} and {other} in {preset.ID}");
                        }
                    }

                    foreach (var pack in preset.RoomPacks)
                    {
                        Assert.That(pack.Size, Is.EqualTo(extra.Size), preset.ID);
                        Assert.That(pack.Right + 3 <= extra.Left || extra.Right + 3 <= pack.Left ||
                                    pack.Top + 3 <= extra.Bottom || extra.Top + 3 <= pack.Bottom,
                            $"No corridor space between {pack} and {extra} in {preset.ID}");
                    }

                    foreach (var variant in protoManager.EnumeratePrototypes<DungeonRoomPackPrototype>())
                    {
                        if (variant.Size != extra.Size)
                            continue;

                        var baseRooms = preset.RoomPacks.Count * variant.Rooms.Count;
                        Assert.That(baseRooms, Is.EqualTo(15), preset.ID);
                        Assert.That(baseRooms + variant.Rooms.Count, Is.EqualTo(18), preset.ID);
                        Assert.That(floor.Count * variant.Rooms.Count, Is.EqualTo(9), preset.ID);
                    }
                }
                // SCM-end

                for (var i = 0; i < preset.RoomPacks.Count; i++)
                {
                    var pack = preset.RoomPacks[i];

                    // Assert that anything exists at this size
                    var rotated = new Vector2i(pack.Size.Y, pack.Size.X);

                    Assert.Multiple(() =>
                    {
                        Assert.That(sizes.Contains(pack.Size) || sizes.Contains(rotated), $"Didn't find any dungeon room prototypes for {pack.Size} for {preset.ID} index {i}");
                        Assert.That(pack.Bottom, Is.GreaterThanOrEqualTo(0), "All dungeon room packs need their y-axis to be above 0!");
                    });
                }
            }
        });

        await pair.CleanReturnAsync();
    }
}
