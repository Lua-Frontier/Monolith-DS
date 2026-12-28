using Content.Client.Viewport;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._Scp.Vignette;

public sealed partial class VignetteOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> VignetteShader = "Vignette";

    [Dependency] private IPrototypeManager _prototype = default!;

    private readonly ShaderInstance _shader;

    public bool Enabled; // SCM
    public float Strength = 1f; // SCM

    public VignetteOverlay()
    {
        IoCManager.InjectDependencies(this);

        _shader = _prototype.Index<ShaderPrototype>(VignetteShader).Instance().Duplicate();
    }

    public override OverlaySpace Space => OverlaySpace.WorldSpace;

    // SCM-start: the shader only blends a dark edge over the frame and never reads the screen,
    // the full screen copy every frame (and once more for every z-level eye) was wasted.
    public override bool RequestScreenTexture => false;

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        // Mono: Prevent a stupid bug with Z eyes causing multiple vignettes showing causing rendering issues.
        // This took me too long to find for how simple it was.
        return Enabled && Strength > 0f && args.Viewport.Eye is not ScalingViewport.ZEye;
    }
    // SCM-end

    protected override void Draw(in OverlayDrawArgs args)
    {
        _shader.SetParameter("vignette_color", Color.Black.WithAlpha(Strength)); // SCM: WithAlpha(0.9f), шейдер раньше игнорировал альфу

        args.WorldHandle.UseShader(_shader);
        args.WorldHandle.DrawRect(args.WorldBounds, Color.White);
        args.WorldHandle.UseShader(null);
    }
}
