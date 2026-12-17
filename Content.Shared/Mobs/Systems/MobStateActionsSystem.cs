using Content.Shared.Actions;
using Content.Shared.Mobs.Components;
using Robust.Shared.Network; // LuaM
using Robust.Shared.Player; // LuaM

namespace Content.Shared.Mobs.Systems;

/// <summary>
///     Adds and removes defined actions when a mob's <see cref="MobState"/> changes.
/// </summary>
public sealed partial class MobStateActionsSystem : EntitySystem
{
    [Dependency] private SharedActionsSystem _actions = default!;
    [Dependency] private INetManager _net = default!; // LuaM

    // LuaM-start
    [Dependency] private ActionContainerSystem _containers = default!;
    private readonly Queue<EntityUid> _prepareCrit = new();
    private const int OwnersPerTick = 2;
    // LuaM-end

    /// <inheritdoc/>
    public override void Initialize()
    {
        // LuaM-start
        if (_net.IsServer)
            SubscribeLocalEvent<MobStateActionsComponent, PlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<MobStateActionsComponent, ComponentShutdown>(OnShutdown);
        // LuaM-end
        SubscribeLocalEvent<MobStateActionsComponent, MobStateChangedEvent>(OnMobStateChanged);
        SubscribeLocalEvent<MobStateComponent, ComponentInit>(OnMobStateComponentInit);
    }

    // LuaM-start
    private static bool IsStandardCritAction(string id) =>
        id is "ActionCritSuccumb" or "ActionCritFakeDeath" or "ActionCritLastWords";

    private void OnPlayerAttached(Entity<MobStateActionsComponent> ent, ref PlayerAttachedEvent args)
    {
        if (ent.Comp.Actions.ContainsKey(MobState.Critical))
            _prepareCrit.Enqueue(ent.Owner);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // Spread the first spawn across ticks. An earlier crit uses the normal synchronous path.
        for (var i = 0; i < OwnersPerTick && _prepareCrit.TryDequeue(out var uid); i++)
        {
            if (!HasComp<ActorComponent>(uid) || !HasComp<ActionsComponent>(uid) ||
                !TryComp<MobStateComponent>(uid, out var state) || state.CurrentState != MobState.Alive ||
                !TryComp<MobStateActionsComponent>(uid, out var states) ||
                !states.Actions.TryGetValue(MobState.Critical, out var ids) ||
                TerminatingOrDeleted(uid) || EntityManager.IsQueuedForDeletion(uid))
                continue;

            foreach (var id in ids)
            {
                if (!IsStandardCritAction(id) || states.InactiveCritActions?.ContainsKey(id) == true)
                    continue;

                // Only store the action. Attachment and StartDelay belong to the actual transition.
                if (_containers.AddAction(uid, id) is { } action)
                    (states.InactiveCritActions ??= new()).Add(id, action);
            }
        }
    }
    // LuaM-end

    private void OnMobStateChanged(EntityUid uid, MobStateActionsComponent component, MobStateChangedEvent args)
    {
        ComposeActions(uid, component, args.NewMobState, args.OldMobState); // LuaM
    }

    private void OnMobStateComponentInit(EntityUid uid, MobStateComponent component, ComponentInit args)
    {
        if (!TryComp<MobStateActionsComponent>(uid, out var mobStateActionsComp))
            return;

        ComposeActions(uid, mobStateActionsComp, component.CurrentState);
    }

    /// <summary>
    /// Adds or removes actions from a mob based on mobstate.
    /// </summary>
    // LuaM-start
    private void ComposeActions(EntityUid uid, MobStateActionsComponent component, MobState newMobState,
        MobState oldMobState = MobState.Invalid)
    {
        if (!TryComp<ActionsComponent>(uid, out var actions))
        {
            DeleteInactiveActions(uid, component);
            return;
        }

        // Keep only the body's own standard crit actions, and only while recovering.
        var recovering = _net.IsServer && oldMobState == MobState.Critical && newMobState == MobState.Alive;
        foreach (var act in component.GrantedActions)
        {
            if (recovering &&
                TryComp<InstantActionComponent>(act, out var data) &&
                data.AttachedEntity == uid && data.Container == uid &&
                !data.Temporary && data.Charges == null && !EntityManager.IsQueuedForDeletion(act) &&
                MetaData(act).EntityPrototype?.ID is { } id &&
                IsStandardCritAction(id) &&
                (component.InactiveCritActions ??= new()).TryAdd(id, act))
            {
                _actions.RemoveAction(uid, act, actions, data);
                continue;
            }

            Del(act);
        }
        component.GrantedActions.Clear();

        if (component.Actions.TryGetValue(newMobState, out var toGrant))
        {
            foreach (var id in toGrant)
            {
                EntityUid? act = newMobState == MobState.Critical ? TakeCritAction(uid, component, id) : null;
                if (_actions.AddAction(uid, ref act, id, uid, actions))
                    component.GrantedActions.Add(act.Value);
            }
        }

        // Death and changes to the configured set must not leave unused actions behind.
        if (newMobState != MobState.Alive)
            DeleteInactiveActions(uid, component);
    }

    private EntityUid? TakeCritAction(EntityUid uid, MobStateActionsComponent component, string id)
    {
        if (component.InactiveCritActions == null || !component.InactiveCritActions.Remove(id, out var act) ||
            !TryComp<InstantActionComponent>(act, out var data) || data.Container != uid ||
            data.AttachedEntity != null || TerminatingOrDeleted(act) || EntityManager.IsQueuedForDeletion(act))
            return null;

        var prototype = MetaData(act).EntityPrototype;
        if (prototype?.ID != id || !prototype.TryComp(out InstantActionComponent? defaults, Factory) ||
            data.Temporary || data.Charges != null || defaults.Charges != null)
        {
            Del(act);
            return null;
        }

        // AddAction dirties the component and reapplies StartDelay, including on the same tick.
        data.Enabled = defaults.Enabled;
        data.Toggled = defaults.Toggled;
        data.UseDelay = defaults.UseDelay;
        data.StartDelay = defaults.StartDelay;
        data.Cooldown = null;
        return act;
    }

    private void OnShutdown(Entity<MobStateActionsComponent> ent, ref ComponentShutdown args)
    {
        if (!TerminatingOrDeleted(ent.Owner))
            DeleteInactiveActions(ent.Owner, ent.Comp);
    }

    private void DeleteInactiveActions(EntityUid uid, MobStateActionsComponent component)
    {
        if (component.InactiveCritActions is not { Count: > 0 } inactive)
            return;

        foreach (var act in inactive.Values)
        {
            if (TryComp<InstantActionComponent>(act, out var data) && data.Container == uid && data.AttachedEntity == null)
                Del(act);
        }

        inactive.Clear();
    }
    // LuaM-end
}
