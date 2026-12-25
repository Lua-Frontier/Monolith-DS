using Content.Shared.Audio;
using Content.Shared.GameTicking;
using AudioComponent = Robust.Shared.Audio.Components.AudioComponent;

namespace Content.Client.Audio;

public sealed partial class ContentAudioSystem : SharedContentAudioSystem
{
    // Need how much volume to change per tick and just remove it when it drops below "0"
    private readonly Dictionary<EntityUid, (float VolumeChange, MusicChannel Channel)> _fadingOut = new(); // LuaM

    // Need volume change per tick + target volume.
    private readonly Dictionary<EntityUid, (float VolumeChange, float TargetVolume)> _fadingIn = new();

    private readonly List<EntityUid> _fadeToRemove = new();

    private const float MinVolume = -32f;
    private const float DefaultDuration = 2f;

    /*
     * Gain multipliers for specific audio sliders.
     * The float value will get multiplied by this when setting
     * i.e. a gain of 0.5f x 3 will equal 1.5f which is supported in OpenAL.
     */

    public const float MasterVolumeMultiplier = 3f;
    public const float MidiVolumeMultiplier = 0.25f;
    public const float AmbienceMultiplier = 3f;
    public const float AmbientMusicMultiplier = 3f;
    public const float LobbyMultiplier = 3f;
    public const float InterfaceMultiplier = 2f;
    public const float TtsMultiplier = 3f; // Corvax-TTS
    public const float CombatMultiplier = 3f; //Mono

    // LuaM-start: the music sliders display whole percentages, including for saved settings.
    internal static float NormalizeMusicGain(float gain, float scale) => gain <= 0.005f * scale ? 0f : gain;
    // LuaM-end

    public override void Initialize()
    {
        base.Initialize();

        UpdatesOutsidePrediction = true;
        InitializeAmbientMusic();
        InitializeLobbyMusic();
        SubscribeNetworkEvent<RoundRestartCleanupEvent>(OnRoundCleanup);
    }

    private void OnRoundCleanup(RoundRestartCleanupEvent ev)
    {
        _fadingOut.Clear();

        // Preserve lobby music but everything else should get dumped.
        var lobbyMusic = _lobbySoundtrackInfo?.MusicStreamEntityUid;
        TryComp(lobbyMusic, out AudioComponent? lobbyMusicComp);
        var oldMusicGain = lobbyMusicComp?.Gain;

        var restartAudio = _lobbyRoundRestartAudioStream;
        TryComp(restartAudio, out AudioComponent? restartComp);
        var oldAudioGain = restartComp?.Gain;

        SilenceAudio();

        if (oldMusicGain != null)
        {
            Audio.SetGain(lobbyMusic, oldMusicGain.Value, lobbyMusicComp);
        }

        if (oldAudioGain != null)
        {
            Audio.SetGain(restartAudio, oldAudioGain.Value, restartComp);
        }
        PlayRestartSound(ev);
    }

    public override void Shutdown()
    {
        base.Shutdown();
        ShutdownAmbientMusic();
        ShutdownLobbyMusic();
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (!_timing.IsFirstTimePredicted)
            return;

        UpdateAmbientMusic(frameTime);
        UpdateLobbyMusic();
        UpdateFades(frameTime);
    }

    #region Fades

    public void FadeOut(EntityUid? stream, AudioComponent? component = null, float duration = DefaultDuration)
    {
        if (stream == null || duration <= 0f || !Resolve(stream.Value, ref component, false)) // LuaM: the stream may have already ended
            return;

        // Just in case
        // TODO: Maybe handle the removals by making it seamless?
        _fadingIn.Remove(stream.Value);
        // LuaM start
        var diff = component.Params.Volume - MinVolume;
        if (!float.IsFinite(diff) || diff <= 0f)
        {
            _fadingOut.Remove(stream.Value);
            _audio.Stop(stream);
            return;
        }

        var channel = stream == _ambientMusicStream ? _playingChannel : MusicChannel.None;
        _fadingOut[stream.Value] = (diff / duration, channel);
        // LuaM end
    }

    // LuaM-start
    private void SilenceMusicStream(EntityUid stream)
    {
        _fadingIn.Remove(stream);
        _fadingOut.Remove(stream);
        if (!TryComp(stream, out AudioComponent? component))
            return;

        // Stop queues deletion. Silence the source before the next tick.
        _audio.SetGain(stream, 0f, component);
        _audio.Stop(stream, component);
    }
    // LuaM-end

    public void FadeIn(EntityUid? stream, AudioComponent? component = null, float duration = DefaultDuration)
    {
        // LuaM start
        if (stream == null || duration <= 0f || !Resolve(stream.Value, ref component, false) || !float.IsFinite(component.Params.Volume) || component.Params.Volume <= MinVolume)
            return;

        _fadingOut.Remove(stream.Value);
        var curVolume = component.Params.Volume;
        var change = (MinVolume - curVolume) / duration;
        _fadingIn[stream.Value] = (change, curVolume);
        _audio.SetVolume(stream, MinVolume, component);
        // LuaM end
    }

    private void UpdateFades(float frameTime)
    {
        _fadeToRemove.Clear();

        foreach (var (stream, (change, _)) in _fadingOut) // LuaM
        {
            if (!TryComp(stream, out AudioComponent? component))
            {
                _fadeToRemove.Add(stream);
                continue;
            }

            var volume = component.Params.Volume - change * frameTime; // LuaM
            volume = float.IsFinite(volume) ? MathF.Max(MinVolume, volume) : MinVolume; // LuaM
            _audio.SetVolume(stream, volume, component);

            if (volume <= MinVolume) // LuaM
            {
                _audio.Stop(stream);
                _fadeToRemove.Add(stream);
            }
        }

        foreach (var stream in _fadeToRemove)
        {
            _fadingOut.Remove(stream);
        }

        _fadeToRemove.Clear();

        foreach (var (stream, (change, target)) in _fadingIn)
        {
            // Cancelled elsewhere
            if (!TryComp(stream, out AudioComponent? component))
            {
                _fadeToRemove.Add(stream);
                continue;
            }

            var volume = component.Params.Volume - change * frameTime; // LuaM
            volume = float.IsFinite(volume) ? MathF.Min(target, volume) : target; // LuaM
            _audio.SetVolume(stream, volume, component);

            if (volume >= target) // LuaM
            {
                _fadeToRemove.Add(stream);
            }
        }

        foreach (var stream in _fadeToRemove)
        {
            _fadingIn.Remove(stream);
        }
    }

    #endregion
}

/// <summary>
/// Raised whenever ambient music tries to play.
/// </summary>
[ByRefEvent]
public record struct PlayAmbientMusicEvent(bool Cancelled = false);
