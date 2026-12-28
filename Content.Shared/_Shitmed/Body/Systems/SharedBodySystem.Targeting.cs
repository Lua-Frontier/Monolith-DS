using Content.Shared._SCM.Traits; // SCM
using Content.Shared.Body.Components;
using Content.Shared.Body.Part;
using Content.Shared._Shitmed.Body.Events;
using Content.Shared._Shitmed.Cybernetics; // SCM
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.FixedPoint;
using Content.Shared.IdentityManagement;
using Content.Shared._Shitmed.Medical.Surgery.Steps.Parts;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Content.Shared.Standing;
using Content.Shared._Shitmed.Targeting;
using Content.Shared._Shitmed.Targeting.Events;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;
using System.Linq;
using Content.Shared.Inventory;

// Namespace has set accessors, leaving it on the default.
namespace Content.Shared.Body.Systems;

public partial class SharedBodySystem
{
    private static readonly ProtoId<DamageModifierSetPrototype> PartDamageId = "PartDamage";
    [Dependency] private INetManager _net = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private IRobustRandom _random = default!;

    [Dependency] private SharedPopupSystem _popup = default!;
    private readonly string[] _severingDamageTypes = { "Slash", "Piercing", "Blunt" };
    // SCM-start
    // Each check is synchronous. Keep FIFO order and the original 5 ms budget,
    // but also bound the healing updates that will need replication after this system runs.
    private const int MaxHealingUpdatesPerTick = 512;
    private static readonly TimeSpan HealingBudget = TimeSpan.FromMilliseconds(5);
    private readonly Queue<Entity<BodyPartComponent>> _pendingHealing = new();
    private readonly Stopwatch _healingTimer = new();
    // SCM-end

    private EntityQuery<TargetingComponent> _queryTargeting;
    private void InitializeIntegrityQueue()
    {
        _queryTargeting = GetEntityQuery<TargetingComponent>();
        SubscribeLocalEvent<BodyComponent, TryChangePartDamageEvent>(OnTryChangePartDamage);
        SubscribeLocalEvent<BodyComponent, DamageModifyEvent>(OnBodyDamageModify);
        SubscribeLocalEvent<BodyPartComponent, DamageModifyEvent>(OnPartDamageModify);
        SubscribeLocalEvent<BodyPartComponent, DamageChangedEvent>(OnDamageChanged);
    }

    // SCM-start
    private void ProcessPendingHealing()
    {
        if (_pendingHealing.Count == 0)
            return;

        _healingTimer.Restart();
        var remaining = _net.IsServer ? MaxHealingUpdatesPerTick : int.MaxValue;
        while (_pendingHealing.TryDequeue(out var part))
        {
            if (ProcessIntegrityTick(part))
                remaining--;

            if (remaining == 0 || _healingTimer.Elapsed >= HealingBudget)
                break;
        }
    }

    private bool ProcessIntegrityTick(Entity<BodyPartComponent> entity)
    {
        if (entity.Comp.Deleted || !TryComp<DamageableComponent>(entity, out var damageable))
            return false;

        var damage = damageable.TotalDamage;

        if (entity.Comp is { Body: { } body }
            && damage > entity.Comp.MinIntegrity
            && damage <= entity.Comp.IntegrityThresholds[TargetIntegrity.HeavilyWounded]
            && _queryTargeting.HasComp(body)
            && !_mobState.IsDead(body))
        {
            Damageable.TryChangeDamage(entity, GetHealingSpecifier(entity), canSever: false, targetPart: GetTargetBodyPart(entity));
            return true;
        }

        return false;
    }
    // SCM-end

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        ProcessPendingHealing(); // SCM

        if (!_timing.IsFirstTimePredicted)
            return;

        using var query = EntityQueryEnumerator<BodyPartComponent>();
        while (query.MoveNext(out var ent, out var part))
        {
            part.HealingTimer += frameTime;

            if (part.HealingTimer >= part.HealingTime)
            {
                part.HealingTimer = 0;
                _pendingHealing.Enqueue((ent, part)); // SCM
            }
        }
    }

    private void OnTryChangePartDamage(Entity<BodyComponent> ent, ref TryChangePartDamageEvent args)
    {
        // If our target has a TargetingComponent, that means they will take limb damage
        // And if their attacker also has one, then we use that part.
        if (_queryTargeting.TryComp(ent, out var targetEnt))
        {
            var damage = args.Damage;
            TargetBodyPart? targetPart = null;

            if (args.TargetPart != null)
            {
                targetPart = args.TargetPart;
            }
            else if (args.Origin.HasValue && _queryTargeting.TryComp(args.Origin.Value, out var targeter))
            {
                targetPart = targeter.Target;
                // If the target is Torso then have a 33% chance to hit another part
                if (targetPart.Value == TargetBodyPart.Torso)
                {
                    var additionalPart = GetRandomPartSpread(_random, 10);
                    targetPart = targetPart.Value | additionalPart;
                }
            }
            else
            {
                // If there's an origin in this case, that means it comes from an entity without TargetingComponent,
                // such as an animal, so we attack a random part.
                if (args.Origin.HasValue)
                {
                    targetPart = GetRandomBodyPart(ent, targetEnt);
                }
                // Otherwise we damage all parts equally (barotrauma, explosions, etc).
                else if (damage != null)
                {
                    // Division by 2 cuz damaging all parts by the same damage by default is too much.
                    damage /= 2;
                    targetPart = TargetBodyPart.All;
                }
            }

            if (targetPart == null)
                return;

            if (!TryChangePartDamage(ent, args.Damage, args.IgnoreResistances, args.CanSever, args.CanEvade, args.PartMultiplier, targetPart.Value)
                && args.CanEvade)
            {
                if (_net.IsServer)
                    _popup.PopupEntity(Loc.GetString("surgery-part-damage-evaded", ("user", Identity.Entity(ent, EntityManager))), ent);

                args.Evaded = true;
            }
        }
    }

    private void OnBodyDamageModify(Entity<BodyComponent> bodyEnt, ref DamageModifyEvent args)
    {
        if (args.TargetPart != null)
        {
            var (targetType, _) = ConvertTargetBodyPart(args.TargetPart.Value);
            args.Damage *= GetPartDamageModifier(targetType);
        }
    }

    private void OnPartDamageModify(Entity<BodyPartComponent> partEnt, ref DamageModifyEvent args)
    {
        if (partEnt.Comp.Body != null
            && TryComp(partEnt.Comp.Body.Value, out InventoryComponent? inventory))
            _inventory.RelayEvent((partEnt.Comp.Body.Value, inventory), ref args);

        if (Prototypes.TryIndex<DamageModifierSetPrototype>(PartDamageId, out var partModifierSet))
            args.Damage = DamageSpecifier.ApplyModifierSet(args.Damage, partModifierSet);

        args.Damage *= GetPartDamageModifier(partEnt.Comp.PartType);
    }

    // SCM-start
    private static readonly TargetBodyPart[] DamageTargets = SharedTargetingSystem.GetValidParts();

    // Preserve the first match in body traversal order, including for duplicate limbs.
    private EntityUid[] FindDamageTargets(EntityUid entity)
    {
        var parts = new EntityUid[DamageTargets.Length];
        foreach (var (uid, part) in GetBodyChildren(entity))
        {
            if (GetTargetBodyPart(part) is not { } target ||
                ConvertTargetBodyPart(target).Symmetry != part.Symmetry)
                continue;

            var index = Array.IndexOf(DamageTargets, target);
            if (index >= 0 && !parts[index].IsValid())
                parts[index] = uid;
        }

        return parts;
    }

    private bool TryChangePartDamage(EntityUid entity,
        DamageSpecifier damage,
        bool ignoreResistances,
        bool canSever,
        bool canEvade,
        float partMultiplier,
        TargetBodyPart targetParts)
    {
        var landed = false;
        var revision = _partTreeRevision;
        var mask = (int) targetParts;
        var parts = (mask & (mask - 1)) != 0 ? FindDamageTargets(entity) : null;

        for (var i = 0; i < DamageTargets.Length; i++)
        {
            var target = DamageTargets[i];
            if (!targetParts.HasFlag(target))
                continue;

            var (targetType, targetSymmetry) = ConvertTargetBodyPart(target);
            // Roll even if the targeted limb is absent, as in the original lazy lookup.
            if (canEvade && TryEvadeDamage(entity, GetEvadeChance(targetType)))
                continue;

            // Damage callbacks can detach an entire subtree before the next target.
            var part = parts != null && revision == _partTreeRevision
                ? parts[i]
                : GetBodyChildrenOfType(entity, targetType, symmetry: targetSymmetry).FirstOrDefault().Id;
            if (!part.IsValid())
                continue;

            var damageResult = Damageable.TryChangeDamage(part, damage * partMultiplier, ignoreResistances, canSever: canSever);
            if (damageResult != null && damageResult.GetTotal() != 0)
                landed = true;
        }

        return landed;
    }
    // SCM-end

    // SCM: the owner of the limb can make it harder to tear off
    private float GetSeverIntegrity(Entity<BodyPartComponent> part)
    {
        return TryComp<SeverIntegrityModifierComponent>(part.Comp.Body, out var modifier)
            ? part.Comp.SeverIntegrity * modifier.Multiplier
            : part.Comp.SeverIntegrity;
    }

    private void OnDamageChanged(Entity<BodyPartComponent> partEnt, ref DamageChangedEvent args)
    {
        if (!TryComp<DamageableComponent>(partEnt, out var damageable))
            return;

        var severed = false;
        var partIdSlot = GetParentPartAndSlotOrNull(partEnt)?.Slot;
        var delta = args.DamageDelta;
        // SCM-start: a limb weaker than its disable threshold can be torn off while it still works
        var severIntegrity = GetSeverIntegrity(partEnt);
        var mustBeDisabled = severIntegrity >= partEnt.Comp.IntegrityThresholds[TargetIntegrity.CriticallyWounded];
        // SCM-end

        if (args.CanSever
            && !_timing.ApplyingState // SCM: A damage snapshot cannot tell us whether the server severed the limb.
            && partEnt.Comp.CanSever
            && partIdSlot is not null
            && delta != null
            && !HasComp<BodyPartReattachedComponent>(partEnt)
            && (!partEnt.Comp.Enabled || !mustBeDisabled) // SCM: !Enabled > (!Enabled || !mustBeDisabled)
            && damageable.TotalDamage >= severIntegrity // SCM: SeverIntegrity > GetSeverIntegrity
            && _severingDamageTypes.Any(damageType => delta.DamageDict.TryGetValue(damageType, out var value) && value > 0))
            severed = true;

        CheckBodyPart(partEnt, GetTargetBodyPart(partEnt), severed, damageable);

        // SCM: Damageable tracks damage. Enable changes and detachment dirty the part themselves.
        if (severed)
            DropPart(partEnt);
    }

    /// <summary>
    /// Gets the random body part rolling a number between 1 and 9, and returns
    /// Torso if the result is 9 or more. The higher torsoWeight is, the higher chance to return it.
    /// By default, the chance to return Torso is 50%.
    /// </summary>
    private static TargetBodyPart GetRandomPartSpread(IRobustRandom random, ushort torsoWeight = 9)
    {
        const int targetPartsAmount = 9;
        // 5 = amount of target parts except Torso
        return random.Next(1, targetPartsAmount + torsoWeight) switch
        {
            1 => TargetBodyPart.Head,
            2 => TargetBodyPart.RightArm,
            3 => TargetBodyPart.RightHand,
            4 => TargetBodyPart.LeftArm,
            5 => TargetBodyPart.LeftHand,
            6 => TargetBodyPart.RightLeg,
            7 => TargetBodyPart.RightFoot,
            8 => TargetBodyPart.LeftLeg,
            9 => TargetBodyPart.LeftFoot,
            _ => TargetBodyPart.Torso,
        };
    }

    public TargetBodyPart? GetRandomBodyPart(EntityUid uid, TargetingComponent? target = null)
    {
        if (!Resolve(uid, ref target))
            return null;

        var totalWeight = target.TargetOdds.Values.Sum();
        var randomValue = _random.NextFloat() * totalWeight;

        foreach (var (part, weight) in target.TargetOdds)
        {
            if (randomValue <= weight)
                return part;
            randomValue -= weight;
        }

        return TargetBodyPart.Torso; // Default to torso if something goes wrong
    }

    /// <summary>
    /// This should be called after body part damage was changed.
    /// </summary>
    public void CheckBodyPart(
        Entity<BodyPartComponent> partEnt,
        TargetBodyPart? targetPart,
        bool severed,
        DamageableComponent? damageable = null)
    {
        if (!Resolve(partEnt, ref damageable))
            return;

        var integrity = damageable.TotalDamage;

        // KILL the body part
        if (partEnt.Comp.Enabled && integrity >= partEnt.Comp.IntegrityThresholds[TargetIntegrity.CriticallyWounded])
        {
            var ev = new BodyPartEnableChangedEvent(false);
            RaiseLocalEvent(partEnt, ref ev);
        }

        // LIVE the body part
        if (!partEnt.Comp.Enabled && integrity <= partEnt.Comp.IntegrityThresholds[partEnt.Comp.EnableIntegrity] && !severed
            && !(TryComp<CyberneticsComponent>(partEnt, out var cybernetics) && cybernetics.Disabled)) // SCM
        {
            var ev = new BodyPartEnableChangedEvent(true);
            RaiseLocalEvent(partEnt, ref ev);
        }

        if (_queryTargeting.TryComp(partEnt.Comp.Body, out var targeting)
            && HasComp<MobStateComponent>(partEnt.Comp.Body))
        {
            // SCM-start
            var status = targeting.BodyStatus;
            if (targetPart is { } part && status.TryGetValue(part, out var previous) && previous != TargetIntegrity.Dead)
            {
                var current = GetIntegrityThreshold(partEnt.Comp, integrity.Float(), severed);
                var changed = previous != current;
                if (changed)
                    status[part] = current;

                // Groin mirrors the torso even if only the mirrored entry needs repair.
                if (part == TargetBodyPart.Torso &&
                    (!status.TryGetValue(TargetBodyPart.Groin, out var groin) || groin != current))
                {
                    status[TargetBodyPart.Groin] = current;
                    changed = true;
                }

                if (!changed)
                    return;

                var body = partEnt.Comp.Body.Value;
                Dirty(body, targeting);
                // The client redraws all parts from the same tick's replicated state.
                if (_net.IsServer && targeting.LastIntegrityNotification != _timing.CurTick)
                {
                    targeting.LastIntegrityNotification = _timing.CurTick;
                    RaiseNetworkEvent(new TargetIntegrityChangeEvent(GetNetEntity(body)), body);
                }
            }
            // SCM-end
        }
    }

    /// <summary>
    /// Gets the integrity of all body parts in the entity.
    /// </summary>
    public Dictionary<TargetBodyPart, TargetIntegrity> GetBodyPartStatus(EntityUid entityUid)
    {
        var result = new Dictionary<TargetBodyPart, TargetIntegrity>();

        if (!TryComp<BodyComponent>(entityUid, out var body))
            return result;

        foreach (var part in SharedTargetingSystem.GetValidParts())
        {
            result[part] = TargetIntegrity.Severed;
        }

        foreach (var partComponent in GetBodyChildren(entityUid, body))
        {
            var targetBodyPart = GetTargetBodyPart(partComponent.Component.PartType, partComponent.Component.Symmetry);

            if (targetBodyPart != null && TryComp<DamageableComponent>(partComponent.Id, out var damageable))
                result[targetBodyPart.Value] = GetIntegrityThreshold(partComponent.Component, damageable.TotalDamage.Float(), false);
        }

        // Hardcoded shitcode for Groin :)
        result[TargetBodyPart.Groin] = result[TargetBodyPart.Torso];

        return result;
    }

    public TargetBodyPart? GetTargetBodyPart(Entity<BodyPartComponent> part) => GetTargetBodyPart(part.Comp.PartType, part.Comp.Symmetry);
    public TargetBodyPart? GetTargetBodyPart(BodyPartComponent part) => GetTargetBodyPart(part.PartType, part.Symmetry);

    /// <summary>
    /// Converts Enums from BodyPartType to their Targeting system equivalent.
    /// </summary>
    public TargetBodyPart? GetTargetBodyPart(BodyPartType type, BodyPartSymmetry symmetry)
    {
        return (type, symmetry) switch
        {
            (BodyPartType.Head, _) => TargetBodyPart.Head,
            (BodyPartType.Torso, _) => TargetBodyPart.Torso,
            (BodyPartType.Arm, BodyPartSymmetry.Left) => TargetBodyPart.LeftArm,
            (BodyPartType.Arm, BodyPartSymmetry.Right) => TargetBodyPart.RightArm,
            (BodyPartType.Hand, BodyPartSymmetry.Left) => TargetBodyPart.LeftHand,
            (BodyPartType.Hand, BodyPartSymmetry.Right) => TargetBodyPart.RightHand,
            (BodyPartType.Leg, BodyPartSymmetry.Left) => TargetBodyPart.LeftLeg,
            (BodyPartType.Leg, BodyPartSymmetry.Right) => TargetBodyPart.RightLeg,
            (BodyPartType.Foot, BodyPartSymmetry.Left) => TargetBodyPart.LeftFoot,
            (BodyPartType.Foot, BodyPartSymmetry.Right) => TargetBodyPart.RightFoot,
            _ => null
        };
    }

    /// <summary>
    /// Converts Enums from Targeting system to their BodyPartType equivalent.
    /// </summary>
    public (BodyPartType Type, BodyPartSymmetry Symmetry) ConvertTargetBodyPart(TargetBodyPart targetPart)
    {
        return targetPart switch
        {
            TargetBodyPart.Head => (BodyPartType.Head, BodyPartSymmetry.None),
            TargetBodyPart.Torso => (BodyPartType.Torso, BodyPartSymmetry.None),
            TargetBodyPart.Groin => (BodyPartType.Torso, BodyPartSymmetry.None), // TODO: Groin is not a part type yet
            TargetBodyPart.LeftArm => (BodyPartType.Arm, BodyPartSymmetry.Left),
            TargetBodyPart.LeftHand => (BodyPartType.Hand, BodyPartSymmetry.Left),
            TargetBodyPart.RightArm => (BodyPartType.Arm, BodyPartSymmetry.Right),
            TargetBodyPart.RightHand => (BodyPartType.Hand, BodyPartSymmetry.Right),
            TargetBodyPart.LeftLeg => (BodyPartType.Leg, BodyPartSymmetry.Left),
            TargetBodyPart.LeftFoot => (BodyPartType.Foot, BodyPartSymmetry.Left),
            TargetBodyPart.RightLeg => (BodyPartType.Leg, BodyPartSymmetry.Right),
            TargetBodyPart.RightFoot => (BodyPartType.Foot, BodyPartSymmetry.Right),
            _ => (BodyPartType.Torso, BodyPartSymmetry.None)
        };

    }

    public DamageSpecifier GetHealingSpecifier(BodyPartComponent part)
    {
        var damage = new DamageSpecifier()
        {
            DamageDict = new Dictionary<string, FixedPoint2>()
            {
                { "Blunt", -part.SelfHealingAmount },
                { "Slash", -part.SelfHealingAmount },
                { "Piercing", -part.SelfHealingAmount },
                { "Heat", -part.SelfHealingAmount },
                { "Cold", -part.SelfHealingAmount },
                { "Shock", -part.SelfHealingAmount },
                { "Caustic", -part.SelfHealingAmount * 0.1}, // not much caustic healing
            }
        };

        return damage;
    }

    /// <summary>
    /// Fetches the damage multiplier for part integrity based on part types.
    /// </summary>
    /// TODO: Serialize this per body part.
    public static float GetPartDamageModifier(BodyPartType partType)
    {
        return partType switch
        {
            BodyPartType.Head => 0.5f, // 50% damage, necks are hard to cut
            BodyPartType.Torso => 1.0f, // 100% damage
            BodyPartType.Arm => 0.7f, // 70% damage
            BodyPartType.Hand => 0.7f, // 70% damage
            BodyPartType.Leg => 0.7f, // 70% damage
            BodyPartType.Foot => 0.7f, // 70% damage
            _ => 0.5f
        };
    }

    /// <summary>
    /// Fetches the TargetIntegrity equivalent of the current integrity value for the body part.
    /// </summary>
    public static TargetIntegrity GetIntegrityThreshold(BodyPartComponent component, float integrity, bool severed)
    {
        if (severed)
            return TargetIntegrity.Severed;
        else if (!component.Enabled)
            return TargetIntegrity.Disabled;

        var targetIntegrity = TargetIntegrity.Healthy;
        foreach (var threshold in component.IntegrityThresholds)
        {
            if (integrity <= threshold.Value)
                targetIntegrity = threshold.Key;
        }

        return targetIntegrity;
    }

    /// <summary>
    /// Fetches the chance to evade integrity damage for a body part.
    /// Used when the entity is not dead, laying down, or incapacitated.
    /// </summary>
    public static float GetEvadeChance(BodyPartType partType)
    {
        return partType switch
        {
            BodyPartType.Head => 0.70f,  // 70% chance to evade
            BodyPartType.Arm => 0.20f,   // 20% chance to evade
            BodyPartType.Hand => 0.20f, // 20% chance to evade
            BodyPartType.Leg => 0.20f,   // 20% chance to evade
            BodyPartType.Foot => 0.20f, // 20% chance to evade
            BodyPartType.Torso => 0f, // 0% chance to evade
            _ => 0f
        };
    }

    public bool CanEvadeDamage(EntityUid uid)
    {
        if (!TryComp<MobStateComponent>(uid, out var mobState)
            || !TryComp<StandingStateComponent>(uid, out var standingState)
            || _mobState.IsCritical(uid, mobState)
            || _mobState.IsDead(uid, mobState))
            return false;

        return true;
    }

    public bool TryEvadeDamage(EntityUid uid, float evadeChance)
    {
        if (!CanEvadeDamage(uid))
            return false;

        return _random.NextFloat() < evadeChance;
    }

}
