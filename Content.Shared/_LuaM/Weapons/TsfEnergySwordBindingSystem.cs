using Content.Shared.Actions;
using Content.Shared._Mono.Company;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.ItemRecall;
using Content.Shared.Mind.Components;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Weapons;

[Serializable, NetSerializable]
public sealed partial class BindTsfEnergySwordDoAfterEvent : SimpleDoAfterEvent;

public sealed partial class TsfEnergySwordBindingSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private ActionContainerSystem _actionContainer = default!;
    [Dependency] private CompanyAccessReaderSystem _companyAccess = default!;
    [Dependency] private SharedItemRecallSystem _itemRecall = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<CompanyAccessReaderComponent, GetVerbsEvent<InteractionVerb>>(OnGetVerbs);
        SubscribeLocalEvent<CompanyAccessReaderComponent, BindTsfEnergySwordDoAfterEvent>(OnBindDoAfter);
    }

    private void OnGetVerbs(Entity<CompanyAccessReaderComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        if (!IsUpgradeableSword(ent.Owner) || !_hands.IsHolding(args.User, ent.Owner, out _) ||
            !_companyAccess.HasCompanyAccess(args.User, ent.Comp))
            return;

        var verb = new InteractionVerb
        {
            Text = Loc.GetString(HasComp<RecallMarkerComponent>(ent.Owner)
                ? "tsf-double-sword-bind-already-bound"
                : "tsf-double-sword-bind-verb"),
            Message = Loc.GetString(HasComp<RecallMarkerComponent>(ent.Owner)
                ? "tsf-double-sword-bind-already-bound"
                : "tsf-double-sword-bind-description"),
            Disabled = HasComp<RecallMarkerComponent>(ent.Owner),
        };

        if (!verb.Disabled)
        {
            var user = args.User;
            verb.Act = () => StartBinding(ent, user);
        }

        args.Verbs.Add(verb);
    }

    private void StartBinding(Entity<CompanyAccessReaderComponent> sword, EntityUid user)
    {
        if (!IsUpgradeableSword(sword.Owner) || HasComp<RecallMarkerComponent>(sword.Owner) ||
            !_hands.IsHolding(user, sword.Owner, out _) || !_companyAccess.HasCompanyAccess(user, sword.Comp))
            return;

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, TimeSpan.FromSeconds(3),
            new BindTsfEnergySwordDoAfterEvent(), sword.Owner, target: sword.Owner, used: sword.Owner)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        });
    }

    private void OnBindDoAfter(Entity<CompanyAccessReaderComponent> sword, ref BindTsfEnergySwordDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled)
            return;

        args.Handled = true;
        if (!_net.IsServer)
            return;

        if (!IsUpgradeableSword(sword.Owner) || HasComp<RecallMarkerComponent>(sword.Owner) ||
            !_hands.IsHolding(args.User, sword.Owner, out _) || !_companyAccess.HasCompanyAccess(args.User, sword.Comp))
        {
            _popup.PopupEntity(Loc.GetString("tsf-double-sword-bind-failed"), args.User, args.User);
            return;
        }

        if (!TryComp<MindContainerComponent>(args.User, out var mindContainer) || mindContainer.Mind is not { } mind ||
            _actionContainer.AddAction(mind, "ActionItemRecall") is not { } action ||
            !TryComp<ItemRecallComponent>(action, out var recall))
        {
            _popup.PopupEntity(Loc.GetString("tsf-double-sword-bind-failed"), args.User, args.User);
            return;
        }

        if (!_itemRecall.TryMarkItem((action, recall), sword.Owner, removeActionOnMarkedItemShutdown: true))
        {
            _actionContainer.RemoveAction(action);
            _popup.PopupEntity(Loc.GetString("tsf-double-sword-bind-failed"), args.User, args.User);
            return;
        }

        _popup.PopupEntity(Loc.GetString("tsf-double-sword-bind-success"), args.User, args.User);
    }

    private bool IsUpgradeableSword(EntityUid uid)
    {
        var prototype = MetaData(uid).EntityPrototype?.ID;
        return prototype is "EnergySwordNfsdDoubleReinforced" or "EnergySwordNfsdDoubleAwakened";
    }
}
