using System.Threading;
using System.Threading.Tasks;
using Content.Server.NPC.Components;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared.CCVar;
using Robust.Shared.Configuration;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;

namespace Content.Server.NPC.HTN.PrimitiveTasks.Operators;

/// <summary>
/// Moves an NPC to the specified target key. Hands the actual steering off to NPCSystem.Steering
/// </summary>
public sealed partial class MoveToOperator : HTNOperator, IHtnConditionalShutdown
{
    [Dependency] private IEntityManager _entManager = default!;
    private NPCSteeringSystem _steering = default!;
    private PathfindingSystem _pathfind = default!;
    private SharedTransformSystem _transform = default!;
    private IConfigurationManager _cfg = default!;

    private bool _doNearbyPlayerCheck;

    /// <summary>
    /// When to shut the task down.
    /// </summary>
    [DataField("shutdownState")]
    public HTNPlanState ShutdownState { get; private set; } = HTNPlanState.TaskFinished;

    /// <summary>
    /// Should we assume the MovementTarget is reachable during planning or should we pathfind to it?
    /// </summary>
    [DataField("pathfindInPlanning")]
    public bool PathfindInPlanning = true;

    /// <summary>
    /// When we're finished moving to the target should we remove its key?
    /// </summary>
    [DataField("removeKeyOnFinish")]
    public bool RemoveKeyOnFinish = true;

    /// <summary>
    /// Target Coordinates to move to. This gets removed after execution.
    /// </summary>
    [DataField("targetKey")]
    public string TargetKey = "TargetCoordinates";

    /// <summary>
    /// Where the pathfinding result will be stored (if applicable). This gets removed after execution.
    /// </summary>
    [DataField("pathfindKey")]
    public string PathfindKey = NPCBlackboard.PathfindKey;

    /// <summary>
    /// How close we need to get before considering movement finished.
    /// </summary>
    [DataField("rangeKey")]
    public string RangeKey = "MovementRange";

    /// <summary>
    /// Do we only need to move into line of sight.
    /// </summary>
    [DataField("stopOnLineOfSight")]
    public bool StopOnLineOfSight;

    // <Monolith> - early port of wizden#38846
    /// <summary>
    /// Velocity below which we count as successfully braked.
    /// Don't care about velocity if null.
    /// </summary>
    [DataField]
    public float? BrakeMaxVelocity = 0.03f;

    /// <summary>
    /// If either we or the target are offgrid, gets assigned to make us just move directly to target without pathfinding.
    /// </summary>
    [DataField]
    public string DirectMoveTargetKey = "DirectMoveTarget";
    // </Monolith>

    private const string MovementCancelToken = "MovementCancelToken";

    public override void Initialize(IEntitySystemManager sysManager)
    {
        base.Initialize(sysManager);
        _pathfind = sysManager.GetEntitySystem<PathfindingSystem>();
        _steering = sysManager.GetEntitySystem<NPCSteeringSystem>();
        _transform = sysManager.GetEntitySystem<SharedTransformSystem>();
        _cfg = IoCManager.Resolve<IConfigurationManager>();

        _cfg.OnValueChanged(CCVars.NPCMovementCheckPlayerDistances, UpdateDoNearbyPlayerCheck, true);
    }

    private void UpdateDoNearbyPlayerCheck(bool newValue)
    {
        _doNearbyPlayerCheck = newValue;
    }

    public override async Task<(bool Valid, Dictionary<string, object>? Effects)> Plan(NPCBlackboard blackboard,
        CancellationToken cancelToken)
    {
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, _entManager))
        {
            return (false, null);
        }

        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<TransformComponent>(owner, out var xform) ||
            !_entManager.TryGetComponent<PhysicsComponent>(owner, out var body))
            return (false, null);

        // SCM-start
        if (xform.MapUid == null || xform.MapUid != _transform.GetMap(targetCoordinates))
            return (false, null);

        var ownerGrid = xform.GridUid;
        var targetGrid = _transform.GetGrid(targetCoordinates);
        var doDirectMove = ownerGrid == null || targetGrid == null;
        // SCM-end

        var range = blackboard.GetValueOrDefault<float>(RangeKey, _entManager);

        if (_doNearbyPlayerCheck) // don't do the check at all if it's false, save More performance
        {
            var pos = _transform.GetWorldPosition(owner);
            var nearest = _steering.GetNearestPlayerEntity(pos);

            if (nearest is { Distance: > 2000f })
                return (false, null);
        }

        if (xform.Coordinates.TryDistance(_entManager, targetCoordinates, out var distance)
            && distance <= range)
        {
            // In range
            return (true, new Dictionary<string, object>()
            {
                {NPCBlackboard.OwnerCoordinates, blackboard.GetValueOrDefault<EntityCoordinates>(NPCBlackboard.OwnerCoordinates, _entManager)}
            });
        }

        if (!PathfindInPlanning)
        {
            return (true, new Dictionary<string, object>()
            {
                {NPCBlackboard.OwnerCoordinates, targetCoordinates}
            });
        }

        // SCM-start
        // Only docking portals connect navigation meshes. Avoid searching the entire ship without an exit.
        if (ownerGrid is { } from && targetGrid is { } to && from != to &&
            (!_pathfind.HasPortals(from) || !_pathfind.HasPortals(to)))
            return (false, null);

        if (!doDirectMove
            && _entManager.TryGetComponent<NPCSteeringComponent>(owner, out var currentSteering)
            && !currentSteering.DirectMove
            && currentSteering.Status == SteeringStatus.Moving
            && currentSteering.CurrentPath.Count > 0
            && currentSteering.Coordinates.Equals(targetCoordinates))
        {
            return (true, new Dictionary<string, object>()
            {
                {NPCBlackboard.OwnerCoordinates, targetCoordinates}
            });
        }
        // SCM-end

        // Monolith - early port of wizden#38846
        if (!doDirectMove)
        {
            var path = await _pathfind.GetPath(
                owner, // SCM
                xform.Coordinates,
                targetCoordinates, // SCM
                range,
                cancelToken,
                _pathfind.GetFlags(blackboard));

            // SCM-start: docking and grid traversal may have changed either endpoint while the job ran.
            if (path.Result != PathResult.Path || xform.Deleted || xform.GridUid != ownerGrid ||
                _transform.GetGrid(targetCoordinates) != targetGrid || xform.MapUid != _transform.GetMap(targetCoordinates))
            {
                return (false, null);
            }
            // SCM-end

            return (true, new Dictionary<string, object>()
            {
                {NPCBlackboard.OwnerCoordinates, targetCoordinates},
                {PathfindKey, path}
            });
        }
        // else try move directly to target without pathing
        else
        {
            return (true, new Dictionary<string, object>()
            {
                {NPCBlackboard.OwnerCoordinates, targetCoordinates},
                {DirectMoveTargetKey, true}
            });
        }
    }

    // Given steering is complicated we'll hand it off to a dedicated system rather than this singleton operator.

    private const string TargetLostKey = "SCMMoveTargetLost"; // SCM

    public override void Startup(NPCBlackboard blackboard)
    {
        base.Startup(blackboard);

        // Need to remove the planning value for execution.
        blackboard.Remove<EntityCoordinates>(NPCBlackboard.OwnerCoordinates);
        var uid = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);
        // SCM-start
        blackboard.Remove<bool>(TargetLostKey);
        if (!blackboard.TryGetValue<EntityCoordinates>(TargetKey, out var targetCoordinates, _entManager)
            || _transform.GetMap(targetCoordinates) is not { } targetMap
            || targetMap != _entManager.GetComponent<TransformComponent>(uid).MapUid)
        {
            targetCoordinates = _entManager.GetComponent<TransformComponent>(uid).Coordinates;
            blackboard.SetValue(TargetLostKey, true);
        }
        // SCM-end

        // Re-use the path we may have if applicable.
        var comp = _steering.Register(uid, targetCoordinates);
        comp.ArriveOnLineOfSight = StopOnLineOfSight;

        if (blackboard.TryGetValue<float>(RangeKey, out var range, _entManager))
        {
            comp.Range = range;
        }

        // SCM-start: a reused registration can still be in direct mode from the previous target.
        comp.DirectMove = blackboard.TryGetValue<bool>(DirectMoveTargetKey, out var direct, _entManager) && direct
            && (_transform.GetGrid(targetCoordinates) == null || _entManager.GetComponent<TransformComponent>(uid).GridUid == null);
        if (!comp.DirectMove && blackboard.TryGetValue<PathResultEvent>(PathfindKey, out var result, _entManager))
        {
            // SCM-end

            if (blackboard.TryGetValue<EntityCoordinates>(NPCBlackboard.OwnerCoordinates, out var coordinates, _entManager))
            {
                var mapCoords = _transform.ToMapCoordinates(coordinates);
                _steering.PrunePath(uid, mapCoords, _transform.ToMapCoordinates(targetCoordinates).Position - mapCoords.Position, result.Path);
            }

            comp.CurrentPath = new Queue<PathPoly>(result.Path);
        }
        comp.InRangeMaxSpeed = BrakeMaxVelocity; // Monolith
    }

    public override HTNOperatorStatus Update(NPCBlackboard blackboard, float frameTime)
    {
        var owner = blackboard.GetValue<EntityUid>(NPCBlackboard.Owner);

        if (!_entManager.TryGetComponent<NPCSteeringComponent>(owner, out var steering))
            return HTNOperatorStatus.Failed;

        if (blackboard.ContainsKey(TargetLostKey)) // SCM
            return HTNOperatorStatus.Failed; // SCM

        // Just keep moving in the background and let the other tasks handle it.
        if (ShutdownState == HTNPlanState.PlanFinished && steering.Status == SteeringStatus.Moving)
        {
            return HTNOperatorStatus.Finished;
        }

        return steering.Status switch
        {
            SteeringStatus.InRange => HTNOperatorStatus.Finished,
            SteeringStatus.NoPath => HTNOperatorStatus.Failed,
            SteeringStatus.Moving => HTNOperatorStatus.Continuing,
            _ => throw new ArgumentOutOfRangeException()
        };
    }

    public void ConditionalShutdown(NPCBlackboard blackboard)
    {
        // Cleanup the blackboard and remove steering.
        blackboard.Remove<bool>(TargetLostKey); // SCM
        if (blackboard.TryGetValue<CancellationTokenSource>(MovementCancelToken, out var cancelToken, _entManager))
        {
            cancelToken.Cancel();
            blackboard.Remove<CancellationTokenSource>(MovementCancelToken);
        }

        // OwnerCoordinates is only used in planning so dump it.
        blackboard.Remove<PathResultEvent>(PathfindKey);
        // Monolith - early port of wizden#38846
        // also clear DirectMove
        blackboard.Remove<bool>(DirectMoveTargetKey);

        if (RemoveKeyOnFinish)
        {
            blackboard.Remove<EntityCoordinates>(TargetKey);
        }

        _steering.Unregister(blackboard.GetValue<EntityUid>(NPCBlackboard.Owner));
    }
}
