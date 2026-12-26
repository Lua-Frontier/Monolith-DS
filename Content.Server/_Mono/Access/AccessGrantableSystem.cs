using Content.Server.Popups;
using Content.Shared.Access.Components;
using Content.Shared.Access.Systems; // SCM
using Content.Shared.Interaction;

namespace Content.Server._Mono.Access;

public sealed partial class AccessGrantableSystem : EntitySystem
{
    [Dependency] private PopupSystem _popupSystem = default!;
    [Dependency] private SharedAccessSystem _access = default!; // SCM

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<AccessGrantableComponent, AfterInteractUsingEvent>(OnAfterInteractUsing);
    }

    private void OnAfterInteractUsing(Entity<AccessGrantableComponent> ent, ref AfterInteractUsingEvent args)
    {
        if (args.Target != ent || !args.CanReach || !HasComp<IdCardComponent>(args.Used))
            return;

        if (!TryComp<AccessComponent>(ent, out var ourAccess) || !TryComp<AccessComponent>(args.Used, out var cardAccess))
            return;

        var beforeLength = ourAccess.Tags.Count;
        _access.TryAddTags(ent, cardAccess.Tags, ourAccess); // SCM
        var addedLength = ourAccess.Tags.Count - beforeLength;

        if (addedLength == 0)
        {
            _popupSystem.PopupEntity(Loc.GetString("agent-id-no-new", ("card", args.Used)), ent);
            return;
        }

        if (addedLength == 1)
        {
            _popupSystem.PopupEntity(Loc.GetString("agent-id-new-1", ("card", args.Used)), ent);
            return;
        }

        _popupSystem.PopupEntity(Loc.GetString("agent-id-new", ("number", addedLength), ("card", args.Used)), ent);
    }
}
