/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Client._LuaM.Audio; // LuaM
using Content.Shared._LuaM.Boombox;
using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Boombox;

public sealed partial class BoomboxPlaybackSystem : EntitySystem
{
    private const float MaxDistance = 10f; // LuaM
    [Dependency] private SharedTransformSystem _transform = default!; // LuaM
    [Dependency] private SpatialAudioSystem _spatial = default!; // LuaM
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BoomboxPlaybackComponent, ComponentShutdown>(OnShutdown);
    }

    private void OnShutdown(Entity<BoomboxPlaybackComponent> ent, ref ComponentShutdown args)
        => Stop(ent.Comp);

    private void Stop(BoomboxPlaybackComponent playback)
    {
        if (playback.LocalStream is not { } source)
            return;

        playback.LocalStream = null;
        if (TerminatingOrDeleted(source))
            return;

        // LuaM: StopPlaying rewinds the live source before stopping it. Pause until deletion instead.
        if (TryComp<AudioComponent>(source, out var audio))
            audio.Pause();
        QueueDel(source);
    }

    // LuaM-start
    private bool InRange(TransformComponent transform)
    {
        var listener = _audio.GetListenerCoordinates();
        var source = _transform.GetMapCoordinates(transform);
        return listener.MapId == source.MapId &&
               (listener.Position - source.Position).LengthSquared() <= MaxDistance * MaxDistance;
    }
    // LuaM-end

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        var now = _timing.CurTime;
        var playerVolume = _spatial.MusicPlayerVolumeDb; // LuaM
        var query = AllEntityQuery<BoomboxPlaybackComponent, TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var playback, out var transform, out var meta))
        {
            var elapsed = now - playback.Start;
            if (playback.Paused || playback.Volume <= 0 || float.IsNegativeInfinity(playerVolume) || playback.LoadFailed || // LuaM
                meta.EntityPaused || transform.MapID == MapId.Nullspace ||
                elapsed >= playback.Duration || playback.Path.Length == 0)
            {
                Stop(playback);
                continue;
            }

            var volume = 20f * MathF.Log10(playback.Volume / 100f) + playerVolume; // LuaM
            var position = Math.Max(0f, (float) elapsed.TotalSeconds);
            if (playback.LocalStream == null || TerminatingOrDeleted(playback.LocalStream.Value))
            {
                // LuaM-start: PVS can extend beyond hearing range. Only decode on first approach.
                if (!InRange(transform))
                    continue;

                // PlayEntity starts the decoder before returning. Supply the offset up front.
                var parameters = AudioParams.Default.WithMaxDistance(MaxDistance).WithVolume(volume).WithPlayOffset(position);
                // LuaM-end
                if (playback.Vehicle)
                    parameters = parameters.WithReferenceDistance(2f);
                // Keep one source on the replicated timeline throughout entry, exit and window changes.
                var stream = _audio.PlayEntity(new SoundPathSpecifier(playback.Path),
                    Filter.Local(), uid, false, parameters);
                if (stream == null)
                {
                    playback.LoadFailed = true; // LuaM: don't retry a missing file every frame.
                    continue;
                }

                playback.LocalStream = stream.Value.Entity;
                playback.LocalStart = playback.Start;
                // LuaM: also synchronize AudioStart and the local despawn timer.
                _audio.SetPlaybackPosition(stream.Value.Entity, position);
                continue;
            }

            if (!TryComp<AudioComponent>(playback.LocalStream, out var audio))
                continue;

            if (playback.LocalStart != playback.Start)
            {
                playback.LocalStart = playback.Start;
                _audio.SetPlaybackPosition(playback.LocalStream.Value, position);
            }

            // LuaM-start: SetVolume writes to the live source even when spatial audio muted it.
            if (audio.Params.Volume == volume)
                continue;

            if (InRange(transform) && !float.IsNegativeInfinity(audio.Volume))
                _audio.SetVolume(playback.LocalStream, volume, audio);
            else
                Stop(playback);
            // LuaM-end
        }
    }
}
