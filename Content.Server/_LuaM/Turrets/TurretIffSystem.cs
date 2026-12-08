using Content.Server.Construction;
using Content.Server.NPC.HTN;
using Content.Shared._LuaM.Turrets;
using Content.Shared._Mono.Company;
using Content.Shared._Mono.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Access.Components;
using Content.Shared.Ghost;
using Content.Shared.NPC.Systems;
using Robust.Shared.Prototypes;

namespace Content.Server._LuaM.Turrets;

public sealed partial class TurretIffSystem : SharedTurretIffSystem
{
    [Dependency] private HTNSystem _htn = default!;
    [Dependency] private NpcFactionSystem _faction = default!;
    [Dependency] private ShipAccessReaderSystem _shipAccess = default!;

    private static readonly ProtoId<CompanyPrototype> NoCompany = "None";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<TurretIffComponent, SpawnedAfterInteractEvent>(OnSpawned);
        SubscribeLocalEvent<TurretIffComponent, GetConstructionToolUseDurationEvent>(OnGetToolUseDuration);
    }

    private void OnSpawned(Entity<TurretIffComponent> ent, ref SpawnedAfterInteractEvent args)
    {
        var cards = GetCards(args.User);
        ent.Comp.Ship = FindShip(Transform(ent).GridUid, args.User, cards);
        ent.Comp.Company = FindCompany(cards);
        _faction.IgnoreEntity(ent.Owner, args.User);
    }

    private void OnGetToolUseDuration(Entity<TurretIffComponent> ent, ref GetConstructionToolUseDurationEvent args)
    {
        args.Duration *= GetDelayMultiplier(ent, args.User);
    }

    public override bool IsFriendly(Entity<TurretIffComponent> ent, EntityUid target)
    {
        if (_faction.IsIgnored(ent.Owner, target)
            || TryComp<GhostComponent>(target, out var ghost) && ghost.CanGhostInteract)
            return true;

        if (ent.Comp.Ship == null && ent.Comp.Company == null)
            return false;

        var cards = GetCards(target);
        if (ent.Comp.Ship is { } ship && IsCrew(ship, target, cards))
            return true;

        if (ent.Comp.Company is not { } company)
            return false;

        foreach (var card in cards)
        {
            if (TryComp<IdCardComponent>(card, out var id) && id.CompanyName == company)
                return true;
        }

        return false;
    }

    protected override void SetFiringEnabled(Entity<TurretIffComponent> ent, bool enabled)
    {
        if (TryComp<HTNComponent>(ent, out var htn))
            _htn.SetHTNEnabled((ent, htn), enabled);
    }

    private HashSet<EntityUid> GetCards(EntityUid user)
    {
        var cards = _shipAccess.FindAccessibleIdCards(user);
        cards.UnionWith(_shipAccess.FindAccessibleVouchers(user));
        return cards;
    }

    private EntityUid? FindShip(EntityUid? grid, EntityUid user, HashSet<EntityUid> cards)
    {
        if (grid != null && HasComp<ShuttleDeedComponent>(grid) && IsCrew(grid.Value, user, cards))
            return grid;

        foreach (var card in cards)
        {
            if (TryComp<ShuttleDeedComponent>(card, out var deed) && Exists(deed.ShuttleUid))
                return deed.ShuttleUid;
        }

        var query = EntityQueryEnumerator<ShipGuestAccessComponent>();
        while (query.MoveNext(out var uid, out var guests))
        {
            if (IsGuest(guests, user, cards))
                return uid;
        }

        return null;
    }

    private ProtoId<CompanyPrototype>? FindCompany(HashSet<EntityUid> cards)
    {
        foreach (var card in cards)
        {
            if (TryComp<IdCardComponent>(card, out var id)
                && !string.IsNullOrEmpty(id.CompanyName.Id)
                && id.CompanyName != NoCompany)
                return id.CompanyName;
        }

        return null;
    }

    private bool IsCrew(EntityUid ship, EntityUid user, HashSet<EntityUid> cards)
    {
        foreach (var card in cards)
        {
            if (TryComp<ShuttleDeedComponent>(card, out var deed) && deed.ShuttleUid == ship)
                return true;
        }

        return TryComp<ShipGuestAccessComponent>(ship, out var guests) && IsGuest(guests, user, cards);
    }

    private static bool IsGuest(ShipGuestAccessComponent guests, EntityUid user, HashSet<EntityUid> cards)
    {
        return guests.GuestCyborgs.Contains(user) || guests.GuestIdCards.Overlaps(cards);
    }
}
