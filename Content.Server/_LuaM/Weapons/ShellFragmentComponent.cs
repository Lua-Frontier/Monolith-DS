namespace Content.Server._LuaM.Weapons;

/// <summary>Special impact rules for secondary fragments, independent of the carrier shell.</summary>
[RegisterComponent]
public sealed partial class ShellFragmentComponent : Component
{
    [DataField]
    public bool PierceAll;

    [DataField]
    public float WallRicochetChance;

    [DataField]
    public int RicochetsLeft;

    public HashSet<EntityUid>? Pierced;
    public EntityUid? LastWall;
}
