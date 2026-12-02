using Content.Server._NF.Worldgen.Components.Carvers;

namespace Content.Server._LuaM.Worldgen;

/// <summary>
/// Marks world generation debris that spawns a hostile drone,
/// see <see cref="WorldGenDistanceCarverComponent.DroneDistanceThresholds"/>.
/// </summary>
[RegisterComponent]
public sealed partial class DroneDebrisComponent : Component;
