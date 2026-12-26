using System.Linq; // SCM: inspect the body prototype's organ slots.
using Content.Shared.Body.Events;
using Content.Server.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared._Shitmed.Body.Organ;
using Content.Server._Shitmed.DelayedDeath;
// SCM-start: Only bodies whose prototype defines a heart require one.
using Content.Shared.Body.Components;
using Content.Shared.Body.Prototypes;
using Robust.Shared.Prototypes;
// SCM-end

namespace Content.Server._Shitmed.Body.Organ;

public sealed partial class HeartSystem : EntitySystem
{
    [Dependency] private SharedBodySystem _bodySystem = default!;
    // SCM-start: Only bodies whose prototype defines a heart require one.
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    // SCM-end
    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<HeartComponent, OrganAddedToBodyEvent>(HandleAddition);
        SubscribeLocalEvent<HeartComponent, OrganRemovedFromBodyEvent>(HandleRemoval);
    }

    private void HandleRemoval(EntityUid uid, HeartComponent _, ref OrganRemovedFromBodyEvent args)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(args.OldBody))
            return;

        // SCM-start: A heart added to a species without a heart slot is not vital to it.
        if (!RequiresHeart(args.OldBody))
            return;
        // SCM-end

        // TODO: Add some form of very violent bleeding effect.
        EnsureComp<DelayedDeathComponent>(args.OldBody);
    }

    private void HandleAddition(EntityUid uid, HeartComponent _, ref OrganAddedToBodyEvent args)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(args.Body))
            return;

        // SCM-start: Ignore non-native hearts on species that do not need one.
        if (!RequiresHeart(args.Body))
            return;
        // SCM-end

        if (_bodySystem.TryGetBodyOrganEntityComps<BrainComponent>(args.Body, out var _))
            RemComp<DelayedDeathComponent>(args.Body);
    }

    // SCM-start: Determine vital heart requirement from the body's actual template.
    private bool RequiresHeart(EntityUid bodyUid)
    {
        if (!TryComp<BodyComponent>(bodyUid, out var body)
            || body.Prototype is not { } bodyPrototypeId
            || !_prototypeManager.TryIndex(bodyPrototypeId, out BodyPrototype? prototype))
            return true;

        return prototype.Slots.Values.Any(slot => slot.Organs.ContainsKey("heart"));
    }
    // SCM-end
    // Shitmed-End
}
