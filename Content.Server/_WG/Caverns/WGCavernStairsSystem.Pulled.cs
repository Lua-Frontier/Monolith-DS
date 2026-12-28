// SCM-start
using System.Numerics;
using Content.Server.Salvage.Expeditions;
using Content.Shared._WG.PlanetCities;
using Content.Shared.ActionBlocker;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Interaction;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
// SCM-end
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._WG.Caverns;
using Content.Shared.Movement.Pulling.Components;
using Content.Shared.Movement.Pulling.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Timing;

namespace Content.Server._WG.Caverns;

public sealed partial class WGCavernStairsSystem
{
    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private PullingSystem _pulling = default!;
    [Dependency] private SharedContainerSystem _container = default!;

    /// <summary>How much rope a pull taken up again after a level change has, in tiles: about what one started beside its puller has.</summary>
    public const float CarryRope = 1.15f;

    // SCM-start
    [Dependency] private SharedInteractionSystem _scmInteractions = default!;
    [Dependency] private SharedHandsSystem _scmHands = default!;
    [Dependency] private ActionBlockerSystem _scmBlocker = default!;

    private readonly record struct CityStair(EntityUid From, EntityUid To, Vector2 Position, int Offset);

    private readonly List<(EntityUid Puller, EntityUid Pulled, GameTick Tick, CityStair? Stair)> _ended = new();

    private void SCMOnStairMove(Entity<PullerComponent> ent, ref CEZLevelBeforeMapMoveEvent args)
    {
        if (ent.Comp.Pulling is not { } pulled || Transform(ent).MapUid is not { } from ||
            !_zLevels.TryMapOffset(from, args.Offset, out var to) || to.Comp.Depth != args.CurrentZLevel ||
            TerminatingOrDeleted(pulled) || Transform(pulled).MapUid != from)
            return;

        var stair = new CityStair(from, to.Owner, _transform.GetWorldPosition(ent), args.Offset);
        if (SCMOpenStair(stair) && _scmInteractions.InRangeUnobstructed(ent.Owner, pulled))
            _ended.Add((ent.Owner, pulled, _timing.CurTick, stair));
    }

    private bool SCMOpenStair(CityStair stair)
    {
        var lower = stair.Offset > 0 ? stair.From : stair.To;
        var upper = stair.Offset > 0 ? stair.To : stair.From;
        if (!HasComp<WGPlanetCityGridComponent>(upper) &&
            (!TryComp<SalvageExpeditionBasementComponent>(lower, out var basement) || basement.Surface != upper) ||
            !_zLevels.TryMapUp(lower, out var above) || above.Owner != upper ||
            _zLevels.HasTileAbove(stair.Position, lower) ||
            !_map.TryFindGridAt(lower, stair.Position, out var gridUid, out var grid) || gridUid != lower)
            return false;

        var tile = _map.WorldToTile(lower, grid, stair.Position);
        foreach (var uid in _map.GetAnchoredEntities((lower, grid), tile))
        {
            if (TryComp<CEZLevelHighGroundComponent>(uid, out var step) && step.Stick)
                return true;
        }

        return false;
    }

    private bool SCMFollowStair(EntityUid puller, EntityUid pulled, CityStair stair)
    {
        // A tick can also mean a new pull, a closed shaft, a container or a second map change.
        if (TerminatingOrDeleted(puller) || TerminatingOrDeleted(pulled) ||
            !_scmBlocker.CanConsciouslyPerformAction(puller) ||
            !TryComp<PullerComponent>(puller, out var hand) || hand.Pulling != null ||
            hand.NeedsHands && !_scmHands.TryGetEmptyHand(puller, out _) ||
            !TryComp<PullableComponent>(pulled, out var body) || body.Puller != null ||
            !HasComp<CEZPhysicsComponent>(puller) || !HasComp<CEZPhysicsComponent>(pulled) ||
            !TryComp<PhysicsComponent>(pulled, out var physics) || physics.BodyType == BodyType.Static ||
            _container.IsEntityOrParentInContainer(puller) || _container.IsEntityOrParentInContainer(pulled) ||
            Transform(puller).MapUid != stair.To || Transform(pulled).Anchored || !SCMOpenStair(stair))
            return false;

        var source = Transform(pulled);
        var landing = new MapCoordinates(stair.Position, Transform(stair.To).MapID);
        if (!_scmInteractions.InRangeUnobstructed(landing, puller))
            return false;

        // Both might have taken the step independently.
        if (source.MapUid == stair.To)
            return _scmInteractions.InRangeUnobstructed(puller, pulled);

        if (source.MapUid != stair.From ||
            !_scmInteractions.InRangeUnobstructed(new MapCoordinates(stair.Position, source.MapID), pulled))
            return false;

        // Cross at the verified opening, never through the floor beneath the trailing body.
        _transform.SetWorldPosition(pulled, stair.Position);
        return _zLevels.TryMove(pulled, stair.Offset) && source.MapUid == stair.To;
    }
    // SCM-end

    private void UpdatePulled()
    {
        // A tick late: the hand that held the pull is only free once the tick it ended on is over.
        for (var i = _ended.Count - 1; i >= 0; i--)
        {
            var (puller, pulled, tick, stair) = _ended[i]; // SCM

            if (tick >= _timing.CurTick)
                continue;

            _ended.RemoveAt(i);
            if (stair == null || SCMFollowStair(puller, pulled, stair.Value)) // SCM
                BringPulled(puller, pulled);
        }
    }

    /// <summary>
    /// Has what a puller was pulling follow it to the level it changed to, a tick from now. A change of level ends
    /// every pull: it clears the joints of whoever changes map.
    /// </summary>
    public void BringPulledSoon(EntityUid puller, EntityUid pulled)
    {
        foreach (var ended in _ended)
        {
            if (ended.Puller == puller && ended.Pulled == pulled)
                return;
        }

        _ended.Add((puller, pulled, _timing.CurTick, null)); // SCM
    }

    /// <summary>Puts what was pulled on its puller's spot, a level up or down if need be, and takes hold of it again.</summary>
    public bool BringPulled(EntityUid puller, EntityUid pulled)
    {
        if (TerminatingOrDeleted(puller)
            || TerminatingOrDeleted(pulled)
            || !TryComp<CEZPhysicsComponent>(puller, out var level)
            || !HasComp<CEZPhysicsComponent>(pulled)
            || _container.IsEntityInContainer(pulled))
            return false;

        var pullerXform = Transform(puller);

        if (pullerXform.MapUid is not { } to || Transform(pulled).MapUid is not { } from)
            return false;

        if (to != from)
        {
            int offset;
            if (TryComp<WGCavernLayerComponent>(from, out var below) && below.Ground == to)
                offset = 1;
            else if (TryComp<WGCavernLayerComponent>(to, out var layer) && layer.Ground == from)
                offset = -1;
            else
                return false;

            if (!_zLevels.TryMove(pulled, offset) || Transform(pulled).MapUid != to)
                return false;
        }

        // Onto the puller's own spot, which is known to hold it up: on stairs the tiles behind it don't.
        _transform.SetWorldPosition(pulled, _transform.GetWorldPosition(pullerXform));
        _zLevels.SetZPosition(pulled, level.LocalPosition);
        _zLevels.SetZVelocity(pulled, 0f);

        if (!_pulling.TryStartPull(puller, pulled)
            || !TryComp<PullableComponent>(pulled, out var pullable)
            || !TryComp<JointComponent>(pulled, out var joints))
            return false;

        // A pull's rope is as long as its two ends were apart, which here is nothing.
        var id = pullable.PullJointId;
        if (id != null && joints.GetJoints.TryGetValue(id, out var joint) && joint is DistanceJoint rope)
            rope.MaxLength = CarryRope;

        return true;
    }
}
