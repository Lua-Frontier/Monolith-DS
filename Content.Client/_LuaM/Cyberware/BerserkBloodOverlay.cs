using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Cyberware;

// LuaM-start
public sealed partial class BerserkBloodOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> BloodShader = "BerserkBlood";

    [Dependency] private IPrototypeManager _proto = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IEntityManager _entities = default!;

    public override OverlaySpace Space => OverlaySpace.WorldSpace;
    public override bool RequestScreenTexture => true;
    private readonly ShaderInstance _shader;

    public BerserkBloodOverlay()
    {
        IoCManager.InjectDependencies(this);
        ZIndex = 85;
        _shader = _proto.Index(BloodShader).InstanceUnique();
    }

    public void UpdateEffect(float strength, float loss, float pulse, float fault, float stun, bool reduced)
    {
        _shader.SetParameter("intensity", strength * (reduced ? 0.42f : 1f));
        _shader.SetParameter("loss", loss);
        _shader.SetParameter("stun", reduced ? 0f : stun);
        _shader.SetParameter("pulse", reduced ? 0f : pulse);
        _shader.SetParameter("fault", reduced ? 0f : fault);
        _shader.SetParameter("detail", reduced ? 0f : 1f);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        return _entities.TryGetComponent(_player.LocalEntity, out EyeComponent? eye)
            && args.Viewport.Eye == eye.Eye;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (ScreenTexture == null)
            return;

        _shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawRect(args.WorldBounds, Color.White);
        handle.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }
}
// LuaM-end
