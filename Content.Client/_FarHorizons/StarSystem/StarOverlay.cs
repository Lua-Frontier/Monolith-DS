using System.Numerics;
using Content.Client.Parallax;
using Content.Client._LuaM.Parallax; // LuaM
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components; // LuaM
using Robust.Shared.Prototypes;
using Robust.Shared.Timing; // LuaM

namespace Content.Client._FarHorizons.StarSystem;

public sealed class StarOverlay : Overlay
{
    private readonly IEntityManager _entMan;
    private readonly IPrototypeManager _protoMan;

    private readonly ILightManager _lights = IoCManager.Resolve<ILightManager>(); // LuaM

    private Star? _star = null;
    private ShaderInstance? _shaderInstance = null;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

    // LuaM-start: Wolfgate BlackHole background lensing (AGPL-3.0-or-later).
    internal const float BackgroundParallax = 0.05f;
    private const float BlackHoleRadius = 12f;
    private const float BlackHoleEffectRadius = 5.2f;

    internal static bool IsBlackHole(Star? star) =>
        star?.Shader is "BlackHoleG" or "BlackHoleB" or "BlackHoleC" or "BlackHoleDebris";

    // One unit matches the bright Proteus band (52 world units, ~303 on the scanner).
    private const float SupernovaRadius = 57.1f;
    internal const float SupernovaReach = 1.5f;

    private static bool RefractsBackground(Star? star) => IsBlackHole(star) || star?.Shader == "SupernovaStar";

    // Clyde supplies shader TIME from the same clock. Only the moving front needs a copy.
    private readonly IGameTiming _timing = IoCManager.Resolve<IGameTiming>();
    public override bool RequestScreenTexture => IsBlackHole(_star) ||
        (_star?.Shader == "SupernovaStar" && _timing.RealTime.TotalSeconds % 36.0 is >= 4.9 and < 20.0);
    // LuaM-end

    public StarOverlay(IEntityManager entMan, IPrototypeManager protoMan)
    {
        ZIndex = ParallaxSystem.ParallaxZIndex + 1;
        _entMan = entMan;
        _protoMan = protoMan;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (!_entMan.TryGetComponent<StarSystemMapComponent>(args.MapUid, out var starSystem) ||
            starSystem.StarSystem == null)
        {
            _star = null;
            _shaderInstance = null;
            return false;
        }

        var star = starSystem.StarSystem.Star;

        // LuaM-start: avoid a screen copy when the whole lensing field is offscreen.
        if (RefractsBackground(star))
        {
            var eye = args.WorldAABB.Center;
            var offset = _entMan.System<ZoneParallaxSystem>().GetSkyOffset(args);
            var center = eye + (star.Position + offset - eye) * BackgroundParallax;
            var radius = star.VisualRadius * (IsBlackHole(star)
                ? BlackHoleRadius * BlackHoleEffectRadius
                : SupernovaRadius * SupernovaReach);
            if (Vector2.DistanceSquared(center, args.WorldAABB.ClosestPoint(center)) > radius * radius)
                return false;
        }
        // LuaM-end

        if (_star == star)
            return true;

        _shaderInstance = SetupStarShader(star);
        _star = star;
        return true;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (_shaderInstance == null) return;

        var handle = args.WorldHandle;
        var viewportBounds = args.WorldAABB;

        var view = _entMan.System<ZoneParallaxSystem>().GetSkyView(args); // LuaM
        _shaderInstance.SetParameter("viewportMin", view.Min); // LuaM
        _shaderInstance.SetParameter("viewportSize", viewportBounds.Size);
        _shaderInstance.SetParameter("parallaxCenter", view.Center); // LuaM
        
        // LuaM-start: the depth map is current only when Clyde drew FOV for this eye.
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

        PrepareRefractionShader(args); // LuaM
        handle.UseShader(_shaderInstance);
        handle.DrawRect(viewportBounds, Color.White);
        handle.UseShader(null);
    }

    // LuaM-start: adapted from Wolfgate BlackHole, without Lattice state.
    private void PrepareRefractionShader(in OverlayDrawArgs args)
    {
        if (!RefractsBackground(_star) || _shaderInstance == null)
            return;

        var blackHole = IsBlackHole(_star);
        if (blackHole)
            _shaderInstance.SetParameter("scopePixelWidth", 0f);
        else
            _shaderInstance.SetParameter("onScope", false);
        _shaderInstance.SetParameter("parallaxFactor", BackgroundParallax);
        _shaderInstance.SetParameter("solarRadiusFactor", blackHole ? BlackHoleRadius : SupernovaRadius);
        _shaderInstance.SetParameter("effectRadius", blackHole ? BlackHoleEffectRadius : SupernovaReach);
        if (!RequestScreenTexture || ScreenTexture == null)
        {
            _shaderInstance.SetParameter("hasBackground", false);
            return;
        }

        _shaderInstance.SetParameter("hasBackground", true);

        var origin = args.Viewport.WorldToLocal(Vector2.Zero);
        var right = args.Viewport.WorldToLocal(Vector2.UnitX) - origin;
        var up = args.Viewport.WorldToLocal(Vector2.UnitY) - origin;
        right.Y = -right.Y;
        up.Y = -up.Y;
        _shaderInstance.SetParameter("SCREEN_TEXTURE", ScreenTexture);
        _shaderInstance.SetParameter("worldToScreenX", right);
        _shaderInstance.SetParameter("worldToScreenY", up);
    }
    // LuaM-end

    private ShaderInstance? SetupStarShader(Star star) => CreateStarShader(star, _protoMan); // LuaM

    // LuaM: shared shader construction for the sector and navigation displays.
    public static ShaderInstance? CreateStarShader(Star star, IPrototypeManager prototypes)
    {
        if (!prototypes.TryIndex<ShaderPrototype>(star.Shader, out var shaderProto))
            return null;
        
        var shader = shaderProto.InstanceUnique();

        var starPos = star.Position;
        var starColor = new Vector3(star!.Color.R, star!.Color.G, star!.Color.B);

        shader.SetParameter("starWorldPos", starPos);
        shader.SetParameter("starRadius", star.VisualRadius); // LuaM
        shader.SetParameter("starColor", starColor);
        shader.SetParameter("starLuminosity", star.Luminocity);
        shader.SetParameter("rotationAngle", star.Rotation);

        if (star.Rings != null)
        {
            shader.SetParameter("hasRings", true);
            shader.SetParameter("ringsRadiusInner", star.Rings.RadiusInner);
            shader.SetParameter("ringsRadiusOuter", star.Rings.RadiusOuter);
            shader.SetParameter("ringsBandFrequency", star.Rings.BandFrequency);

            var ringsColor1 = new Vector3(star.Rings.Color1.R, star.Rings.Color1.G, star.Rings.Color1.B);
            shader.SetParameter("ringsColor1", ringsColor1);
            var ringsColor2 = new Vector3(star.Rings.Color2.R, star.Rings.Color2.G, star.Rings.Color2.B);
            shader.SetParameter("ringsColor2", ringsColor2);
            var ringsColor3 = new Vector3(star.Rings.Color3.R, star.Rings.Color3.G, star.Rings.Color3.B);
            shader.SetParameter("ringsColor3", ringsColor3);
        }
        else
        {
            shader.SetParameter("hasRings", false);
        }

        return shader;
    }

    public void ResetShader()
    {
        _star = null;
        _shaderInstance = null;
    }
}