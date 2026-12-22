/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._CE.ZLevels.Core.EntitySystems;
using Content.Shared._CE.ZLevels.Flight.Components; // LuaM
using Content.Shared.Movement.Components;
using Robust.Shared.Timing; // LuaM

namespace Content.Shared._CE.ZLevels.Flight;

/// <summary>
/// Lets you move up and down with a jetpack.
/// </summary>
public sealed partial class CEZJetpackFlightSystem : EntitySystem
{
    /// <summary>
    /// Settle zone around each level.
    /// </summary>
    private const float SettleZone = 0.25f;

    [Dependency] private CESharedZLevelsSystem _zLevels = default!;
    [Dependency] private IGameTiming _luamTiming = default!; // LuaM
    [Dependency] private Robust.Shared.Configuration.IConfigurationManager _luamCfg = default!; // LuaM
    private bool _luamEnabled; // LuaM

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_luamCfg, Content.Shared._LuaM.CCVar.LuaMCVars.ZLevelsGridNetworks, value => _luamEnabled = value, true); // LuaM

        SubscribeLocalEvent<JetpackUserComponent, ComponentStartup>(OnJetpackStart);
        SubscribeLocalEvent<JetpackUserComponent, ComponentShutdown>(OnJetpackStop);

        SubscribeLocalEvent<JetpackUserComponent, CECheckGravityEvent>(OnGetGravity);
        SubscribeLocalEvent<JetpackUserComponent, CEGetZVelocityEvent>(OnGetZVelocity);
    }

    private void OnJetpackStart(Entity<JetpackUserComponent> ent, ref ComponentStartup args)
    {
        if (!_luamEnabled) // LuaM
            return;

        // No Z levels to move through.
        if (!TryComp<CEZPhysicsComponent>(ent, out var zPhys))
            return;

        RefreshThrust((ent.Owner, zPhys)); // LuaM
    }

    private void OnJetpackStop(Entity<JetpackUserComponent> ent, ref ComponentShutdown args)
    {
        if (!_luamEnabled) // LuaM
            return;

        if (!TryComp<CEZPhysicsComponent>(ent, out var zPhys))
            return;

        RefreshThrust((ent.Owner, zPhys)); // LuaM
    }

    // LuaM-start
    public bool HasThrust(EntityUid uid) =>
        _luamEnabled && TryComp<JetpackUserComponent>(uid, out var user) && user.LifeStage < ComponentLifeStage.Stopping;

    // Wings can start or stop while the pack is active. Restoring a saved flag
    // would leave thrust off, or permanently enabled, after removing the pack.
    public void RefreshThrust(Entity<CEZPhysicsComponent> body)
    {
        // While applying state the two flight components may be updated in either
        // order. The server already supplied both thrust and gravity on the body.
        if (_luamTiming.ApplyingState)
            return;

        var enabled = HasThrust(body.Owner) || TryComp<CEZFlyerComponent>(body, out var flyer) && flyer.Active;
        if (body.Comp.VelocityRaiseEvent != enabled)
        {
            body.Comp.VelocityRaiseEvent = enabled;
            DirtyField(body.Owner, body.Comp, nameof(CEZPhysicsComponent.VelocityRaiseEvent));
        }

        body.Comp.SleepTimer = 0f;
        _zLevels.UpdateGravityState((body.Owner, body.Comp));
    }

    public void WakeForInput(EntityUid user)
    {
        if (!_luamEnabled || !HasComp<CEZMapComponent>(Transform(user).MapUid) ||
            !TryComp<CEZPhysicsComponent>(user, out var body))
            return;

        // A pack starts slowly enough to satisfy the sleep thresholds for a few
        // ticks. WakeBody alone does not reset the timer of an already active body.
        body.SleepTimer = 0f;
        _zLevels.WakeBody((user, body));
    }
    // LuaM-end

    private void OnGetGravity(Entity<JetpackUserComponent> ent, ref CECheckGravityEvent args)
    {
        if (!_luamEnabled) // LuaM
            return;

        if (ent.Comp.LifeStage >= ComponentLifeStage.Stopping)
            return;

        // No Z-gravity with your jetpack on.
        args.Gravity *= 0f;
    }

    private void OnGetZVelocity(Entity<JetpackUserComponent> ent, ref CEGetZVelocityEvent args)
    {
        if (!_luamEnabled) // LuaM
            return;

        if (!TryComp<JetpackComponent>(ent.Comp.Jetpack, out var jetpack))
            return; // If this somehow fails, god help us all

        jetpack.IsZMoving = false;

        var pos = args.Target.Comp.LocalPosition;
        var velocity = args.Target.Comp.Velocity;
        var input = (ent.Comp.AscendHeld ? 1f : 0f) - (ent.Comp.DescendHeld ? 1f : 0f);

        float target;
        if (input != 0f)
            target = input * jetpack.FlightMaxSpeed;
        else if (pos <= SettleZone)
            target = -pos * jetpack.FlightSettleGain;
        else if (pos >= 1f - SettleZone)
            target = (1f - pos) * jetpack.FlightSettleGain;
        else
            target = 0f;

        // Lerp towards target.
        var newVelocity = velocity + (target - velocity) * jetpack.FlightResponsiveness * args.FrameTime;

        if (input == 0f && pos <= SettleZone && pos + newVelocity * args.FrameTime <= 0f)
        {
            if (pos != 0f)
                _zLevels.SetZPosition(args.Target.AsNullable(), 0f);
            if (velocity != 0f)
                _zLevels.SetZVelocity(args.Target.AsNullable(), 0f);
            return;
        }

        if (MathF.Abs(newVelocity - velocity) > 0.001f)
        {
            jetpack.IsZMoving = true;
            _zLevels.SetZVelocity(args.Target.AsNullable(), newVelocity);
        }
    }
}
