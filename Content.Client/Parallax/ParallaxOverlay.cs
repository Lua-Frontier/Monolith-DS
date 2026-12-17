using System.Numerics;
using Content.Client.Parallax.Managers;
using Content.Client.Viewport; // CrystallEdge
using Content.Client._WG.Caverns; // WOLFGATE(Caverns)
using Content.Client._LuaM.Parallax; // LuaM
using Content.Shared._CE.ZLevels.Core.Components; // CrystallEdge
using Content.Shared._CE.ZLevels.Core.EntitySystems; // CrystallEdge
using Content.Shared.CCVar;
using Content.Shared.Parallax.Biomes;
using Robust.Client.Graphics;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client.Parallax;

public sealed partial class ParallaxOverlay : Overlay
{
    [Dependency] private IEntityManager _entManager = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    [Dependency] private IConfigurationManager _configurationManager = default!;
    private SharedMapSystem _mapManager => _entManager.System<SharedMapSystem>();
    [Dependency] private IParallaxManager _manager = default!;
    private readonly ParallaxSystem _parallax;
    private readonly CESharedZLevelsSystem _zLevel; //CrystallEdge

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowWorld;

    public ParallaxOverlay()
    {
        ZIndex = ParallaxSystem.ParallaxZIndex;
        IoCManager.InjectDependencies(this);
        _parallax = _entManager.System<ParallaxSystem>();
        _zLevel = _entManager.System<CESharedZLevelsSystem>(); //CrystallEdge
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.MapId == MapId.Nullspace)
            return false;

        if (_entManager.System<WGCavernViewSystem>().HidesSky(args.MapUid, args.WorldAABB)) // WOLFGATE(Caverns): no sky in a cavern or through a cavern mouth.
            return false;

        //CrystallEdge draw parallax only for lowest zlevel
        if (args.Viewport.Eye is ScalingViewport.ZEye zEye)
            return zEye.DrawParallax;

        // Transit maps are mostly-empty carriers for a moving ship; painting the
        // skybox on them would overwrite the already-rendered world below.
        if (_entManager.HasComponent<CEZTransitMapComponent>(args.MapUid))
            return false;

        return !_zLevel.TryMapDown(args.MapUid, out _);
        //CrystallEdge end
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        if (args.MapId == MapId.Nullspace)
            return;

        if (!_configurationManager.GetCVar(CCVars.ParallaxEnabled))
            return;

        var position = args.Viewport.Eye?.Position.Position ?? Vector2.Zero;
        var worldHandle = args.WorldHandle;

        var realTime = (float) _timing.RealTime.TotalSeconds;

        // LuaM-start
        var zones = _entManager.System<ZoneParallaxSystem>();
        var skyOffset = zones.GetSkyOffset(args);
        if (zones.TryGetBlend(args.MapUid, out var blend, out var underlay))
        {
            if (underlay)
                DrawLayers(worldHandle, args.WorldAABB, _parallax.GetParallaxLayers(args.MapId), position, skyOffset, realTime, 1f);

            foreach (var (id, alpha) in blend)
            {
                DrawLayers(worldHandle, args.WorldAABB, _manager.GetParallaxLayers(id), position, skyOffset, realTime, alpha);
            }

            worldHandle.UseShader(null);
            return;
        }

        DrawLayers(worldHandle, args.WorldAABB, _parallax.GetParallaxLayers(args.MapId), position, skyOffset, realTime, 1f);
        worldHandle.UseShader(null);
    }

    private void DrawLayers(DrawingHandleWorld worldHandle, Box2 worldAABB, ParallaxLayerPrepared[] layers, Vector2 position, Vector2 skyOffset, float realTime, float alpha)
    {
        Color? modulate = alpha < 1f ? Color.White.WithAlpha(alpha) : null;
        // LuaM-end
        foreach (var layer in layers)
        {
            ShaderInstance? shader;

            if (!string.IsNullOrEmpty(layer.Config.Shader))
                shader = _prototypeManager.Index<ShaderPrototype>(layer.Config.Shader).Instance();
            else
                shader = null;

            worldHandle.UseShader(shader);
            var tex = layer.Texture;

            // Size of the texture in world units.
            var size = (tex.Size / (float) EyeManager.PixelsPerMeter) * layer.Config.Scale;

            // LuaM-start
            if (layer.Config.Bake is { } bake)
                tex = _entManager.System<ParallaxBakeSystem>().GetTexture(worldHandle, bake, tex, size.X);
            // LuaM-end

            // The "home" position is the effective origin of this layer.
            // Parallax shifting is relative to the home, and shifts away from the home and towards the Eye centre.
            // The effects of this are such that a slowness of 1 anchors the layer to the centre of the screen, while a slowness of 0 anchors the layer to the world.
            // (For values 0.0 to 1.0 this is in effect a lerp, but it's deliberately unclamped.)
            // The ParallaxAnchor adapts the parallax for station positioning and possibly map-specific tweaks.
            var home = layer.Config.WorldHomePosition + _manager.ParallaxAnchor;
            if (layer.Config.Slowness != 0f) // LuaM: слой с нулевым параллаксом закреплён в мире
                home += skyOffset;
            var scrolled = layer.Config.Scrolling * realTime;

            // Origin - start with the parallax shift itself.
            var originBL = (position - home) * layer.Config.Slowness + scrolled;

            // Place at the home.
            originBL += home;

            // Adjust.
            originBL += layer.Config.WorldAdjustPosition;

            // Centre the image.
            originBL -= size / 2;

            if (layer.Config.Tiled)
            {
                // Remove offset so we can floor.
                var flooredBL = worldAABB.BottomLeft - originBL;

                // Floor to background size.
                flooredBL = (flooredBL / size).Floored() * size;

                // Re-offset.
                flooredBL += originBL;

                for (var x = flooredBL.X; x < worldAABB.Right; x += size.X)
                {
                    for (var y = flooredBL.Y; y < worldAABB.Top; y += size.Y)
                    {
                        worldHandle.DrawTextureRect(tex, Box2.FromDimensions(new Vector2(x, y), size), modulate); // LuaM: modulate
                    }
                }
            }
            else
            {
                worldHandle.DrawTextureRect(tex, Box2.FromDimensions(originBL, size), modulate); // LuaM: modulate
            }
        }
    }
}

