/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
// LuaM-start
using Content.Client.Audio;
using Content.Shared._LuaM.CCVar;
using Content.Shared.Audio.Jukebox;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
// LuaM-end
using Content.Shared._LuaM.Vehicles.Components;
using Robust.Client.Audio;
using Robust.Client.Player;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Systems;

namespace Content.Client._LuaM.Audio;

/// <summary>
/// Resolve audibility and the final direct filter before restoring gain. OpenAL can mix
/// between any two writes, including writes made in the same game frame.
/// </summary>
public sealed partial class SpatialAudioSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _maps = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private IPlayerManager _players = default!;
    // LuaM-start
    [Dependency] private IConfigurationManager _cfg = default!;
    private EntityQuery<JukeboxComponent> _jukeboxes;
    public float MusicPlayerVolumeDb { get; private set; }

    private const float ClosedOutward = 5f;
    private const float ClosedInward = 4f;
    private const float OpenWindow = 0.35f;
    // LuaM-end

    // The main thread owns the dictionary. Each audio worker updates only its own sample.
    private sealed class WallSample
    {
        public float Previous;
        public bool Muted = true;
    }

    private readonly Dictionary<EntityUid, WallSample> _walls = new();
    private EntityQuery<PhysicsComponent> _bodies;
    private EntityQuery<TransformComponent> _transforms;
    private EntityQuery<VehicleCrewProtectionComponent> _cabins;
    private EntityQuery<VehicleOccupantComponent> _occupants;

    public override void Initialize()
    {
        base.Initialize();
        // LuaM-start: audio workers only read the cached local level.
        _jukeboxes = GetEntityQuery<JukeboxComponent>();
        Subs.CVar(_cfg, LuaMCVars.MusicPlayerVolume, gain =>
        {
            gain = float.IsFinite(gain) ? Math.Clamp(gain, 0f, 1f) : 0f;
            MusicPlayerVolumeDb = SharedAudioSystem.GainToVolume(ContentAudioSystem.NormalizeMusicGain(gain, 1f));
        }, true);
        // LuaM-end
        _bodies = GetEntityQuery<PhysicsComponent>();
        _transforms = GetEntityQuery<TransformComponent>();
        _cabins = GetEntityQuery<VehicleCrewProtectionComponent>();
        _occupants = GetEntityQuery<VehicleOccupantComponent>();
        SubscribeLocalEvent<AudioComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<AudioComponent, ComponentRemove>(OnRemove);
        _audio.ProcessStreamOverride += ProcessStream;
    }

    public override void Shutdown()
    {
        _audio.ProcessStreamOverride -= ProcessStream;
        _walls.Clear();
        base.Shutdown();
    }

    private void OnInit(Entity<AudioComponent> ent, ref ComponentInit args)
        => _walls[ent.Owner] = new WallSample();

    private void OnRemove(Entity<AudioComponent> ent, ref ComponentRemove args)
        => _walls.Remove(ent.Owner);

    // Called in parallel by Robust.AudioSystem. Only mutate the current source.
    public void ProcessStream(EntityUid uid, AudioComponent audio, TransformComponent transform, MapCoordinates listener)
    {
        if (listener.MapId != transform.MapID && !(audio.Global && transform.MapID == MapId.Nullspace))
            Mute(uid, audio);
        else if (audio.Global)
            audio.Volume = audio.Params.Volume;
        else
            UpdateSpatial(uid, audio, transform.ParentUid, listener);

        // Keep inaudible sources running so that re-entry preserves playback time.
        if (!audio.Started)
        {
            audio.Started = true;
            audio.StartPlaying();
        }
    }

    private void Mute(EntityUid uid, AudioComponent audio)
    {
        audio.Gain = 0f;
        if (_walls.TryGetValue(uid, out var sample))
        {
            sample.Previous = 0f;
            sample.Muted = true;
        }
    }

    private void UpdateSpatial(EntityUid uid, AudioComponent audio, EntityUid parent, MapCoordinates listener)
    {
        var position = (audio.Flags & AudioFlags.GridAudio) != 0
            ? _maps.GetGridPosition(parent)
            : _transform.GetWorldPosition(uid);
        var delta = position - listener.Position;
        var distance = delta.Length();
        if (_audio.GetAudioDistance(distance) > audio.MaxDistance)
        {
            Mute(uid, audio);
            return;
        }

        if (distance < 0.01f)
        {
            position = listener.Position;
            delta = Vector2.Zero;
            distance = 0f;
        }

        var ignoreWalls = (audio.Flags & AudioFlags.NoOcclusion) != 0;
        var wall = ignoreWalls ? 0f : _audio.GetOcclusion(listener, delta, distance, parent);
        if (_walls.TryGetValue(uid, out var sample))
        {
            // Obstructions take effect immediately. Require a second clear ray before
            // opening the filter, so a single miss at a wall seam cannot expose a buffer.
            var previous = sample.Previous;
            sample.Previous = wall;
            if (!ignoreWalls)
                wall = MathF.Max(wall, previous);
        }

        var occlusion = ResolveOcclusion(uid, parent, wall); // LuaM
        // LuaM-start: affect only the jukebox's song, leaving other sounds on the machine alone.
        var song = _jukeboxes.TryGetComponent(parent, out var jukebox) && jukebox.AudioStream == uid;
        var volume = song ? MusicPlayerVolumeDb : audio.Params.Volume;
        var silent = float.IsNegativeInfinity(volume);
        // A replicated seek or resume can also reset a jukebox's live gain between frames.
        var restoring = !silent && occlusion > 0f && (sample is { Muted: true } || song && audio.Gain == 0f);
        // LuaM-end
        if (sample != null)
            sample.Muted = silent;

        // Without EFX, Robust derives attenuation from the ratio of two gains.
        // On leaving zero gain, prime that ratio below audibility before restoring volume.
        if (restoring)
            audio.Gain = 1e-10f;
        if (restoring || audio.Occlusion != occlusion)
            audio.Occlusion = occlusion;

        audio.Position = position;
        if (_bodies.TryGetComponent(parent, out var body))
            audio.Velocity = _physics.GetMapLinearVelocity(parent, body);
        audio.Volume = volume; // LuaM
    }

    // LuaM-start
    private EntityUid? ListenerCabin()
        => _occupants.TryGetComponent(_players.LocalEntity, out var rider) && _cabins.HasComponent(rider.Vehicle)
            ? rider.Vehicle
            : null;

    // Speech, held items and music are descendants of the vehicle. Sounds on the
    // chassis itself (engine, horn) and external weapons stay outside.
    private EntityUid? SourceCabin(EntityUid source)
    {
        while (_transforms.TryGetComponent(source, out var transform))
        {
            var parent = transform.ParentUid;
            if (!parent.IsValid() || parent == transform.GridUid || parent == transform.MapUid)
                break;

            if (_cabins.HasComponent(parent))
                return HasComp<HardpointItemComponent>(source) ? null : parent;

            source = parent;
        }

        return null;
    }

    public bool SuppressRoomEcho(EntityUid source)
        => ListenerCabin() != null || SourceCabin(source) != null;

    private float WindowOcclusion(EntityUid vehicle, float closed)
        => TryComp<VehicleWindowsComponent>(vehicle, out var windows) && windows.Open ? OpenWindow : closed;

    public float CabinOcclusion => ListenerCabin() is { } vehicle ? WindowOcclusion(vehicle, ClosedInward) : 0f;

    private float ResolveOcclusion(EntityUid stream, EntityUid parent, float wall)
    {
        var inside = ListenerCabin();
        if (inside != null && TryComp<VehicleCabinSoundComponent>(stream, out var sound) && sound.Vehicle == inside)
            return wall;

        var source = SourceCabin(parent);
        if (inside == source)
            return inside == null ? wall : 0f;

        // Preserve stronger wall occlusion and avoid stacking filters between cars.
        if (source is { } from)
            wall = MathF.Max(wall, WindowOcclusion(from, ClosedOutward));
        if (inside is { } to)
            wall = MathF.Max(wall, WindowOcclusion(to, ClosedInward));
        return wall;
    }
    // LuaM-end
}
