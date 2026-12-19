/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._LuaM.Nebula;
using JetBrains.Annotations;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Client.UserInterface.CustomControls;

namespace Content.Client._LuaM.Nebula;

[UsedImplicitly]
public sealed class NebulaMiningBoundUserInterface(EntityUid owner, Enum uiKey) : BoundUserInterface(owner, uiKey)
{
    private Label? _report;
    private Button? _toggle;
    private bool _running;

    protected override void Open()
    {
        base.Open();
        var window = this.CreateWindow<DefaultWindow>();
        window.Title = EntMan.GetComponent<MetaDataComponent>(Owner).EntityName;
        var box = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Vertical, SeparationOverride = 10 };
        window.Contents.AddChild(box);
        _report = new Label { Text = Loc.GetString("nebula-mining-wait"), MinWidth = 350 };
        _toggle = new Button { Visible = false };
        _toggle.OnPressed += _ => SendMessage(new NebulaMiningSwitch(!_running));
        box.AddChild(_report);
        box.AddChild(_toggle);
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        base.UpdateState(state);
        if (state is not NebulaMiningState data || _report == null || _toggle == null)
            return;

        _report.Text = data.Report;
        _toggle.Visible = data.Running.HasValue;
        _running = data.Running == true;
        _toggle.Text = Loc.GetString(_running ? "nebula-mining-stop" : "nebula-mining-start");
    }
}
