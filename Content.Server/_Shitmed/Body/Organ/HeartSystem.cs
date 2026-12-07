using System.Linq; // LuaM: inspect the body prototype's organ slots.
using Content.Shared.Body.Events;
using Content.Server.Body.Components;
using Content.Shared.Body.Systems;
using Content.Shared._Shitmed.Body.Organ;
using Content.Server._Shitmed.DelayedDeath;
// LuaM-start: Only bodies whose prototype defines a heart require one.
using Content.Shared.Body.Components;
using Content.Shared.Body.Prototypes;
using Robust.Shared.Prototypes;
// LuaM-end

namespace Content.Server._Shitmed.Body.Organ;

public sealed partial class HeartSystem : EntitySystem
{
    [Dependency] private SharedBodySystem _bodySystem = default!;
    // LuaM-start: Only bodies whose prototype defines a heart require one.
    [Dependency] private IPrototypeManager _prototypeManager = default!;
    // LuaM-end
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

        // LuaM-start: A heart added to a species without a heart slot is not vital to it.
        if (!RequiresHeart(args.OldBody))
            return;
        // LuaM-end

        // TODO: Add some form of very violent bleeding effect.
        EnsureComp<DelayedDeathComponent>(args.OldBody);
    }

    private void HandleAddition(EntityUid uid, HeartComponent _, ref OrganAddedToBodyEvent args)
    {
        if (TerminatingOrDeleted(uid) || TerminatingOrDeleted(args.Body))
            return;

        // LuaM-start: Ignore non-native hearts on species that do not need one.
        if (!RequiresHeart(args.Body))
            return;
        // LuaM-end

        if (_bodySystem.TryGetBodyOrganEntityComps<BrainComponent>(args.Body, out var _))
            RemComp<DelayedDeathComponent>(args.Body);
    }

    // LuaM-start: Determine vital heart requirement from the body's actual template.
    private bool RequiresHeart(EntityUid bodyUid)
    {
        if (!TryComp<BodyComponent>(bodyUid, out var body)
            || body.Prototype is not { } bodyPrototypeId
            || !_prototypeManager.TryIndex(bodyPrototypeId, out BodyPrototype? prototype))
            return true;

        return prototype.Slots.Values.Any(slot => slot.Organs.ContainsKey("heart"));
    }
    // LuaM-end
    // Shitmed-End
}
