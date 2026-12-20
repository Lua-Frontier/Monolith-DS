using Content.Shared._Mono.CorticalBorer;
using Content.Shared.CCVar;
using Content.Shared.Ghost;
using Content.Shared._LuaM.Cyberware; // LuaM
using Content.Shared.StatusIcon;
using Content.Shared.StatusIcon.Components;
using Content.Shared.Stealth.Components;
using Content.Shared.Whitelist;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Configuration;

namespace Content.Client.StatusIcon;

/// <summary>
/// This handles rendering gathering and rendering icons on entities.
/// </summary>
public sealed partial class StatusIconSystem : SharedStatusIconSystem
{
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IOverlayManager _overlay = default!;
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private EntityWhitelistSystem _entityWhitelist = default!;

    private bool _globalEnabled;
    private bool _localEnabled;

    /// <inheritdoc/>
    public override void Initialize()
    {
        Subs.CVar(_configuration, CCVars.LocalStatusIconsEnabled, OnLocalStatusIconChanged, true);
        Subs.CVar(_configuration, CCVars.GlobalStatusIconsEnabled, OnGlobalStatusIconChanged, true);
    }

    private void OnLocalStatusIconChanged(bool obj)
    {
        _localEnabled = obj;
        UpdateOverlayVisible();
    }

    private void OnGlobalStatusIconChanged(bool obj)
    {
        _globalEnabled = obj;
        UpdateOverlayVisible();
    }

    private void UpdateOverlayVisible()
    {
        if (_overlay.RemoveOverlay<StatusIconOverlay>())
            return;

        if (_globalEnabled && _localEnabled)
            _overlay.AddOverlay(new StatusIconOverlay());
    }

    public List<StatusIconData> GetStatusIcons(EntityUid uid, MetaDataComponent? meta = null)
    {
        return GetStatusIcons(uid, meta, new List<StatusIconData>()); // LuaM
    }

    // LuaM-start: the world overlay owns a reusable buffer. Other callers keep their own lists.
    internal List<StatusIconData> GetStatusIcons(EntityUid uid, MetaDataComponent? meta, List<StatusIconData> list)
    {
        list.Clear();
        // LuaM-end
        // LuaM-start
        if (_playerManager.LocalEntity is { } viewer && uid != viewer &&
            TryComp<BerserkHeartComponent>(viewer, out var heart) && heart.Frenzy)
            return list;
        // LuaM-end
        if (!Resolve(uid, ref meta))
            return list;

        if (meta.EntityLifeStage >= EntityLifeStage.Terminating)
            return list;

        var ev = new GetStatusIconsEvent(list);
        RaiseLocalEvent(uid, ref ev);
        return ev.StatusIcons;
    }

    /// <summary>
    /// For overlay to check if an entity can be seen.
    /// </summary>
    public bool IsVisible(Entity<MetaDataComponent> ent, StatusIconData data)
    {
        var viewer = _playerManager.LocalSession?.AttachedEntity;

        // Always show our icons to our entity
        if (viewer == ent.Owner)
            return true;

        if (data.VisibleToGhosts && HasComp<GhostComponent>(viewer))
            return true;

        // LuaM-start: a berserk in frenzy can not tell who is who, so no job or other icons on others
        if (TryComp<BerserkHeartComponent>(viewer, out var berserk) && berserk.Frenzy)
            return false;
        // LuaM-end

        if (data.HideInContainer && (ent.Comp.Flags & MetaDataFlags.InContainer) != 0)
            return false;

        if (data.HideOnStealth && TryComp<StealthComponent>(ent, out var stealth) && stealth.Enabled)
            return false;

        if (TryComp<SpriteComponent>(ent, out var sprite) && !sprite.Visible)
            return false;

        if (data.ShowTo != null && !_entityWhitelist.IsValid(data.ShowTo, viewer))
            return false;

        if (HasComp<CorticalBorerComponent>(ent)) // Mono
            return false;

        return true;
    }
}
