using System.Numerics;
using Content.Client.Parallax;
using Content.Client._LuaM.Parallax; // LuaM
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;
using Robust.Shared.Map.Components; // LuaM

namespace Content.Client._FarHorizons.StarSystem;

public sealed class AsteroidBeltOverlay : Overlay
{
    private readonly IEntityManager _entMan;
    private readonly IPrototypeManager _protoMan;

    private readonly ILightManager _lights = IoCManager.Resolve<ILightManager>(); // LuaM

    private Star? _star = null;
    private AsteroidBelt? _belt = null;
    private ShaderInstance? _shaderInstance = null;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

    public AsteroidBeltOverlay(IEntityManager entMan, IPrototypeManager protoMan)
    {
        ZIndex = ParallaxSystem.ParallaxZIndex + 2; // LuaM: draw after stellar background lensing.
        _entMan = entMan;
        _protoMan = protoMan;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (!_entMan.TryGetComponent<StarSystemMapComponent>(args.MapUid, out var starSystem) ||
            starSystem.StarSystem == null ||
            starSystem.StarSystem.AsteroidBelt == null)
        {
            _star = null;
            _belt = null;
            _shaderInstance = null;
            return false;
        }

        var belt = starSystem.StarSystem.AsteroidBelt;

        if (_belt == belt)
            return true;

        _star = starSystem.StarSystem.Star;
        _shaderInstance = CreateBeltShader(_star, belt, _protoMan); // LuaM
        _belt = belt;
        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (_shaderInstance == null)
            return;
        
        var handle = args.WorldHandle;
        var viewportBounds = args.WorldAABB;
        var view = _entMan.System<ZoneParallaxSystem>().GetSkyView(args); // LuaM
        _shaderInstance.SetParameter("viewportMin", view.Min); // LuaM
        _shaderInstance.SetParameter("viewportSize", viewportBounds.Size);

        // LuaM-start: match the star's camera position and wall-edge occlusion.
        _shaderInstance.SetParameter("parallaxCenter", view.Center); // LuaM
        var useFov = _lights.Enabled && _lights.DrawHardFov &&
            args.Viewport.Eye is { DrawFov: true, DrawLight: true } &&
            _entMan.TryGetComponent<MapComponent>(args.MapUid, out var map) && map.LightingEnabled;
        _shaderInstance.SetParameter("useFov", useFov);
        if (useFov)
        {
            _shaderInstance.SetParameter("fovOrigin", view.FovOrigin);
            _shaderInstance.SetParameter("fovDepth", args.Viewport.FovRenderTarget.Texture);
        }
        // LuaM-end
        handle.UseShader(_shaderInstance);
        handle.DrawRect(viewportBounds, Color.White);
        handle.UseShader(null);
    }

    // LuaM: shared by the sector and navigation displays.
    public static ShaderInstance? CreateBeltShader(Star star, AsteroidBelt belt, IPrototypeManager prototypes)
    {
        if (!prototypes.TryIndex<ShaderPrototype>(belt.Shader, out var shaderProto) ||
            !prototypes.TryIndex(belt.Palette, out var palette))
            return null;
        
        var shader = shaderProto.InstanceUnique();

        var starPos = star.Position;
        var starColor = new Vector3(star!.Color.R, star!.Color.G, star!.Color.B);

        shader.SetParameter("starWorldPos", starPos);
        shader.SetParameter("starRadius", star.Radius); // LuaM: exact protostar silhouette
        shader.SetParameter("starColor", starColor);
        shader.SetParameter("starLuminosity", star.Luminocity);

        var beltPos = belt.Position;

        shader.SetParameter("asteroidBeltPos", beltPos);
        shader.SetParameter("asteroidBeltRadialSize", belt.RadialSize);

        var color1 = new Vector3(palette.Color1.R, palette.Color1.G, palette.Color1.B);
        shader.SetParameter("color1", color1);
        var color2 = new Vector3(palette.Color2.R, palette.Color2.G, palette.Color2.B);
        shader.SetParameter("color2", color2);
        var color3 = new Vector3(palette.Color3.R, palette.Color3.G, palette.Color3.B);
        shader.SetParameter("color3", color3);
        var color4 = new Vector3(palette.Color4.R, palette.Color4.G, palette.Color4.B);
        shader.SetParameter("color4", color4);

        return shader;
    }

    public void ResetShader()
    {
        _belt = null;
        _shaderInstance = null;
    }
}