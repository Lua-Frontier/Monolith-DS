/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Client._FarHorizons.StarSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Robust.Client.Graphics;
using Content.Shared.Station.Components;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._SCM.StarSystem;

/// <summary>Draws the sector's stellar body within its navigation footprint.</summary>
public sealed class StarScopeSprite : IDisposable
{
    private const float CoronaReach = 1.45f;
    private const float BlackHoleReach = 5.2f;
    private readonly IPrototypeManager _prototypes;
    private Star? _star;
    private ShaderInstance? _shader;
    private ShaderInstance? _disk;

    // Use the same geometric centre as the station shield, only for the grid spanning the origin.
    public static Vector2 DisplayCentre(IEntityManager entities, EntityUid? map, Vector2 origin)
    {
        var transforms = entities.System<SharedTransformSystem>();
        var query = entities.EntityQueryEnumerator<StationMemberComponent, MapGridComponent, TransformComponent>();
        while (query.MoveNext(out _, out _, out var grid, out var xform))
        {
            if (xform.MapUid != map)
                continue;

            var world = transforms.GetWorldMatrix(xform);
            if (Matrix3x2.Invert(world, out var inverse) &&
                grid.LocalAABB.Contains(Vector2.Transform(origin, inverse)))
                return Vector2.Transform(grid.LocalAABB.Center, world);
        }
        return origin;
    }

    public StarScopeSprite(IPrototypeManager prototypes)
    {
        _prototypes = prototypes;
    }

    // SCM-start
    internal static bool UsesDiskScale(PlanetarySystem system) =>
        system.Star.Shader == "GalaxyStar" || (system.Star.Shader == "ProteusStar" && system.AsteroidBelt != null);
    // SCM-end

    public void Draw(DrawingHandleScreen handle, PlanetarySystem system, Vector2 centre, float radius, float turn, UIBox2 bounds)
    {
        // Keep the luminous band outside the central station hull.
        if (UsesDiskScale(system)) // SCM
            radius *= 1.65f;

        if (radius <= 0f || !UIBox2.FromDimensions(centre - new Vector2(radius * 1.42f),
                new Vector2(radius * 2.84f)).Intersects(bounds))
            return;

        var star = system.Star;
        if (!ReferenceEquals(_star, star))
        {
            _shader?.Dispose();
            _disk?.Dispose();
            _disk = star.Shader == "ProteusStar" && system.AsteroidBelt is { } belt
                ? AsteroidBeltOverlay.CreateBeltShader(star, belt, _prototypes)
                : null;
            _star = star;
            _shader = StarOverlay.CreateStarShader(star, _prototypes);
        }
        if (_shader == null)
            return;

        var blackHole = StarOverlay.IsBlackHole(star); // SCM
        var supernova = star.Shader == "SupernovaStar";
        var reach = blackHole ? BlackHoleReach : MathF.Max(CoronaReach, (star.Rings?.RadiusOuter ?? 0f) + 0.15f);
        // Fit the whole dust envelope in the same footprint and share the core scale.
        var diskReach = _disk != null && system.AsteroidBelt is { } disk
            ? disk.RadialSize.Y * 1.35f
            : 0f;
        if (supernova)
        {
            reach = StarOverlay.SupernovaReach;
            _shader.SetParameter("onScope", true);
        }
        else if (star.Shader == "ProteusStar")
            reach = MathF.Max(2.6f, diskReach / (25f * star.Radius));
        // SCM-start
        else if (star.Shader == "GalaxyStar")
        {
            reach = 1.35f;
            _shader.SetParameter("scopePixelWidth", reach / radius);
        }
        // SCM-end
        _shader.SetParameter("starWorldPos", Vector2.Zero);
        _shader.SetParameter("starRadius", 1f);
        _shader.SetParameter("solarRadiusFactor", 1f);
        _shader.SetParameter("parallaxFactor", 1f);
        _shader.SetParameter("parallaxCenter", Vector2.Zero);
        _shader.SetParameter("viewportMin", new Vector2(-reach));
        _shader.SetParameter("viewportSize", new Vector2(reach * 2f));
        _shader.SetParameter("useFov", false);
        if (blackHole || supernova)
        {
            _shader.SetParameter("scopePixelWidth", reach / radius); // SCM
            _shader.SetParameter("effectRadius", reach);
            _shader.SetParameter("hasBackground", false);
            _shader.SetParameter("worldToScreenX", Vector2.Zero);
            _shader.SetParameter("worldToScreenY", Vector2.Zero);
        }

        var transform = handle.GetTransform();
        handle.UseShader(_shader);
        handle.SetTransform(Matrix3x2.CreateRotation(turn, centre) * transform);
        var rect = UIBox2.FromDimensions(centre - new Vector2(radius), new Vector2(radius * 2f));
        handle.DrawRect(rect, Color.White);
        if (_disk != null && diskReach > 0f)
        {
            _disk.SetParameter("useFov", false);
            _disk.SetParameter("parallaxCenter", star.Position);
            _disk.SetParameter("viewportMin", star.Position - new Vector2(diskReach));
            _disk.SetParameter("viewportSize", new Vector2(2f * diskReach));
            handle.UseShader(_disk);
            handle.DrawRect(rect, Color.White);
        }
        handle.SetTransform(transform);
        handle.UseShader(null);
    }

    public void Dispose()
    {
        _shader?.Dispose();
        _disk?.Dispose();
        _disk = null;
        _shader = null;
        _star = null;
    }
}
