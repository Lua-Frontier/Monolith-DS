using Content.Server.NPC;
using Content.Server.NPC.HTN;
using Content.Server.NPC.HTN.PrimitiveTasks;
using Content.Server.Power.Components;
using Content.Server.Power.EntitySystems;
using Content.Shared.Construction.Components;
using Robust.Shared.Map;
using System.Threading;
using System.Threading.Tasks;

namespace Content.Server._Mono.NPC.HTN.Operators;

/// <summary>
/// Makes guns of parent shuttle fire at specified target key. Hands the targeting off to ShipTargetingSystem.
/// </summary>
public sealed partial class ShipFireGunsOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    private PowerReceiverSystem _power = default!;
    private ShipTargetingSystem _targeting = default!;

    /// <summary>
    /// When to shut the task down.
    /// </summary>
    [DataField]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished;

    /// <summary>
    /// When this operator finishes, should we remove the target key?
    /// </summary>
    [DataField]
    public bool RemoveKeyOnFinish = true;

    /// <summary>
    /// Target EntityCoordinates to shoot at.
    /// </summary>
    [DataField]
    public string TargetKey = "ShipTargetCoordinates";

    /// <summary>
    /// How good to lead the target.
    /// </summary>
    [DataField]
    public float LeadingAccuracy = 1f;

    /// <summary>
    /// Whether to require us to be anchored.
    /// Here because HTN does not allow us to continuously check a condition by itself.
    /// Ignored if we're not anchorable.
    /// </summary>
    [DataField]
    public bool RequireAnchored = true;

    /// <summary>
    /// Whether to require us to be powered, if we have ApcPowerReceiver.
    /// </summary>
    [DataField]
    public bool RequirePowered = true;

    private const string TargetingCancelToken = "ShipTargetingCancelToken";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _power = sysManager.GetEntitySystem<PowerReceiverSystem>();
        _targeting = sysManager.GetEntitySystem<ShipTargetingSystem>();
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, _entManager)
            || !targetCoordinates.IsValid(_entManager)) // SCM
        {
            return (false, null);
        }

        return (true, new Dictionary<string, object>()
        {
            {NPCBlackboard.OwnerCoordinates, targetCoordinates}
        });
    }

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        // Need to remove the planning value for execution.
        blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        // SCM-start
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, _entManager)
            || !targetCoordinates.IsValid(_entManager))
            return;
        // SCM-end
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        var comp = _targeting.Target(uid, targetCoordinates);

        if (comp == null)
            return;

        comp.LeadingAccuracy = LeadingAccuracy;
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var target, _entManager)
            || !target.IsValid(_entManager) // SCM
            || !_entManager.TryGetComponent<TransformComponent>(owner, out var xform)
            // also fail if we're anchorable but are unanchored and require to be anchored
            || RequireAnchored
                && _entManager.TryGetComponent<AnchorableComponent>(owner, out var anchorable) && !xform.Anchored
            || RequirePowered
                && _entManager.TryGetComponent<ApcPowerReceiverComponent>(owner, out var receiver) && !_power.IsPowered(owner, receiver)
        )
            return HTNOperatorStatus.Failed;

        // SCM-start: only a change to this pilot's target should restart the movement plan.
        if (_entManager.TryGetComponent<ShipTargetingComponent>(owner, out var targeting) && targeting.Target != target)
            return HTNOperatorStatus.Finished;
        if (targeting == null)
        {
            if (_targeting.Target(owner, target) is not { } restored)
                return HTNOperatorStatus.Failed;
            restored.LeadingAccuracy = LeadingAccuracy;
        }
        // SCM-end

        if (ShutdownState == HTNPlanState.PlanFinished)
            return HTNOperatorStatus.Finished;

        return HTNOperatorStatus.Continuing;
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        // Cleanup the blackboard and remove steering.
        if (blackboard.TryGetValue<CancellationTokenSource>(TargetingCancelToken, out var cancelToken, _entManager))
        {
            cancelToken.Cancel();
            blackboard.Remove<CancellationTokenSource>(TargetingCancelToken);
        }

        if (RemoveKeyOnFinish)
            blackboard.Remove<EntityCoordinates>(TargetKey);

        _targeting.Stop(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner));
    }

    public override void PlanShutdown(NPCBlackboard blackboard)
    {
        base.PlanShutdown(blackboard);

        ConditionalShutdown(blackboard);
    }
}
