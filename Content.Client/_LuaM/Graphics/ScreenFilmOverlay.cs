using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Graphics;

// -- Виньетка и зерно постоянно, хроматическая аберрация короткой вспышкой от урона и ЭМИ
public sealed partial class ScreenFilmOverlay : Overlay
{
    private const float GrainFps = 24f;
    private const float AberrationPixels = 6f;
    private const float PulseDecay = 4f;
    private static readonly ProtoId<ShaderPrototype> Shader = "LuaMScreenFilm";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly ShaderInstance _shader;
    private float _pulse;

    public bool Film;
    public bool Aberration;
    public bool StaticGrain;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;

    public ScreenFilmOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(Shader).InstanceUnique();
        ZIndex = 50;
    }

    public void Pulse(float strength)
    {
        if (Aberration)
            _pulse = MathF.Max(_pulse, Math.Clamp(strength, 0f, 1f));
    }

    public void Decay(float frameTime)
    {
        _pulse = MathF.Max(0f, _pulse - PulseDecay * frameTime);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return (Film || _pulse > 0.01f) && args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var frame = StaticGrain ? 0f : MathF.Floor((float) (_timing.RealTime.TotalSeconds * GrainFps) % 997f);
        _shader.SetParameter("sceneTexture", ScreenTexture);
        _shader.SetParameter("vignette", Film ? 1f : 0f);
        _shader.SetParameter("grain", Film ? 1f : 0f);
        _shader.SetParameter("aberration", _pulse * _pulse * AberrationPixels);
        _shader.SetParameter("seed", frame * 0.618f);
        var world = args.WorldHandle;
        world.UseShader(_shader);
        world.DrawRect(args.WorldBounds, Color.White);
        world.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }
}
