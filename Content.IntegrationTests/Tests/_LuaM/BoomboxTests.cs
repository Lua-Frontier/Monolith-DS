/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System;
using System.Linq;
using System.Numerics;
using Content.Client._LuaM.Audio;
using Content.Client._LuaM.Boombox;
using Content.Shared._LuaM.Boombox;
// LuaM-start
using Content.Shared._LuaM.CCVar;
using Content.Shared.Audio.Jukebox;
using Robust.Shared.Configuration;
// LuaM-end
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Buckle;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Item;
using Content.Shared.Storage;
using Content.Shared.Verbs;
using Robust.Client.Audio;
using Robust.Client.Graphics; // LuaM
using Robust.Shared.Graphics; // LuaM
using Robust.Shared.Audio.Components;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Localization;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.UnitTesting.Pool;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class BoomboxTests
{
    [Test]
    public async Task PlaybackModesAndChipRemoval()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        var ui = server.System<SharedUserInterfaceSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var containers = server.System<SharedContainerSystem>();
        ProtoId<BoomboxPlaylistPrototype> playlist = "viper";
        var last = server.ResolveDependency<IPrototypeManager>().Index(playlist).Tracks.Count - 1;
        var ticks = server.ResolveDependency<IGameTiming>().TickRate * 2;
        EntityUid box = default;
        EntityUid bag = default; // LuaM
        BoomboxUiState previousTrack = null!; // LuaM
        EntityUid stream = default;

        EntityUid MusicSource(EntityUid parent)
        {
            using var children = entities.GetComponent<TransformComponent>(parent).ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                if (!entities.TryGetComponent<BoomboxPlaybackComponent>(child, out var audio))
                    continue;

                var file = audio.Path;
                if (file.StartsWith("/Audio/_LuaM/Boombox/", System.StringComparison.Ordinal))
                    return child;
            }

            return EntityUid.Invalid;
        }

        const BoomboxUiKey key = BoomboxUiKey.Key;

        BoomboxUiState State()
        {
            Assert.That(ui.TryGetUiState<BoomboxUiState>(box, key, out var state), Is.True);
            return state;
        }

        void Send(BoomboxAction action, int value = 0)
        {
            var message = new BoomboxMessage(action, value, State()) { UiKey = key };
            entities.EventBus.RaiseLocalEvent(box, (object) message);
        }

        void NearEnd()
        {
            Assert.That(State().Duration.TotalSeconds, Is.GreaterThan(2));
            Send(BoomboxAction.Seek, (int) State().Duration.TotalSeconds - 1);
        }

        await server.WaitAssertion(() =>
        {
            box = entities.SpawnEntity("PortableBoombox", map.GridCoords);
            Assert.That(server.System<SharedItemSystem>().GetItemShape(entities.GetComponent<ItemComponent>(box)).GetArea(), Is.EqualTo(9));
            Assert.That(State().Playlist, Is.EqualTo("standard"));
            Assert.That(slots.TryEject(box, "music_chip", null, out _), Is.True);
            var chip = entities.SpawnEntity("BoomboxMusicChipViper", map.GridCoords);
            Assert.That(slots.TryInsert(box, "music_chip", chip, null), Is.True);
            Assert.That(State().Mode, Is.EqualTo(BoomboxMode.Single));
            bag = entities.SpawnEntity("ClothingBackpack", map.GridCoords);
            Assert.That(containers.Insert(box, containers.GetContainer(bag, "storagebase")), Is.True);
            Send(BoomboxAction.Select, -1); // LuaM: an invalid selection must not consume the cooldown.
            Send(BoomboxAction.PlayPause);
            Assert.That(State().Playing, Is.True);
            stream = MusicSource(bag);
            Assert.That(stream, Is.Not.EqualTo(EntityUid.Invalid));
            Assert.That(containers.TryRemoveFromContainer(box), Is.True);
        });

        await pair.RunTicksSync(ticks / 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(MusicSource(box), Is.EqualTo(stream));
            Assert.That(entities.HasComponent<AudioComponent>(stream), Is.False);
            var timeline = entities.GetComponent<BoomboxPlaybackComponent>(stream);
            var start = timeline.Start;
            Send(BoomboxAction.Volume, 75);
            Assert.That(timeline.Start, Is.EqualTo(start));
            Assert.That(timeline.Volume, Is.EqualTo(75));
            Send(BoomboxAction.Seek, 60);
            Assert.That(timeline.Start, Is.EqualTo(State().Start));
            Assert.That(timeline.Start, Is.LessThan(start));
            Send(BoomboxAction.PlayPause);
            Assert.That(State().Paused, Is.True);
            Assert.That(timeline.Paused, Is.True);
            Send(BoomboxAction.Seek, 35);
            Assert.That(timeline.Start, Is.EqualTo(TimeSpan.FromSeconds(35)));
            // LuaM-start: remove the previous carrier before the next anchor check.
            Assert.That(containers.Insert(box, containers.GetContainer(bag, "storagebase")), Is.True);
        });
        await pair.RunTicksSync(ticks / 4);
        await server.WaitAssertion(() =>
        {
            Assert.That(MusicSource(bag), Is.EqualTo(stream));
            Assert.That(containers.TryRemoveFromContainer(box), Is.True);
            entities.DeleteEntity(bag);
        });
        await pair.RunTicksSync(ticks / 4);
        await server.WaitAssertion(() =>
        {
            var restored = entities.GetComponent<BoomboxPlaybackComponent>(MusicSource(box));
            Assert.That(restored.Paused, Is.True);
            Assert.That(restored.Start, Is.EqualTo(TimeSpan.FromSeconds(35)));
            Assert.That(restored.Volume, Is.EqualTo(75));
            // LuaM-end
            Send(BoomboxAction.PlayPause);
            Assert.That(State().Playing, Is.True);
            NearEnd();
        });

        await pair.RunTicksSync(ticks);
        await server.WaitAssertion(() =>
        {
            Assert.That(State().Playing, Is.False);
            Assert.That(State().Index, Is.Zero);
            Send(BoomboxAction.CycleMode);
            Assert.That(State().Mode, Is.EqualTo(BoomboxMode.Playlist));
            Send(BoomboxAction.PlayPause);
            previousTrack = State(); // LuaM
            NearEnd();
        });

        await pair.RunTicksSync(ticks);
        await server.WaitAssertion(() =>
        {
            Assert.That(State().Index, Is.EqualTo(1));
            Assert.That(State().Playing, Is.True);
            // LuaM-start
            var start = State().Start;
            entities.EventBus.RaiseLocalEvent(box, (object) new BoomboxMessage(BoomboxAction.Seek, 20, previousTrack!) { UiKey = key });
            Assert.That(State().Start, Is.EqualTo(start));
            // LuaM-end
            Send(BoomboxAction.CycleMode);
            Assert.That(State().Mode, Is.EqualTo(BoomboxMode.RepeatOne));
            NearEnd();
        });

        await pair.RunTicksSync(ticks);
        await server.WaitAssertion(() =>
        {
            Assert.That(State().Playing, Is.True);
            Assert.That(State().Index, Is.EqualTo(1));
            Send(BoomboxAction.CycleMode);
            Assert.That(State().Mode, Is.EqualTo(BoomboxMode.Single));
            Send(BoomboxAction.CycleMode);
            Send(BoomboxAction.Select, last);
            NearEnd();
        });

        await pair.RunTicksSync(ticks);
        await server.WaitAssertion(() =>
        {
            Assert.That(State().Playing, Is.False);
            Assert.That(State().Index, Is.EqualTo(last));
            Send(BoomboxAction.PlayPause);
            Assert.That(State().Playing, Is.True);
            Assert.That(slots.TryEject(box, "music_chip", null, out _), Is.True);
            Assert.That(State().Playing, Is.False);
            Assert.That(State().Playlist, Is.Null);
        });
        await pair.RunTicksSync(2);
        await server.WaitAssertion(() => Assert.That(MusicSource(box), Is.EqualTo(EntityUid.Invalid)));
        await pair.CleanReturnAsync();
    }

    // LuaM-start
    [Test]
    public async Task PortableStartsOnlyWhenAudibleAtCurrentPosition()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var listener = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var ui = server.System<SharedUserInterfaceSystem>();
        const BoomboxUiKey key = BoomboxUiKey.Key;
        EntityUid box = default;

        void Send(BoomboxAction action, int value)
        {
            Assert.That(ui.TryGetUiState<BoomboxUiState>(box, key, out var state), Is.True);
            server.EntMan.EventBus.RaiseLocalEvent(box, (object) new BoomboxMessage(action, value, state)
                { UiKey = key, Actor = listener });
        }

        await server.WaitAssertion(() =>
        {
            box = server.EntMan.SpawnEntity("PortableBoombox", server.EntMan.GetComponent<TransformComponent>(listener).Coordinates);
            Send(BoomboxAction.Volume, 0);
            Send(BoomboxAction.PlayPause, 0);
            Send(BoomboxAction.Seek, 15);
        });
        await pair.RunTicksSync(12);

        var netBox = server.EntMan.GetNetEntity(box);
        var playback = client.System<BoomboxPlaybackSystem>();
        var eyes = client.ResolveDependency<IEyeManager>();
        var oldEye = eyes.CurrentEye;
        var eye = new Eye();
        BoomboxPlaybackComponent Stream() => client.EntMan.EntityQuery<BoomboxPlaybackComponent>().Single(s => !s.Vehicle);
        try
        {
            await client.WaitAssertion(() =>
            {
                eye.Position = client.System<SharedTransformSystem>().GetMapCoordinates(client.EntMan.GetEntity(netBox));
                eyes.CurrentEye = eye;
                playback.FrameUpdate(0.016f);
                Assert.That(Stream().LocalStream, Is.Null);
                eye.Position = eye.Position.Offset(12, 0);
            });
            await server.WaitAssertion(() => Send(BoomboxAction.Volume, 50));
            await pair.RunTicksSync(8);
            await client.WaitAssertion(() =>
            {
                var stream = Stream();
                Assert.That(stream.Volume, Is.EqualTo(50));
                playback.FrameUpdate(0.016f);
                Assert.That(stream.LocalStream, Is.Null);
                eye.Position = eye.Position.Offset(-12, 0);
                playback.FrameUpdate(0.016f);
                Assert.That(stream.LocalStream, Is.Not.Null);
                var audio = client.EntMan.GetComponent<AudioComponent>(stream.LocalStream!.Value);
                Assert.That(audio.Params.PlayOffsetSeconds, Is.InRange(15f, 18f));
                Assert.That((audio.AudioStart - stream.Start).TotalSeconds, Is.EqualTo(0d).Within(0.01));

                var cfg = client.ResolveDependency<IConfigurationManager>();
                var old = cfg.GetCVar(LuaMCVars.MusicPlayerVolume);
                try
                {
                    var initial = audio.Params.Volume;
                    cfg.SetCVar(LuaMCVars.MusicPlayerVolume, 0.5f);
                    playback.FrameUpdate(0.016f);
                    Assert.That(audio.Params.Volume, Is.EqualTo(initial - 3.0103f).Within(0.001f));
                    cfg.SetCVar(LuaMCVars.MusicPlayerVolume, 0f);
                    playback.FrameUpdate(0.016f);
                    Assert.That(stream.LocalStream, Is.Null);
                    Assert.That(stream.Volume, Is.EqualTo(50));
                    cfg.SetCVar(LuaMCVars.MusicPlayerVolume, 1f);
                    playback.FrameUpdate(0.016f);
                    var resumed = client.EntMan.GetComponent<AudioComponent>(stream.LocalStream!.Value);
                    Assert.That(resumed.Params.Volume, Is.EqualTo(initial));
                    Assert.That(resumed.Params.PlayOffsetSeconds, Is.InRange(15f, 18f));
                }
                finally
                {
                    cfg.SetCVar(LuaMCVars.MusicPlayerVolume, old);
                }
            });
        }
        finally
        {
            await client.WaitPost(() => eyes.CurrentEye = oldEye);
        }
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task JukeboxUsesLocalPlayerVolume()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var listener = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var boxes = new[] { "Jukebox", "JukeboxShip", "JukeboxWallmount", "JukeboxWallmountShip" };
        var streams = new NetEntity[boxes.Length];
        await server.WaitAssertion(() =>
        {
            var entities = server.EntMan;
            var coords = entities.GetComponent<TransformComponent>(listener).Coordinates;
            for (var i = 0; i < boxes.Length; i++)
            {
                var box = entities.SpawnEntity(boxes[i], coords);
                entities.EventBus.RaiseLocalEvent(box, (object) new JukeboxSelectedMessage("FlipFlap")
                    { Actor = listener, UiKey = JukeboxUiKey.Key });
                entities.EventBus.RaiseLocalEvent(box, (object) new JukeboxPlayingMessage
                    { Actor = listener, UiKey = JukeboxUiKey.Key });
                var source = entities.GetComponent<JukeboxComponent>(box).AudioStream;
                Assert.That(source, Is.Not.Null, boxes[i]);
                streams[i] = entities.GetNetEntity(source!.Value);
            }
        });
        await pair.RunTicksSync(12);
        await client.WaitAssertion(() =>
        {
            var cfg = client.ResolveDependency<IConfigurationManager>();
            var old = cfg.GetCVar(LuaMCVars.MusicPlayerVolume);
            var mixer = client.System<SpatialAudioSystem>();
            var engine = client.System<AudioSystem>();
            static float Wall(MapCoordinates listenerPos, Vector2 delta, float distance, EntityUid? ignored) => 4f;
            engine.GetOcclusionOverride += Wall;
            try
            {
                foreach (var stream in streams)
                {
                    var uid = client.EntMan.GetEntity(stream);
                    var audio = client.EntMan.GetComponent<AudioComponent>(uid);
                    var transform = client.EntMan.GetComponent<TransformComponent>(uid);
                    var position = client.System<SharedTransformSystem>().GetMapCoordinates(uid);
                    foreach (var gain in new[] { 0f, 0.5f, 1f })
                    {
                        cfg.SetCVar(LuaMCVars.MusicPlayerVolume, gain);
                        mixer.ProcessStream(uid, audio, transform, position);
                        Assert.That(audio.Volume, Is.EqualTo(10f * MathF.Log10(gain)).Within(0.001f));
                        Assert.That(audio.Params.Volume, Is.EqualTo(float.NegativeInfinity));
                        Assert.That(audio.Occlusion, Is.EqualTo(4f));
                    }
                }
            }
            finally
            {
                engine.GetOcclusionOverride -= Wall;
                cfg.SetCVar(LuaMCVars.MusicPlayerVolume, old);
            }
        });
        await pair.CleanReturnAsync();
    }
    // LuaM-end

    [Test]
    public async Task VehicleRadioAndChip()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var driver = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var ui = server.System<SharedUserInterfaceSystem>();
        var slots = server.System<ItemSlotsSystem>();
        var verbs = server.System<SharedVerbSystem>();
        var loc = server.ResolveDependency<ILocalizationManager>();
        const BoomboxUiKey key = BoomboxUiKey.Key;
        const string slotId = SharedVehicleRadioSystem.Slot;
        EntityUid car = default;
        EntityUid chip = default;

        // LuaM-start
        void CheckChipSound(string file)
        {
            var count = 0;
            using var children = entities.GetComponent<TransformComponent>(driver).ChildEnumerator;
            while (children.MoveNext(out var child))
            {
                if (entities.TryGetComponent<AudioComponent>(child, out var sound) && sound.FileName == file)
                    count++;
            }

            Assert.That(count, Is.EqualTo(1), file);
        }
        // LuaM-end

        await server.WaitAssertion(() =>
        {
            var coords = entities.GetComponent<TransformComponent>(driver).Coordinates;
            foreach (var id in new[] { "LuaMVehicleHumvee", "LuaMVehicleHumveeMedical", "LuaMVehicleHumveeTransport",
                         "LuaMVehicleHumveeARC", "LuaMVehicleHumveeOneMan", "LuaMVehicleCoupe", "LuaMVehicleSport" })
            {
                car = entities.SpawnEntity(id, coords);
                Assert.That(entities.HasComponent<VehicleRadioComponent>(car), Is.True, id);
                Assert.That(entities.HasComponent<VehicleWindowsComponent>(car), Is.True, id); // LuaM
                Assert.That(ui.HasUi(car, StorageComponent.StorageUiKey.Key), Is.True, id);
                Assert.That(ui.HasUi(car, key), Is.True, id);
                Assert.That(slots.TryGetSlot(car, slotId, out var slot), Is.True, id);
                Assert.That(slot.Item, Is.Null, id);
                if (id != "LuaMVehicleSport")
                    entities.DeleteEntity(car);
            }

            chip = entities.SpawnEntity("BoomboxMusicChipViper", coords);
            // LuaM-start
            var title = loc.GetString("luam-vehicle-radio-title");
            Assert.That(verbs.GetLocalVerbs(car, driver, typeof(Verb)).Any(v => v.Text == title), Is.False);
            Assert.That(ui.TryOpenUi(car, key, driver), Is.False);
            Assert.That(slots.TryInsert(car, slotId, chip, driver), Is.False);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car), Is.True);
            Assert.That(slots.TryInsert(car, slotId, chip, driver), Is.True);
            CheckChipSound("/Audio/Weapons/Guns/MagIn/revolver_magin.ogg");
            // LuaM-end
            verbs.GetLocalVerbs(car, driver, typeof(Verb)).Single(v => v.Text == title).Act();
            Assert.That(ui.IsUiOpen(car, key, driver), Is.True);
            Assert.That(ui.TryGetUiState<BoomboxUiState>(car, key, out var state), Is.True);
            Assert.That(state.Playlist, Is.EqualTo("viper"));
            entities.EventBus.RaiseLocalEvent(car, (object) new BoomboxMessage(BoomboxAction.PlayPause, 0,
                state) { UiKey = key, Actor = driver });
        });

        await pair.RunTicksSync(12);
        var netCar = entities.GetNetEntity(car);
        var netDriver = entities.GetNetEntity(driver);
        await client.WaitAssertion(() =>
        {
            var vehicle = client.EntMan.GetEntity(netCar);
            var player = client.EntMan.GetEntity(netDriver);
            Assert.That(client.System<SharedUserInterfaceSystem>().IsUiOpen(vehicle, key, player), Is.True);
            Assert.That(client.System<SharedVehicleRadioSystem>().IsInside(vehicle, player), Is.True);
            var stream = client.EntMan.EntityQuery<BoomboxPlaybackComponent>().Single(s => s.Vehicle);
            Assert.That(stream.Path, Does.Contain("/viper/"));
            var playback = client.System<BoomboxPlaybackSystem>();
            playback.FrameUpdate(0.016f);
            Assert.That(stream.LocalStream, Is.Not.Null);
            var audio = client.EntMan.GetComponent<AudioComponent>(stream.LocalStream!.Value);
            // Simulate a decoder half a second ahead. Ordinary frames must leave it alone.
            var time = client.ResolveDependency<IGameTiming>().CurTime;
            var ahead = (float) (time - stream.Start).TotalSeconds + 0.5f;
            audio.PlaybackPosition = ahead;
            playback.FrameUpdate(0.016f);
            Assert.That(audio.PlaybackPosition, Is.EqualTo(ahead));
            // LuaM-start: headless audio shares one dummy source with exterior sounds.
            var source = stream.LocalStream.Value;
            client.System<SpatialAudioSystem>().ProcessStream(source, audio,
                client.EntMan.GetComponent<TransformComponent>(source),
                client.System<SharedTransformSystem>().GetMapCoordinates(player));
            // LuaM-end
            Assert.That(audio.Occlusion, Is.Zero);
            // LuaM-start
            var cfg = client.ResolveDependency<IConfigurationManager>();
            var old = cfg.GetCVar(LuaMCVars.MusicPlayerVolume);
            try
            {
                cfg.SetCVar(LuaMCVars.MusicPlayerVolume, 0f);
                playback.FrameUpdate(0.016f);
                Assert.That(stream.LocalStream, Is.Null);
            }
            finally
            {
                cfg.SetCVar(LuaMCVars.MusicPlayerVolume, old);
                playback.FrameUpdate(0.016f);
            }
            Assert.That(stream.LocalStream, Is.Not.Null);
            // LuaM-end
        });
        await server.WaitAssertion(() =>
        {
            entities.EventBus.RaiseLocalEvent(car, new VehicleWindowsActionEvent { Performer = driver });
            Assert.That(ui.TryGetUiState<BoomboxUiState>(car, key, out var playing), Is.True);
            entities.EventBus.RaiseLocalEvent(car, (object) new BoomboxMessage(BoomboxAction.Seek, 65,
                playing) { UiKey = key, Actor = driver });
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() =>
        {
            var vehicle = client.EntMan.GetEntity(netCar);
            Assert.That(client.EntMan.GetComponent<VehicleWindowsComponent>(vehicle).Open, Is.True);
            var playback = client.System<BoomboxPlaybackSystem>();
            playback.FrameUpdate(0.016f);
            var stream = client.EntMan.EntityQuery<BoomboxPlaybackComponent>().Single(s => s.Vehicle);
            var audio = client.EntMan.GetComponent<AudioComponent>(stream.LocalStream!.Value);
            Assert.That(stream.LocalStart, Is.EqualTo(stream.Start));
            // LuaM-start: the window motor shares DummyAudioSource, but not the radio's seek timestamp.
            var start = audio.AudioStart;
            var position = client.ResolveDependency<IGameTiming>().CurTime - start;
            Assert.That(position.TotalSeconds, Is.InRange(64d, 67d));
            // LuaM-end
            audio.PlaybackPosition = 64.5f;
            playback.FrameUpdate(0.016f);
            Assert.That(audio.PlaybackPosition, Is.EqualTo(64.5f));
        });
        await server.WaitAssertion(() =>
        {
            var eject = verbs.GetLocalVerbs(car, driver, typeof(AlternativeVerb))
                .Single(v => v.Text == loc.GetString("luam-boombox-slot"));
            eject.Act();
            CheckChipSound("/Audio/Weapons/Guns/MagOut/revolver_magout.ogg"); // LuaM
            Assert.That(slots.TryGetSlot(car, slotId, out var slot), Is.True);
            Assert.That(slot.Item, Is.Null);
            Assert.That(entities.EntityExists(chip), Is.True);
            Assert.That(ui.TryGetUiState<BoomboxUiState>(car, key, out var state), Is.True);
            Assert.That(state.Playlist, Is.Null);
            Assert.That(state.Playing, Is.False);
        });
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() =>
            Assert.That(client.EntMan.EntityQuery<BoomboxPlaybackComponent>().Any(s => s.Vehicle), Is.False));
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task RadioOutsideLockedCoupe()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, DummyTicker = false });
        var (server, client) = pair;
        var listener = await VehicleClientTests.PlaceRiderOnTestGrid(pair);
        var entities = server.EntMan;
        var ui = server.System<SharedUserInterfaceSystem>();
        var slots = server.System<ItemSlotsSystem>();
        const BoomboxUiKey key = BoomboxUiKey.Key;
        const string slotId = SharedVehicleRadioSystem.Slot;
        EntityUid car = default;
        EntityUid driver = default;
        EntityUid? source = null;
        await server.WaitAssertion(() =>
        {
            var coords = entities.GetComponent<TransformComponent>(listener).Coordinates;
            car = entities.SpawnEntity("LuaMVehicleCoupe", coords);
            driver = entities.SpawnEntity("MobHuman", coords);
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(driver, driver, car), Is.True);
            entities.EventBus.RaiseLocalEvent(car, new VehicleLockActionEvent { Performer = driver });
            var chip = entities.SpawnEntity("BoomboxMusicChipViper", coords);
            Assert.That(slots.TryInsert(car, slotId, chip, listener), Is.False);
            Assert.That(slots.TryInsert(car, slotId, chip, driver), Is.True);
            Assert.That(slots.TryEject(car, slotId, listener, out _), Is.False);
            Assert.That(ui.TryGetUiState<BoomboxUiState>(car, key, out var state), Is.True);

            void Play(EntityUid user) => entities.EventBus.RaiseLocalEvent(car, (object) new BoomboxMessage(
                BoomboxAction.PlayPause, 0, state) { UiKey = key, Actor = user });

            Play(listener);
            Assert.That(ui.TryGetUiState<BoomboxUiState>(car, key, out var blocked), Is.True);
            Assert.That(blocked.Playing, Is.False);
            Play(driver);
        });

        void CheckRadio(float occlusion, float wall = 0f)
        {
            // In headless tests the shared dummy source also receives unrelated sounds.
            var stream = client.EntMan.EntityQuery<BoomboxPlaybackComponent>().Single(s => s.Vehicle);
            var playback = client.System<BoomboxPlaybackSystem>();
            playback.FrameUpdate(0.016f);
            Assert.That(stream.LocalStream, Is.Not.Null);
            source ??= stream.LocalStream;
            Assert.That(stream.LocalStream, Is.EqualTo(source));
            var audio = client.EntMan.GetComponent<AudioComponent>(source!.Value);
            Assert.That(client.EntMan.EntityQuery<AudioComponent>().Count(a => a.FileName == stream.Path), Is.EqualTo(1));
            Assert.That(audio.Auxiliary, Is.Null);
            var spatial = client.System<SpatialAudioSystem>();
            var engine = client.System<AudioSystem>();
            var transform = client.EntMan.GetComponent<TransformComponent>(source.Value);
            var position = client.System<SharedTransformSystem>().GetMapCoordinates(source.Value);
            float Wall(MapCoordinates listenerPos, Vector2 delta, float distance, EntityUid? ignored) => wall;
            engine.GetOcclusionOverride += Wall;
            try
            {
                spatial.ProcessStream(source.Value, audio, transform, position);
                spatial.ProcessStream(source.Value, audio, transform, position);
                Assert.That(audio.Volume, Is.EqualTo(20f * MathF.Log10(0.5f)).Within(0.01f));
                Assert.That(audio.Occlusion, Is.EqualTo(occlusion));
            }
            finally
            {
                engine.GetOcclusionOverride -= Wall;
            }
        }

        await pair.RunTicksSync(12);
        await client.WaitAssertion(() =>
        {
            CheckRadio(5f);
            CheckRadio(6f, wall: 6f);
        });
        await server.WaitAssertion(() =>
        {
            entities.EventBus.RaiseLocalEvent(car, new VehicleLockActionEvent { Performer = driver });
            Assert.That(server.System<SharedBuckleSystem>().TryBuckle(listener, listener, car), Is.True);
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() => CheckRadio(0f, wall: 5f));
        await server.WaitAssertion(() =>
        {
            // LuaM-start
            Assert.That(ui.TryOpenUi(car, key, listener), Is.True);
            server.System<SharedBuckleSystem>().Unbuckle(listener, null);
            Assert.That(ui.IsUiOpen(car, key, listener), Is.False);
            Assert.That(slots.TryEject(car, slotId, listener, out _), Is.False);
            Assert.That(ui.TryOpenUi(car, key, listener), Is.False);
            // LuaM-end
            entities.EventBus.RaiseLocalEvent(car, new VehicleWindowsActionEvent { Performer = driver });
        });
        await pair.RunTicksSync(10);
        await client.WaitAssertion(() => CheckRadio(0.35f));
        await server.WaitAssertion(() => Assert.That(slots.TryEject(car, slotId, driver, out _), Is.True));
        await pair.RunTicksSync(5);
        await client.WaitAssertion(() => Assert.That(client.EntMan.EntityExists(source!.Value), Is.False));
        await pair.CleanReturnAsync();
    }
}
