namespace Content.Shared._LuaM.Stacks;

/// <summary>
/// A stack of this lying loose on the floor pulls in nearby stacks of the same kind, like materials do.
/// For stacks that are neither materials nor unit stacks: cables, machine parts, floor tiles, research disks.
/// </summary>
[RegisterComponent]
public sealed partial class StackMagnetComponent : Component;
