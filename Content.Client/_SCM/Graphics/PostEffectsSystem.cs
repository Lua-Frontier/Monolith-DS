using System.Numerics;
using Content.Shared._Mono.ShipGuns;
using Content.Shared._NF.Emp.Components;
using Content.Shared._SCM.CCVar;
using Content.Shared.CCVar;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs.Components;
using Content.Shared.Physics;
using Content.Shared.Weapons.Ranged.Systems;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._SCM.Graphics;

// -- Каждый эффект — отдельный оверлей на своей галочке: выключенный не создаётся и ничего не стоит
public sealed partial class PostEffectsSystem : EntitySystem
{
    private static readonly EntProtoId LaserFlash = "SCMLaserImpactFlash";
    private static readonly EntProtoId LaserMuzzleFlash = "SCMLaserMuzzleFlash";
    private const float ShipGunMuzzleReach = 3f;
    private static readonly TimeSpan MuzzleFlashInterval = TimeSpan.FromSeconds(0.1);
    private const float EmpRange = 4f;
    private const float MinDamagePulse = 2f;
    private const float FullDamagePulse = 25f;

    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedPointLightSystem _lights = default!;
    [Dependency] private SharedTransformSystem _transforms = default!;

    private GlowOverlay? _glow;
    private HeatHazeOverlay? _haze;
    private ShockwaveOverlay? _shockwave;
    private TrailOverlay? _trails;
    private SpeedStreaksOverlay? _speedStreaks;
    private ScreenFilmOverlay? _film;
    private DustMotesOverlay? _dust;
    private PuddleReflectionOverlay? _reflections;
    private EntityShadowOverlay? _shadows;
    private ObjectEffectSources? _objects;
    private ContactShadowOverlay? _contacts;
    private ItemGlowOverlay? _itemGlow;
    private LaserEffectsOverlay? _lasers;
    private ThrusterPlumeOverlay? _plumes;
    private HitFlashOverlay? _hitFlash;
    private FireOverlay? _fire;

    private readonly HashSet<EntityUid> _impactHits = new();
    private readonly HashSet<Entity<ShipGunTypeComponent>> _muzzleGuns = new();
    private readonly Dictionary<EntityUid, TimeSpan> _nextMuzzleFlash = new();
    private readonly List<EntityUid> _expiredMuzzles = new();
    private EntityUid? _damageOwner;
    private FixedPoint2 _lastDamage;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, SCMCVars.GlowEnabled, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.GlowIntensity, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.GlowStreaks, _ => UpdateOverlays());
        // SCM-start
        Subs.CVar(_cfg, SCMCVars.ColorBleed, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.SoftHighlights, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.FilmTone, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.LightScattering, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.MetalFloorSheen, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.PuddleRipples, _ => UpdateOverlays());
        // SCM-end
        Subs.CVar(_cfg, SCMCVars.HeatHazeEnabled, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.Shockwaves, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.ProjectileTrails, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.SpeedBlur, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.DamageAberration, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.FilmGrain, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.DustMotes, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.PuddleReflections, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.EntityShadows, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.ContactShadows, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.ItemGlow, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.LaserEffects, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.ThrusterEffects, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.HitFlash, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.ShaderFire, _ => UpdateOverlays());
        Subs.CVar(_cfg, SCMCVars.PuddleFlames, _ => UpdateOverlays());
        Subs.CVar(_cfg, CCVars.ReducedMotion, _ => UpdateOverlays());
        SubscribeLocalEvent<EmpBlastComponent, ComponentInit>(OnEmpBlastInit); // Startup занят общей EmpBlastSystem
        SubscribeNetworkEvent<SharedGunSystem.HitscanEvent>(OnHitscan);
        UpdateOverlays();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        Remove(ref _glow);
        Remove(ref _haze);
        Remove(ref _shockwave);
        Remove(ref _trails);
        Remove(ref _speedStreaks);
        Remove(ref _film);
        Remove(ref _dust);
        Remove(ref _reflections);
        Remove(ref _shadows);
        Remove(ref _contacts);
        Remove(ref _itemGlow);
        _objects = null;
        Remove(ref _lasers);
        Remove(ref _plumes);
        Remove(ref _hitFlash);
        Remove(ref _fire);
    }

    private void UpdateOverlays()
    {
        // -- Всё, что шевелит картинку, уважает «Снижение интенсивности визуальных эффектов»
        var motion = !_cfg.GetCVar(CCVars.ReducedMotion);
        var intensity = Math.Clamp(_cfg.GetCVar(SCMCVars.GlowIntensity), 0f, 1f);

        if (Set(ref _glow, _cfg.GetCVar(SCMCVars.GlowEnabled) && intensity > 0f, static () => new GlowOverlay()) is { } glow)
        {
            glow.Intensity = intensity;
            glow.Streaks = _cfg.GetCVar(SCMCVars.GlowStreaks);
            // SCM-start
            glow.ColorBleed = _cfg.GetCVar(SCMCVars.ColorBleed);
            glow.SoftHighlights = _cfg.GetCVar(SCMCVars.SoftHighlights);
            // SCM-end
        }

        Set(ref _haze, motion && _cfg.GetCVar(SCMCVars.HeatHazeEnabled), static () => new HeatHazeOverlay());
        Set(ref _shockwave, motion && _cfg.GetCVar(SCMCVars.Shockwaves), static () => new ShockwaveOverlay());
        Set(ref _trails, _cfg.GetCVar(SCMCVars.ProjectileTrails), static () => new TrailOverlay());
        Set(ref _speedStreaks, motion && _cfg.GetCVar(SCMCVars.SpeedBlur), static () => new SpeedStreaksOverlay());
        // SCM-start
        var motes = motion && _cfg.GetCVar(SCMCVars.DustMotes);
        var scatter = _cfg.GetCVar(SCMCVars.LightScattering);
        var metal = _cfg.GetCVar(SCMCVars.MetalFloorSheen);
        if (Set(ref _dust, motes || scatter || metal, static () => new DustMotesOverlay()) is { } dust)
        {
            dust.Motes = motes;
            dust.Scattering = scatter;
            dust.MetalSheen = metal;
        }

        var reflections = _cfg.GetCVar(SCMCVars.PuddleReflections);
        var ripples = _cfg.GetCVar(SCMCVars.PuddleRipples);
        if (Set(ref _reflections, reflections || ripples, static () => new PuddleReflectionOverlay()) is { } puddles)
        {
            puddles.Reflections = reflections;
            puddles.Ripples = ripples;
            puddles.StaticRipples = !motion;
        }
        // SCM-end
        Set(ref _shadows, _cfg.GetCVar(SCMCVars.EntityShadows), static () => new EntityShadowOverlay());
        Set(ref _lasers, _cfg.GetCVar(SCMCVars.LaserEffects), static () => new LaserEffectsOverlay());
        Set(ref _plumes, _cfg.GetCVar(SCMCVars.ThrusterEffects), static () => new ThrusterPlumeOverlay());
        Set(ref _hitFlash, _cfg.GetCVar(SCMCVars.HitFlash), static () => new HitFlashOverlay());
        var fire = FireEffects.Read(_cfg);
        if (Set(ref _fire, fire.Gas || fire.Puddles, static () => new FireOverlay()) is { } overlay)
            overlay.Effects = fire;

        var contacts = _cfg.GetCVar(SCMCVars.ContactShadows);
        var itemGlow = _cfg.GetCVar(SCMCVars.ItemGlow);
        if (contacts || itemGlow)
        {
            var objects = _objects ??= new ObjectEffectSources();
            objects.SetEnabled(contacts, itemGlow);
            Set(ref _contacts, contacts, () => new ContactShadowOverlay(objects));
            Set(ref _itemGlow, itemGlow, () => new ItemGlowOverlay(objects));
        }
        else
        {
            Remove(ref _contacts);
            Remove(ref _itemGlow);
            _objects = null;
        }

        var film = _cfg.GetCVar(SCMCVars.FilmGrain);
        var aberration = motion && _cfg.GetCVar(SCMCVars.DamageAberration);
        // SCM-start
        var tone = _cfg.GetCVar(SCMCVars.FilmTone);
        if (Set(ref _film, film || tone || aberration, static () => new ScreenFilmOverlay()) is { } screenFilm)
        {
            screenFilm.Tone = tone;
            // SCM-end
            screenFilm.Film = film;
            if (aberration && !screenFilm.Aberration)
                _damageOwner = null;
            screenFilm.Aberration = aberration;
            screenFilm.StaticGrain = !motion;
        }
    }

    // -- Вызывается из ColorFlashEffectSystem: при включённой галочке красное умножение спрайта заменяется светлой вспышкой
    public bool TryHitFlash(EntityUid uid, Color color)
    {
        return _hitFlash != null && _hitFlash.Add(uid, color);
    }

    // -- Фабрика вместо ограничения new(): new T() компилируется в Activator, а его запрещает песочница клиента
    private T? Set<T>(ref T? overlay, bool enabled, Func<T> create) where T : Overlay
    {
        if (!enabled)
        {
            Remove(ref overlay);
            return null;
        }

        if (overlay == null)
        {
            overlay = create();
            _overlays.AddOverlay(overlay);
        }

        return overlay;
    }

    private void Remove<T>(ref T? overlay) where T : Overlay
    {
        if (overlay == null)
            return;

        _overlays.RemoveOverlay(overlay);
        overlay.Dispose();
        overlay = null;
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);
        if (_film is not { Aberration: true } film)
            return;

        film.Decay(frameTime);
        TrackDamage(film);
    }

    private void TrackDamage(ScreenFilmOverlay film)
    {
        var local = _player.LocalEntity;
        if (local == null || !TryComp(local, out DamageableComponent? damageable))
        {
            _damageOwner = null;
            return;
        }

        var total = damageable.TotalDamage;
        if (_damageOwner != local)
        {
            _damageOwner = local;
            _lastDamage = total;
            return;
        }

        var taken = (total - _lastDamage).Float();
        _lastDamage = total;
        if (taken >= MinDamagePulse)
            film.Pulse(0.35f + 0.65f * Math.Clamp(taken / FullDamagePulse, 0f, 1f));
    }

    // -- ЭМИ спавнит EffectEmpBlast (у Луа — свой вариант), оба с EmpBlastComponent; вспышка, если камера в зоне удара
    private void OnEmpBlastInit(Entity<EmpBlastComponent> ent, ref ComponentInit args)
    {
        if (_film is not { Aberration: true } film)
            return;

        var eye = _eye.CurrentEye.Position;
        var position = _transforms.GetMapCoordinates(ent);
        if (position.MapId == eye.MapId && (position.Position - eye.Position).Length() <= ent.Comp.VisualRange + EmpRange)
            film.Pulse(1f);
    }

    // -- Луч хитскана приходит кусками: дульная вспышка, сам луч и попадание. Координаты относительно грида стрелка
    private void OnHitscan(SharedGunSystem.HitscanEvent ev)
    {
        if (_lasers == null)
            return;

        foreach (var (netCoordinates, angle, sprite, distance) in ev.Sprites)
        {
            if (sprite is not SpriteSpecifier.Rsi rsi)
                continue;

            var coordinates = GetCoordinates(netCoordinates);
            if (!TryComp(coordinates.EntityId, out TransformComponent? relative))
                continue;

            var position = _transforms.ToMapCoordinates(coordinates);
            var direction = (angle + _transforms.GetWorldRotation(relative)).ToVec();
            var state = rsi.RsiState;
            var color = GetLaserColor(state);

            if (state.Contains("impact"))
                OnLaserImpact(position, direction, color);
            else if (state.Contains("muzzle"))
                OnLaserMuzzle(coordinates, position, color);
            else if (distance > 0.01f)
            {
                var local = angle.ToVec() * distance / 2f;
                _lasers.AddBeam(coordinates.EntityId, coordinates.Position - local, coordinates.Position + local, color);
            }
        }
    }

    // -- Корабельная лазерная турель подсвечивает ствол при выстреле. Ручные лазеры не трогаем: рядом с дулом ищем саму энергетическую турель.
    // -- Скорострельные стреляют чаще, чем гаснет вспышка: одной вспышки на турель за MuzzleFlashInterval хватает
    private void OnLaserMuzzle(EntityCoordinates muzzle, MapCoordinates position, Color color)
    {
        _muzzleGuns.Clear();
        _lookup.GetEntitiesInRange(position, ShipGunMuzzleReach, _muzzleGuns);
        EntityUid? turret = null;
        foreach (var gun in _muzzleGuns)
        {
            if (gun.Comp.Type == ShipGunType.Energy)
            {
                turret = gun.Owner;
                break;
            }
        }

        if (turret is not { } owner)
            return;

        var now = _timing.RealTime;
        if (_nextMuzzleFlash.TryGetValue(owner, out var next) && now < next)
            return;

        if (_nextMuzzleFlash.Count > 64)
            PruneMuzzleFlashes(now);

        _nextMuzzleFlash[owner] = now + MuzzleFlashInterval;
        var flash = SpawnAtPosition(LaserMuzzleFlash, muzzle);
        _lights.SetColor(flash, color);
    }

    private void PruneMuzzleFlashes(TimeSpan now)
    {
        _expiredMuzzles.Clear();
        foreach (var (uid, next) in _nextMuzzleFlash)
        {
            if (next <= now)
                _expiredMuzzles.Add(uid);
        }

        foreach (var uid in _expiredMuzzles)
            _nextMuzzleFlash.Remove(uid);
    }

    // -- Промах тоже присылает попадание — на максимальной дальности в пустоте. Искры и свет только там, где есть во что попасть
    private void OnLaserImpact(MapCoordinates position, Vector2 backwards, Color color)
    {
        if (_lasers == null || !HitsSolid(position))
            return;

        _lasers.AddImpact(position.MapId, position.Position, -backwards, color);
        var flash = Spawn(LaserFlash, position);
        _lights.SetColor(flash, color);
    }

    // -- Вентиляции, трубы и предметы на полу тоже физические тела, но луч сквозь них проходит: считаем только твёрдые
    private bool HitsSolid(MapCoordinates position)
    {
        _impactHits.Clear();
        _lookup.GetEntitiesIntersecting(position.MapId, Box2.CenteredAround(position.Position, new Vector2(0.3f, 0.3f)),
            _impactHits, LookupFlags.Static | LookupFlags.Dynamic);
        foreach (var uid in _impactHits)
        {
            if (!TryComp(uid, out FixturesComponent? fixtures))
                continue;

            var mob = HasComp<MobStateComponent>(uid);
            foreach (var fixture in fixtures.Fixtures.Values)
            {
                if (fixture.Hard && (mob || (fixture.CollisionLayer & (int) CollisionGroup.Impassable) != 0))
                    return true;
            }
        }

        return false;
    }

    private static Color GetLaserColor(string state)
    {
        if (state.Contains("xray") || state.StartsWith("rad"))
            return Color.FromHex("#5dff7a");
        if (state.Contains("pulse") || state.Contains("gauss") || state.Contains("proton"))
            return Color.FromHex("#4fb4ff");
        if (state.Contains("omni"))
            return Color.FromHex("#b46bff");
        if (state.Contains("overcharged"))
            return Color.FromHex("#ffa13d");
        if (state.StartsWith("uv") || state.StartsWith("u_"))
            return Color.FromHex("#e05cff");
        return Color.FromHex("#ff4a3d");
    }
}
