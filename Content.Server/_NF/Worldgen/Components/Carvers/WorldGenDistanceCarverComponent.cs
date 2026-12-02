using Content.Server._LuaM.Worldgen; // LuaM

namespace Content.Server._NF.Worldgen.Components.Carvers;

/// <summary>
/// This denotes an entity that spawns fewer asteroids around it.
/// </summary>
[RegisterComponent]
public sealed partial class WorldGenDistanceCarverComponent : Component
{
    /// <summary>
    /// The probability that something within a given distance is generated.
    /// No need to be ordered.
    /// </summary>
    [DataField]
    public List<WorldGenDistanceThreshold> DistanceThresholds = new();

    /// <summary>
    /// The probability that something within a given squared distance is generated.
    /// For internal use, _must_ be ordered in descending order of distance.
    /// </summary>
    [ViewVariables]
    public List<WorldGenDistanceThreshold> SquaredDistanceThresholds = new();

    // LuaM-start
    /// <summary>
    /// The same as <see cref="DistanceThresholds"/>, but only for drones (<see cref="DroneDebrisComponent"/>).
    /// Asteroids and wrecks ignore it, so a wide zone without drones doesn't empty the asteroid clusters.
    /// </summary>
    [DataField]
    public List<WorldGenDistanceThreshold> DroneDistanceThresholds = new();

    [ViewVariables]
    public List<WorldGenDistanceThreshold> SquaredDroneDistanceThresholds = new();
    // LuaM-end
}

[DataDefinition]
public sealed partial class WorldGenDistanceThreshold
{
    /// <summary>
    /// The maximum distance within the threshold.
    /// </summary>
    [DataField]
    public float MaxDistance;

    /// <summary>
    /// The probability that something within this distance will spawn.
    /// </summary>
    [DataField]
    public float Prob = 1.0f;
}
