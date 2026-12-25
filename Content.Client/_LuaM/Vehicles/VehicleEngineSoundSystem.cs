/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._LuaM.Vehicles.Components;
using Robust.Client.Audio;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Components;
using Robust.Shared.Audio.Sources;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Vehicles;

// -- Гул мотора собирается из четырёх зацикленных слоёв, которые плавно перетекают друг в друга по скорости
public sealed partial class VehicleEngineSoundSystem : EntitySystem
{
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private static readonly float[] Centers = { 0f, 0.3f, 0.62f, 0.95f };
    private const float LayerWidth = 0.34f;
    private const float RpmSmoothing = 4f;
    private const float BoostPitch = 1.12f; // LuaM
    private const float MinSkidSpeed = 1f;

    private readonly Dictionary<EntityUid, EngineAudio> _engines = new();
    private readonly List<EntityUid> _stale = new();

    private sealed class EngineAudio
    {
        public readonly EntityUid?[] Layers = new EntityUid?[4];
        public readonly float[] Volumes = { float.NaN, float.NaN, float.NaN, float.NaN };
        public readonly float[] Pitches = { float.NaN, float.NaN, float.NaN, float.NaN };
        public readonly float[] SilentTime = new float[4]; // LuaM
        public EntityUid? Skid;
        public float Rpm;
        // LuaM-start
        public float Boost;
        public float BoostRpm;
        // LuaM-end
        public float OffTime;
        public bool Seen;
    }

    // LuaM-start
    // Отсечка привязана к началу форсажа. Звук и стрелка используют одну фазу.
    internal static float BoostRpm(VehicleOverchargeComponent? boost, TimeSpan now)
    {
        if (boost == null || now >= boost.ActiveUntil)
            return 0f;

        var elapsed = (float) (boost.Duration - (boost.ActiveUntil - now)).TotalSeconds;
        var phase = MathF.Max(0f, elapsed - 0.18f) % 0.24f;
        var cut = phase < 0.055f ? phase / 0.055f : MathF.Max(0f, (0.20f - phase) / 0.145f);
        return 1f - 0.06f * cut;
    }
    // LuaM-end

    // LuaM: на удалении машины во время ApplyState Stop пропускается. Петли убирает _stale в кадре.
    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var listener = _audio.GetListenerCoordinates();
        var now = _timing.CurTime;

        var query = EntityQueryEnumerator<VehicleEngineComponent, GridVehicleMoverComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var engine, out var mover, out var xform))
        {
            var pos = _transform.GetMapCoordinates(uid, xform);
            var inRange = pos.MapId == listener.MapId &&
                          (pos.Position - listener.Position).LengthSquared() <= engine.MaxDistance * engine.MaxDistance;
            var running = engine.EngineOn && now >= engine.ReadyAt;
            var fadeIn = TimeSpan.FromSeconds(engine.StartFadeTime);
            var audible = engine.EngineOn && now >= engine.ReadyAt - fadeIn;

            if (!inRange)
            {
                if (_engines.Remove(uid, out var old))
                    StopAll(old);

                continue;
            }

            _engines.TryGetValue(uid, out var audio);
            var gain = 1f;
            if (audible)
            {
                if (audio == null)
                {
                    audio = new EngineAudio();
                    _engines[uid] = audio;
                }

                // -- Гул заводится поверх хвоста стартера и плавно нарастает, а не врубается на полную с щелчком
                audio.OffTime = 0f;
                if (engine.StartFadeTime > 0f)
                    gain = Math.Clamp((float) ((now - (engine.ReadyAt - fadeIn)).TotalSeconds / engine.StartFadeTime), 0f, 1f);
            }
            else
            {
                // -- Заглушенный мотор ещё немного гудит под звук глушения и плавно затихает
                if (audio == null)
                    continue;

                audio.OffTime += frameTime;
                gain = 1f - Math.Clamp((audio.OffTime - engine.StopFadeDelay) / MathF.Max(engine.StopFadeTime, 0.01f), 0f, 1f);
                if (gain <= 0f)
                {
                    _engines.Remove(uid);
                    StopAll(audio);
                    continue;
                }
            }

            audio.Seen = true;
            var speed = MathF.Abs(mover.CurrentSpeed);
            var target = mover.EngineLoad; // LuaM
            audio.Rpm += (target - audio.Rpm) * Math.Clamp(frameTime * RpmSmoothing, 0f, 1f);

            // LuaM-start
            var rpm = running ? BoostRpm(CompOrNull<VehicleOverchargeComponent>(uid), now) : 0f;
            var boosted = rpm > 0f;
            if (boosted)
                audio.BoostRpm = rpm;
            audio.Boost = Math.Clamp(audio.Boost + frameTime * (boosted ? 6f : -4f), 0f, 1f);
            UpdateLayer(uid, engine, audio, 0, engine.IdleSound, gain, frameTime);
            UpdateLayer(uid, engine, audio, 1, engine.SlowSound, gain, frameTime);
            UpdateLayer(uid, engine, audio, 2, engine.MediumSound, gain, frameTime);
            UpdateLayer(uid, engine, audio, 3, engine.FastSound, gain, frameTime);
            // LuaM-end

            var skidding = running && speed >= MinSkidSpeed && !mover.Floating && !HasComp<HoverVehicleComponent>(uid) &&
                           (mover.Handbrake || MathF.Abs(mover.DriftDegrees) >= engine.SkidDegrees);
            if (skidding && audio.Skid == null)
            {
                audio.Skid = Play(uid, engine.SkidSound, engine.SkidVolume, engine.MaxDistance);
                _audio.PlayEntity(engine.SkidStartSound, Filter.Local(), uid, false, AudioParams.Default.WithVolume(engine.SkidVolume).WithMaxDistance(engine.MaxDistance));
            }
            else if (!skidding && audio.Skid != null)
            {
                audio.Skid = _audio.Stop(audio.Skid);
            }
        }

        _stale.Clear();
        foreach (var (uid, audio) in _engines)
        {
            if (!audio.Seen)
                _stale.Add(uid);

            audio.Seen = false;
        }

        foreach (var uid in _stale)
        {
            if (_engines.Remove(uid, out var audio))
                StopAll(audio);
        }
    }

    private void UpdateLayer(EntityUid uid, VehicleEngineComponent engine, EngineAudio audio, int index, SoundSpecifier? sound, float gain, float frameTime) // LuaM
    {
        if (sound == null)
            return;

        var weight = MathF.Max(0f, 1f - MathF.Abs(audio.Rpm - Centers[index]) / LayerWidth);
        if (index == 0 && audio.Rpm <= Centers[0])
            weight = 1f;

        // LuaM: на форсаже плавно оставляем только верхний слой на полной громкости.
        weight = MathHelper.Lerp(weight, index == 3 ? 1f : 0f, audio.Boost) * gain;

        // LuaM-start
        // Не занимаем аудиоканал нулевым слоем. При колебаниях у границы оставляем короткий запас.
        if (weight <= 0.001f)
        {
            if (audio.Layers[index] == null)
                return;

            audio.SilentTime[index] += frameTime;
            if (audio.SilentTime[index] >= 0.25f)
            {
                StopLayer(audio, index);
                return;
            }
        }
        else
            audio.SilentTime[index] = 0f;

        audio.Layers[index] ??= Play(uid, sound, float.NegativeInfinity, engine.MaxDistance);
        // LuaM-end
        if (audio.Layers[index] is not { } stream || !TryComp<AudioComponent>(stream, out var comp))
            return;

        var volume = weight > 0.001f ? engine.Volume + SharedAudioSystem.GainToVolume(weight) : float.NegativeInfinity;
        if (audio.Volumes[index] != volume)
        {
            audio.Volumes[index] = volume;
            _audio.SetVolume(stream, volume, comp);
        }

        // LuaM-start
        var rpm = MathHelper.Lerp(audio.Rpm, 1f, audio.Boost);
        var pitch = engine.BasePitch * (1f + (rpm - Centers[index]) * engine.PitchRange * 2f);
        pitch = Math.Clamp(pitch * MathHelper.Lerp(1f, BoostPitch * audio.BoostRpm, audio.Boost), 0.7f, 1.5f);
        // LuaM-end
        if (MathHelper.CloseTo(audio.Pitches[index], pitch, 0.002f))
            return;

        audio.Pitches[index] = pitch;
        IAudioSource source = comp;
        source.Pitch = pitch;
    }

    private EntityUid? Play(EntityUid uid, SoundSpecifier? sound, float volume, float maxDistance)
    {
        var param = AudioParams.Default.WithLoop(true).WithVolume(volume).WithMaxDistance(maxDistance);
        return _audio.PlayEntity(sound, Filter.Local(), uid, false, param)?.Entity;
    }

    // LuaM-start
    private void StopLayer(EngineAudio audio, int index)
    {
        audio.Layers[index] = _audio.Stop(audio.Layers[index]);
        audio.Volumes[index] = float.NaN;
        audio.Pitches[index] = float.NaN;
    }
    // LuaM-end

    private void StopAll(EngineAudio audio)
    {
        for (var i = 0; i < audio.Layers.Length; i++)
            StopLayer(audio, i); // LuaM

        audio.Skid = _audio.Stop(audio.Skid);
    }
}
