// LuaM-start
using Content.Goobstation.Client.Audio;
using Content.Shared._LuaM.Cyberware;
using Robust.Shared.Audio.Components;
using Robust.Shared.Timing;
// LuaM-end
using Content.Shared.CCVar;
using Content.Shared.Chat;
using Content.Shared.Corvax.TTS;
using Content.Shared._LuaM.Hearing; // LuaM
using Robust.Client.Audio;
using Robust.Client.Player; // LuaM
using Robust.Client.ResourceManagement;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.ContentPack;
using Robust.Shared.Utility;

namespace Content.Client.Corvax.TTS;

/// <summary>
/// Plays TTS audio in world.
/// </summary>
// ReSharper disable once InconsistentNaming
public sealed partial class TTSSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IResourceManager _res = default!;
    [Dependency] private AudioSystem _audio = default!;
    [Dependency] private IPlayerManager _player = default!; // LuaM

    private ISawmill _sawmill = default!;

    // Static so the root survives system shutdown/reinit, e.g. round restart.
    private static readonly MemoryContentRoot ContentRoot = new();
    private static bool _rootRegistered;
    private static readonly ResPath Prefix = ResPath.Root / "TTS";

    private const float WhisperFade = 3f;
    private const float MinimalVolume = -6f;
    private const float VoiceRange = 10f;
    private const float WhisperMuffledRange = 5f;

    private float _volume;
    private float _volumeRadio;
    private bool _playRadio = true;
    private int _fileIdx;

    // LuaM-start
    [Dependency] private AudioEffectSystem _effects = default!;
    [Dependency] private IGameTiming _timing = default!;

    private readonly Queue<Echo> _echoes = new();
    private readonly Dictionary<EntityUid, float> _voices = new();
    private TimeSpan _nextMix;
    private bool _mixActive;
    private readonly record struct Echo(TimeSpan Due, EntityUid Listener, EntityUid? Source,
        AudioStream Stream, ResolvedPathSpecifier Path, AudioParams Parameters);

    public bool HasVoiceEffect(EntityUid uid) => _voices.ContainsKey(uid) &&
        TryComp<BerserkHeartComponent>(_player.LocalEntity, out var heart) && heart.Active;

    private float Distortion()
    {
        if (!TryComp<BerserkHeartComponent>(_player.LocalEntity, out var heart) || !heart.Active)
            return 0f;
        return 0.18f + 0.82f * heart.Progress(_timing.CurTime);
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_voices.Count == 0 && _echoes.Count == 0)
            return;

        var now = _timing.RealTime;
        while (_echoes.TryPeek(out var echo) && echo.Due <= now)
        {
            _echoes.Dequeue();
            if (_player.LocalEntity == echo.Listener && Distortion() > 0f &&
                !HasComp<DeafComponent>(echo.Listener) && (echo.Source == null || Exists(echo.Source)))
                PlayVoice(echo.Stream, echo.Source, echo.Path, echo.Parameters, true);
        }

        if (now < _nextMix)
            return;
        _nextMix = now + TimeSpan.FromSeconds(0.1);
        var amount = Distortion();
        foreach (var (uid, volume) in _voices)
        {
            if (!TryComp<AudioComponent>(uid, out var audio))
            {
                _voices.Remove(uid);
                continue;
            }

            if (amount > 0f && !_mixActive)
                _effects.TryAddEffect((uid, audio), "Hangar");
            else if (amount == 0f && _mixActive)
                _effects.TryRemoveEffect((uid, audio));

            if (amount > 0f || _mixActive)
                _audio.SetVolume(uid, volume - 12f * amount, audio);
        }
        _mixActive = amount > 0f;
    }

    private void PlayVoice(AudioStream stream, EntityUid? source, ResolvedPathSpecifier path, AudioParams parameters, bool delayed)
    {
        var amount = Distortion();
        var mix = parameters.AddVolume(-12f * amount).WithPitchScale(1f - amount * (delayed ? 0.18f : 0.12f));
        var played = source is { } speaker
            ? _audio.PlayEntity(stream, speaker, path, mix)
            : _audio.PlayGlobal(stream, path, mix);
        if (played is not { } voice)
            return;

        _voices[voice.Entity] = parameters.Volume;
        if (amount <= 0f)
            return;

        _effects.TryAddEffect((voice.Entity, voice.Component), "Hangar");
        // Share the decoded buffer. The delayed voice also works without OpenAL EFX.
        if (!delayed && _player.LocalEntity is { } listener && _echoes.Count < 12)
        {
            _echoes.Enqueue(new Echo(_timing.RealTime + TimeSpan.FromSeconds(0.235), listener,
                source, stream, path, parameters.AddVolume(-12f + 10f * amount)));
        }
    }
    // LuaM-end

    public override void Initialize()
    {
        _sawmill = Logger.GetSawmill("tts");
        if (!_rootRegistered)
        {
            _res.AddRoot(Prefix, ContentRoot);
            _rootRegistered = true;
        }

        _cfg.OnValueChanged(CCVars.TTSVolume, OnTtsVolumeChanged, true);
        _cfg.OnValueChanged(CCVars.TTSVolumeRadio, OnTtsRadioVolumeChanged, true);
        _cfg.OnValueChanged(CCVars.RadioTTSSoundsEnabled, OnTtsPlayRadioChanged, true);
        SubscribeNetworkEvent<PlayTTSEvent>(OnPlayTTS);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        _voices.Clear(); // LuaM
        _echoes.Clear(); // LuaM
        _cfg.UnsubValueChanged(CCVars.TTSVolume, OnTtsVolumeChanged);
        _cfg.UnsubValueChanged(CCVars.TTSVolumeRadio, OnTtsRadioVolumeChanged);
        _cfg.UnsubValueChanged(CCVars.RadioTTSSoundsEnabled, OnTtsPlayRadioChanged);
    }

    public void RequestPreviewTTS(string voiceId)
    {
        RaiseNetworkEvent(new RequestPreviewTTSEvent(voiceId));
    }

    private void OnTtsVolumeChanged(float volume)
    {
        _volume = volume;
    }

    private void OnTtsRadioVolumeChanged(float volume)
    {
        _volumeRadio = volume;
    }

    private void OnTtsPlayRadioChanged(bool radio)
    {
        _playRadio = radio;
    }

    private void OnPlayTTS(PlayTTSEvent ev)
    {
        if (ev.IsRadio && !_playRadio)
            return;

        // LuaM-start: deaf creatures hear no voices at all, not even muffled
        if (HasComp<DeafComponent>(_player.LocalEntity))
            return;
        // LuaM-end

        if (ev.Data is not { Length: > 0 })
        {
            _sawmill.Warning("TTS event has no audio data");
            return;
        }

        _sawmill.Verbose($"Play TTS audio {ev.Data.Length} bytes from {ev.SourceUid} entity");

        var filePath = new ResPath($"{_fileIdx++}.ogg");
        ContentRoot.AddOrUpdateFile(filePath, ev.Data);

        var audioResource = new AudioResource();
        audioResource.Load(IoCManager.Instance!, Prefix / filePath);
        var soundSpecifier = new ResolvedPathSpecifier(Prefix / filePath);

        var audioParams = AudioParams.Default
            .WithVolume(AdjustVolume(ev.IsWhisper, ev.IsRadio))
            .WithMaxDistance(AdjustDistance(ev.IsWhisper));

        if (ev.SourceUid != null)
        {
            if (TryGetEntity(ev.SourceUid.Value, out var sourceUid))
                PlayVoice(audioResource.AudioStream, sourceUid.Value, soundSpecifier, audioParams, false); // LuaM
        }
        else
        {
            PlayVoice(audioResource.AudioStream, null, soundSpecifier, audioParams, false); // LuaM
        }

        ContentRoot.RemoveFile(filePath);
    }

    private float AdjustVolume(bool isWhisper, bool isRadio)
    {
        var volume = MinimalVolume + SharedAudioSystem.GainToVolume(_volume);

        if (isWhisper && !isRadio)
            volume -= SharedAudioSystem.GainToVolume(WhisperFade);
        else if (isRadio)
            volume = MinimalVolume + SharedAudioSystem.GainToVolume(_volumeRadio);

        return volume;
    }

    private float AdjustDistance(bool isWhisper)
    {
        return isWhisper ? WhisperMuffledRange : VoiceRange;
    }
}
