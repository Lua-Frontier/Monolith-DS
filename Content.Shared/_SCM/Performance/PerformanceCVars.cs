using Robust.Shared.Configuration;

namespace Content.Shared._SCM.Performance;

[CVarDefs]
public sealed class PerformanceCVars
{
    public static readonly CVarDef<bool> DeviceNetGuardEnabled =
        CVarDef.Create("scm.device_net_guard.enabled", true, CVar.SERVERONLY);

    public static readonly CVarDef<float> DeviceNetGuardTickBudgetMs =
        CVarDef.Create("scm.device_net_guard.tick_budget_ms", 8f, CVar.SERVERONLY);

    public static readonly CVarDef<int> DeviceNetGuardMinPacketsPerTick =
        CVarDef.Create("scm.device_net_guard.min_packets_per_tick", 256, CVar.SERVERONLY);

    public static readonly CVarDef<int> DeviceNetGuardMaxBacklog =
        CVarDef.Create("scm.device_net_guard.max_backlog", 200000, CVar.SERVERONLY);

    public static readonly CVarDef<float> SlowTickThresholdMs =
        CVarDef.Create("scm.slow_tick.threshold_ms", 250f, CVar.SERVERONLY);

    public static readonly CVarDef<int> SlowTickTop =
        CVarDef.Create("scm.slow_tick.top", 20, CVar.SERVERONLY);

    public static readonly CVarDef<bool> SlowTickProfile =
        CVarDef.Create("scm.slow_tick.profile", true, CVar.SERVERONLY);

    public static readonly CVarDef<float> SlowTickSummaryMinutes =
        CVarDef.Create("scm.slow_tick.summary_minutes", 10f, CVar.SERVERONLY);

    public static readonly CVarDef<float> ChunkUnloadGrace =
        CVarDef.Create("scm.worldgen.unload_grace", 10f, CVar.SERVERONLY);

    public static readonly CVarDef<float> ChunkPruneAfter =
        CVarDef.Create("scm.worldgen.chunk_prune_after", 300f, CVar.SERVERONLY);

    public static readonly CVarDef<float> MapDeletionBudgetMs =
        CVarDef.Create("scm.map_deletion.budget_ms", 4f, CVar.SERVERONLY);

    public static readonly CVarDef<float> MapInitBudgetMs =
        CVarDef.Create("scm.map_init.budget_ms", 4f, CVar.SERVERONLY);

    public static readonly CVarDef<float> JobsBroadcastInterval =
        CVarDef.Create("scm.station_jobs.broadcast_interval", 2f, CVar.SERVERONLY);

    public static readonly CVarDef<bool> IdleHelmsSkipWorldgen =
        CVarDef.Create("scm.worldgen.idle_helms_skip", true, CVar.SERVERONLY);

    /// <summary>Fast ship shots with nothing near their path are moved once per tick outside of the physics solver. Needs <see cref="ProjectileShortRays"/>.</summary>
    public static readonly CVarDef<bool> ProjectileFreeFlight =
        CVarDef.Create("scm.projectile.free_flight", true, CVar.SERVERONLY);

    /// <summary>Fast projectiles search only the stretch they cover this tick instead of their whole line across the map.</summary>
    public static readonly CVarDef<bool> ProjectileShortRays =
        CVarDef.Create("scm.projectile.short_rays", true, CVar.SERVERONLY);

    /// <summary>Searches of fast projectiles run on several threads. Needs <see cref="ProjectileShortRays"/>.</summary>
    public static readonly CVarDef<bool> ProjectileParallelRays =
        CVarDef.Create("scm.projectile.parallel_rays", true, CVar.SERVERONLY);

    public static readonly CVarDef<float> ThrowSweepSpeed =
        CVarDef.Create("scm.throw_sweep_speed", 6f, CVar.SERVERONLY);

    public static readonly CVarDef<float> ImpactThrowMax =
        CVarDef.Create("scm.impact_throw_max", 12f, CVar.SERVERONLY);

    /// <summary>Fraction of a grid impact that passes each surviving wall between it and its target. One disables cover.</summary>
    public static readonly CVarDef<float> ImpactWallShare =
        CVarDef.Create("scm.impact.wall_share", 0.03f, CVar.SERVERONLY);

    /// <summary>Seconds in which further contacts of two grids at the same spot only slow them down. After that they are freed if stuck. Zero disables both and extra hits.</summary>
    public static readonly CVarDef<float> ImpactRepeatDelay =
        CVarDef.Create("scm.impact.repeat_delay", 0.5f, CVar.SERVERONLY);

    /// <summary>Whether impacts break floors layer by layer instead of straight into space.</summary>
    public static readonly CVarDef<bool> ImpactTileLayers =
        CVarDef.Create("scm.impact.tile_layers", true, CVar.SERVERONLY);

    /// <summary>Every this many m/s of impact speed add one more hit. They land wherever else the grids touch, what is left goes deeper through the breaches. Zero disables extra hits.</summary>
    public static readonly CVarDef<float> ImpactSpeedPerHit =
        CVarDef.Create("scm.impact.speed_per_hit", 50f, CVar.SERVERONLY);

    /// <summary>Least time in seconds between the hits of one impact.</summary>
    public static readonly CVarDef<float> ImpactHitDelay =
        CVarDef.Create("scm.impact.hit_delay", 0.1f, CVar.SERVERONLY);

    public static readonly CVarDef<bool> RepairDataToolOnly =
        CVarDef.Create("scm.net.repair_data_tool_only", true, CVar.SERVERONLY);

    // SCM-start
    /// <summary>Fraction of a blast reaching targets behind a surviving wall. One disables cover.</summary>
    public static readonly CVarDef<float> ExplosionWallShare =
        CVarDef.Create("wg.explosion_wall_share", 0.1f, CVar.SERVERONLY);
    // SCM-end

    public static readonly CVarDef<bool> MicroExplosions =
        CVarDef.Create("scm.battle_load.micro_explosions", true, CVar.SERVERONLY);

    public static readonly CVarDef<float> MicroExplosionMaxTotal =
        CVarDef.Create("scm.battle_load.micro_max_total", 10f, CVar.SERVERONLY);

    public static readonly CVarDef<float> MicroExplosionMaxTile =
        CVarDef.Create("scm.battle_load.micro_max_tile", 2f, CVar.SERVERONLY);

    public static readonly CVarDef<float> ExplosionMergeDistance =
        CVarDef.Create("scm.battle_load.merge_distance", 3f, CVar.SERVERONLY);

    public static readonly CVarDef<float> ExplosionMergeMaxTotal =
        CVarDef.Create("scm.battle_load.merge_max_total", 150f, CVar.SERVERONLY);
}
