// LuaM-start
using Content.Shared._LuaM.Vehicles;
using Content.Shared._LuaM.Vehicles.Components;
using Content.Shared.Actions;
// LuaM-end
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.Inventory;
using Content.Shared.Inventory.Events;
using Content.Shared.Input;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Power.Components;
using Content.Shared.Power.EntitySystems;
using Content.Shared.Projectiles;
using Content.Shared.Verbs;
using Robust.Shared.Input.Binding;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Shared._Mono.PersonalShield;

public sealed partial class SharedPersonalShieldSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!; // LuaM
    [Dependency] private SharedBatterySystem _battery = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;

    [Dependency] private EntityQuery<ItemToggleComponent> _itemToggleQuery = default!;
    [Dependency] private EntityQuery<BatteryComponent> _batteryQuery = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PersonalShieldComponent, PersonalShieldActionEvent>(OnAction);
        // LuaM-start
        SubscribeLocalEvent<PersonalShieldComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<PersonalShieldComponent, BeforeDamageChangedEvent>(OnHullDamage);
        SubscribeLocalEvent<PersonalShieldComponent, VehicleSeatsChangedEvent>(OnSeatChanged);
        SubscribeLocalEvent<PersonalShieldComponent, ItemToggledEvent>(OnShieldToggled);
        // LuaM-end
        SubscribeLocalEvent<PersonalShieldComponent, InventoryRelayedEvent<BeforeDamageChangedEvent>>(OnBeforeDamageChanged);
        SubscribeLocalEvent<PersonalShieldComponent, ItemToggleActivateAttemptEvent>(OnActivateAttempt);
        SubscribeLocalEvent<PersonalShieldComponent, GotUnequippedEvent>(OnUnequipped);
        SubscribeLocalEvent<PersonalShieldComponent, ExaminedEvent>(OnExamined);
        // LuaM-start
        SubscribeLocalEvent<PersonalShieldComponent, GetVerbsEvent<Verb>>(OnGetVerbs);
        SubscribeLocalEvent<ProjectileComponent, ProjectileHitEvent>(OnProjectileHit);

        CommandBinds.Builder
            .Bind(ContentKeyFunctions.ToggleHardsuitShield,
                InputCmdHandler.FromDelegate(ToggleWornHardsuitShield, handle: false, outsidePrediction: false))
            .Register<SharedPersonalShieldSystem>();
    }

    public override void Shutdown()
    {
        base.Shutdown();
        CommandBinds.Unregister<SharedPersonalShieldSystem>();
    }

    private void ToggleWornHardsuitShield(ICommonSession? session)
    {
        if (session?.AttachedEntity is not { Valid: true } wearer || !Exists(wearer) ||
            !_inventory.TryGetSlotEntity(wearer, "outerClothing", out var suit) ||
            !TryComp<PersonalShieldComponent>(suit.Value, out _) ||
            !_itemToggleQuery.TryComp(suit.Value, out var toggle))
            return;

        _toggle.Toggle((suit.Value, toggle), wearer);
    }

    private void OnGetVerbs(Entity<PersonalShieldComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (!args.CanAccess || !args.CanInteract)
            return;

        var isBroken = ent.Comp.Runtime.Offline > 0f || ent.Comp.Runtime.Shatter > 0f;
        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("personal-shield-reset-verb"),
            Icon = new SpriteSpecifier.Texture(new ResPath("/Textures/Interface/VerbIcons/refresh.svg.192dpi.png")),
            Disabled = isBroken,
            Message = isBroken ? Loc.GetString("personal-shield-reset-already-broken") : null,
            Act = () =>
            {
                if (!TryComp<PersonalShieldComponent>(ent, out var shield) ||
                    shield.Runtime.Offline > 0f || shield.Runtime.Shatter > 0f)
                    return;

                Fracture((ent, shield));
            },
        });
    }
        // LuaM-end

    private void OnAction(Entity<PersonalShieldComponent> ent, ref PersonalShieldActionEvent ev)
    {
        // LuaM-start
        if (ent.Comp.VehicleMounted)
        {
            if (ev.Handled || !TryComp<VehicleSeatsComponent>(ent, out var seats) || seats.Driver != ev.Performer)
                return;

            ev.Handled = _toggle.Toggle((ent, _itemToggleQuery.Comp(ent)), ev.Performer);
            return;
        }
        // LuaM-end

        _toggle.Toggle((ent, _itemToggleQuery.Comp(ent)), ev.Performer);
    }

    // LuaM-start
    private void OnMapInit(Entity<PersonalShieldComponent> ent, ref MapInitEvent args)
    {
        if (!ent.Comp.VehicleMounted)
            return;

        ent.Comp.Runtime.Charge = ent.Comp.Shield.MaxCharge;
        Dirty(ent);
    }

    private bool HasVehiclePower(EntityUid uid) =>
        TryComp<VehicleSeatsComponent>(uid, out var seats) && seats.Driver != null &&
        TryComp<VehicleEngineComponent>(uid, out var engine) && engine.EngineOn;

    private void OnSeatChanged(Entity<PersonalShieldComponent> ent, ref VehicleSeatsChangedEvent args)
    {
        if (_net.IsClient || !ent.Comp.VehicleMounted || args.Role != VehicleSeatRole.Driver)
            return;

        if (args.Seated)
        {
            SyncDriverAction(ent, args.Occupant, false);
            return;
        }

        _toggle.TryDeactivate(ent.Owner);
        if (ent.Comp.Runtime.Recovering)
        {
            ent.Comp.Runtime.Recovering = false;
            Dirty(ent);
        }
    }

    private void OnShieldToggled(Entity<PersonalShieldComponent> ent, ref ItemToggledEvent args)
    {
        if (ent.Comp.VehicleMounted && TryComp<VehicleSeatsComponent>(ent, out var seats) && seats.Driver is { } driver)
            SyncDriverAction(ent, driver, args.Activated);
    }

    private void SyncDriverAction(EntityUid vehicle, EntityUid driver, bool active)
    {
        foreach (var (uid, action) in _actions.GetActions(driver))
        {
            if (action.Container == vehicle && action is InstantActionComponent { Event: PersonalShieldActionEvent })
                _actions.SetToggled(uid, active);
        }
    }

    // Поле перехватывает урон непосредственно на корпусе. У него нет своей фикстуры на пути снаряда.
    private void OnHullDamage(Entity<PersonalShieldComponent> ent, ref BeforeDamageChangedEvent args)
    {
        if (ent.Comp.VehicleMounted && ent.Comp.IsUp && HasVehiclePower(ent))
            BlockDamage(ent, ref args);
    }

    private void OnBeforeDamageChanged(Entity<PersonalShieldComponent> ent, ref InventoryRelayedEvent<BeforeDamageChangedEvent> ev)
    {
        if (ent.Comp.IsUp && _inventory.InSlotWithFlags(ent.Owner, ent.Comp.Shield.RequiredSlot))
            BlockDamage(ent, ref ev.Args);
    }

    private void BlockDamage(Entity<PersonalShieldComponent> ent, ref BeforeDamageChangedEvent args)
    {
        var shield = ent.Comp;
        if (args.Cancelled || !args.Damage.AnyPositive() || shield.Runtime.Charge <= 0f)
            return;
        // LuaM-end

        // LuaM-start
        var blocked = args.Damage;
        DamageSpecifier? bypass = null;
        if (blocked.DamageDict.ContainsKey("Asphyxiation")
            || blocked.DamageDict.ContainsKey("Bloodloss")
            || blocked.DamageDict.ContainsKey("Poison")
            || blocked.DamageDict.ContainsKey("Cellular"))
        {
            blocked = new DamageSpecifier(args.Damage);
            blocked.DamageDict.Remove("Asphyxiation");
            blocked.DamageDict.Remove("Bloodloss");
            blocked.DamageDict.Remove("Poison");
            blocked.DamageDict.Remove("Cellular");
            if (!blocked.AnyPositive())
                return;

            bypass = new DamageSpecifier(args.Damage);
            foreach (var type in blocked.DamageDict.Keys)
                bypass.DamageDict.Remove(type);
        }
        // LuaM-end

        var forceShatter = args.Tool is { } tool && HasComp<PersonalShieldBreakerComponent>(tool);
        var incoming = DamageSpecifier.ApplyModifierSet(blocked, shield.Shield.BlockDamageModifier) // LuaM
            .GetTotal().Float();
        if (incoming <= 0f && !forceShatter)
            return;

        shield.Runtime.Charge = forceShatter ? 0f : MathF.Max(shield.Runtime.Charge - incoming, 0f);
        // LuaM-start
        if (bypass == null)
            args.Cancelled = true;
        else
            args.Damage = bypass;
        // LuaM-end

        if (shield.Runtime.Charge <= 0f)
            Fracture(ent);
        else if (args.Origin is { } origin && IsPlayerDamage(origin))
            TriggerDamageFlare(ent);

        Dirty(ent);
    }

    private void OnProjectileHit(Entity<ProjectileComponent> ent, ref ProjectileHitEvent args)
    {
        if (!_net.IsClient || !_timing.IsFirstTimePredicted ||
            args.Shooter is not { } shooter || !HasComp<ActorComponent>(shooter) ||
            !args.Damage.AnyPositive())
        {
            return;
        }

        var slots = _inventory.GetSlotEnumerator(args.Target);
        while (slots.NextItem(out var item))
        {
            if (TryComp<PersonalShieldComponent>(item, out var shield) && shield.IsUp)
                TriggerDamageFlare((item, shield));
        }
    }

    private bool IsPlayerDamage(EntityUid origin)
    {
        return HasComp<ActorComponent>(origin) ||
               _inventory.TryGetContainingEntity(origin, out var holder) && HasComp<ActorComponent>(holder.Value);
    }

    private void TriggerDamageFlare(Entity<PersonalShieldComponent> ent)
    {
        if (ent.Comp.Visuals.DamageFlareTime <= 0f)
            return;

        ent.Comp.Runtime.DamageFlareUntil = _timing.CurTime + TimeSpan.FromSeconds(ent.Comp.Visuals.DamageFlareTime);
        Dirty(ent);
    }

    private void OnActivateAttempt(Entity<PersonalShieldComponent> ent, ref ItemToggleActivateAttemptEvent args)
    {
        // LuaM-start
        if (ent.Comp.VehicleMounted)
        {
            if (!HasVehiclePower(ent))
            {
                args.Cancelled = true;
                args.Popup = Loc.GetString("luam-vehicle-shield-engine-off");
                return;
            }

            if (args.User != Comp<VehicleSeatsComponent>(ent).Driver && !(args.User == null && ent.Comp.Runtime.Recovering))
            {
                args.Cancelled = true;
                return;
            }
        }
        else if (!_inventory.InSlotWithFlags(ent.Owner, ent.Comp.Shield.RequiredSlot))
        // LuaM-end
        {
            args.Cancelled = true;
            args.Popup = Loc.GetString("personal-shield-toggle-not-equipped");
            return;
        }

        var runtime = ent.Comp.Runtime;
        if (runtime.Offline <= 0f && runtime.Shatter <= 0f)
            return;

        args.Cancelled = true;
        args.Popup = Loc.GetString("personal-shield-toggle-fractured",
            ("seconds", (int) MathF.Ceiling(runtime.Offline)));
    }

    private void OnUnequipped(Entity<PersonalShieldComponent> ent, ref GotUnequippedEvent args)
    {
        if ((args.SlotFlags & ent.Comp.Shield.RequiredSlot) != ent.Comp.Shield.RequiredSlot)
            return;

        _toggle.TryDeactivate(ent.Owner, args.Equipee);
    }

    private void OnExamined(Entity<PersonalShieldComponent> ent, ref ExaminedEvent args)
    {
        var shield = ent.Comp;
        string msg;

        if (shield.Runtime.Shatter > 0f)
            msg = Loc.GetString("personal-shield-examine-broken");
        else if (shield.Runtime.Offline > 0f)
            msg = Loc.GetString("personal-shield-examine-offline",
                ("seconds", (int)MathF.Ceiling(shield.Runtime.Offline)));
        else if (shield.IsUp)
            msg = Loc.GetString("personal-shield-examine-up",
                ("percent", (int)MathF.Round(shield.Runtime.Charge / MathF.Max(shield.Shield.MaxCharge, 1f) * 100f)));
        else if (shield.Runtime.Form > 0f)
            msg = Loc.GetString("personal-shield-examine-spinup",
                ("percent", (int)MathF.Round(shield.Runtime.Form * 100f)));
        else
            msg = Loc.GetString("personal-shield-examine-down");

        args.PushMarkup(msg);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        if (_net.IsClient)
            return;

        var query = EntityQueryEnumerator<PersonalShieldComponent>();
        while (query.MoveNext(out var uid, out var shield))
        {
            var ent = (uid, shield);
            var before = shield.Runtime;
            var stats = GetStats(ent);

            // LuaM-start
            var powered = !shield.VehicleMounted || HasVehiclePower(uid);
            if (!powered)
            {
                shield.Runtime.Recovering = false;
                _toggle.TryDeactivate(uid);
            }
            // LuaM-end

            if (shield.Runtime.Shatter > 0f)
            {
                shield.Runtime.Shatter += frameTime / MathF.Max(shield.Visuals.ShatterTime, 0.01f);
                if (shield.Runtime.Shatter >= 1f)
                {
                    shield.Runtime.Shatter = 0f;
                    shield.Runtime.Form = 0f;
                }

                DirtyIfChanged(ent, before);
                continue;
            }

            // LuaM-start
            if (shield.RemoveAfterFade && shield.Runtime.Form <= 0f)
            {
                RemCompDeferred<PersonalShieldComponent>(uid);
                continue;
            }
            // LuaM-end

            if (shield.Runtime.Offline > 0f)
            {
                shield.Runtime.Offline = MathF.Max(shield.Runtime.Offline - frameTime, 0f);

                // LuaM add start:

                if (shield.Runtime.Offline <= 0f && shield.Runtime.Recovering)
                    _toggle.TryActivate(uid);

                // LuaM add end.

                DirtyIfChanged(ent, before);
                continue;
            }

            // LuaM-start
            var equipped = shield.VehicleMounted ? powered : _inventory.InSlotWithFlags(uid, shield.Shield.RequiredSlot);
            var activated = !_itemToggleQuery.TryComp(uid, out var toggle) || toggle.Activated;
            var running = !shield.RemoveAfterFade && equipped && activated && TryDrawPower(ent, stats.PowerDraw, frameTime);
            // LuaM-end

            var step = frameTime / MathF.Max(stats.SpinupTime, 0.01f);

            if (running)
            {
                shield.Runtime.Recovering = false; // LuaM AutoRecover
                shield.Runtime.Form = MathF.Min(shield.Runtime.Form + step, 1f);

                // LuaM-start
                // Only a new or fractured shield starts empty. Cycling power preserves damage.
                if (before.Form >= 1f)
                    shield.Runtime.Charge = MathF.Min(shield.Runtime.Charge + stats.RegenRate * frameTime, stats.MaxCharge);
                else if (shield.IsUp && shield.Runtime.Charge <= 0f)
                    shield.Runtime.Charge = shield.Shield.MaxCharge;
            }
            else if (shield.Runtime.Form > 0f)
            {
                shield.Runtime.Form = MathF.Max(shield.Runtime.Form - step, 0f);
            }

            // LuaM: The shield recharges while worn and switched off.
            if (equipped && !activated)
                shield.Runtime.Charge = MathF.Min(shield.Runtime.Charge + stats.RegenRate * frameTime, stats.MaxCharge);
            // LuaM-end

            DirtyIfChanged(ent, before);
        }
    }

    private bool TryDrawPower(Entity<PersonalShieldComponent> ent, float powerDraw, float frameTime)
    {
        if (powerDraw <= 0f || !_batteryQuery.HasComp(ent))
            return true;

        return _battery.TryUseCharge(ent, powerDraw * frameTime);
    }

    public GetPersonalShieldStatsEvent GetStats(Entity<PersonalShieldComponent> ent)
    {
        var ev = new GetPersonalShieldStatsEvent(ent.Comp.Shield);
        RaiseLocalEvent(ent, ref ev);
        return ev;
    }

    // Oops!
    public void Fracture(Entity<PersonalShieldComponent> ent)
    {
        TriggerDamageFlare(ent);
        ent.Comp.Runtime.Shatter = float.Epsilon;
        ent.Comp.Runtime.Charge = 0f;
        ent.Comp.Runtime.Offline = GetStats(ent).BreakCooldown;
        ent.Comp.Runtime.Recovering = true; // LuaM AutoRecover
        Dirty(ent, ent.Comp);
        _toggle.TryDeactivate(ent.Owner);
    }

    private void DirtyIfChanged(Entity<PersonalShieldComponent> ent, PersonalShieldRuntime before)
    {
        var now = ent.Comp.Runtime;
        if (MathHelper.CloseTo(before.Form, now.Form)
            && MathHelper.CloseTo(before.Shatter, now.Shatter)
            && MathHelper.CloseTo(before.Charge, now.Charge)
            && MathHelper.CloseTo(before.Offline, now.Offline)
            && before.Recovering == now.Recovering) // LuaM AutoRecover
        {
            return;
        }

        Dirty(ent, ent.Comp);
    }
}
