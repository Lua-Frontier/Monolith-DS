using System.Numerics;
using Content.Shared.Buckle.Components;
using Content.Shared.Light.Components;
using Content.Shared.Light.EntitySystems;
using Content.Shared.Mobs.Components;
using Content.Shared.Standing;
using Content.Shared.Stealth.Components;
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

namespace Content.Client._LuaM.Graphics;

// -- Тени существ: пятно под ногами и силуэт спрайта, положенный на пол в сторону от ближайших ламп и солнца.
// -- Силуэты рендерятся в общий атлас (как SpriteView), затем рисуются перекошенными квадами.
// -- Рисуются до сущностей, поэтому освещение ложится поверх: в темноте тень не видна сама собой
public sealed partial class EntityShadowOverlay : Overlay
{
    private const float RefreshInterval = 0.1f;
    private const float LampCheckInterval = 0.5f;
    private const float LampCheckMoveSquared = 0.25f;
    private const int MaxMobs = 96;
    private const int MaxLamps = 3;
    private const int MaxLampRays = 5;
    private const float LampStickiness = 1.35f;
    private const float MinLampDistance = 0.35f;
    private const float LampEndInset = 0.25f;
    private const float DefaultWidth = 0.75f;
    private const float ContactAlpha = 0.28f;
    private const float LampAlpha = 0.62f;
    private const float SunAlpha = 0.55f;
    private const float MinVisibleAlpha = 0.02f;
    private const int AtlasCells = 8;
    private const int CellPixels = 64;
    private const float CellHalfMeters = CellPixels / 2f / EyeManager.PixelsPerMeter;
    private const float AtlasInterval = 1f / 30f;
    private const float TiltedRotation = 0.15f;
    private const float FlatOffset = 0.12f;
    private const float IndoorAmbient = 0.03f;
    private const float FadeRate = 2f;
    private const float TiltRate = 4f;
    private const int TextureSize = 64;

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

    private static readonly ProtoId<ShaderPrototype> SilhouetteShader = "LuaMShadowSilhouette";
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

    private float _nextRefresh;
    private float _lastDraw;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowEntities;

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
        _texture = CreateTexture();
        _silhouette = _prototypes.Index(SilhouetteShader).InstanceUnique();
        _silhouetteFlat = _prototypes.Index(SilhouetteShader).InstanceUnique();
        _silhouette.SetParameter("fadeStrength", 0.65f);
        _silhouetteFlat.SetParameter("fadeStrength", 0f);
        for (var cell = AtlasCells * AtlasCells - 1; cell >= 0; cell--)
            _freeCells.Push(cell);
        _atlas = _clyde.CreateRenderTarget(new Vector2i(AtlasCells * CellPixels, AtlasCells * CellPixels),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
            new TextureSampleParameters { Filter = true },
            "luam-shadow-atlas");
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
        return _clyde.LoadTextureFromImage(image, "luam-entity-shadow", parameters);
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

        if (now >= _nextRefresh)
        {
            _nextRefresh = now + RefreshInterval;
            Refresh(now, args.MapId, args.MapUid, args.WorldAABB.Enlarged(2f));
        }

        // -- Экранные оси в мировых координатах: спрайты рисуются стоя относительно экрана при любом повороте камеры
        var viewport = args.Viewport;
        var screenCenter = viewport.Size / 2f;
        var origin = viewport.LocalToWorld(screenCenter).Position;
        var screenUp = origin - viewport.LocalToWorld(screenCenter + new Vector2(0f, 32f)).Position;
        screenUp = screenUp.LengthSquared() > 0f ? Vector2.Normalize(screenUp) : Vector2.UnitY;
        var eyeRotation = viewport.Eye?.Rotation ?? Angle.Zero;

        var fade = FadeRate * frameTime;
        _silhouettes.Clear();
        var world = args.WorldHandle;
        foreach (var (uid, shadow) in _shadows)
        {
            if (!_entities.TryGetComponent(uid, out TransformComponent? xform) || xform.MapID != args.MapId
                || !_entities.TryGetComponent(uid, out SpriteComponent? sprite))
            {
                ReleaseCell(shadow);
                continue;
            }

            // -- Лампы запомнены в координатах грида: летящий или поворачивающий шаттл уносит их вместе с существом
            shadow.GridToWorld = shadow.Grid is { } shadowGrid && _entities.TryGetComponent(shadowGrid, out TransformComponent? shadowGridXform)
                ? _transforms.GetWorldMatrix(shadowGridXform)
                : Matrix3x2.Identity;

            var lit = false;
            for (var i = shadow.Casts.Count - 1; i >= 0; i--)
            {
                var cast = shadow.Casts[i];
                cast.Alpha = MoveTowards(cast.Alpha, cast.Target, fade);
                if (cast.Alpha <= 0f && cast.Target <= 0f)
                {
                    shadow.Casts.RemoveAt(i);
                    continue;
                }

                shadow.Casts[i] = cast;
                lit |= cast.Alpha > MinVisibleAlpha;
            }

            // -- Падающий или лежащий спрайт повёрнут, и его границы без поворота врут: тень кладём под тело целиком, без растяжки.
            // -- Переход между стоячей и лежачей тенью плавный: длинная тень укорачивается и гаснет, плоская проявляется
            var position = _transforms.GetWorldPosition(xform);
            var tilted = shadow.Lying || Math.Abs(sprite.Rotation.Reduced().Theta) > TiltedRotation;
            shadow.Tilt = MoveTowards(shadow.Tilt, tilted ? 1f : 0f, TiltRate * frameTime);
            var bounds = _sprites.GetLocalBounds((uid, sprite)).Translated(sprite.Offset);
            var footOffset = Math.Clamp(MathF.Min(-bounds.Bottom - 0.08f, shadow.Width * 0.55f), 0.1f, 0.9f);
            var feet = position - screenUp * (footOffset * (1f - shadow.Tilt));

            var contact = shadow.Width * (0.8f + 0.3f * shadow.Tilt);
            world.DrawTextureRect(_texture,
                Box2.CenteredAround(feet, new Vector2(contact, contact)),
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

            _silhouettes.Add(new Silhouette(uid, sprite, xform, shadow, feet, footOffset,
                MathF.Max(bounds.Top + footOffset, 0.3f), standFits ? 1f - shadow.Tilt : 0f, flatFits ? shadow.Tilt : 0f));
        }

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
            screen.RenderInRenderTarget(_atlas, () =>
            {
                screen.SetTransform(Matrix3x2.Identity);
                foreach (var item in silhouettes)
                {
                    screen.DrawEntity(item.Uid, CellCenter(item.Shadow.Cell), Vector2.One,
                        transforms.GetWorldRotation(item.Xform), eyeRotation, null, item.Sprite, item.Xform, transforms);
                }
            }, Color.Transparent);
        }

        var screenRight = new Vector2(screenUp.Y, -screenUp.X);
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
                if (alpha <= MinVisibleAlpha || !TryGetCast(cast, item.Feet, item.Shadow, out var direction, out var length))
                    continue;

                if (flat)
                {
                    var shift = item.Feet + direction * FlatOffset;
                    world.SetTransform(new Matrix3x2(screenRight.X, screenRight.Y, screenUp.X, screenUp.Y, shift.X, shift.Y));
                    world.DrawTextureRectRegion(_atlas.Texture, new Box2(-halfMeters, -halfMeters, halfMeters, halfMeters),
                        Color.White.WithAlpha(alpha * 0.8f), region);
                    continue;
                }

                // -- Ось «вверх» спрайта ложится вдоль тени, а поперечная остаётся близкой к экранной «вправо»: тень скошена, а не
                // -- повёрнута, поэтому упавшая вниз тень не зеркалится. Небольшая добавка поперёк не даёт боковой тени сплющиться в линию
                var stretch = length / item.Height;
                var across = screenRight - direction * (Vector2.Dot(screenRight, direction) * 0.75f)
                    + new Vector2(-direction.Y, direction.X) * 0.25f;
                across = across.LengthSquared() > 0.0001f ? Vector2.Normalize(across) : screenRight;
                world.SetTransform(new Matrix3x2(
                    across.X, across.Y,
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

    private bool TryGetCast(in Cast cast, Vector2 feet, MobShadow shadow, out Vector2 direction, out float length)
    {
        if (cast.Sun)
        {
            direction = cast.SunDirection;
            length = Math.Clamp(cast.SunLength * 0.55f, 0.3f, 2.5f);
        }
        else
        {
            var away = feet - Vector2.Transform(cast.Position, shadow.GridToWorld);
            var distance = away.Length();
            if (distance < 0.01f)
            {
                direction = default;
                length = 0f;
                return false;
            }

            direction = away / distance;
            length = Math.Clamp(0.2f + distance * 0.35f, 0.25f, 1.6f);
        }

        length *= Math.Clamp(shadow.Width / DefaultWidth, 0.5f, 1.5f) * (1f - 0.65f * shadow.Tilt);
        return true;
    }

    // -- Запасной вариант для спрайтов крупнее ячейки атласа: мягкое вытянутое пятно
    private void DrawBlobs(DrawingHandleWorld world, MobShadow shadow, Vector2 feet, float weight)
    {
        foreach (var cast in shadow.Casts)
        {
            var alpha = cast.Alpha * weight;
            if (alpha <= MinVisibleAlpha || !TryGetCast(cast, feet, shadow, out var direction, out var length))
                continue;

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
                shadow.Tilt = _entities.TryGetComponent(uid, out StandingStateComponent? fresh) && !fresh.Standing ? 1f : 0f;
                _shadows[uid] = shadow;
            }

            count++;
            shadow.Seen = true;
            shadow.Lying = _entities.TryGetComponent(uid, out StandingStateComponent? standing) && !standing.Standing;

            // -- Лампы и лучи пересчитываются, только если существо сдвинулось или прошло полсекунды;
            // -- направление тени всё равно считается каждый кадр от запомненной позиции лампы
            var position = _transforms.GetWorldPosition(xform);
            var toGrid = xform.GridUid is { } probeGrid ? _transforms.GetInvWorldMatrix(probeGrid) : Matrix3x2.Identity;
            var probe = Vector2.Transform(position, toGrid);
            var checkLamps = now >= shadow.NextLampCheck
                || (probe - shadow.LampProbe).LengthSquared() > LampCheckMoveSquared
                || xform.GridUid != shadow.Grid
                || indoors != shadow.Indoors;

            // -- Перешло на другой грид: гаснущие тени старых ламп переводим в его координаты, чтобы они не прыгнули
            if (xform.GridUid != shadow.Grid)
            {
                var oldToWorld = shadow.Grid is { } oldGrid && _entities.TryGetComponent(oldGrid, out TransformComponent? oldGridXform)
                    ? _transforms.GetWorldMatrix(oldGridXform)
                    : Matrix3x2.Identity;
                var oldToNew = oldToWorld * toGrid;
                for (var i = 0; i < shadow.Casts.Count; i++)
                {
                    var cast = shadow.Casts[i];
                    cast.Position = Vector2.Transform(cast.Position, oldToNew);
                    shadow.Casts[i] = cast;
                }
            }

            for (var i = 0; i < shadow.Casts.Count; i++)
            {
                var cast = shadow.Casts[i];
                if (cast.Sun || checkLamps)
                    cast.Target = 0f;
                shadow.Casts[i] = cast;
            }

            var sunAlpha = !indoors && sun != null ? Math.Clamp(sun.Alpha, 0f, 1f) : 0f;
            if (sunAlpha > 0f && sun!.Direction.LengthSquared() > 0.0001f)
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
            FindLamps(uid, mapId, position, shadow);
            var sum = 0f;
            foreach (var lamp in _candidates)
                sum += lamp.Weight;

            var share = sum + (indoors ? IndoorAmbient : outdoorAmbient) * 3f + 0.1f;
            foreach (var lamp in _candidates)
            {
                SetCast(shadow, new Cast
                {
                    Source = lamp.Uid,
                    Position = Vector2.Transform(lamp.Position, toGrid),
                    Target = LampAlpha * lamp.Weight / share,
                });
            }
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
            shadow.Casts[i] = update;
            return;
        }

        shadow.Casts.Add(update);
    }

    // -- Тень падает только на пол: в космосе и на пустом тайле её нет; под крышей нет солнца
    private bool OnFloor(TransformComponent xform, out bool indoors)
    {
        indoors = false;
        if (xform.GridUid is not { } gridUid || !_entities.TryGetComponent(gridUid, out MapGridComponent? grid))
            return false;

        // -- Несомое тело привязано к несущему: своей тени на полу у него нет. Пристёгнутое к стулу или кровати — привязано к ним, тень остаётся
        if (xform.ParentUid != gridUid && xform.ParentUid != xform.MapUid && !_entities.HasComponent<StrapComponent>(xform.ParentUid))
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
    private void FindLamps(EntityUid mob, MapId mapId, Vector2 position, MobShadow shadow)
    {
        _candidates.Clear();
        _lights.Clear();
        _lightTree.QueryAabb(_lights, mapId, Box2.CenteredAround(position, new Vector2(0.2f)));
        foreach (var (uid, light, xform) in _lights)
        {
            if (!light.Enabled || light.Radius <= 0f || xform.ParentUid == mob)
                continue;

            var (lightPosition, rotation) = _transforms.GetWorldPositionRotation(xform);
            lightPosition += rotation.RotateVec(light.Offset);
            var distance = (position - lightPosition).Length();
            if (distance < MinLampDistance || distance >= light.Radius)
                continue;

            var falloff = 1f - distance / light.Radius;
            var weight = falloff * falloff * Math.Clamp(light.Energy, 0f, 3f);
            if (weight > 0.01f)
            {
                // -- Свет без теней лучом не проверяется, поэтому уступает настоящим лампам место в тройке
                var rank = (HasCast(shadow, uid) ? weight * LampStickiness : weight) * (light.CastShadows ? 1f : 0.6f);
                _candidates.Add(new LampCandidate(uid, lightPosition, weight, rank, light.CastShadows));
            }
        }

        _candidates.Sort(static (a, b) => b.Rank.CompareTo(a.Rank));
        var found = 0;
        var rays = 0;
        for (var i = 0; i < _candidates.Count; i++)
        {
            var lamp = _candidates[i];
            var visible = found < MaxLamps && rays < MaxLampRays;
            if (visible && lamp.CastShadows)
            {
                rays++;
                var toMob = Vector2.Normalize(position - lamp.Position);
                visible = _occluders.InRangeUnoccluded(
                    new MapCoordinates(position, mapId),
                    new MapCoordinates(lamp.Position + toMob * LampEndInset, mapId),
                    0f,
                    true);
            }

            if (!visible)
            {
                _candidates.RemoveAt(i--);
                continue;
            }

            found++;
        }
    }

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

    private readonly record struct LampCandidate(EntityUid Uid, Vector2 Position, float Weight, float Rank, bool CastShadows);

    private struct Cast
    {
        public bool Sun;
        public EntityUid Source;
        public Vector2 Position;
        public Vector2 SunDirection;
        public float SunLength;
        public float Alpha;
        public float Target;
    }

    private sealed class MobShadow
    {
        public readonly List<Cast> Casts = new();
        public float Width;
        public bool Lying;
        public float Tilt;
        public bool Seen;
        public bool Indoors;
        public Vector2 LampProbe;
        public Matrix3x2 GridToWorld = Matrix3x2.Identity;
        public EntityUid? Grid;
        public float NextLampCheck;
        public int Cell = -1;
    }
}
