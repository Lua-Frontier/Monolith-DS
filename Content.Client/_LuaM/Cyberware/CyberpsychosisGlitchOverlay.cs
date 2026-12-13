/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._Goobstation.Sandevistan;
using Content.Shared._LuaM.Cyberware;
using Content.Shared.Mobs.Systems; // LuaM
using Robust.Shared.Timing; // LuaM
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Cyberware;

public sealed partial class CyberpsychosisGlitchOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> GlitchShader = "LuaMCyberwareGlitch"; // LuaM
    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IEntityManager _entities = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true; // LuaM

    // LuaM-start
    [Dependency] private IGameTiming _timing = default!;
    private const float FadeSeconds = 2f;
    private EntityUid? _fading;
    private TimeSpan _fadeStart;
    private float _fadeIntensity;

    public void FadeOut(EntityUid uid, float intensity)
    {
        if (_player.LocalEntity != uid || intensity <= 0f)
            return;

        _fading = uid;
        _fadeStart = _timing.RealTime;
        _fadeIntensity = intensity;
    }
    // LuaM-end

    private readonly ShaderInstance _glitch;

    public CyberpsychosisGlitchOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = 90; // LuaM: after damage, monochrome vision and screen film.
        _glitch = _proto.Index(GlitchShader).InstanceUnique();
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (_player.LocalEntity is not { } uid || !_entities.TryGetComponent(uid, out EyeComponent? eye)
            || args.Viewport.Eye != eye.Eye)
            return false;

        var viewer = _entities.GetComponentOrNull<CyberpsychosisGlitchComponent>(uid);
        var intensity = viewer?.Intensity ?? _entities.GetComponentOrNull<SandevistanGlitchComponent>(uid)?.Intensity ?? 0f;
        // LuaM-start: keep the original pattern, fade the final composite.
        var opacity = 1f;
        if (intensity > 0f)
            _fading = null;
        else
        {
            if (_fading != uid)
                return false;

            var t = (float) (_timing.RealTime - _fadeStart).TotalSeconds / FadeSeconds;
            if (t >= 1f || !_entities.System<MobStateSystem>().IsAlive(uid))
            {
                _fading = null;
                return false;
            }

            intensity = _fadeIntensity;
            opacity = 1f - t * t * (3f - 2f * t);
        }
        _glitch.SetParameter("opacity", opacity);
        // LuaM-end

        _glitch.SetParameter("intensity", Math.Clamp(intensity, 0f, 1f));
        _glitch.SetParameter("psychosis", viewer != null ? 1f : 0f);
        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        _glitch.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        var handle = args.WorldHandle;
        handle.UseShader(_glitch);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _glitch.Dispose();
        base.DisposeBehavior();
    }
}
