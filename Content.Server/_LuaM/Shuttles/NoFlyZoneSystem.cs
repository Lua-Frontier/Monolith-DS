/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Numerics;
using Content.Server.Chat.Systems;
using Content.Shared._LuaM.Announcements;
using Content.Shared._LuaM.CCVar;
using Content.Shared._LuaM.Shuttles;
using Content.Shared.Access.Systems;
using Content.Shared.GameTicking;
using Content.Shared.Power.EntitySystems;
using Robust.Server.GameStates;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Shuttles;

public sealed partial class NoFlyZoneSystem : EntitySystem
{
    [Dependency] private MapRadiusIndicatorSystem _indicators = default!;
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private SharedGameTicker _ticker = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private AccessReaderSystem _access = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private PvsOverrideSystem _pvs = default!;

    // Extraction moves the vault to a disposal map before deleting it. Keep the announced sector coordinates.
    private readonly Dictionary<EntityUid, Vector2> _vaultCenters = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<NoFlyConsoleComponent, CancelNoFlyZoneMessage>(OnCancel); // LuaM
        SubscribeLocalEvent<NoFlyConsoleComponent, DeclareNoFlyZoneMessage>(OnDeclare);
        SubscribeLocalEvent<NoFlyZoneComponent, EntParentChangedMessage>(OnMapChanged);
        SubscribeLocalEvent<NoFlyZoneComponent, EntityTerminatingEvent>(OnTerminating);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ => _vaultCenters.Clear());
    }

    private void OnDeclare(Entity<NoFlyConsoleComponent> ent, ref DeclareNoFlyZoneMessage args)
    {
        var xform = Transform(ent);
        var center = args.Center;
        if (!xform.Anchored || xform.MapUid is not { } map || center.MapId != xform.MapID ||
            center.MapId == MapId.Nullspace || !float.IsFinite(center.Position.LengthSquared()) ||
            args.Minutes is < NoFlyZoneComponent.MinMinutes or > NoFlyZoneComponent.MaxMinutes ||
            args.Radius is < NoFlyZoneComponent.MinRadius or > NoFlyZoneComponent.MaxRadius ||
            (args.Radius - NoFlyZoneComponent.MinRadius) % NoFlyZoneComponent.RadiusStep != 0 ||
            !_power.IsPowered(ent.Owner) || !_access.IsAllowed(args.Actor, ent.Owner))
            return;

        var now = _timing.CurTime;
        var cooldown = _config.GetCVar(LuaMCVars.NoFlyCooldown);
        if (cooldown && _ticker.RoundDuration() < NoFlyZoneComponent.Cooldown)
            return;

        var query = AllEntityQuery<NoFlyZoneComponent>();
        while (cooldown && query.MoveNext(out _, out var other))
        {
            if (other.Faction == ent.Comp.Faction && other.ReadyAt > now)
                return;
        }

        var uid = Spawn("LuaMNoFlyZone", new EntityCoordinates(map, center.Position));
        var zone = Comp<NoFlyZoneComponent>(uid);
        zone.Faction = ent.Comp.Faction;
        zone.EndsAt = now + TimeSpan.FromMinutes(args.Minutes);
        zone.ReadyAt = cooldown ? now + NoFlyZoneComponent.Cooldown : now;
        Dirty(uid, zone);

        var circle = Comp<MapRadiusIndicatorComponent>(uid);
        circle.Center = center.Position;
        circle.Radius = args.Radius;
        Dirty(uid, circle);
        _pvs.AddGlobalOverride(uid);

        Announce(zone.Faction, "no-fly-announcement", center.Position, args.Minutes, args.Radius);
    }

    // LuaM-start
    private void OnCancel(Entity<NoFlyConsoleComponent> ent, ref CancelNoFlyZoneMessage args)
    {
        var xform = Transform(ent);
        if (!xform.Anchored || !_power.IsPowered(ent.Owner) || !_access.IsAllowed(args.Actor, ent.Owner) ||
            !TryGetEntity(args.Zone, out var uid) || !TryComp<NoFlyZoneComponent>(uid, out var zone) ||
            zone.Faction != ent.Comp.Faction || zone.Faction == NoFlyFaction.Admin ||
            Transform(uid.Value).MapID != xform.MapID)
            return;

        Cancel(uid.Value, zone);
    }

    public bool Cancel(EntityUid uid, NoFlyZoneComponent zone)
    {
        if (MetaData(uid).EntityPrototype?.ID != "LuaMNoFlyZone" || zone.EndsAt <= _timing.CurTime ||
            !TryComp<MapRadiusIndicatorComponent>(uid, out var circle))
            return false;

        // Keep the marker until ReadyAt so cancellation cannot bypass the faction cooldown.
        zone.EndsAt = _timing.CurTime;
        Dirty(uid, zone);
        RemComp<MapRadiusIndicatorComponent>(uid);
        Announce(zone.Faction, "no-fly-cancelled", circle.Center ?? Vector2.Zero, caption: zone.Caption);
        return true;
    }

    public void AnnounceCustom(string caption, Vector2 center, int minutes, int radius)
    {
        Announce(NoFlyFaction.Admin, "no-fly-announcement", center, minutes, radius, caption);
    }
    // LuaM-end

    public void ActivateVaultZone(Entity<NoFlyZoneComponent> vault)
    {
        if (HasComp<MapRadiusIndicatorComponent>(vault))
            return;

        var circle = AddComp<MapRadiusIndicatorComponent>(vault);
        circle.Radius = NoFlyZoneComponent.VaultRadius;
        Dirty(vault.Owner, circle);
        var center = _indicators.GetCenter(vault, circle, Transform(vault));
        _vaultCenters[vault.Owner] = center;
        Announce(vault.Comp.Faction, "no-fly-vault-announcement", center);
    }

    private void OnMapChanged(Entity<NoFlyZoneComponent> ent, ref EntParentChangedMessage args)
    {
        if (args.OldMapId != args.Transform.MapUid)
            EndVaultZone(ent);
    }

    private void OnTerminating(Entity<NoFlyZoneComponent> ent, ref EntityTerminatingEvent args)
    {
        EndVaultZone(ent);
    }

    private void EndVaultZone(Entity<NoFlyZoneComponent> vault)
    {
        if (_vaultCenters.Remove(vault.Owner, out var center))
            Announce(vault.Comp.Faction, "no-fly-vault-ended", center);
    }

    private void Announce(NoFlyFaction faction, string messageKey, Vector2 center, int minutes = 0, int radius = NoFlyZoneComponent.VaultRadius, string? caption = null) // LuaM
    {
        var tsf = faction == NoFlyFaction.Tsf;
        var title = Loc.GetString(tsf ? "comms-console-announcement-title-tsf" : "comms-console-announcement-title-rogue");
        var message = Loc.GetString(messageKey,
            ("x", (int) center.X),
            ("y", (int) center.Y),
            ("radius", radius / 1000f),
            ("minutes", minutes));
        // LuaM-start
        if (faction == NoFlyFaction.Admin)
        {
            _chat.DispatchGlobalAnnouncement(message, caption);
            return;
        }
        // LuaM-end
        _chat.DispatchGlobalAnnouncement(message, title,
            colorOverride: Color.FromHex(tsf ? "#5ABEFF" : "#F26868"),
            style: tsf ? ScreenAnnouncementStyle.Tsf : ScreenAnnouncementStyle.Vanguard);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<NoFlyZoneComponent>();
        while (query.MoveNext(out var uid, out var zone))
        {
            // Vault zones belong to the event grid. Only standalone console markers expire here.
            if (HasComp<MapGridComponent>(uid) || _timing.CurTime < zone.EndsAt)
                continue;

            if (TryComp<MapRadiusIndicatorComponent>(uid, out var circle))
            {
                var center = _indicators.GetCenter(uid, circle, Transform(uid));
                RemComp<MapRadiusIndicatorComponent>(uid);
                Announce(zone.Faction, "no-fly-ended", center, caption: zone.Caption); // LuaM
            }

            if (_timing.CurTime >= zone.ReadyAt)
                QueueDel(uid);
        }
    }
}
