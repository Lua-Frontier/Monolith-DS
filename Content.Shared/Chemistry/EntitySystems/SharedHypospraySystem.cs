// SCM-start
using System.Diagnostics.CodeAnalysis;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.DoAfter;
// SCM-end
using Content.Shared.Chemistry.Components;
using Content.Shared.Timing;
using Content.Shared.Verbs;
using Content.Shared.Popups;
using Robust.Shared.Player;
using Content.Shared.Administration.Logs;

namespace Content.Shared.Chemistry.EntitySystems;

public abstract partial class SharedHypospraySystem : EntitySystem
{
    // SCM-start
    [Dependency] private ItemSlotsSystem _slots = default!;
    [Dependency] protected SharedDoAfterSystem _doAfter = default!;
    // SCM-end
    [Dependency] protected UseDelaySystem _useDelay = default!;
    [Dependency] protected SharedPopupSystem _popup = default!;
    [Dependency] protected SharedSolutionContainerSystem _solutionContainers = default!;
    [Dependency] protected ISharedAdminLogManager _adminLogger = default!;
    [Dependency] protected ReactiveSystem _reactiveSystem = default!;
    
    public override void Initialize()
    {
        SubscribeLocalEvent<HyposprayComponent, GetVerbsEvent<AlternativeVerb>>(AddToggleModeVerb);
    }

    // SCM-start
    public bool TryGetSolution(Entity<HyposprayComponent> entity,
        [NotNullWhen(true)] out Entity<SolutionComponent>? soln,
        [NotNullWhen(true)] out Solution? solution)
    {
        if (entity.Comp.VialSlot is not { } slot)
            return _solutionContainers.TryGetSolution(entity.Owner, entity.Comp.SolutionName, out soln, out solution);

        soln = null;
        solution = null;
        return _slots.GetItemOrNull(entity, slot) is { } vial &&
               _solutionContainers.TryGetFitsInDispenser(vial, out soln, out solution);
    }

    protected void CancelInjection(HyposprayComponent component)
    {
        if (_doAfter.IsRunning(component.ActiveInjection))
            _doAfter.Cancel(component.ActiveInjection);

        component.ActiveInjection = null;
    }

    private void AddDoseVerbs(Entity<HyposprayComponent> entity, ref GetVerbsEvent<AlternativeVerb> args)
    {
        if (entity.Comp.TransferAmounts is not { } amounts)
            return;

        var user = args.User;
        var priority = 0;
        foreach (var amount in amounts)
        {
            args.Verbs.Add(new AlternativeVerb
            {
                Text = Loc.GetString("comp-solution-transfer-verb-amount", ("amount", amount)),
                Category = VerbCategory.SetTransferAmount,
                Priority = priority--,
                Act = () =>
                {
                    if (entity.Comp.TransferAmount != amount)
                    {
                        CancelInjection(entity.Comp);
                        entity.Comp.TransferAmount = amount;
                        Dirty(entity);
                    }

                    _popup.PopupClient(Loc.GetString("comp-solution-transfer-set-amount", ("amount", amount)), entity, user);
                }
            });
        }
    }
    // SCM-end

    // <summary>
    // Uses the OnlyMobs field as a check to implement the ability
    // to draw from jugs and containers with the hypospray
    // Toggleable to allow people to inject containers if they prefer it over drawing
    // </summary>
    private void AddToggleModeVerb(Entity<HyposprayComponent> entity, ref GetVerbsEvent<AlternativeVerb> args)
    {
        // SCM-start
        if (!args.CanAccess || !args.CanInteract || args.Hands == null)
            return;

        AddDoseVerbs(entity, ref args);
        if (entity.Comp.InjectOnly)
            return;
        // SCM-end

        var (_, component) = entity;
        var user = args.User;
        var verb = new AlternativeVerb
        {
            Text = Loc.GetString("hypospray-verb-mode-label"),
            Act = () =>
            {
                ToggleMode(entity, user);
            }
        };
        args.Verbs.Add(verb);
    }

    private void ToggleMode(Entity<HyposprayComponent> entity, EntityUid user)
    {
        SetMode(entity, !entity.Comp.OnlyAffectsMobs);
        string msg = entity.Comp.OnlyAffectsMobs ? "hypospray-verb-mode-inject-mobs-only" : "hypospray-verb-mode-inject-all";
        _popup.PopupClient(Loc.GetString(msg), entity, user);
    }

    public void SetMode(Entity<HyposprayComponent> entity, bool onlyAffectsMobs)
    {
        if (entity.Comp.OnlyAffectsMobs == onlyAffectsMobs)
            return;

        entity.Comp.OnlyAffectsMobs = onlyAffectsMobs;
        Dirty(entity);
    }
}
