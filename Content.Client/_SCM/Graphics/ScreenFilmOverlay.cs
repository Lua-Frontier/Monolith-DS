using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._SCM.Graphics;

// -- Виньетка и зерно постоянно, хроматическая аберрация короткой вспышкой от урона и ЭМИ
public sealed partial class ScreenFilmOverlay : Overlay
{
    private const float GrainFps = 24f;
    // SCM-start
    private const float FilmVignette = 1.4f;
    private const float GrainStrength = 1.6f;
    // SCM-end
    // -- Расхождение каналов на краю экрана и в центре: чисто радиальное в центре равно нулю, а персонаж стоит именно там
    private const float AberrationPixels = 10f;
    private const float AberrationCenterPixels = 3.5f;
    private const float PulseDecay = 1.25f;
    private const float PulseVignette = 1.5f;
    private static readonly ProtoId<ShaderPrototype> Shader = "SCMScreenFilm";

    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly ShaderInstance _shader;
    private float _pulse;

    private bool _aberration;

    public bool Film;
    public bool Tone; // SCM
    public bool StaticGrain;

    public bool Aberration
    {
        get => _aberration;
        set
        {
            _aberration = value;
            if (!value)
                _pulse = 0f;
        }
    }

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
        return (Film || Tone || _pulse > 0.01f) && args.Viewport.Eye != null && args.Viewport.Eye == _eye.CurrentEye; // SCM
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        var frame = StaticGrain ? 0f : MathF.Floor((float) (_timing.RealTime.TotalSeconds * GrainFps) % 997f);
        _shader.SetParameter("sceneTexture", ScreenTexture);
        // SCM-start
        _shader.SetParameter("vignette", (Film ? FilmVignette : 0f) + _pulse * PulseVignette);
        _shader.SetParameter("grain", Film ? GrainStrength : 0f);
        _shader.SetParameter("filmTone", Tone ? 1f : 0f);
        // SCM-end
        _shader.SetParameter("aberration", _pulse * AberrationPixels);
        _shader.SetParameter("aberrationCenter", _pulse * AberrationCenterPixels);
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
