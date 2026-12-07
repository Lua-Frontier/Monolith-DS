using System.Linq;
using Content.Server.Popups;
using Content.Shared._LuaM.Abilities.Slime;
using Content.Shared.Body.Components;
using Content.Shared.Body.Organ;
using Content.Shared.Body.Part;
using Content.Shared.Body.Prototypes;
using Content.Shared.Body.Systems;
using Content.Shared.Damage;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Nutrition.Components;
using Content.Shared.Nutrition.EntitySystems;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server._LuaM.Abilities.Slime;

public sealed partial class SlimeRegenerateLimbSystem : EntitySystem
{
    private static readonly ProtoId<DamageTypePrototype> CellularDamage = "Cellular";

    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private HungerSystem _hunger = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedAudioSystem _audio = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SlimeRegenerateLimbEvent>(OnRegenerateLimb);
    }

    private void OnRegenerateLimb(SlimeRegenerateLimbEvent args)
    {
        var uid = args.Performer;
        if (!TryComp<BodyComponent>(uid, out var body)
            || body.Prototype is not { } bodyPrototypeId
            || !_prototypes.TryIndex(bodyPrototypeId, out BodyPrototype? prototype)
            || _body.GetRootPartOrNull(uid, body) is not { } root)
            return;

        var missingTargets = FindMissingTargets(prototype, root.Entity);
        if (missingTargets.Count == 0)
        {
            _popup.PopupEntity(Loc.GetString("slime-regenerate-no-missing-parts"), uid, uid);
            args.Handled = true;
            return;
        }

        var missing = _random.Pick(missingTargets);
        var coordinates = Transform(missing.Parent).Coordinates;
        var regrownUid = Spawn(missing.Prototype, coordinates);

        if (missing.PartSlot is { } partSlot)
        {
            if (!TryComp<BodyPartComponent>(regrownUid, out var part)
                || !_body.AttachPart(missing.Parent, partSlot, regrownUid, missing.ParentPart, part))
            {
                QueueDel(regrownUid);
                return;
            }

            // A completely missing arm or leg also loses its child hand or foot.
            RestoreMissingDescendants(prototype, missing.SlotId, regrownUid, part);
        }
        else
        {
            if (!TryComp<OrganComponent>(regrownUid, out var organ)
                || !_body.InsertOrgan(missing.Parent, regrownUid, missing.SlotId, missing.ParentPart, organ))
            {
                QueueDel(regrownUid);
                return;
            }
        }

        // Regrowth empties the slime's hunger meter and causes cellular damage.
        if (TryComp<HungerComponent>(uid, out var hunger))
            _hunger.SetHunger(uid, 0, hunger);

        _damageable.TryChangeDamage(uid,
            new DamageSpecifier(_prototypes.Index(CellularDamage), 15),
            ignoreResistances: true,
            interruptsDoAfters: false);

        _audio.PlayPvs(new SoundCollectionSpecifier("OrganInteraction"), uid);
        _popup.PopupEntity(Loc.GetString("slime-regenerate-part-user"), uid, uid);
        _popup.PopupEntity(Loc.GetString("slime-regenerate-part-others", ("entity", uid)),
            uid, Filter.PvsExcept(uid), true);
        args.Handled = true;
    }

    private List<MissingGrowthTarget> FindMissingTargets(BodyPrototype prototype, EntityUid root)
    {
        var result = new List<MissingGrowthTarget>();
        var visited = new HashSet<string> { prototype.Root };
        var pending = new Queue<(string Slot, EntityUid Part)>();
        pending.Enqueue((prototype.Root, root));

        while (pending.TryDequeue(out var current))
        {
            if (!prototype.Slots.TryGetValue(current.Slot, out var parentSlot)
                || !TryComp<BodyPartComponent>(current.Part, out var parentPart))
                continue;

            foreach (var childSlotId in parentSlot.Connections)
            {
                if (!visited.Add(childSlotId)
                    || !prototype.Slots.TryGetValue(childSlotId, out var childSlot)
                    || childSlot.Part is not { } partPrototype
                    || !parentPart.Children.TryGetValue(childSlotId, out var bodyPartSlot)
                    || !_containers.TryGetContainer(current.Part,
                        SharedBodySystem.GetPartSlotContainerId(childSlotId), out var container))
                    continue;

                var occupant = container.ContainedEntities.FirstOrDefault();
                if (occupant.Valid)
                {
                    // Any existing prosthesis or other body part occupies the slot.
                    if (TryComp<BodyPartComponent>(occupant, out _))
                        pending.Enqueue((childSlotId, occupant));

                    continue;
                }

                result.Add(new MissingGrowthTarget(current.Part, parentPart, childSlotId,
                    partPrototype, bodyPartSlot));
            }

            foreach (var (organSlotId, organPrototype) in parentSlot.Organs)
            {
                if (!parentPart.Organs.ContainsKey(organSlotId)
                    || !_containers.TryGetContainer(current.Part,
                        SharedBodySystem.GetOrganContainerId(organSlotId), out var organContainer)
                    || organContainer.ContainedEntities.Count > 0)
                    continue;

                result.Add(new MissingGrowthTarget(current.Part, parentPart, organSlotId,
                    organPrototype, null));
            }
        }

        return result;
    }

    private void RestoreMissingDescendants(
        BodyPrototype prototype,
        string parentSlotId,
        EntityUid parentUid,
        BodyPartComponent parentPart)
    {
        if (!prototype.Slots.TryGetValue(parentSlotId, out var parentSlot))
            return;

        RestoreMissingOrgans(parentSlot, parentUid, parentPart);

        foreach (var childSlotId in parentSlot.Connections)
        {
            if (!prototype.Slots.TryGetValue(childSlotId, out var childSlot)
                || childSlot.Part is not { } partPrototype
                || !parentPart.Children.TryGetValue(childSlotId, out var bodyPartSlot)
                || !_containers.TryGetContainer(parentUid,
                    SharedBodySystem.GetPartSlotContainerId(childSlotId), out var container))
                continue;

            var occupant = container.ContainedEntities.FirstOrDefault();
            if (occupant.Valid)
            {
                // Preserve installed parts, but continue through an existing body part.
                if (TryComp<BodyPartComponent>(occupant, out var existingPart))
                    RestoreMissingDescendants(prototype, childSlotId, occupant, existingPart);

                continue;
            }

            var newPartUid = Spawn(partPrototype, Transform(parentUid).Coordinates);
            if (!TryComp<BodyPartComponent>(newPartUid, out var newPart)
                || !_body.AttachPart(parentUid, bodyPartSlot, newPartUid, parentPart, newPart))
            {
                QueueDel(newPartUid);
                continue;
            }

            RestoreMissingDescendants(prototype, childSlotId, newPartUid, newPart);
        }
    }

    private void RestoreMissingOrgans(
        BodyPrototypeSlot parentSlot,
        EntityUid parentUid,
        BodyPartComponent parentPart)
    {
        foreach (var (organSlotId, organPrototype) in parentSlot.Organs)
        {
            if (!parentPart.Organs.ContainsKey(organSlotId)
                || !_containers.TryGetContainer(parentUid,
                    SharedBodySystem.GetOrganContainerId(organSlotId), out var container)
                || container.ContainedEntities.Count > 0)
                continue;

            var organUid = Spawn(organPrototype, Transform(parentUid).Coordinates);
            if (!TryComp<OrganComponent>(organUid, out var organ)
                || !_body.InsertOrgan(parentUid, organUid, organSlotId, parentPart, organ))
                QueueDel(organUid);
        }
    }

    private readonly record struct MissingGrowthTarget(
        EntityUid Parent,
        BodyPartComponent ParentPart,
        string SlotId,
        EntProtoId Prototype,
        BodyPartSlot? PartSlot);
}
