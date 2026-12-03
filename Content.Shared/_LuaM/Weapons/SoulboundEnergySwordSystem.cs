using Content.Shared.Actions;
using Content.Shared._Mono.Company;
using Content.Shared.DoAfter;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Mind.Components;
using Content.Shared.Popups;
using Content.Shared.Verbs;
using Robust.Shared.GameStates;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Weapons;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class SoulboundEnergySwordComponent : Component
{
    [DataField, AutoNetworkedField]
    public EntityUid? BoundMind;

    [DataField, AutoNetworkedField]
    public EntityUid? SummonActionEntity;

    [DataField]
    public string SummonAction = "ActionSummonSoulboundEnergySword";
}

public sealed partial class SummonSoulboundEnergySwordEvent : InstantActionEvent;

[Serializable, NetSerializable]
public sealed partial class BindSoulboundEnergySwordDoAfterEvent : SimpleDoAfterEvent;

public sealed partial class SoulboundEnergySwordSystem : EntitySystem
{
    [Dependency] private ActionContainerSystem _actionContainer = default!;
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private ISharedPlayerManager _player = default!;
    [Dependency] private SharedPvsOverrideSystem _pvs = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SoulboundEnergySwordComponent, GetVerbsEvent<InteractionVerb>>(OnGetBindVerb);
        SubscribeLocalEvent<SoulboundEnergySwordComponent, BindSoulboundEnergySwordDoAfterEvent>(OnBindSoul);
        SubscribeLocalEvent<SoulboundEnergySwordComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<InstantActionComponent, SummonSoulboundEnergySwordEvent>(OnSummonSword);
    }

    private void OnGetBindVerb(Entity<SoulboundEnergySwordComponent> ent, ref GetVerbsEvent<InteractionVerb> args)
    {
        if ((!args.CanAccess && !_hands.IsHolding(args.User, ent.Owner, out _)) || !IsTsf(args.User))
            return;

        if (ent.Comp.BoundMind != null)
        {
            args.Verbs.Add(new InteractionVerb
            {
                Text = Loc.GetString("soulbound-energy-sword-bind-verb"),
                Message = Loc.GetString("soulbound-energy-sword-already-bound"),
                Disabled = true,
            });
            return;
        }

        var user = args.User;
        args.Verbs.Add(new InteractionVerb
        {
            Text = Loc.GetString("soulbound-energy-sword-bind-verb"),
            Message = Loc.GetString("soulbound-energy-sword-bind-verb-description"),
            Act = () => StartBinding(ent, user),
        });
    }

    private void StartBinding(Entity<SoulboundEnergySwordComponent> ent, EntityUid user)
    {
        if (ent.Comp.BoundMind != null || !IsTsf(user))
            return;

        _doAfter.TryStartDoAfter(new DoAfterArgs(
            EntityManager,
            user,
            TimeSpan.FromSeconds(3),
            new BindSoulboundEnergySwordDoAfterEvent(),
            ent,
            target: ent,
            used: ent)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        });
    }

    private void OnBindSoul(Entity<SoulboundEnergySwordComponent> ent, ref BindSoulboundEnergySwordDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled)
            return;

        args.Handled = true;

        if (!_net.IsServer)
            return;

        if (!IsTsf(args.User))
        {
            _popup.PopupClient(Loc.GetString("company-tsf-access-denied"), args.User, args.User);
            return;
        }

        if (ent.Comp.BoundMind != null)
        {
            _popup.PopupClient(Loc.GetString("soulbound-energy-sword-already-bound"), args.User, args.User);
            return;
        }

        if (SoulOf(args.User) is not { } mind)
        {
            _popup.PopupClient(Loc.GetString("soulbound-energy-sword-link-failed"), args.User, args.User);
            return;
        }

        var summonAction = _actionContainer.AddAction(mind, ent.Comp.SummonAction);
        if (summonAction == null)
        {
            _popup.PopupClient(Loc.GetString("soulbound-energy-sword-link-failed"), args.User, args.User);
            return;
        }

        ent.Comp.BoundMind = mind;
        ent.Comp.SummonActionEntity = summonAction;

        Dirty(ent);

        _popup.PopupClient(Loc.GetString("soulbound-energy-sword-linked"), args.User, args.User);
    }

    private void OnSummonSword(Entity<InstantActionComponent> ent, ref SummonSoulboundEnergySwordEvent args)
    {
        args.Handled = true;

        if (!_net.IsServer)
            return;

        var query = EntityQueryEnumerator<SoulboundEnergySwordComponent>();
        while (query.MoveNext(out var sword, out var component))
        {
            if (component.BoundMind != SoulOf(args.Performer) || component.SummonActionEntity != ent.Owner)
                continue;

            if (_hands.IsHolding(args.Performer, sword, out _))
            {
                _popup.PopupClient(Loc.GetString("soulbound-energy-sword-already-held"), args.Performer, args.Performer);
                return;
            }

            _player.TryGetSessionByEntity(args.Performer, out var session);
            if (session != null)
                _pvs.AddSessionOverride(sword, session);

            var summoned = _hands.TryForcePickupAnyHand(args.Performer, sword);

            if (session != null)
                _pvs.RemoveSessionOverride(sword, session);

            var message = summoned
                ? "soulbound-energy-sword-summoned"
                : "soulbound-energy-sword-summon-failed";
            _popup.PopupClient(Loc.GetString(message), args.Performer, args.Performer);
            return;
        }

        _popup.PopupClient(Loc.GetString("soulbound-energy-sword-summon-failed"), args.Performer, args.Performer);
    }

    private void OnShutdown(Entity<SoulboundEnergySwordComponent> ent, ref ComponentShutdown args)
    {
        if (!_net.IsServer)
            return;

        if (ent.Comp.SummonActionEntity is { } summonAction)
            _actionContainer.RemoveAction(summonAction);
    }

    private bool IsTsf(EntityUid user)
    {
        return TryComp<CompanyComponent>(user, out var company)
               && (company.CompanyName == "TSF"
                   || company.CompanyName == "TSFCivilian"
                   || company.CompanyName == "TSFHighComm");
    }

    private EntityUid? SoulOf(EntityUid user)
    {
        return TryComp<MindContainerComponent>(user, out var mindContainer) ? mindContainer.Mind : null;
    }
}
