/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Boombox;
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
    [Dependency] private SharedVehicleRadioSystem _radio = default!;

    // The main thread owns the dictionary. Each audio worker updates only its own sample.
    private sealed class WallSample
    {
        public float Previous;
        public bool Muted = true;
    }

    private readonly Dictionary<EntityUid, WallSample> _walls = new();
    private EntityQuery<PhysicsComponent> _bodies;
    private EntityQuery<BoomboxPlaybackComponent> _playbacks;

    public override void Initialize()
    {
        base.Initialize();
        _bodies = GetEntityQuery<PhysicsComponent>();
        _playbacks = GetEntityQuery<BoomboxPlaybackComponent>();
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

        var occlusion = ResolveOcclusion(parent, wall);
        var silent = float.IsNegativeInfinity(audio.Params.Volume);
        var restoring = sample is { Muted: true } && !silent && occlusion > 0f;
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
        audio.Volume = audio.Params.Volume;
    }

    private float ResolveOcclusion(EntityUid parent, float wall)
    {
        if (!_playbacks.TryGetComponent(parent, out var playback) || !playback.Vehicle)
            return wall;

        var vehicle = Transform(parent).ParentUid;
        if (!TryComp<VehicleRadioComponent>(vehicle, out var radio))
            return wall;

        if (_radio.IsInside(vehicle, _players.LocalEntity))
            return 0f;

        var open = TryComp<VehicleWindowsComponent>(vehicle, out var windows) && windows.Open;
        return MathF.Max(wall, open ? radio.OpenOcclusion : radio.ClosedOcclusion);
    }
}
