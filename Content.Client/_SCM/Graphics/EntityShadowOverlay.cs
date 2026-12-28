/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._SCM.Vehicles.Components; // SCM
using Content.Shared.Buckle.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Mobs.Components;
using Content.Shared.Rotation;
using Content.Shared.Standing;
using Content.Shared.Stealth.Components;
using Content.Shared.Vehicle.Components; // SCM
using Robust.Client.ComponentTrees;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Utility;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Robust.Shared.Maths.Color;

namespace Content.Client._SCM.Graphics;

// -- Тени существ: пятно под ногами и силуэт спрайта, положенный на пол в сторону от ближайших ламп и солнца.
// -- Силуэты рендерятся в общий атлас (как SpriteView), затем рисуются перекошенными квадами.
// -- Тень лежит на полу под жидкостью. Отражение рисуется поверх самой лужи.
public sealed partial class EntityShadowOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> UnshadedShader = "unshaded"; // SCM

    // SCM-start
    private const float RefreshInterval = 0.08f;
    private const float LampCheckInterval = 0.16f;
    private const float LampCheckMoveSquared = 0.04f;
    private const int MaxMobs = 96;
    private const int MaxLamps = 2;
    private const float LampStickiness = 1.15f;
    private const float OverheadRadius = 0.85f;
    // SCM-end
    private const float DefaultWidth = 0.75f;
    private const float ContactAlpha = 0.28f;
    private const float LampAlpha = 0.62f;
    private const float SunAlpha = 0.55f;
    private const float MinVisibleAlpha = 0.02f;
    private const int AtlasCells = 8;
    private const int CellPixels = 64;
    private const float CellHalfMeters = CellPixels / 2f / EyeManager.PixelsPerMeter;
    private const float AtlasInterval = 1f / 30f;
    private const float FlatOffset = 0.085f;
    private const float IndoorAmbient = 0.03f;
    private const float FadeRate = 2f;
    private const int TextureSize = 64;
    // SCM-start
    private const float SurfaceCheckInterval = 0.1f;
    private const float SurfaceStep = 0.125f;
    // SCM-end

    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ILightManager _light = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly EntityLookupSystem _lookup;
    private readonly SharedTransformSystem _transforms;
    private readonly SharedMapSystem _maps;
    private readonly SharedRoofSystem _roofs;
    private readonly LightTreeSystem _lightTree;
    private readonly OccluderSystem _occluders;
    private readonly SpriteSystem _sprites;

    private static readonly ProtoId<ShaderPrototype> SilhouetteShader = "SCMShadowSilhouette";
    private readonly ShaderInstance _silhouette;
    private readonly ShaderInstance _silhouetteFlat;
    private readonly IRenderTexture _atlas;
    private readonly List<Silhouette> _silhouettes = new();
    private readonly Stack<int> _freeCells = new();
    private bool _atlasDirty;
    private float _nextAtlas;

    private readonly OwnedTexture _texture;
    private readonly Dictionary<EntityUid, MobShadow> _shadows = new();
    private readonly Stack<MobShadow> _pool = new();
    private readonly HashSet<Entity<MobStateComponent>> _mobs = new();
    private readonly List<(float Distance, EntityUid Uid)> _ordered = new();
    private readonly HashSet<Entity<SharedPointLightComponent, TransformComponent>> _lights = new();
    private readonly List<LampCandidate> _candidates = new();
    private readonly List<EntityUid> _expired = new();

    private MapId _lastMap;
    private float _nextRefresh;
    private float _lastDraw;

    // SCM-start
    private readonly ShaderInstance _unshaded;
    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    // Оба слоя следуют за анимацией RotationVisualizerSystem, включая прерванное вставание.
    internal static float GroundTilt(IEntityManager entities, EntityUid uid, SpriteComponent sprite)
    {
        if (entities.TryGetComponent(uid, out RotationVisualsComponent? rotation))
        {
            var range = Math.Abs(Angle.ShortestDistance(rotation.VerticalRotation, rotation.HorizontalRotation).Theta);
            if (range > 0.001)
            {
                var angle = Math.Abs(Angle.ShortestDistance(rotation.VerticalRotation, sprite.Rotation).Theta);
                var t = (float) Math.Clamp(angle / range, 0.0, 1.0);
                return t * t * (3f - 2f * t);
            }
        }

        return entities.TryGetComponent(uid, out StandingStateComponent? state) &&
               state.CurrentState != StandingState.Standing ? 1f : 0f;
    }

    internal static float FootOffset(SpriteComponent sprite, Box2 bounds)
    {
        // Large equipment layers must not move the anchor below the soles.
        var sole = 0.42f * MathF.Abs(sprite.Scale.Y) - sprite.Offset.Y;
        return Math.Clamp(MathF.Min(-bounds.Bottom - 0.08f, sole), 0.1f, 0.9f);
    }
    // SCM-end

    public EntityShadowOverlay()
    {
        IoCManager.InjectDependencies(this);
        _lookup = _entities.System<EntityLookupSystem>();
        _transforms = _entities.System<SharedTransformSystem>();
        _maps = _entities.System<SharedMapSystem>();
        _roofs = _entities.System<SharedRoofSystem>();
        _lightTree = _entities.System<LightTreeSystem>();
        _occluders = _entities.System<OccluderSystem>();
        _sprites = _entities.System<SpriteSystem>();
        // Clyde рисует оверлей перед спрайтами равной глубины, но после FloorObjects.
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.Puddles;
        _unshaded = _prototypes.Index(UnshadedShader).Instance();
        _texture = CreateTexture();
        _silhouette = _prototypes.Index(SilhouetteShader).InstanceUnique();
        _silhouetteFlat = _prototypes.Index(SilhouetteShader).InstanceUnique();
        _silhouette.SetParameter("fadeStrength", 0.65f);
        _silhouette.SetParameter("blurPixels", 0f);
        _silhouetteFlat.SetParameter("fadeStrength", 0f);
        _silhouetteFlat.SetParameter("blurPixels", 1.45f);
        for (var cell = AtlasCells * AtlasCells - 1; cell >= 0; cell--)
            _freeCells.Push(cell);
        _atlas = _clyde.CreateRenderTarget(new Vector2i(AtlasCells * CellPixels, AtlasCells * CellPixels),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
            new TextureSampleParameters { Filter = true },
            "scm-shadow-atlas");
    }

    private OwnedTexture CreateTexture()
    {
        using var image = new Image<Rgba32>(Configuration.Default, TextureSize, TextureSize);
        var pixels = image.GetPixelSpan();
        for (var y = 0; y < TextureSize; y++)
        {
            for (var x = 0; x < TextureSize; x++)
            {
                var u = (x + 0.5f) / TextureSize * 2f - 1f;
                var v = (y + 0.5f) / TextureSize * 2f - 1f;
                var falloff = MathF.Max(0f, 1f - (u * u + v * v));
                pixels[y * TextureSize + x] = new Rgba32(255, 255, 255, (byte) (falloff * falloff * 255f));
            }
        }

        var parameters = new TextureLoadParameters
        {
            SampleParameters = new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.None },
            Srgb = false,
        };
        return _clyde.LoadTextureFromImage(image, "scm-entity-shadow", parameters);
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
    {
        if (args.Viewport.Eye is not { DrawLight: true } eye || eye != _eye.CurrentEye || !_light.Enabled)
            return false;

        return !_entities.TryGetComponent(args.MapUid, out MapComponent? map) || map.LightingEnabled;
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var now = (float) _timing.RealTime.TotalSeconds;
        var frameTime = Math.Clamp(now - _lastDraw, 0f, 0.25f);
        _lastDraw = now;

        if (args.MapId != _lastMap || now >= _nextRefresh)
        {
            _lastMap = args.MapId;
            _nextRefresh = now + RefreshInterval;
            Refresh(now, args.MapId, args.MapUid, args.WorldAABB.Enlarged(2f));
        }

        // SCM-start
        if (_shadows.Count == 0)
            return;
        // SCM-end

        // -- Экранные оси в мировых координатах: спрайты рисуются стоя относительно экрана при любом повороте камеры
        var viewport = args.Viewport;
        var screenCenter = viewport.Size / 2f;
        var origin = viewport.LocalToWorld(screenCenter).Position;
        var screenUp = origin - viewport.LocalToWorld(screenCenter + new Vector2(0f, 32f)).Position;
        screenUp = screenUp.LengthSquared() > 0f ? Vector2.Normalize(screenUp) : Vector2.UnitY;
        var eyeRotation = viewport.Eye?.Rotation ?? Angle.Zero;

        var screenRight = new Vector2(screenUp.Y, -screenUp.X);
        var fade = FadeRate * frameTime;
        _silhouettes.Clear();
        var world = args.WorldHandle;
        world.UseShader(_unshaded);
        foreach (var (uid, shadow) in _shadows)
        {
            if (!_entities.TryGetComponent(uid, out TransformComponent? xform) || xform.MapID != args.MapId
                || !HasFloorParent(xform) // SCM
                || !_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.AddToTree
                || sprite.Color.A <= 0f || _entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled)
            {
                ReleaseCell(shadow);
                continue;
            }

            // SCM-start
            var position = _transforms.GetWorldPosition(xform);
            shadow.Center = position;
            UpdateLamps(shadow, position, args.MapId);
            // SCM-end

            var lit = false;
            for (var i = shadow.Casts.Count - 1; i >= 0; i--)
            {
                var cast = shadow.Casts[i];
                // SCM: retire obsolete projections quickly when a door closes or the source changes.
                cast.Alpha = MoveTowards(cast.Alpha, cast.Target, cast.Target <= 0f ? fade * 2.5f : fade);
                if (cast.Alpha <= 0f && cast.Target <= 0f)
                {
                    shadow.Casts.RemoveAt(i);
                    continue;
                }

                shadow.Casts[i] = cast;
                lit |= cast.Alpha > MinVisibleAlpha;
            }

            var tilt = GroundTilt(_entities, uid, sprite);
            if (tilt != shadow.Tilt && shadow.Cell >= 0)
                _atlasDirty = true;
            shadow.Tilt = tilt;
            var bounds = _sprites.GetLocalBounds((uid, sprite)).Translated(sprite.Offset);
            var footOffset = FootOffset(sprite, bounds) * (1f - tilt);
            var feet = position - screenUp * footOffset;
            UpdateSurfaceLimits(shadow, feet, xform, now);

            // При падении опора плавно переходит от ступней к корпусу.
            var contact = shadow.Width * new Vector2(0.8f + 0.9f * tilt, 0.8f - 0.12f * tilt);
            var footprint = Box2.CenteredAround(feet, contact);
            world.DrawTextureRect(_texture, new Box2Rotated(footprint, -eyeRotation, feet),
                Color.Black.WithAlpha(ContactAlpha));

            var radius = MathF.Max(MathF.Max(-bounds.Left, bounds.Right), MathF.Max(-bounds.Bottom, bounds.Top));
            // -- Повёрнутый спрайт занимает в ячейке больше места; часть, которая не влезла, рисуется пятном с тем же весом
            var standFits = radius <= CellHalfMeters;
            var flatFits = radius * 1.42f <= CellHalfMeters;
            if (!lit)
            {
                ReleaseCell(shadow);
                continue;
            }

            if (!standFits && !flatFits || !AssignCell(shadow))
            {
                ReleaseCell(shadow);
                DrawBlobs(world, shadow, feet, 1f);
                continue;
            }

            var blobWeight = (standFits ? 0f : 1f - shadow.Tilt) + (flatFits ? 0f : shadow.Tilt);
            if (blobWeight > MinVisibleAlpha)
                DrawBlobs(world, shadow, feet, blobWeight);

            // SCM-start: a horizontal shear collapses to a line, so crossfade to a soft footprint.
            if (standFits && shadow.Tilt < 1f)
                DrawBlobs(world, shadow, feet, 1f - shadow.Tilt, screenUp);
            // SCM-end
            _silhouettes.Add(new Silhouette(uid, sprite, xform, shadow, feet, footOffset,
                MathF.Max(bounds.Top + footOffset, 0.3f), standFits ? 1f - shadow.Tilt : 0f, flatFits ? shadow.Tilt : 0f));
        }

        world.UseShader(null); // SCM
        if (_silhouettes.Count == 0)
            return;

        // -- Атлас: у каждого существа своя постоянная ячейка 2×2 м; перерисовка 30 раз в секунду или при новой ячейке
        if (_atlasDirty || now >= _nextAtlas)
        {
            _atlasDirty = false;
            _nextAtlas = now + AtlasInterval;
            var screen = args.RenderHandle.DrawingHandleScreen;
            var silhouettes = _silhouettes;
            var transforms = _transforms;
            var renderHandle = args.RenderHandle;
            screen.RenderInRenderTarget(_atlas, () =>
            {
                screen.SetTransform(Matrix3x2.Identity);
                foreach (var item in silhouettes)
                {
                    // SCM-start
                    var center = CellCenter(item.Shadow.Cell);
                    renderHandle.SetScissor(new UIBox2i((int) center.X - CellPixels / 2, (int) center.Y - CellPixels / 2,
                        (int) center.X + CellPixels / 2, (int) center.Y + CellPixels / 2));
                    screen.DrawEntity(item.Uid, center, Vector2.One,
                        transforms.GetWorldRotation(item.Xform) + eyeRotation, Angle.Zero,
                        item.Sprite.EnableDirectionOverride ? item.Sprite.DirectionOverride : null, item.Sprite, item.Xform, transforms);
                    renderHandle.SetScissor(null);
                    // SCM-end
                }
            }, Color.Transparent);
        }

        DrawSilhouettes(world, _silhouette, false, screenRight, screenUp);
        DrawSilhouettes(world, _silhouetteFlat, true, screenRight, screenUp);
        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    private void DrawSilhouettes(DrawingHandleWorld world, ShaderInstance shader, bool flat, Vector2 screenRight, Vector2 screenUp)
    {
        world.UseShader(shader);
        foreach (var item in _silhouettes)
        {
            var weight = flat ? item.FlatWeight : item.StandWeight;
            if (weight <= MinVisibleAlpha)
                continue;

            // -- Полпикселя отступа от края ячейки: билинейная выборка не цепляет соседей
            var center = CellCenter(item.Shadow.Cell);
            var half = CellPixels / 2f - 0.5f;
            var bottom = flat ? center.Y + half : center.Y + item.FootOffset * EyeManager.PixelsPerMeter;
            var region = new UIBox2(center.X - half, center.Y - half, center.X + half, bottom);
            var halfMeters = half / EyeManager.PixelsPerMeter;

            foreach (var cast in item.Shadow.Casts)
            {
                var alpha = cast.Alpha * weight;
                if (alpha <= MinVisibleAlpha || !TryGetCast(cast, item.Shadow, out var direction, out var length))
                    continue;

                if (flat)
                {
                    // Атлас уже содержит наклон тела. Его центр остаётся на самом персонаже.
                    var shift = item.Shadow.Center + direction * MathF.Min(FlatOffset, length);
                    world.SetTransform(new Matrix3x2(screenRight.X, screenRight.Y, screenUp.X, screenUp.Y, shift.X, shift.Y));
                    world.DrawTextureRectRegion(_atlas.Texture, new Box2(-halfMeters, -halfMeters, halfMeters, halfMeters),
                        Color.White.WithAlpha(alpha * 0.65f), region);
                    continue;
                }

                // SCM-start: keep the original horizontal foot span and shear the body away from the light.
                alpha *= SilhouetteWeight(direction, screenUp);
                if (alpha <= MinVisibleAlpha)
                    continue;
                var stretch = length / item.Height;
                // SCM-end
                world.SetTransform(new Matrix3x2(
                    screenRight.X, screenRight.Y,
                    direction.X * stretch, direction.Y * stretch,
                    item.Feet.X, item.Feet.Y));
                var quad = new Box2(-halfMeters, 0f, halfMeters, (bottom - region.Top) / EyeManager.PixelsPerMeter);
                world.DrawTextureRectRegion(_atlas.Texture, quad, Color.White.WithAlpha(alpha), region);
            }
        }
    }

    private bool AssignCell(MobShadow shadow)
    {
        if (shadow.Cell >= 0)
            return true;

        if (_freeCells.Count == 0)
            return false;

        shadow.Cell = _freeCells.Pop();
        _atlasDirty = true;
        return true;
    }

    private void ReleaseCell(MobShadow shadow)
    {
        if (shadow.Cell < 0)
            return;

        _freeCells.Push(shadow.Cell);
        shadow.Cell = -1;
    }

    private static Vector2 CellCenter(int index)
    {
        return new Vector2(index % AtlasCells * CellPixels + CellPixels / 2f, index / AtlasCells * CellPixels + CellPixels / 2f);
    }

    private bool TryGetCast(in Cast cast, MobShadow shadow, out Vector2 direction, out float length, bool limitSurface = true)
    {
        if (cast.Sun)
        {
            direction = cast.SunDirection;
            length = Math.Clamp(cast.SunLength * 0.55f, 0.3f, 2.5f);
        }
        else
        {
            var away = shadow.Center - cast.Position; // SCM
            var distance = away.Length();
            if (distance < 0.01f)
            {
                direction = default;
                length = 0f;
                return false;
            }

            direction = away / distance;
            length = MathF.Min(distance * 0.42f, 1.55f); // SCM
        }

        length *= Math.Clamp(shadow.Width / DefaultWidth, 0.5f, 1.5f) * (1f - 0.65f * shadow.Tilt);
        // SCM-start
        if (limitSurface)
            length = MathF.Min(length, cast.SurfaceLength);
        return length > 0.02f;
        // SCM-end
    }

    // SCM-start
    private static float SilhouetteWeight(Vector2 direction, Vector2 screenUp)
    {
        // Below 27 degrees the shear compresses sprite details into sharp horizontal streaks.
        // Keep only the soft projection there, fading the silhouette back in toward 65 degrees.
        var vertical = MathF.Abs(Vector2.Dot(direction, screenUp));
        var t = Math.Clamp((vertical - 0.45f) / (0.91f - 0.45f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }
    // SCM-end

    // Soft fallback for oversized sprites and grazing angles.
    private void DrawBlobs(DrawingHandleWorld world, MobShadow shadow, Vector2 feet, float weight, Vector2? screenUp = null)
    {
        foreach (var cast in shadow.Casts)
        {
            var alpha = cast.Alpha * weight;
            if (alpha <= MinVisibleAlpha || !TryGetCast(cast, shadow, out var direction, out var length))
                continue;

            // SCM-start
            if (screenUp is { } up)
            {
                alpha *= 1f - SilhouetteWeight(direction, up);
                if (alpha <= MinVisibleAlpha)
                    continue;
            }
            // SCM-end
            var size = new Vector2(shadow.Width * 0.75f, length + shadow.Width * 0.4f);
            var center = feet + direction * (length * 0.5f);
            var angle = new Angle(MathF.Atan2(-direction.X, direction.Y));
            world.DrawTextureRect(_texture,
                new Box2Rotated(Box2.CenteredAround(center, size), angle, center),
                Color.Black.WithAlpha(alpha));
        }
    }

    private static float MoveTowards(float value, float target, float delta)
    {
        return value < target ? MathF.Min(target, value + delta) : MathF.Max(target, value - delta);
    }

    private void Refresh(float now, MapId mapId, EntityUid mapUid, Box2 bounds)
    {
        foreach (var shadow in _shadows.Values)
            shadow.Seen = false;

        _mobs.Clear();
        _lookup.GetEntitiesIntersecting(mapId, bounds, _mobs, LookupFlags.Uncontained | LookupFlags.Approximate);

        _entities.TryGetComponent(mapUid, out SunShadowComponent? sun);
        var ambient = Color.FromSrgb(_clyde.GetClearColor(mapUid));
        var outdoorAmbient = 0.2126f * ambient.R + 0.7152f * ambient.G + 0.0722f * ambient.B;

        // -- Ближние к камере существа первыми: при толпе больше MaxMobs тени не скачут между случайными наборами
        var center = bounds.Center;
        _ordered.Clear();
        foreach (var mob in _mobs)
            _ordered.Add(((_transforms.GetWorldPosition(mob.Owner) - center).LengthSquared(), mob.Owner));
        _ordered.Sort(static (a, b) => a.Distance.CompareTo(b.Distance));

        var count = 0;
        foreach (var (_, uid) in _ordered)
        {
            if (count >= MaxMobs)
                break;

            if (!_entities.TryGetComponent(uid, out SpriteComponent? sprite) || !sprite.Visible || sprite.ContainerOccluded)
                continue;

            if (_entities.TryGetComponent(uid, out StealthComponent? stealth) && stealth.Enabled)
                continue;

            var xform = _entities.GetComponent<TransformComponent>(uid);
            if (!OnFloor(xform, out var indoors))
                continue;

            if (!_shadows.TryGetValue(uid, out var shadow))
            {
                shadow = _pool.Count > 0 ? _pool.Pop() : new MobShadow();
                shadow.Width = BodyWidth(uid);
                shadow.Casts.Clear();
                shadow.NextLampCheck = 0f;
                shadow.Cell = -1;
                shadow.NextSurfaceCheck = 0f;
                shadow.Tilt = 0f;
                _shadows[uid] = shadow;
            }

            count++;
            shadow.Seen = true;

            // -- Состав ламп и видимость обновляются редко; положение и яркость выбранных ламп — каждый кадр.
            var position = _transforms.GetWorldPosition(xform);
            var toGrid = xform.GridUid is { } probeGrid ? _transforms.GetInvWorldMatrix(probeGrid) : Matrix3x2.Identity;
            var probe = Vector2.Transform(position, toGrid);
            // SCM-start
            var sunAlpha = !indoors && sun != null && sun.Direction.LengthSquared() > 0.0001f
                ? Math.Clamp(sun.Alpha, 0f, 1f)
                : 0f;
            var sunlight = SunAlpha * sunAlpha > MinVisibleAlpha;
            var checkLamps = now >= shadow.NextLampCheck || sunlight != shadow.Sunlight
                || (probe - shadow.LampProbe).LengthSquared() > LampCheckMoveSquared
                || xform.GridUid != shadow.Grid
                || indoors != shadow.Indoors;
            // SCM-end

            for (var i = 0; i < shadow.Casts.Count; i++)
            {
                var cast = shadow.Casts[i];
                if (cast.Sun || checkLamps)
                {
                    cast.Target = 0f;
                    cast.Selected = false;
                }
                shadow.Casts[i] = cast;
            }

            if (sunlight && sun != null) // SCM
            {
                SetCast(shadow, new Cast
                {
                    Sun = true,
                    SunDirection = Vector2.Normalize(sun.Direction),
                    SunLength = sun.Direction.Length(),
                    Target = SunAlpha * sunAlpha,
                });
            }

            if (!checkLamps)
                continue;

            // -- Разброс по uid, чтобы проверки разных существ не совпадали в одном кадре
            shadow.NextLampCheck = now + LampCheckInterval * (0.75f + (uid.Id % 8) / 16f);
            shadow.LampProbe = probe;
            shadow.Grid = xform.GridUid;
            shadow.Indoors = indoors;
            shadow.NextSurfaceCheck = 0f;
            // SCM-start: reserve a projection for sunlight when it is present.
            shadow.Ambient = (indoors ? IndoorAmbient : outdoorAmbient) * 3f + 0.1f;
            shadow.Sunlight = sunlight;
            FindLamps(uid, mapId, position, shadow, sunlight ? MaxLamps - 1 : MaxLamps);
            // SCM-end
        }

        _expired.Clear();
        foreach (var (uid, shadow) in _shadows)
        {
            if (!shadow.Seen)
                _expired.Add(uid);
        }

        foreach (var uid in _expired)
        {
            var expired = _shadows[uid];
            ReleaseCell(expired);
            _pool.Push(expired);
            _shadows.Remove(uid);
        }
    }

    private static void SetCast(MobShadow shadow, Cast update)
    {
        for (var i = 0; i < shadow.Casts.Count; i++)
        {
            var cast = shadow.Casts[i];
            if (cast.Sun != update.Sun || cast.Source != update.Source)
                continue;

            update.Alpha = cast.Alpha;
            update.SurfaceLength = cast.SurfaceLength;
            shadow.Casts[i] = update;
            return;
        }

        update.SurfaceLength = float.MaxValue;
        shadow.NextSurfaceCheck = 0f;
        shadow.Casts.Add(update);
    }

    // SCM-start
    // Check between refreshes too. A visible passenger shares the vehicle's shadow.
    private bool HasFloorParent(TransformComponent xform)
    {
        var parent = xform.ParentUid;
        if (parent == xform.GridUid || parent == xform.MapUid)
            return true;

        return _entities.HasComponent<StrapComponent>(parent) &&
               !_entities.HasComponent<GridVehicleMoverComponent>(parent) &&
               !_entities.HasComponent<VehicleComponent>(parent);
    }
    // SCM-end

    // -- Тень падает только на пол: в космосе и на пустом тайле её нет; под крышей нет солнца
    private bool OnFloor(TransformComponent xform, out bool indoors)
    {
        indoors = false;
        if (xform.GridUid is not { } gridUid || !_entities.TryGetComponent(gridUid, out MapGridComponent? grid))
            return false;

        if (!HasFloorParent(xform)) // SCM
            return false;

        var coordinates = _transforms.WithEntityId(xform.Coordinates, gridUid);
        var indices = _maps.LocalToTile(gridUid, grid, coordinates);
        if (!_maps.TryGetTileRef(gridUid, grid, indices, out var tile) || tile.Tile.IsEmpty)
            return false;

        indoors = _entities.HasComponent<ImplicitRoofComponent>(gridUid)
            || _entities.TryGetComponent(gridUid, out RoofComponent? roof) && _roofs.IsRooved((gridUid, grid, roof), indices);
        return true;
    }

    // -- Лампы, чей радиус накрывает существо; лучом проверяем только самые сильные, чтобы свет из-за стены не давал тень.
    // -- Уже отбрасывающая тень лампа держится, пока другая не станет заметно сильнее: иначе тени скачут между соседними лампами
    // SCM-start
    private void FindLamps(EntityUid mob, MapId mapId, Vector2 position, MobShadow shadow, int slots)
    {
        _candidates.Clear();
        _lights.Clear();
        _lightTree.QueryAabb(_lights, mapId, Box2.CenteredAround(position, new Vector2(0.2f)));
        foreach (var (uid, light, xform) in _lights)
        {
            if (uid == mob || xform.ParentUid == mob ||
                !TryGetLamp(light, xform, position, out var lightPosition, out var weight))
                continue;

            if (!light.CastShadows)
            {
                shadow.Ambient += weight;
                continue;
            }

            var rank = weight * DirectionalShare(position, lightPosition) * (HasCast(shadow, uid) ? LampStickiness : 1f);
            _candidates.Add(new LampCandidate(uid, lightPosition, weight, rank));
        }

        _candidates.Sort(static (a, b) => b.Rank.CompareTo(a.Rank));
        var found = 0;
        var extra = 0;
        foreach (var lamp in _candidates)
        {
            // Limit the extra visibility rays used only for diffuse fill.
            if (found >= slots)
            {
                if (extra >= 2)
                    break;
                extra++;
            }
            if (!_occluders.InRangeUnoccluded(new MapCoordinates(position, mapId),
                    new MapCoordinates(lamp.Position, mapId), 0f, false))
                continue;

            if (found >= slots || lamp.Rank <= 0.001f)
            {
                shadow.Ambient += lamp.Weight;
                continue;
            }

            SetCast(shadow, new Cast
            {
                Source = lamp.Uid,
                Position = lamp.Position,
                Selected = true,
                Strength = found == 0 && !shadow.Sunlight ? 1f : 0.45f,
            });
            found++;
        }
    }

    private static float DirectionalShare(Vector2 position, Vector2 lamp)
    {
        var t = MathF.Min(1f, Vector2.Distance(position, lamp) / OverheadRadius);
        return t * t * (3f - 2f * t);
    }
    // SCM-end

    // SCM-start
    private bool TryGetLamp(SharedPointLightComponent light, TransformComponent xform, Vector2 position,
        out Vector2 lightPosition, out float weight)
    {
        var (origin, rotation) = _transforms.GetWorldPositionRotation(xform);
        lightPosition = origin + rotation.RotateVec(light.Offset);
        weight = 0f;
        if (!light.Enabled || light.ContainerOccluded || light.Radius <= 0f)
            return false;

        var delta = position - lightPosition;
        var distance = delta.Length();
        if (distance >= light.Radius)
            return false;

        // Та же кривая затухания, что у light_shared.swsl, с высотой источника 1 м.
        var s = Math.Clamp(MathF.Sqrt(delta.LengthSquared() + 1f) / light.Radius, 0f, 1f);
        var s2 = s * s;
        var curve = s + (s2 - s) * Math.Clamp(light.CurveFactor, 0f, 1f);
        var attenuation = (1f - s2) * (1f - s2) / (1f + MathF.Max(0f, light.Falloff) * curve);
        var color = Color.FromSrgb(light.Color);
        weight = attenuation * MathF.Max(0f, light.Energy)
            * (0.2126f * color.R + 0.7152f * color.G + 0.0722f * color.B);

        if (_prototypes.TryIndex(light.LightMask, out var mask))
        {
            var relative = Angle.FromWorldVec(delta) - SharedPointLightSystem.GetMaskWorldRotation(light, rotation);
            var coverage = 0f;
            foreach (var cone in mask.LightCones)
            {
                var angle = Math.Abs(Angle.ShortestDistance(relative, cone.Direction));
                if (angle > cone.OuterWidth.Theta)
                    continue;
                if (angle <= cone.InnerWidth.Theta)
                {
                    coverage = 1f;
                    break;
                }

                var span = cone.OuterWidth.Theta - cone.InnerWidth.Theta;
                if (span > 0)
                    coverage = MathF.Max(coverage, (float) ((cone.OuterWidth.Theta - angle) / span));
            }
            weight *= coverage;
        }

        return weight > 0.001f;
    }

    private void UpdateLamps(MobShadow shadow, Vector2 position, MapId mapId)
    {
        var sum = 0f;
        for (var i = 0; i < shadow.Casts.Count; i++)
        {
            var cast = shadow.Casts[i];
            if (cast.Sun)
                continue;

            cast.Weight = 0f;
            if (_entities.TryGetComponent(cast.Source, out PointLightComponent? light)
                && _entities.TryGetComponent(cast.Source, out TransformComponent? xform)
                && xform.MapID == mapId && light.CastShadows
                && TryGetLamp(light, xform, position, out var lampPosition, out var weight))
            {
                cast.Position = lampPosition;
                if (cast.Selected)
                    cast.Weight = weight;
            }
            sum += cast.Weight;
            shadow.Casts[i] = cast;
        }

        for (var i = 0; i < shadow.Casts.Count; i++)
        {
            var cast = shadow.Casts[i];
            if (cast.Sun)
                continue;
            cast.Target = LampAlpha * cast.Strength * cast.Weight * DirectionalShare(position, cast.Position)
                / (sum + shadow.Ambient);
            shadow.Casts[i] = cast;
        }
    }

    // Консервативно укорачиваем проекцию; это не обрезка полного контура по геометрии стен.
    private void UpdateSurfaceLimits(MobShadow shadow, Vector2 feet, TransformComponent xform, float now)
    {
        if (now < shadow.NextSurfaceCheck)
            return;
        shadow.NextSurfaceCheck = now + SurfaceCheckInterval;
        if (shadow.Casts.Count == 0 || xform.GridUid is not { } gridUid ||
            !_entities.TryGetComponent(gridUid, out MapGridComponent? grid))
            return;

        var toGrid = _transforms.GetInvWorldMatrix(gridUid);
        for (var i = 0; i < shadow.Casts.Count; i++)
        {
            var cast = shadow.Casts[i];
            cast.SurfaceLength = 0f;
            if (TryGetCast(cast, shadow, out var direction, out var length, false))
            {
                var margin = shadow.Width * 0.2f;
                var extent = length + margin;
                var hit = _occluders.IntersectRay(xform.MapID, new Ray(feet, direction), extent);
                if (hit is { } obstacle)
                    extent = MathF.Max(0f, obstacle.Distance - 0.05f);

                var across = new Vector2(direction.Y, -direction.X) * shadow.Width * 0.5f;
                var safe = 0f;
                for (var step = SurfaceStep; step <= extent + SurfaceStep; step += SurfaceStep)
                {
                    var distance = MathF.Min(step, extent);
                    var point = feet + direction * distance;
                    if (!HasFloor(point) || !HasFloor(point - across) || !HasFloor(point + across))
                        break;
                    safe = distance;
                    if (distance >= extent)
                        break;
                }
                cast.SurfaceLength = safe >= length + margin ? float.MaxValue : MathF.Max(0f, safe - margin);
            }
            shadow.Casts[i] = cast;
        }

        bool HasFloor(Vector2 point)
        {
            // Same rounding as WorldToTile, with one inverse transform for all three probes on every step.
            var local = Vector2.Transform(point, toGrid);
            var indices = new Vector2i((int) Math.Floor(local.X / grid.TileSize), (int) Math.Floor(local.Y / grid.TileSize));
            return _maps.TryGetTile(grid, indices, out var tile) && !tile.IsEmpty;
        }
    }
    // SCM-end

    private static bool HasCast(MobShadow shadow, EntityUid lamp)
    {
        foreach (var cast in shadow.Casts)
        {
            if (!cast.Sun && cast.Source == lamp && cast.Alpha > MinVisibleAlpha)
                return true;
        }

        return false;
    }

    private float BodyWidth(EntityUid uid)
    {
        if (!_entities.TryGetComponent(uid, out FixturesComponent? fixtures))
            return DefaultWidth;

        var extent = 0f;
        foreach (var fixture in fixtures.Fixtures.Values)
        {
            if (!fixture.Hard)
                continue;

            var box = fixture.Shape.ComputeAABB(Robust.Shared.Physics.Transform.Empty, 0);
            extent = MathF.Max(extent, MathF.Max(box.Width, box.Height));
        }

        return extent > 0f ? Math.Clamp(extent * 1.1f, 0.3f, 1.8f) : DefaultWidth;
    }

    protected override void DisposeBehavior()
    {
        _texture.Dispose();
        _atlas.Dispose();
        _silhouette.Dispose();
        _silhouetteFlat.Dispose();
        base.DisposeBehavior();
    }

    private readonly record struct Silhouette(
        EntityUid Uid,
        SpriteComponent Sprite,
        TransformComponent Xform,
        MobShadow Shadow,
        Vector2 Feet,
        float FootOffset,
        float Height,
        float StandWeight,
        float FlatWeight);

    private readonly record struct LampCandidate(EntityUid Uid, Vector2 Position, float Weight, float Rank); // SCM

    private struct Cast
    {
        public bool Sun;
        public EntityUid Source;
        public Vector2 Position;
        public Vector2 SunDirection;
        public float SunLength;
        public float Alpha;
        public float Target;
        public float Weight; // SCM
        public float Strength; // SCM
        public bool Selected; // SCM
        public float SurfaceLength; // SCM
    }

    private sealed class MobShadow
    {
        public readonly List<Cast> Casts = new();
        public Vector2 Center; // SCM
        public float Width;
        public float Tilt;
        public bool Seen;
        public bool Indoors;
        public bool Sunlight; // SCM
        public Vector2 LampProbe;
        public float Ambient; // SCM
        public float NextSurfaceCheck; // SCM
        public EntityUid? Grid;
        public float NextLampCheck;
        public int Cell = -1;
    }
}
