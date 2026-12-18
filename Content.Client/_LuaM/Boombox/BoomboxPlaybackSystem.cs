/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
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

        // Local playback is presentation-only. Stop immediately, even during a prediction reset.
        if (TryComp<AudioComponent>(source, out var audio))
            audio.StopPlaying();
        QueueDel(source);
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        var now = _timing.CurTime;
        var query = AllEntityQuery<BoomboxPlaybackComponent, TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out var uid, out var playback, out var transform, out var meta))
        {
            var elapsed = now - playback.Start;
            if (playback.Paused || meta.EntityPaused || transform.MapID == MapId.Nullspace ||
                elapsed >= playback.Duration || playback.Path.Length == 0)
            {
                Stop(playback);
                continue;
            }

            var volume = playback.Volume == 0 ? float.NegativeInfinity : 20f * MathF.Log10(playback.Volume / 100f);
            var position = Math.Max(0f, (float) elapsed.TotalSeconds);
            if (playback.LocalStream == null || TerminatingOrDeleted(playback.LocalStream.Value))
            {
                var parameters = AudioParams.Default.WithMaxDistance(10f).WithVolume(volume);
                if (playback.Vehicle)
                    parameters = parameters.WithReferenceDistance(2f);
                // Keep one source on the replicated timeline throughout entry, exit and window changes.
                var stream = _audio.PlayEntity(new SoundPathSpecifier(playback.Path),
                    Filter.Local(), uid, false, parameters);
                if (stream == null)
                    continue;

                playback.LocalStream = stream.Value.Entity;
                playback.LocalStart = playback.Start;
                _audio.SetPlaybackPosition(stream.Value.Entity, position);
            }

            if (!TryComp<AudioComponent>(playback.LocalStream, out var audio))
                continue;

            if (playback.LocalStart != playback.Start)
            {
                playback.LocalStart = playback.Start;
                _audio.SetPlaybackPosition(playback.LocalStream.Value, position);
            }

            _audio.SetVolume(playback.LocalStream, volume, audio);
        }
    }
}
