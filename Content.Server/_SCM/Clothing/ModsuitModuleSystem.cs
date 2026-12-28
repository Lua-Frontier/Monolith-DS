/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.PowerCell;
using Content.Shared._Goobstation.Clothing.Components;
using Content.Shared._Goobstation.Clothing.Systems;
using Content.Shared._SCM.Clothing.ModsuitModules;
using Content.Shared._SCM.Movement; // SCM
using Content.Shared._Mono.PersonalShield;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._WG.Planets.Jetpack; // SCM
using Content.Shared.Actions;
using Content.Shared.Clothing;
using Content.Shared.Clothing.Components;
using Content.Shared.Damage.Components;
using Content.Shared.Inventory;
using Content.Shared.Item.ItemToggle;
using Content.Shared.Item.ItemToggle.Components;
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Content.Shared.Power;
using Content.Shared.PowerCell;
using Content.Shared.PowerCell.Components;
using Content.Shared.Slippery;
using Content.Shared.Toggleable;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization.Manager;

namespace Content.Server._SCM.Clothing;

public sealed partial class ModsuitModuleSystem : EntitySystem
{
    private static readonly EntProtoId AtmosphericJetpack = "WGJetpackAtmospheric"; // SCM

    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IComponentFactory _factory = default!;
    [Dependency] private ISerializationManager _serialization = default!;
    [Dependency] private PowerCellSystem _power = default!;
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private SharedJetpackSystem _jetpacks = default!;
    [Dependency] private InventorySystem _inventory = default!;
    [Dependency] private SharedMagbootsSystem _magnets = default!;
    [Dependency] private ItemToggleSystem _toggle = default!;
    [Dependency] private MovementSpeedModifierSystem _movement = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ModsuitControllerComponent, ClothingControlSealCompleteEvent>(OnSeal);
        SubscribeLocalEvent<ModsuitControllerComponent, PowerCellSlotEmptyEvent>(OnEmpty);
        SubscribeLocalEvent<ModsuitControllerComponent, ChargeChangedEvent>(OnCharge);
        SubscribeLocalEvent<ModsuitControllerComponent, ClothingGotUnequippedEvent>(OnUnequip);
        SubscribeLocalEvent<ModsuitSocketsComponent, MapInitEvent>(OnBootInit);
        SubscribeLocalEvent<ModsuitModuleComponent, EntGotRemovedFromContainerMessage>(OnModuleEjected); // SCM
        SubscribeLocalEvent<ModsuitModuleComponent, ToggleActionEvent>(OnBootToggle);
        SubscribeLocalEvent<ModsuitShieldComponent, PersonalShieldActionEvent>(OnShieldToggle);
        SubscribeLocalEvent<ModsuitModuleComponent, ModsuitWeaponToggleEvent>(OnWeaponToggle);
    }

    private void OnSeal(Entity<ModsuitControllerComponent> ent, ref ClothingControlSealCompleteEvent args)
    {
        SetActive(ent, args.IsSealed && _power.HasDrawCharge(ent));
    }

    private void OnEmpty(Entity<ModsuitControllerComponent> ent, ref PowerCellSlotEmptyEvent args)
    {
        SetActive(ent, false);
    }

    private void OnUnequip(Entity<ModsuitControllerComponent> ent, ref ClothingGotUnequippedEvent args)
    {
        SetActive(ent, false);
    }

    private void OnCharge(Entity<ModsuitControllerComponent> ent, ref ChargeChangedEvent args)
    {
        if (Comp<SealableClothingControlComponent>(ent).IsCurrentlySealed)
            SetActive(ent, args.Charge >= Comp<PowerCellDrawComponent>(ent).DrawRate);
    }

    private void SetActive(Entity<ModsuitControllerComponent> ent, bool active)
    {
        var suit = ent.Comp;
        if (active == suit.ActiveWearer.HasValue ||
            (suit.ActiveWearer ?? Comp<SealableClothingControlComponent>(ent).WearerEntity) is not { } wearer)
            return;

        if (!active && suit.GrantedSurgery)
        {
            RemComp<SurgeryIgnoreClothingComponent>(wearer);
            suit.GrantedSurgery = false;
        }

        // SCM-start
        // Removing the last attached part can leave the controller itself intact.
        if (!TryComp<ToggleableClothingComponent>(ent, out var clothing))
        {
            suit.ActiveWearer = null;
            if (active || TerminatingOrDeleted(ent.Owner))
                return;

            suit.Gloves = null;
            suit.Weapon = null;
            suit.Speed = suit.ShieldSpeed = 1f;
            Dirty(ent);
            RemoveJetpack(ent.Owner);
            if (!TerminatingOrDeleted(wearer))
                _movement.RefreshMovementSpeedModifiers(wearer);
            return;
        }

        suit.ActiveWearer = active ? wearer : null;
        var parts = clothing.ClothingUids;
        // SCM-end
        foreach (var (part, slot) in parts)
        {
            if (TerminatingOrDeleted(part) || !TryComp<ModsuitSocketsComponent>(part, out var mount))
                continue;

            var sockets = mount.Sockets;
            switch (slot)
            {
                case "outerClothing" when sockets["mod_chest"].Item is { } projector &&
                                          TryComp<ModsuitShieldComponent>(projector, out var shield):
                    if (active)
                        AddModuleAction(wearer, ref shield.Action, "ActionActivatePersonalShield", projector, part);
                    else
                    {
                        SetShield(ent, wearer, part, shield, false);
                        _actions.RemoveAction(shield.Action);
                    }
                    break;
                case "shoes" when sockets["mod_boots"].Item is { } module &&
                                  TryComp<ModsuitModuleComponent>(module, out var boots):
                    if (HasComp<JumpAbilityComponent>(module))
                    {
                        if (active)
                            AddModuleAction(wearer, ref boots.JumpAction, "ActionGravityJump", module, part);
                        else
                            _actions.RemoveAction(boots.JumpAction);
                    }
                    else if (boots.Speed != 1f)
                    {
                        if (active)
                            AddModuleAction(wearer, ref boots.BootAction, "ActionModsuitToggleSpeed", module, part);
                        else
                        {
                            SetSpeed(ent, boots, wearer, false);
                            _actions.RemoveAction(boots.BootAction);
                        }
                    }
                    else if (boots.BootModifiers != null)
                    {
                        if (active)
                        {
                            _magnets.ConfigureModsuitBoots(part, boots.RequiresGrid);
                            AddModuleAction(wearer, ref boots.BootAction, "ActionModsuitToggleMagboots", module, part);
                            SetMagnets(part, boots, wearer, false);
                        }
                        else
                        {
                            SetMagnets(part, boots, wearer, false);
                            _actions.RemoveAction(boots.BootAction);
                            RemComp<MagbootsComponent>(part);
                        }
                    }
                    break;
                case "gloves":
                    if (suit.Weapon is { } oldWeapon && TryComp<ModsuitModuleComponent>(oldWeapon, out var oldModule))
                        _actions.RemoveAction(oldModule.WeaponAction);

                    suit.Gloves = active ? part : null;
                    suit.Weapon = null;
                    mount.ActiveGun = null;
                    Dirty(part, mount);
                    if (sockets["mod_gloves"].Item is not { } insert ||
                        !TryComp<ModsuitModuleComponent>(insert, out var gloveModule))
                        break;

                    SetGloveModifiers(part, gloveModule, active && gloveModule.WeaponEnabled);

                    if (active && gloveModule.SurgeryThroughClothing && !HasComp<SurgeryIgnoreClothingComponent>(wearer))
                    {
                        AddComp<SurgeryIgnoreClothingComponent>(wearer);
                        suit.GrantedSurgery = true;
                    }

                    if (active && (gloveModule.GloveModifiers != null || HasComp<GunComponent>(insert)))
                    {
                        suit.Weapon = insert;
                        if (gloveModule.WeaponEnabled && HasComp<GunComponent>(insert))
                            mount.ActiveGun = insert;
                        var action = gloveModule.GloveModifiers != null
                            ? "ActionModsuitToggleParamedic"
                            : "ActionModsuitToggleWeapon";
                        AddModuleAction(wearer, ref gloveModule.WeaponAction, action, insert, part);
                        _actions.SetToggled(gloveModule.WeaponAction, gloveModule.WeaponEnabled);
                    }
                    break;
            }
        }

        // SCM-start
        if (!TryComp<ModsuitSocketsComponent>(ent, out var socketsComp) ||
            !socketsComp.Sockets.TryGetValue("mod_jet", out var jetSlot) ||
            jetSlot.Item is not { } moduleId)
            return;

        if (!active)
        {
            RemoveJetpack(ent.Owner);
            return;
        }

        JetpackComponent pack;
        if (HasComp<WGAtmosphericJetpackComponent>(moduleId))
        {
            if (!_prototypes.Index(AtmosphericJetpack).TryComp<JetpackComponent>(out var profile, _factory))
                return;

            var atmospheric = EnsureComp<WGAtmosphericJetpackComponent>(ent);
            atmospheric.FuelModule = moduleId;
            Dirty(ent.Owner, atmospheric);
            // MapInit creates the action, so supply the atmospheric profile before attaching the component.
            pack = _serialization.CreateCopy(profile, notNullableOverride: true);
            AddComp(ent.Owner, pack);
        }
        else
        {
            pack = EnsureComp<JetpackComponent>(ent);
            // Match BaseJetpack for both tank sizes.
            pack.Acceleration = 1.15f;
            pack.WeightlessModifier = 2.4f;
            pack.MoleUsage = 0.00085f;
        }

        AddModuleAction(wearer, ref pack.ToggleActionEntity, pack.ToggleAction, ent.Owner, ent.Owner);
        Dirty(ent.Owner, pack);
    }

    private void RemoveJetpack(EntityUid core)
    {
        if (!TryComp<JetpackComponent>(core, out var pack))
            return;

        // SetEnabled also disarms the wearer. Preserve any different pack selected in the meantime.
        if (TryComp<ArmedJetpackComponent>(pack.JetpackUser, out var armed) && armed.Jetpack != core)
            RemComp<ActiveJetpackComponent>(core);
        else
            _jetpacks.SetEnabled(core, pack, false, pack.JetpackUser);

        _actions.RemoveAction(pack.ToggleActionEntity);
        QueueDel(pack.ToggleActionEntity);
        RemComp<JetpackComponent>(core);
        RemComp<WGAtmosphericJetpackComponent>(core);
    }
    // SCM-end

    private void AddModuleAction(EntityUid wearer, ref EntityUid? actionId, string prototype, EntityUid provider, EntityUid part)
    {
        // Keep events on the module, but show the actual suit part on the hotbar.
        if (!_actions.AddAction(wearer, ref actionId, out var action, prototype, provider))
            return;

        action.ItemIconStyle = ItemActionIconStyle.BigItem;
        _actions.SetEntityIcon(actionId.Value, part, action);
    }

    private void OnShieldToggle(Entity<ModsuitShieldComponent> ent, ref PersonalShieldActionEvent args)
    {
        if (args.Handled || args.Action.Owner != ent.Comp.Action ||
            !_inventory.TryGetSlotEntity(args.Performer, "outerClothing", out var chest) ||
            Transform(ent).ParentUid != chest ||
            !TryComp<AttachedClothingComponent>(chest, out var part) ||
            !TryComp<ModsuitControllerComponent>(part.AttachedUid, out var suit) || suit.ActiveWearer != args.Performer)
            return;

        SetShield((part.AttachedUid, suit), args.Performer, chest.Value, ent.Comp,
            !TryComp<PersonalShieldComponent>(chest, out var field) || field.RemoveAfterFade);
        args.Handled = true;
    }

    private void SetShield(Entity<ModsuitControllerComponent> core, EntityUid wearer, EntityUid chest,
        ModsuitShieldComponent module, bool enabled)
    {
        if (enabled)
        {
            if (!_prototypes.Index(module.Profile).TryComp<PersonalShieldComponent>(out var profile, _factory))
                return;

            var field = EnsureComp<PersonalShieldComponent>(chest);
            field.RemoveAfterFade = false;
            field.Shield = _serialization.CreateCopy(profile.Shield, notNullableOverride: true);
            field.Shield.MaxCharge = module.Capacity;
            field.Shield.BreakCooldown = module.BreakCooldown;
            field.Shield.PowerDraw = 0f; // The pack pays for the installed module.
            field.Visuals.Color = module.Color.WithAlpha(field.Visuals.Color.A);
            field.Runtime = module.Runtime;
            Dirty(chest, field);
        }
        else if (TryComp<PersonalShieldComponent>(chest, out var field) && !field.RemoveAfterFade)
        {
            // Keep damage and fracture cooldown on the removable projector across power cycles.
            module.Runtime = field.Runtime;
            module.Runtime.Form = 0f;
            module.Runtime.Shatter = 0f;
            field.RemoveAfterFade = true;
        }

        core.Comp.ShieldSpeed = enabled ? module.Speed : 1f;
        Dirty(core);
        _movement.RefreshMovementSpeedModifiers(wearer);
        _actions.SetToggled(module.Action, enabled);
    }

    private void OnBootInit(Entity<ModsuitSocketsComponent> ent, ref MapInitEvent args)
    {
        if (ent.Comp.Sockets.TryGetValue("mod_boots", out var slot) && !slot.HasItem)
            ClearBootModifiers(ent);
    }

    // SCM-start
    private void OnModuleEjected(Entity<ModsuitModuleComponent> ent, ref EntGotRemovedFromContainerMessage args)
    {
        var part = args.Container.Owner;
        if (TerminatingOrDeleted(part) || !HasComp<ModsuitSocketsComponent>(part))
            return;

        if (args.Container.ID == "mod_boots")
            ClearBootModifiers(part);
        else if (args.Container.ID == "mod_jet")
            RemoveJetpack(part);
    }
    // SCM-end

    private void ClearBootModifiers(EntityUid shoes)
    {
        var changed = RemComp<ClothingSpeedModifierComponent>(shoes);
        changed |= RemComp<ClothingSlowOnDamageModifierComponent>(shoes);
        if (changed && TryComp<AttachedClothingComponent>(shoes, out var part) &&
            TryComp<SealableClothingControlComponent>(part.AttachedUid, out var control) &&
            control.WearerEntity is { } wearer)
            _movement.RefreshMovementSpeedModifiers(wearer, alsoFriction: true);
    }

    private void OnBootToggle(Entity<ModsuitModuleComponent> ent, ref ToggleActionEvent args)
    {
        if (args.Handled || args.Action.Owner != ent.Comp.BootAction ||
            !_inventory.TryGetSlotEntity(args.Performer, "shoes", out var shoes) ||
            Transform(ent).ParentUid != shoes ||
            !TryComp<AttachedClothingComponent>(shoes, out var part) ||
            !TryComp<ModsuitControllerComponent>(part.AttachedUid, out var suit) || suit.ActiveWearer != args.Performer)
            return;

        if (ent.Comp.Speed != 1f)
            SetSpeed((part.AttachedUid, suit), ent.Comp, args.Performer, suit.Speed == 1f);
        else if (HasComp<MagbootsComponent>(shoes))
            SetMagnets(shoes.Value, ent.Comp, args.Performer, !_toggle.IsActivated(shoes.Value));
        else
            return;

        args.Handled = true;
    }

    private void SetSpeed(Entity<ModsuitControllerComponent> core, ModsuitModuleComponent module,
        EntityUid wearer, bool enabled)
    {
        core.Comp.Speed = enabled ? module.Speed : 1f;
        Dirty(core);
        _movement.RefreshMovementSpeedModifiers(wearer);
        _actions.SetToggled(module.BootAction, enabled);
    }

    private void SetMagnets(EntityUid shoes, ModsuitModuleComponent module, EntityUid wearer, bool enabled)
    {
        if (module.BootModifiers == null)
            return;

        _toggle.TrySetActive(shoes, enabled, wearer);
        var active = enabled && _toggle.IsActivated(shoes);
        if (active)
        {
            EntityManager.AddComponents(shoes, module.BootModifiers);
            EnsureComp<NoSlipComponent>(shoes);
        }
        else
        {
            EntityManager.RemoveComponents(shoes, module.BootModifiers);
            RemComp<NoSlipComponent>(shoes);
        }

        _movement.RefreshMovementSpeedModifiers(wearer, alsoFriction: true);
        _actions.SetToggled(module.BootAction, active);
    }

    private void SetGloveModifiers(EntityUid gloves, ModsuitModuleComponent module, bool enabled)
    {
        if (module.GloveModifiers is not { } modifiers)
            return;

        if (enabled)
            EntityManager.AddComponents(gloves, modifiers);
        else
            EntityManager.RemoveComponents(gloves, modifiers);
    }

    private void OnWeaponToggle(Entity<ModsuitModuleComponent> ent, ref ModsuitWeaponToggleEvent args)
    {
        if (args.Handled || args.Action.Owner != ent.Comp.WeaponAction ||
            !_inventory.TryGetSlotEntity(args.Performer, "back", out var core) ||
            !TryComp<ModsuitControllerComponent>(core, out var suit) || suit.ActiveWearer != args.Performer ||
            suit.Weapon != ent.Owner || !_inventory.TryGetSlotEntity(args.Performer, "gloves", out var gloves) ||
            suit.Gloves != gloves)
            return;

        ent.Comp.WeaponEnabled = !ent.Comp.WeaponEnabled;
        SetGloveModifiers(gloves.Value, ent.Comp, ent.Comp.WeaponEnabled);
        if (HasComp<GunComponent>(ent))
        {
            var mount = Comp<ModsuitSocketsComponent>(gloves.Value);
            mount.ActiveGun = ent.Comp.WeaponEnabled ? ent.Owner : null;
            Dirty(gloves.Value, mount);
        }
        _actions.SetToggled(ent.Comp.WeaponAction, ent.Comp.WeaponEnabled);
        args.Handled = true;
    }
}
