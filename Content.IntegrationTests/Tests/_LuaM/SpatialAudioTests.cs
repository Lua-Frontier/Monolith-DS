/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Client._LuaM.Audio;
using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class SpatialAudioTests
{
    [Test]
    public async Task WallAndRangeDoNotExposeFullVolume()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var player = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var map = pair.TestMap!;
        NetEntity netSource = default;
        await server.WaitAssertion(() =>
        {
            server.EntMan.SpawnEntity("WallSolid", new EntityCoordinates(map.Grid, 1.5f, 0.5f));
            var item = server.EntMan.SpawnEntity("Crowbar", new EntityCoordinates(map.Grid, 2.5f, 0.5f));
            netSource = server.EntMan.GetNetEntity(item);
        });

        await pair.RunTicksSync(15);
        var netPlayer = server.EntMan.GetNetEntity(player);
        await client.WaitAssertion(() =>
        {
            var entities = client.EntMan;
            var engine = client.System<AudioSystem>();
            var spatial = client.System<SpatialAudioSystem>();
            var transform = client.System<SharedTransformSystem>();
            var listener = transform.GetMapCoordinates(entities.GetEntity(netPlayer));
            var parent = entities.GetEntity(netSource);
            var position = transform.GetMapCoordinates(parent);
            var delta = position.Position - listener.Position;
            var wall = engine.GetOcclusion(listener, delta, delta.Length(), parent);
            Assert.That(wall, Is.GreaterThan(0f));

            var sound = new SoundPathSpecifier("/Audio/Weapons/Guns/MagIn/revolver_magin.ogg");
            var source = engine.PlayEntity(sound, Filter.Local(), parent, false,
                AudioParams.Default.WithMaxDistance(5f).WithVolume(-6f))!.Value;
            var audio = source.Component;
            var xform = entities.GetComponent<TransformComponent>(source.Entity);
            void Update(MapCoordinates ear) => spatial.ProcessStream(source.Entity, audio, xform, ear);

            Update(listener);
            Assert.That(audio.Occlusion, Is.EqualTo(wall));
            Assert.That(audio.Volume, Is.EqualTo(-6f));

            // A single missed obstruction must not let one unfiltered buffer through.
            var clear = new MapCoordinates(position.Position + new Vector2(0.1f, 0f), listener.MapId);
            Update(clear);
            Assert.That(audio.Occlusion, Is.EqualTo(wall));
            Update(listener);
            Assert.That(audio.Occlusion, Is.EqualTo(wall));
            Update(clear);
            Update(clear);
            Assert.That(audio.Occlusion, Is.Zero);

            // The headless backend keeps gain and volume independent, so a temporary
            // restore followed by Gain = 0 would still overwrite the volume sentinel.
            var distant = new MapCoordinates(position.Position + new Vector2(30, 0), listener.MapId);
            audio.Volume = -81f;
            Update(distant);
            Update(distant);
            Assert.That(audio.Gain, Is.Zero);
            Assert.That(audio.Volume, Is.EqualTo(-81f));
            Update(listener);
            Assert.That(audio.Volume, Is.EqualTo(-6f));
            Assert.That(audio.Occlusion, Is.EqualTo(wall));

            engine.SetGain(source.Entity, 0f, audio);
            Update(listener);
            Update(clear);
            Assert.That(float.IsNegativeInfinity(audio.Volume), Is.True);
            engine.Stop(source.Entity);
        });
        await pair.CleanReturnAsync();
    }
}
