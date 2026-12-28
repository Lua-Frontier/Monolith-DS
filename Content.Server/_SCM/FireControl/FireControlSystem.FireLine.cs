using System.Numerics;
using Content.Shared._Crescent.ShipShields;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics;

namespace Content.Server._Mono.FireControl;

public sealed partial class FireControlSystem
{
    [Dependency] private EntityQuery<BroadphaseComponent> _broadphaseQuery;
    [Dependency] private EntityQuery<ShipShieldComponent> _shieldQuery;

    private record struct FireLineState(FireControlSystem System, EntityUid Weapon, EntityUid Grid, int Mask, float Length, bool Blocked);

    /// <summary>
    /// Whether anything on the weapon's own grid stands in the way. Only that grid can block the shot,
    /// so its trees are searched directly instead of looking for every grid along the ray.
    /// </summary>
    private bool OwnGridBlocks(EntityUid weapon, EntityUid grid, BroadphaseComponent broadphase, CollisionRay ray, float length)
    {
        var (_, rotation, invMatrix) = _xform.GetWorldPositionRotationInvMatrix(grid);
        var local = new Ray(Vector2.Transform(ray.Position, invMatrix), (-rotation).RotateVec(ray.Direction));
        var state = new FireLineState(this, weapon, grid, ray.CollisionMask, length, false);

        broadphase.StaticTree.QueryRay(ref state, FireLineCallback, local);
        if (!state.Blocked)
            broadphase.DynamicTree.QueryRay(ref state, FireLineCallback, local);

        return state.Blocked;
    }

    private static bool FireLineCallback(ref FireLineState state, in FixtureProxy proxy, in Vector2 point, float distance)
    {
        if (distance > state.Length || (proxy.Fixture.CollisionLayer & state.Mask) == 0 || !proxy.Fixture.Hard)
            return true;

        // Shields are opaque but never stop our own shots.
        if (proxy.Entity == state.Weapon
            || state.System._shieldQuery.HasComp(proxy.Entity)
            || state.System.Transform(proxy.Entity).GridUid != state.Grid)
            return true;

        state.Blocked = true;
        return false;
    }
}
