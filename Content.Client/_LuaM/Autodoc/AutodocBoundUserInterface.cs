using Content.Shared._LuaM.Autodoc;
using Robust.Client.UserInterface;

namespace Content.Client._LuaM.Autodoc;

public sealed class AutodocBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    [ViewVariables]
    private AutodocWindow? _window;

    protected override void Open()
    {
        base.Open();

        _window = this.CreateWindow<AutodocWindow>();
        _window.SetOwner(Owner);
        _window.OnCreateProgram += title => SendMessage(new AutodocCreateProgramMessage(title));
        _window.OnToggleProgramSafety += program => SendMessage(new AutodocToggleProgramSafetyMessage(program));
        _window.OnRemoveProgram += program => SendMessage(new AutodocRemoveProgramMessage(program));
        _window.OnAddStep += (program, step, index) => SendMessage(new AutodocAddStepMessage(program, step, index));
        _window.OnRemoveStep += (program, step) => SendMessage(new AutodocRemoveStepMessage(program, step));
        _window.OnStart += program => SendMessage(new AutodocStartMessage(program));
        _window.OnStop += () => SendMessage(new AutodocStopMessage());
    }
}
