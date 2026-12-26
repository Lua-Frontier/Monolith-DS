namespace Content.Server._SCM.Speech;

[RegisterComponent, Access(typeof(ArcanAccentSystem))]
public sealed partial class ArcanAccentComponent : Component
{
    [DataField]
    public float PrefixChance = 0.1f;
}
