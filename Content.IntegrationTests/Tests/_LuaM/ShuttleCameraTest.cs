/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Server._LuaM.Shuttles;
using Content.Server.Examine;
using Content.Server.Shuttles.Components;
using Content.Shared._LuaM.Shuttles;
using Content.Shared.Shuttles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class ShuttleCameraTest
{
    [Test]
    public async Task SwitchExamineAndRelease()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var server = pair.Server;
        var entities = server.EntMan;
        EntityUid marker = default;
        await server.WaitAssertion(() =>
        {
            var maps = server.System<SharedMapSystem>();
            for (var y = 0; y <= 24; y++)
                maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(0, y), map.Tile.Tile);

            var start = new EntityCoordinates(map.Grid, 0.5f, 0.5f);
            var user = entities.SpawnEntity("MobHuman", start);
            var helm = entities.SpawnEntity("ComputerShuttle", start);
            var target = entities.SpawnEntity("Crowbar", new EntityCoordinates(map.Grid, 0.5f, 24.5f));
            var eye = entities.GetComponent<EyeComponent>(user);
            var old = eye.Target;
            var cameras = server.System<ShuttleCameraSystem>();
            var examine = server.System<ExamineSystem>();
            void Select(ShuttleCameraView mode)
                => cameras.SetView((helm, entities.GetComponent<ShuttleConsoleComponent>(helm)), user, mode);

            Select(ShuttleCameraView.Front);
            Assert.That(entities.HasComponent<ShuttleCameraComponent>(user), Is.False);
            entities.EnsureComponent<PilotComponent>(user).Console = helm;
            Assert.That(examine.CanExamine(user, target), Is.False);
            Select(ShuttleCameraView.Front);
            Assert.That(eye.Target, Is.Not.Null);
            marker = eye.Target!.Value;
            var pose = entities.GetComponent<TransformComponent>(marker);
            Assert.That(pose.ParentUid, Is.EqualTo(map.Grid.Owner));
            Assert.That(pose.GridTraversal, Is.False);
            Assert.That(pose.LocalPosition.Y, Is.EqualTo(25.5f));
            Assert.That(examine.CanExamine(user, target), Is.True);

            var zoom = server.System<SharedContentEyeSystem>();
            zoom.SetZoom(user, new Vector2(0.75f));
            Assert.That(entities.GetComponent<ContentEyeComponent>(user).TargetZoom.X, Is.EqualTo(0.75f));
            zoom.SetZoom(user, new Vector2(9));
            Assert.That(entities.GetComponent<ContentEyeComponent>(user).TargetZoom.X, Is.EqualTo(4f));
            Assert.That(entities.GetComponent<EyeComponent>(marker).PvsScale, Is.EqualTo(4f));
            Select(ShuttleCameraView.Rear);
            Assert.That(examine.CanExamine(user, target), Is.False);
            Select(ShuttleCameraView.Left);
            Assert.That(pose.LocalPosition.X, Is.LessThan(0));
            Select(ShuttleCameraView.Right);
            Assert.That(pose.LocalPosition.X, Is.GreaterThan(1));
            Select(ShuttleCameraView.External);
            Assert.That(eye.Target, Is.EqualTo(marker));
            Assert.That(pose.LocalPosition, Is.EqualTo(map.Grid.Comp.LocalAABB.Center));
            var hull = server.System<ShuttleHullSystem>();
            var tiles = server.ResolveDependency<ITileDefinitionManager>();
            void Floor(int x, int y, string tile = "Plating")
                => maps.SetTile(map.Grid, map.Grid.Comp, new Vector2i(x, y), new Tile(tiles[tile].TileId));

            EntityUid Place(int x, int y, string prototype = "WallSolid")
            {
                Floor(x, y);
                return entities.SpawnEntity(prototype, new EntityCoordinates(map.Grid, x + 0.5f, y + 0.5f));
            }

            bool Hidden(int x, int y) => hull.CachedPlate(map.Grid, new Vector2i(x, y));

            // A bare deck is exposed. Enclose the target with real walls instead of floor tiles.
            Assert.That(Hidden(0, 24), Is.False);
            Place(-1, 24);
            Place(1, 24);
            Place(0, 23);
            Place(0, 25);
            Assert.That(Hidden(0, 24), Is.True);
            Assert.That(examine.CanExamine(user, target), Is.False);

            Place(-1, 4);
            Place(0, 3);
            Place(0, 5);
            Place(0, 4, "WallPlastitaniumCapital");
            Place(1, 4, "WallPlastitaniumCapital");
            Assert.That(Hidden(0, 4), Is.True);
            var armor = Place(1, 4, "WallArmorAddonSolid");
            server.System<SharedTransformSystem>().SetLocalRotation(armor, new Angle(-Math.PI / 2));
            Assert.That(Hidden(1, 4), Is.False);
            Assert.That(Hidden(0, 4), Is.False);
            Floor(2, 4);
            Assert.That(Hidden(0, 4), Is.False);
            Place(3, 4);
            Assert.That(Hidden(0, 4), Is.True);

            Place(0, 10, "WallShuttleDiagonal");
            for (var y = 9; y <= 11; y++)
            {
                Place(1, y);
                if (y != 11)
                    Place(-1, y);
                if (y != 10)
                    Place(0, y);
            }
            Assert.That(Hidden(0, 10), Is.False);
            Floor(-1, 11);
            Assert.That(Hidden(0, 10), Is.True);

            // Recessed engine behind two exposed tiles, with and without a catwalk.
            var drive = Place(0, 20, "Thruster");
            Place(-1, 20);
            for (var x = 0; x <= 2; x++)
            {
                Place(x, 19);
                Place(x, 21);
            }
            Floor(1, 20);
            Floor(2, 20, "FloorHullReinforced");
            Assert.That(Hidden(2, 20), Is.False);
            Assert.That(Hidden(1, 20), Is.False);
            Assert.That(Hidden(0, 20), Is.False);
            Assert.That(examine.CanExamine(user, drive), Is.True);
            Place(1, 20, "Catwalk");
            Floor(2, 20, "Lattice");
            Assert.That(Hidden(1, 20), Is.False);
            Assert.That(Hidden(0, 20), Is.False);
            Place(3, 20, "ShuttleWindow");
            Assert.That(Hidden(3, 20), Is.False);
            Assert.That(Hidden(1, 20), Is.True);
            Assert.That(Hidden(0, 20), Is.True);
            Assert.That(examine.CanExamine(user, drive), Is.False);

            Select(ShuttleCameraView.Helm);
            Assert.That(eye.PvsScale, Is.EqualTo(4f));
            Assert.That(eye.Target, Is.EqualTo(old));
            Assert.That(entities.HasComponent<ShuttleCameraComponent>(user), Is.False);
            Select(ShuttleCameraView.Left);
            entities.RemoveComponent<PilotComponent>(user);
            zoom.SetZoom(user, new Vector2(4));
            Assert.That(entities.GetComponent<ContentEyeComponent>(user).TargetZoom.X, Is.LessThan(4f));
            Assert.That(eye.Target, Is.EqualTo(old));
        });
        await server.WaitRunTicks(2);
        await server.WaitAssertion(() => Assert.That(entities.EntityExists(marker), Is.False));
        await pair.CleanReturnAsync();
    }
}
