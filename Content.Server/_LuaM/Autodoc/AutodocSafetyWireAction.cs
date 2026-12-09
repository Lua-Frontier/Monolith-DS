using Content.Server.Wires;
using Content.Shared._LuaM.Autodoc;
using Content.Shared.Wires;

namespace Content.Server._LuaM.Autodoc;

public sealed partial class AutodocSafetyWireAction : ComponentWireAction<AutodocComponent>
{
    public override Color Color { get; set; } = Color.Red;
    public override string Name { get; set; } = "wire-name-autodoc-safety";

    public override StatusLightState? GetLightState(Wire wire, AutodocComponent comp)
        => comp.RequireSleeping ? StatusLightState.On : StatusLightState.Off;

    public override object StatusKey => AutodocWireStatus.SafetyIndicator;

    public override bool Cut(EntityUid user, Wire wire, AutodocComponent comp)
    {
        EntityManager.System<AutodocSystem>().SetSafety((wire.Owner, comp), false);
        return true;
    }

    public override bool Mend(EntityUid user, Wire wire, AutodocComponent comp)
    {
        EntityManager.System<AutodocSystem>().SetSafety((wire.Owner, comp), true);
        return true;
    }

    public override void Pulse(EntityUid user, Wire wire, AutodocComponent comp)
    {
        EntityManager.System<AutodocSystem>().SetSafety((wire.Owner, comp), !comp.RequireSleeping);
    }
}
