namespace Content.Shared._SCM.Throwing;

[RegisterComponent]
public sealed partial class ThrowerComponent : Component
{
    [ViewVariables]
    public HashSet<EntityUid> InFlight = new();
}
