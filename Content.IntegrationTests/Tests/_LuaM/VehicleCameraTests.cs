using System.Numerics;
using Content.Client.Movement.Systems;
using Content.Shared._LuaM.Buckle;
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Buckle;
using Content.Shared.Camera;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class VehicleCameraTests
{
    [Test]
    public async Task CameraCentersOnHullUntilRiderLeaves()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var rider = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var buckle = server.System<SharedBuckleSystem>();
        var entities = server.EntMan;
        EntityUid tank = default;
        EntityCoordinates start = default;

        void Board(int seat)
        {
            server.System<SharedTransformSystem>().SetCoordinates(rider, start);
            var slots = entities.GetComponent<StrapSlotsComponent>(tank);
            slots.Requested[rider] = seat;
            Assert.That(buckle.TryBuckle(rider, rider, tank));
            slots.Requested.Remove(rider);
        }

        await server.WaitAssertion(() =>
        {
            start = entities.GetComponent<TransformComponent>(rider).Coordinates;
            tank = entities.SpawnEntity("LuaMVehicleTankYutani", start);
            Board(0);
        });

        var netRider = entities.GetNetEntity(rider);
        var netTank = entities.GetNetEntity(tank);

        async Task CheckView(int? seat, bool external = false)
        {
            await pair.RunTicksSync(12);
            await client.WaitAssertion(() =>
            {
                var player = client.EntMan.GetEntity(netRider);
                var target = seat == null ? player : client.EntMan.GetEntity(netTank);
                if (seat != null)
                    Assert.That(client.EntMan.GetComponent<VehicleOccupantComponent>(player).Seat, Is.EqualTo(seat));
                else
                    Assert.That(client.EntMan.HasComponent<VehicleOccupantComponent>(player), Is.False);

                var eye = client.EntMan.GetComponent<EyeComponent>(player);
                Assert.That(eye.Target, Is.EqualTo(external ? (EntityUid?) target : null));
                var kick = client.EntMan.GetComponent<CameraRecoilComponent>(player);
                kick.BaseOffset = new Vector2(0.13f, -0.07f);
                client.System<ContentEyeSystem>().FrameUpdate(1f / 60f);
                client.System<EyeSystem>().FrameUpdate(1f / 60f);
                var view = client.ResolveDependency<IEyeManager>().CurrentEye;
                var expected = client.System<SharedTransformSystem>().GetMapCoordinates(target);
                Assert.That(view.Position.MapId, Is.EqualTo(expected.MapId));
                Assert.That(Vector2.Distance(view.Position.Position + view.Offset, expected.Position + kick.BaseOffset),
                    Is.LessThan(0.001f));
                kick.BaseOffset = Vector2.Zero;
            });
        }

        await CheckView(0);
        await server.WaitPost(() => server.System<SharedTransformSystem>().SetLocalRotationNoLerp(tank, Angle.FromDegrees(137)));
        await CheckView(0);
        await server.WaitAssertion(() => Assert.That(server.System<VehicleSeatsSystem>().SwitchSeat(
            (tank, entities.GetComponent<VehicleSeatsComponent>(tank)), rider, 1)));
        await CheckView(1);
        // Внешняя камера уже смотрит из центра. Смещение кресла второй раз не применяется.
        await server.WaitPost(() => server.System<SharedEyeSystem>().SetTarget(rider, tank));
        await CheckView(1, external: true);
        await server.WaitPost(() =>
        {
            server.System<SharedEyeSystem>().SetTarget(rider, null);
            server.System<SharedTransformSystem>().SetCoordinates(rider, start.Offset(new Vector2(2.5f, 0f)));
        });
        await CheckView(null);
        await server.WaitAssertion(() => Board(2));
        await CheckView(2);
        await server.WaitPost(() => buckle.Unbuckle(rider, rider));
        await CheckView(null);
        await server.WaitAssertion(() => Board(1));
        await CheckView(1);
        await server.WaitPost(() => entities.DeleteEntity(tank));
        await CheckView(null);
        await pair.CleanReturnAsync();
    }
}
