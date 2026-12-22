/*
 * This file is sublicensed under MIT License
 * https://github.com/space-wizards/space-station-14/blob/master/LICENSE.TXT
 */

namespace Content.Shared._CE.ZLevels.Core.EntitySystems;

public abstract partial class CESharedZLevelsSystem
{
    public int MaxZLevelsBelowRendering { get; private set; } // LuaM
    public static float ZLevelOffset = 0.7f; // LuaM: the client sets it from luam.zlevel_offset

    /// <summary>
    /// Per-level perspective factor: each z-level below the observer is drawn this
    /// much smaller (and each level above this much larger), continuously with depth.
    /// </summary>
    public const float ZLevelViewShrink = 1f; // MONO - TEMP AKA PERMANENT BECAUSE WE DONT HAVE TALL WALLS...

    // LuaM-start
    public float ZGravityForce { get; private set; }
    private float ZVelocityLimit { get; set; }

    /// <summary>
    /// The minimum speed required to trigger LandEvent events.
    /// </summary>
    private float ImpactVelocityLimit { get; set; }
    // LuaM-end

    /// <summary>
    /// Distance to ground above which an entity is considered airborne (synced to BodyStatus.InAir).
    /// </summary>
    public const float AirborneHeightThreshold = 0.15f;
}
