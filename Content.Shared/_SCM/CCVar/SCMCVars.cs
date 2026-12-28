using Robust.Shared.Configuration;

namespace Content.Shared._SCM.CCVar;

[CVarDefs]
public sealed class SCMCVars
{
    // SCM-start
    public static readonly CVarDef<bool> AdaptiveViewport =
        CVarDef.Create("viewport.adaptive_scaling", false, CVar.ARCHIVE | CVar.CLIENTONLY);
    // SCM-end

    // SCM: account IDs sharing this client installation.
    public static readonly CVarDef<string> TraitWarningOptOut =
        CVarDef.Create("scm.trait_warning_opt_out", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<int> MedicalHudStyle =
        CVarDef.Create("scm.medical_hud_style", 0, CVar.ARCHIVE | CVar.CLIENTONLY);

    // SCM: local testing of repeated zone placement.
    public static readonly CVarDef<bool> NoFlyCooldown =
        CVarDef.Create("scm.no_fly_cooldown", true, CVar.SERVER | CVar.REPLICATED);

    public const float DefaultScreenAnnouncementX = 0.5f;
    public const float DefaultScreenAnnouncementY = 0.024074074f;
    public const float DefaultLocationAnnouncementX = 0.5f;
    public const float DefaultLocationAnnouncementY = 0.11203704f;
    public static readonly CVarDef<float> ScreenAnnouncementScale =
        CVarDef.Create("scm.screen_announcement_scale", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);
    public static readonly CVarDef<float> LocationAnnouncementScale =
        CVarDef.Create("scm.location_announcement_scale", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ScreenAnnouncementsEnabled =
        CVarDef.Create("scm.screen_announcements_enabled", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> ScreenAnnouncementX =
        CVarDef.Create("scm.screen_announcement_x", DefaultScreenAnnouncementX, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> ScreenAnnouncementY =
        CVarDef.Create("scm.screen_announcement_y", DefaultScreenAnnouncementY, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<int> ScreenAnnouncementAlignment =
        CVarDef.Create("scm.screen_announcement_alignment", 1, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<int> LocationAnnouncementAlignment =
        CVarDef.Create("scm.location_announcement_alignment", 1, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> LocationAnnouncementX =
        CVarDef.Create("scm.location_announcement_x", DefaultLocationAnnouncementX, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> LocationAnnouncementY =
        CVarDef.Create("scm.location_announcement_y", DefaultLocationAnnouncementY, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> RpPanelEnabled =
        CVarDef.Create("scm.rp_panel_enabled", true, CVar.CLIENT | CVar.ARCHIVE | CVar.REPLICATED);

    public static readonly CVarDef<bool> RpLungeEnabled =
        CVarDef.Create("scm.rp_lunge_enabled", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<string> RpFavoriteInteractions =
        CVarDef.Create("scm.rp_favorite_interactions", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<string> DeliveryFavorites =
        CVarDef.Create("scm.delivery_favorites", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<string> ConstructionFavorites =
        CVarDef.Create("scm.construction_favorites", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> AnnouncementVolume =
        CVarDef.Create("scm.announcement_volume", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // SCM-start
    public static readonly CVarDef<float> MusicPlayerVolume =
        CVarDef.Create("scm.music_player_volume", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);
    // SCM-end

    public static readonly CVarDef<int> ActionsActivePreset =
        CVarDef.Create("scm.actions_active_preset", 0, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> AdvancedHotbar =
        CVarDef.Create("scm.advanced_hotbar", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> SpaceWindVisuals =
        CVarDef.Create("scm.space_wind_visuals", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> RoundIntroEnabled =
        CVarDef.Create("scm.round_intro", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> LobbyBackgroundParallax =
        CVarDef.Create("scm.lobby_background_parallax", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> GlowEnabled =
        CVarDef.Create("scm.glow", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> GlowIntensity =
        CVarDef.Create("scm.glow_intensity", 0.5f, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> HeatHazeEnabled =
        CVarDef.Create("scm.heat_haze", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> GlowStreaks =
        CVarDef.Create("scm.glow_streaks", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    // SCM-start
    public static readonly CVarDef<bool> ColorBleed =
        CVarDef.Create("scm.color_bleed", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> SoftHighlights =
        CVarDef.Create("scm.soft_highlights", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> FilmTone =
        CVarDef.Create("scm.film_tone", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> LightScattering =
        CVarDef.Create("scm.light_scattering", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> MetalFloorSheen =
        CVarDef.Create("scm.metal_floor_sheen", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> PuddleRipples =
        CVarDef.Create("scm.puddle_ripples", false, CVar.ARCHIVE | CVar.CLIENTONLY);
    // SCM-end

    public static readonly CVarDef<bool> Shockwaves =
        CVarDef.Create("scm.shockwaves", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ProjectileTrails =
        CVarDef.Create("scm.projectile_trails", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> SpeedBlur =
        CVarDef.Create("scm.speed_blur", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> DamageAberration =
        CVarDef.Create("scm.damage_aberration", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> FilmGrain =
        CVarDef.Create("scm.film_grain", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> DustMotes =
        CVarDef.Create("scm.dust_motes", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> PuddleReflections =
        CVarDef.Create("scm.puddle_reflections", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> EntityShadows =
        CVarDef.Create("scm.entity_shadows", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ContactShadows =
        CVarDef.Create("scm.contact_shadows", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ItemGlow =
        CVarDef.Create("scm.item_glow", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> BloodEffects =
        CVarDef.Create("scm.blood_effects", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> LaserEffects =
        CVarDef.Create("scm.laser_effects", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ThrusterEffects =
        CVarDef.Create("scm.thruster_effects", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> HitFlash =
        CVarDef.Create("scm.hit_flash", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ShaderFire =
        CVarDef.Create("scm.shader_fire", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> PuddleFlames =
        CVarDef.Create("scm.puddle_flames", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Спящие тела вне планет пропускают обработку жизни, когда рядом нет игроков (WGDormancySystem)
    public static readonly CVarDef<bool> OffPlanetDormancy =
        CVarDef.Create("scm.off_planet_dormancy", false, CVar.SERVERONLY);

    // -- Механики Z-уровней из Monolith#4690 (Wolfgate): трение о землю вместо парковки, столкновения со стенами рельефа,
    // -- полёт на джетпаке между слоями, тени слоёв. Выключено — Z-уровни работают как раньше. Планетам (scm.planet_*) нужно включённым,
    // -- поэтому включено по умолчанию вместе с scm.planet_verda: сервер без этой строки в конфиге сразу поднимает Верду
    public static readonly CVarDef<bool> ZLevelsGridNetworks =
        CVarDef.Create("scm.zlevels_grid_networks", true, CVar.SERVER | CVar.REPLICATED);

    // -- Миры Fervidus, Merak и Thrascias: слои, рельеф, посадка. Выключено — в секторе это декорации без карт
    public static readonly CVarDef<bool> PlanetNetworks =
        CVarDef.Create("scm.planet_networks", false, CVar.SERVER | CVar.REPLICATED);

    // -- Планета Верда с городом Верданск. Включено по умолчанию: сервер без этой строки в конфиге поднимает Верду
    public static readonly CVarDef<bool> PlanetVerda =
        CVarDef.Create("scm.planet_verda", true, CVar.SERVER | CVar.REPLICATED);

    public static readonly CVarDef<bool> PlanetNeris =
        CVarDef.Create("scm.planet_neris", false, CVar.SERVER | CVar.REPLICATED);

    // -- На сколько тайлов на экране сдвинут соседний Z-уровень: высота «обрыва» между уровнями (в CE 0.7)
    public static readonly CVarDef<float> ZLevelOffset =
        CVarDef.Create("scm.zlevel_offset", 0.70f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Самая густая тень от уровня над головой, 0..1 (в CE 0.98)
    public static readonly CVarDef<float> ZLevelShadow =
        CVarDef.Create("scm.zlevel_shadow", 0.6f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Сила размытия и тонировки уровня ниже на каждый этаж глубины, 0..1 (в CE 1 — соседний этаж размыт полностью)
    public static readonly CVarDef<float> ZLevelBlur =
        CVarDef.Create("scm.zlevel_blur", 0.4f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Куда игрок перетащил часы планеты, "x,y" в пикселях интерфейса; пусто — стандартный угол
    public static readonly CVarDef<string> PlanetClockPosition =
        CVarDef.Create("scm.planet_clock_pos", "", CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Зум камеры колесом мыши над игровым экраном
    public static readonly CVarDef<bool> MouseWheelZoom =
        CVarDef.Create("scm.mouse_wheel_zoom", true, CVar.ARCHIVE | CVar.CLIENTONLY);
}
