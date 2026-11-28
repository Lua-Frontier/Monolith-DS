using Content.Shared._LuaM.Botany;
using JetBrains.Annotations;
using Robust.Client.UserInterface;

namespace Content.Client._LuaM.Botany.UI;

[UsedImplicitly]
public sealed class PlantTrayBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private PlantTrayWindow? _window;

    protected override void Open()
    {
        base.Open();
        _window = this.CreateWindow<PlantTrayWindow>();
        var name = EntMan.GetComponent<MetaDataComponent>(Owner).EntityName;
        _window.Title = name;
        _window.SetTray(Owner, name);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is PlantTrayUiState tray)
            _window?.Update(tray);
    }
}
