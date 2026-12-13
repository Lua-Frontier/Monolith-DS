using Content.Shared._LuaM.Hearing;
using Robust.Client.Audio;
using Robust.Client.Player;
using Robust.Shared;
using Robust.Shared.Configuration;

namespace Content.Client._LuaM.Hearing;

/// <summary>
/// Muffles or mutes all sound while the player's own body is deaf.
/// </summary>
public sealed partial class DeafSystem : EntitySystem
{
    [Dependency] private IAudioManager _audio = default!;
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IPlayerManager _player = default!;

    // LuaM-start
    [Dependency] private Robust.Shared.Timing.IGameTiming _timing = default!;
    private float _heartGain = 1f;
    private EntityUid? _listener;
    // LuaM-end
    private bool _deaf;

    public override void Shutdown()
    {
        base.Shutdown();

        if (_deaf)
            Restore();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var deaf = TryComp<DeafComponent>(_player.LocalEntity, out var comp);

        // The engine sets the gain back when the window regains focus or the volume setting changes,
        // so it is held down every frame instead of only once.
        // LuaM-start: retain combat cues and respect stronger independent deafness.
        if (_listener != _player.LocalEntity)
        {
            _listener = _player.LocalEntity;
            _heartGain = 1f;
        }

        var target = 1f;
        if (TryComp<Content.Shared._LuaM.Cyberware.BerserkHeartComponent>(_listener, out var heart))
            target -= (1f - Math.Clamp(heart.MuffledSoundVolume, 0f, 1f)) * heart.Progress(_timing.CurTime);

        _heartGain += Math.Clamp(target - _heartGain, -frameTime, frameTime * 0.16f);
        var gain = Math.Min(_heartGain, deaf ? Math.Clamp(comp!.SoundVolume, 0f, 1f) : 1f);
        if (gain < 1f)
            _audio.SetMasterGain(_cfg.GetCVar(CVars.AudioMasterVolume) * gain);
        else if (_deaf)
            Restore();

        _deaf = gain < 1f;
        // LuaM-end
    }

    private void Restore()
    {
        _deaf = false;
        _audio.SetMasterGain(_cfg.GetCVar(CVars.AudioMasterVolume));
    }
}
