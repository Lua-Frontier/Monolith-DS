using Robust.Shared.Configuration;

namespace Content.Shared._LuaM.CCVar;

[CVarDefs]
public sealed class LuaMCVars
{
    // LuaM: account IDs sharing this client installation.
    public static readonly CVarDef<string> TraitWarningOptOut =
        CVarDef.Create("luam.trait_warning_opt_out", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<int> MedicalHudStyle =
        CVarDef.Create("luam.medical_hud_style", 0, CVar.ARCHIVE | CVar.CLIENTONLY);

    // LuaM: local testing of repeated zone placement.
    public static readonly CVarDef<bool> NoFlyCooldown =
        CVarDef.Create("luam.no_fly_cooldown", true, CVar.SERVER | CVar.REPLICATED);

    public const float DefaultScreenAnnouncementX = 0.5f;
    public const float DefaultScreenAnnouncementY = 0.024074074f;
    public const float DefaultLocationAnnouncementX = 0.5f;
    public const float DefaultLocationAnnouncementY = 0.11203704f;
    public static readonly CVarDef<float> ScreenAnnouncementScale =
        CVarDef.Create("luam.screen_announcement_scale", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);
    public static readonly CVarDef<float> LocationAnnouncementScale =
        CVarDef.Create("luam.location_announcement_scale", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ScreenAnnouncementsEnabled =
        CVarDef.Create("luam.screen_announcements_enabled", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> ScreenAnnouncementX =
        CVarDef.Create("luam.screen_announcement_x", DefaultScreenAnnouncementX, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> ScreenAnnouncementY =
        CVarDef.Create("luam.screen_announcement_y", DefaultScreenAnnouncementY, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<int> ScreenAnnouncementAlignment =
        CVarDef.Create("luam.screen_announcement_alignment", 1, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<int> LocationAnnouncementAlignment =
        CVarDef.Create("luam.location_announcement_alignment", 1, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> LocationAnnouncementX =
        CVarDef.Create("luam.location_announcement_x", DefaultLocationAnnouncementX, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> LocationAnnouncementY =
        CVarDef.Create("luam.location_announcement_y", DefaultLocationAnnouncementY, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> RpPanelEnabled =
        CVarDef.Create("luam.rp_panel_enabled", true, CVar.CLIENT | CVar.ARCHIVE | CVar.REPLICATED);

    public static readonly CVarDef<bool> RpLungeEnabled =
        CVarDef.Create("luam.rp_lunge_enabled", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<string> RpFavoriteInteractions =
        CVarDef.Create("luam.rp_favorite_interactions", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<string> DeliveryFavorites =
        CVarDef.Create("luam.delivery_favorites", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<string> ConstructionFavorites =
        CVarDef.Create("luam.construction_favorites", string.Empty, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> AnnouncementVolume =
        CVarDef.Create("luam.announcement_volume", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // LuaM-start
    public static readonly CVarDef<float> MusicPlayerVolume =
        CVarDef.Create("luam.music_player_volume", 1f, CVar.ARCHIVE | CVar.CLIENTONLY);
    // LuaM-end

    public static readonly CVarDef<int> ActionsActivePreset =
        CVarDef.Create("luam.actions_active_preset", 0, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> AdvancedHotbar =
        CVarDef.Create("luam.advanced_hotbar", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> SpaceWindVisuals =
        CVarDef.Create("luam.space_wind_visuals", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> RoundIntroEnabled =
        CVarDef.Create("luam.round_intro", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> LobbyBackgroundParallax =
        CVarDef.Create("luam.lobby_background_parallax", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> GlowEnabled =
        CVarDef.Create("luam.glow", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<float> GlowIntensity =
        CVarDef.Create("luam.glow_intensity", 0.5f, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> HeatHazeEnabled =
        CVarDef.Create("luam.heat_haze", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> GlowStreaks =
        CVarDef.Create("luam.glow_streaks", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> Shockwaves =
        CVarDef.Create("luam.shockwaves", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ProjectileTrails =
        CVarDef.Create("luam.projectile_trails", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> SpeedBlur =
        CVarDef.Create("luam.speed_blur", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> DamageAberration =
        CVarDef.Create("luam.damage_aberration", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> FilmGrain =
        CVarDef.Create("luam.film_grain", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> DustMotes =
        CVarDef.Create("luam.dust_motes", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> PuddleReflections =
        CVarDef.Create("luam.puddle_reflections", false, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> EntityShadows =
        CVarDef.Create("luam.entity_shadows", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ContactShadows =
        CVarDef.Create("luam.contact_shadows", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ItemGlow =
        CVarDef.Create("luam.item_glow", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> BloodEffects =
        CVarDef.Create("luam.blood_effects", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> LaserEffects =
        CVarDef.Create("luam.laser_effects", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ThrusterEffects =
        CVarDef.Create("luam.thruster_effects", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> HitFlash =
        CVarDef.Create("luam.hit_flash", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> ShaderFire =
        CVarDef.Create("luam.shader_fire", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    public static readonly CVarDef<bool> PuddleFlames =
        CVarDef.Create("luam.puddle_flames", true, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Спящие тела вне планет пропускают обработку жизни, когда рядом нет игроков (WGDormancySystem)
    public static readonly CVarDef<bool> OffPlanetDormancy =
        CVarDef.Create("luam.off_planet_dormancy", false, CVar.SERVERONLY);

    // -- Механики Z-уровней из Monolith#4690 (Wolfgate): трение о землю вместо парковки, столкновения со стенами рельефа,
    // -- полёт на джетпаке между слоями, тени слоёв. Выключено — Z-уровни работают как раньше. Планетам (luam.planet_*) нужно включённым,
    // -- поэтому включено по умолчанию вместе с luam.planet_verda: сервер без этой строки в конфиге сразу поднимает Verda
    public static readonly CVarDef<bool> ZLevelsGridNetworks =
        CVarDef.Create("luam.zlevels_grid_networks", true, CVar.SERVER | CVar.REPLICATED);

    // -- Миры Fervidus, Merak и Thrascias: слои, рельеф, посадка. Выключено — в секторе это декорации без карт
    public static readonly CVarDef<bool> PlanetNetworks =
        CVarDef.Create("luam.planet_networks", false, CVar.SERVER | CVar.REPLICATED);

    // -- Мир Verda с городом Крокус. Включено по умолчанию: сервер без этой строки в конфиге поднимает Verda
    public static readonly CVarDef<bool> PlanetVerda =
        CVarDef.Create("luam.planet_verda", true, CVar.SERVER | CVar.REPLICATED);

    public static readonly CVarDef<bool> PlanetNeris =
        CVarDef.Create("luam.planet_neris", false, CVar.SERVER | CVar.REPLICATED);

    // -- На сколько тайлов на экране сдвинут соседний Z-уровень: высота «обрыва» между уровнями (в CE 0.7)
    public static readonly CVarDef<float> ZLevelOffset =
        CVarDef.Create("luam.zlevel_offset", 0.70f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Самая густая тень от уровня над головой, 0..1 (в CE 0.98)
    public static readonly CVarDef<float> ZLevelShadow =
        CVarDef.Create("luam.zlevel_shadow", 0.6f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Сила размытия и тонировки уровня ниже на каждый этаж глубины, 0..1 (в CE 1 — соседний этаж размыт полностью)
    public static readonly CVarDef<float> ZLevelBlur =
        CVarDef.Create("luam.zlevel_blur", 0.4f, CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Куда игрок перетащил часы планеты, "x,y" в пикселях интерфейса; пусто — стандартный угол
    public static readonly CVarDef<string> PlanetClockPosition =
        CVarDef.Create("luam.planet_clock_pos", "", CVar.ARCHIVE | CVar.CLIENTONLY);

    // -- Зум камеры колесом мыши над игровым экраном
    public static readonly CVarDef<bool> MouseWheelZoom =
        CVarDef.Create("luam.mouse_wheel_zoom", true, CVar.ARCHIVE | CVar.CLIENTONLY);
}
