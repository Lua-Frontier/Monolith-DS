// LuaM-start
using Content.Server.Body.Systems;
using Content.Shared.Body.Components;
using Content.Shared._Shitmed.Targeting;
// LuaM-end
using Content.Shared._Mono.Traits.Physical;
using Content.Shared.Damage;
using Content.Shared.Mobs.Systems;
using Robust.Shared.Timing;

namespace Content.Server._Mono.Traits.Physical;

/// <summary>
/// Applies slow, uncapped regeneration over all existing damage types for entities with PlateletFactoriesComponent.
/// </summary>
public sealed partial class PlateletFactoriesSystem : EntitySystem
{
    [Dependency] private BodySystem _body = default!; // LuaM
    [Dependency] private DamageableSystem _damageable = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private IGameTiming _timing = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlateletFactoriesComponent, ComponentInit>(OnInit);
    }

    private void OnInit(Entity<PlateletFactoriesComponent> ent, ref ComponentInit args)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(0.1f, ent.Comp.IntervalSeconds));
        ent.Comp.NextUpdate = _timing.CurTime + interval;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var curTime = _timing.CurTime;
        var query = EntityQueryEnumerator<PlateletFactoriesComponent>();

        while (query.MoveNext(out var uid, out var comp))
        {
            if (comp.NextUpdate > curTime)
                continue;

            var interval = TimeSpan.FromSeconds(Math.Max(0.1f, comp.IntervalSeconds));
            comp.NextUpdate += interval;
            // LuaM-start: an upgrade resets the timer, don't heal every tick to catch up with the server uptime
            if (comp.NextUpdate <= curTime)
                comp.NextUpdate = curTime + interval;
            // LuaM-end

            Tick(uid, comp);
        }
    }

    private void Tick(EntityUid uid, PlateletFactoriesComponent comp)
    {
        if (!TryComp<DamageableComponent>(uid, out var damage)
            || _mobState.IsDead(uid)
            || (damage.TotalDamage <= 0 && !HasPartDamage(uid))) // LuaM
            return;

        var multiplier = _mobState.IsCritical(uid) ? comp.CritMultiplier : 1f;
        _damageable.TryChangeDamage(uid, comp.DamagePerInterval*multiplier, true, false, damage);
    }

    // LuaM-start
    // A targeted hit can deal more damage to a limb than to the body.
    // Keep using the normal damage pipeline until the attached parts recover too.
    private bool HasPartDamage(EntityUid uid)
    {
        if (!HasComp<TargetingComponent>(uid) || !TryComp<BodyComponent>(uid, out var body))
            return false;

        foreach (var (part, _) in _body.GetBodyChildren(uid, body))
        {
            if (TryComp<DamageableComponent>(part, out var damage) && damage.TotalDamage > 0)
                return true;
        }

        return false;
    }
    // LuaM-end
}
