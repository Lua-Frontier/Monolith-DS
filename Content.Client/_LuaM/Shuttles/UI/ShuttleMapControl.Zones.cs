// LuaM
using System.Numerics;
using Content.Client._LuaM.UserInterface.Hud;
using Content.Shared._Crescent.SpaceBiomes;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleMapControl
{
    private const float MapZoneHoverPixels = 6f;

    private readonly record struct MapZone(EntityUid Source, Vector2 Centre, float Radius, string Name);

    private readonly List<MapZone> _mapZones = new();
    private EntityUid? _mapZonePinned;
    private EntityUid? _mapZoneHovered;
    private Vector2 _mapZonePinnedAt;

    public bool ShowZones = true;

    private void DrawMapZones(DrawingHandleScreen handle, Matrix3x2 matty, Box2 viewBox)
    {
        _mapZones.Clear();
        _mapZoneHovered = null;
        if (!ShowZones)
            return;

        var protos = IoCManager.Resolve<IPrototypeManager>();
        var query = EntManager.EntityQueryEnumerator<SpaceBiomeSourceComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var source, out var xform))
        {
            if (xform.MapID != ViewingMap || source.SwapDistance is not { } radius || radius <= 0f)
                continue;

            var centre = _xformSystem.GetWorldPosition(xform);
            if (!viewBox.Enlarged(radius).Contains(centre))
                continue;

            var name = protos.TryIndex(source.Id, out var biome) ? biome.Name : source.Id.Id;
            _mapZones.Add(new MapZone(uid, centre, radius, name));
        }

        if (_mapZones.Count == 0)
            return;

        var mouse = GetLocalPosition(_inputs.MouseScreenPosition);
        var hovered = FindMapZone(mouse, matty);
        foreach (var zone in _mapZones)
        {
            var uiCentre = MapToScreen(zone.Centre, matty);
            var uiRadius = zone.Radius * MinimapScale;
            if (uiRadius < 4f)
                continue;

            var lit = zone.Source == hovered || zone.Source == _mapZonePinned;
            DrawMapZoneRing(handle, uiCentre, uiRadius, HudPalette.TextDim.WithAlpha(lit ? 0.6f : 0.22f));
        }

        _mapZoneHovered = hovered;
    }

    private void DrawMapZoneLabels(DrawingHandleScreen handle)
    {
        if (_mapZones.Count == 0 || FtlMode)
            return;

        var matty = Matrix3Helpers.CreateInverseTransform(Offset, Angle.Zero);
        var mouse = GetLocalPosition(_inputs.MouseScreenPosition);
        if (_mapZoneHovered is { } hoverZone && hoverZone != _mapZonePinned && FindMapInfoIcon(mouse) == null
            && TryGetMapZone(hoverZone, out var hover))
            DrawMapZoneLabel(handle, hover.Name, mouse);

        if (_mapZonePinned is { } pinned)
        {
            if (TryGetMapZone(pinned, out var zone))
                DrawMapZoneLabel(handle, zone.Name, MapToScreen(_mapZonePinnedAt, matty));
            else if (!EntManager.EntityExists(pinned))
                _mapZonePinned = null;
        }
    }

    private bool TryGetMapZone(EntityUid source, out MapZone zone)
    {
        foreach (var candidate in _mapZones)
        {
            if (candidate.Source != source)
                continue;

            zone = candidate;
            return true;
        }

        zone = default;
        return false;
    }

    private EntityUid? FindMapZone(Vector2 position, Matrix3x2 matty)
    {
        if (!PixelRect.Contains(position.Floored()))
            return null;

        EntityUid? best = null;
        var bestDistance = MapZoneHoverPixels * UIScale;
        foreach (var zone in _mapZones)
        {
            var distance = MathF.Abs(Vector2.Distance(position, MapToScreen(zone.Centre, matty)) - zone.Radius * MinimapScale);
            if (distance > bestDistance)
                continue;

            best = zone.Source;
            bestDistance = distance;
        }

        return best;
    }

    private bool PinMapZone(Vector2 position)
    {
        var matty = Matrix3Helpers.CreateInverseTransform(Offset, Angle.Zero);
        if (FindMapZone(position, matty) is not { } zone)
        {
            _mapZonePinned = null;
            return false;
        }

        _mapZonePinned = zone;
        _mapZonePinnedAt = InverseMapPosition(position);
        return true;
    }

    private void DrawMapZoneRing(DrawingHandleScreen handle, Vector2 centre, float radius, Color color)
    {
        var count = Math.Clamp((int) (radius * 0.25f), 48, 512);
        var verts = new Vector2[count + 1];
        var step = MathF.Tau / count;
        for (var i = 0; i <= count; i++)
        {
            verts[i] = centre + new Vector2(MathF.Cos(i * step), MathF.Sin(i * step)) * radius;
        }

        handle.DrawPrimitives(DrawPrimitiveTopology.LineStrip, verts, color);
    }

    private void DrawMapZoneLabel(DrawingHandleScreen handle, string name, Vector2 at)
    {
        var text = name.ToUpperInvariant();
        var size = handle.GetDimensions(_font, text, 1f);
        var pos = at + new Vector2(10f, -size.Y - 6f);
        pos.X = Math.Clamp(pos.X, 4f, MathF.Max(4f, PixelWidth - size.X - 10f));
        pos.Y = Math.Clamp(pos.Y, 4f, MathF.Max(4f, PixelHeight - size.Y - 6f));
        var box = new UIBox2(pos - new Vector2(4f, 2f), pos + size + new Vector2(4f, 2f));
        handle.DrawRect(box, HudPalette.Background.WithAlpha(0.85f));
        handle.DrawRect(box, HudPalette.Border, false);
        handle.DrawString(_font, pos, text, 1f, HudPalette.Text);
    }
}
