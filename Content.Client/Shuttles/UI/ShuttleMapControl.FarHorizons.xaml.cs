using System.Numerics;
using Content.Client._LuaM.StarSystem; // LuaM
using Content.Shared._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes; // LuaM

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleMapControl
{
    // LuaM-start
    private StarScopeSprite? _starScopeSprite;

    protected override void ExitedTree()
    {
        _starScopeSprite?.Dispose();
        _starScopeSprite = null;
        base.ExitedTree();
    }
    // LuaM-end

    private void DrawStarSystem(DrawingHandleScreen handle, Matrix3x2 matty)
    {
        if (!EntManager.TryGetComponent<TransformComponent>(_shuttleEntity, out var shuttleTransform) ||
            shuttleTransform.MapUid == null ||
            !EntManager.TryGetComponent<StarSystemMapComponent>(shuttleTransform.MapUid.Value, out var starSystem) ||
            starSystem.StarSystem == null)
            return;
        
        var centre = StarScopeSprite.DisplayCentre(EntManager, shuttleTransform.MapUid, starSystem.StarSystem.Star.Position); // LuaM
        var starPos = Vector2.Transform(centre, matty);
        starPos = starPos with { Y = -starPos.Y };
        starPos = ScalePosition(starPos);
        var starRadius = Star.MAP_PIXEL_SIZE * starSystem.StarSystem.Star.VisualRadius * MinimapScale; // LuaM

        // LuaM-start: the stellar body stays below planets, grids and contacts.
        _starScopeSprite ??= new StarScopeSprite(IoCManager.Resolve<IPrototypeManager>());
        _starScopeSprite.Draw(handle, starSystem.StarSystem, starPos, starRadius,
            0f, new UIBox2(Vector2.Zero, PixelSize));
        // LuaM-end

        // WOLFGATE(PlanetScan): worlds draw as their own planet sprite, at a size that reads as a world.
        if (WgDrawScopePlanets(handle, starSystem.StarSystem, shuttleTransform.MapUid)) return;

        foreach (var planet in starSystem.StarSystem.Planets)
        {
            var planetPos = Vector2.Transform(planet.Position, matty);
            planetPos = planetPos with { Y = -planetPos.Y };
            planetPos = ScalePosition(planetPos);
            var planetRadius = Planet.MAP_PIXEL_SIZE * planet.Radius * MinimapScale;
            handle.DrawCircle(planetPos, planetRadius, Color.Gray);
        }
    }
}