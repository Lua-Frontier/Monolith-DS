using System.Numerics;
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

// -- У открытой техники водитель сидит у левого борта: справа на экране при виде вниз, слева при виде вверх,
// -- на дальней стороне при виде вправо и на ближней при виде влево
[TestFixture]
public sealed class VehicleSeatSideTest
{
    // LuaM-start
    [Test]
    public async Task InteriorSeatsKeepTheirSideWhenTurning()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var prototypes = server.ResolveDependency<IPrototypeManager>();
        var factory = server.ResolveDependency<IComponentFactory>();

        await server.WaitAssertion(() =>
        {
            var pairs = 0;
            foreach (var proto in prototypes.EnumeratePrototypes<EntityPrototype>())
            {
                if (proto.Abstract || !proto.TryComp<VehicleInteriorComponent>(out var interior, factory))
                    continue;

                Assert.That(proto.TryComp<StrapSlotsComponent>(out var slots, factory), Is.True, proto.ID);
                var count = slots!.Offsets.Count;
                var offsets = interior.SeatOffsets;
                foreach (var dir in new[] { Direction.South, Direction.North, Direction.East, Direction.West })
                    Assert.That(offsets[dir], Has.Count.EqualTo(count), $"{proto.ID} {dir}");

                // Сравниваем только пары в одном поперечном ряду.
                var south = offsets[Direction.South];
                var north = offsets[Direction.North];
                var east = offsets[Direction.East];
                var west = offsets[Direction.West];
                for (var i = 0; i < count; i++)
                {
                    for (var j = 0; j < count; j++)
                    {
                        if (south[i].Y != south[j].Y || north[i].Y != north[j].Y || south[i].X <= south[j].X)
                            continue;

                        var label = $"{proto.ID} seats {i}, {j}";
                        Assert.That(north[i].X, Is.LessThan(north[j].X), label);
                        Assert.That(east[i].Y, Is.GreaterThan(east[j].Y), label);
                        Assert.That(west[i].Y, Is.LessThan(west[j].Y), label);
                        pairs++;
                    }
                }
            }

            Assert.That(pairs, Is.Positive);
        });

        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task DriverSitsOnLeftSide()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var protoMan = server.ResolveDependency<IPrototypeManager>();
        var factory = server.ResolveDependency<IComponentFactory>();

        await server.WaitAssertion(() =>
        {
            var checkedAny = false;
            foreach (var proto in protoMan.EnumeratePrototypes<EntityPrototype>())
            {
                if (proto.Abstract ||
                    !proto.TryComp<VehicleRiderVisualsComponent>(out var riders, factory) ||
                    !proto.TryComp<VehicleSeatsComponent>(out var seats, factory) ||
                    !proto.TryComp<StrapSlotsComponent>(out var slots, factory) || slots.Offsets.Count != 2)
                {
                    continue;
                }

                var driver = seats.DriverSeat;
                var other = 1 - driver;

                // -- Посадка друг за другом (квадроцикл): борта у мест общие, правило не применимо
                if (riders.SeatOffsets.TryGetValue(Direction.South, out var south) && south.Count == 2)
                {
                    var delta = south[driver] - south[other];
                    if (MathF.Abs(delta.X) <= MathF.Abs(delta.Y))
                        continue;
                }

                checkedAny = true;
                Assert.Multiple(() =>
                {
                    Check(proto.ID, riders, Direction.South, driver, other, (d, o) => d.X > o.X);
                    Check(proto.ID, riders, Direction.North, driver, other, (d, o) => d.X < o.X);
                    Check(proto.ID, riders, Direction.East, driver, other, (d, o) => d.Y > o.Y);
                    Check(proto.ID, riders, Direction.West, driver, other, (d, o) => d.Y < o.Y);
                });
            }

            Assert.That(checkedAny, Is.True);
        });

        await pair.CleanReturnAsync();
    }

    private static void Check(string id, VehicleRiderVisualsComponent riders, Direction dir, int driver, int other,
        Func<Vector2, Vector2, bool> onLeftSide)
    {
        Assert.That(riders.SeatOffsets.TryGetValue(dir, out var offsets) && offsets.Count == 2, Is.True,
            $"{id}: no seat offsets for {dir}");
        Assert.That(onLeftSide(offsets![driver], offsets[other]), Is.True,
            $"{id}: driver is not on the left side when facing {dir}");
    }
}
