using Content.Client.Stylesheets;
using Content.Shared._LuaM.HoloComms;
using Content.Shared._LuaM.Shuttles.Events;
using Content.Shared.Shuttles.BUIStates;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Client.Shuttles.UI;

// LuaM: the right column's target block and the one autopilot block of the NAV screen.
// The radar picks the target (a click on a contact), the block shows it and follows or calls it.
// The autopilot flies to the chosen source: the target (following), the radar marker, or the object picked on MAP.
public sealed partial class NavScreen
{
    public enum AutopilotSource : byte
    {
        Target,
        Marker,
        Object,
    }

    private static readonly TimeSpan TargetQueryInterval = TimeSpan.FromSeconds(2);

    // -- the choice lives for the client session, like the folding sections
    private static AutopilotSource _autopilotSource = AutopilotSource.Marker;

    private Button _followButton = default!;
    private Button _callButton = default!;
    private Button _dismissButton = default!;

    private bool _autopilotActive;
    private EntityUid? _following;

    private EntityUid? _targetQueryGrid;
    private TimeSpan _targetQueryAt;
    private bool _targetCanFollow = true;
    private readonly List<HoloCommsContact> _targetCalls = new();
    private RadarContextMenu? _callMenu;

    public event Action? OnAutopilotStop;
    public event Action? OnAutopilotObject;

    // -- цель общая с картой
    public event Action<EntityUid?>? OnSelectionChanged;
    public Func<bool>? HasMapSelection;

    public void SelectEntity(EntityUid? entity)
    {
        NavRadar.Inspect(entity);
    }

    public List<Content.Shared.Shuttles.BUIStates.DockingPortState>? GetDocks(NetEntity grid) => NavRadar.GetDocks(grid);

    private void InitializeAutopilotBlock()
    {
        _followButton = new Button
        {
            Text = Loc.GetString("shuttle-console-target-follow"),
            ToggleMode = true,
            HorizontalExpand = true,
            StyleClasses = { ConsoleStyles.Button, ConsoleStyles.Green },
        };
        _callButton = new Button
        {
            Text = Loc.GetString("shuttle-console-target-call"),
            HorizontalExpand = true,
            Visible = false,
            StyleClasses = { ConsoleStyles.Button, ConsoleStyles.Blue },
        };
        _dismissButton = new Button
        {
            Text = "×",
            MinWidth = 26,
            ToolTip = Loc.GetString("shuttle-console-target-dismiss"),
            StyleClasses = { ConsoleStyles.Thin },
        };
        NavTargetBlock.Buttons.AddChild(_followButton);
        NavTargetBlock.Buttons.AddChild(_callButton);
        NavTargetBlock.Buttons.AddChild(_dismissButton);

        _followButton.OnPressed += _ =>
        {
            _followButton.Pressed = _following != null && _following == NavTargetBlock.Entity;
            SetAutopilotSource(AutopilotSource.Target);
            FollowFocus();
        };
        _callButton.OnPressed += _ => CallFocus();
        _dismissButton.OnPressed += _ => NavRadar.DismissFocus();
        NavRadar.OnInspect += entity => OnSelectionChanged?.Invoke(entity);

        AutopilotSourceTarget.OnPressed += _ => SetAutopilotSource(AutopilotSource.Target);
        AutopilotSourceMarker.OnPressed += _ => SetAutopilotSource(AutopilotSource.Marker);
        AutopilotSourceObject.OnPressed += _ => SetAutopilotSource(AutopilotSource.Object);
        AutopilotStart.OnPressed += _ =>
        {
            AutopilotStart.Pressed = _autopilotActive;
            StartAutopilot();
        };
        AutopilotStop.OnPressed += _ => OnAutopilotStop?.Invoke();

        SetAutopilotSource(_autopilotSource);
        UpdateTargetButtons();
    }

    private void SetAutopilotSource(AutopilotSource source)
    {
        // -- «К метке» и «Объект» слиты в одну кнопку
        if (source == AutopilotSource.Object)
            source = AutopilotSource.Marker;

        _autopilotSource = source;
        AutopilotSourceTarget.Pressed = source == AutopilotSource.Target;
        AutopilotSourceMarker.Pressed = source == AutopilotSource.Marker;
        AutopilotSourceObject.Pressed = source == AutopilotSource.Object;
    }

    private void StartAutopilot()
    {
        switch (_autopilotSource)
        {
            case AutopilotSource.Target:
                FollowFocus();
                break;
            case AutopilotSource.Marker:
            case AutopilotSource.Object:
                // -- выбранный объект, без него метка
                if (HasMapSelection?.Invoke() == true)
                    OnAutopilotObject?.Invoke();
                else
                    AutopilotToTarget();
                break;
        }
    }

    private void FollowFocus()
    {
        if (NavTargetBlock.Entity is not { } target || !_targetCanFollow)
            return;

        OnRadarFollow?.Invoke(_entManager.GetNetEntity(target));
    }

    private void UpdateAutopilotState(NavInterfaceState state)
    {
        _autopilotActive = state.Autopilot;
        _following = _entManager.GetEntity(state.Following);
        AutopilotStart.Pressed = _autopilotActive;
        AutopilotStop.Disabled = !_autopilotActive;
        UpdateTargetButtons();
    }

    private void UpdateTargetBlock()
    {
        var panel = NavRadar.FocusPanel;
        var previous = NavTargetBlock.Entity;
        NavTargetBlock.Show(panel);

        var target = NavTargetBlock.Entity;
        AutopilotSourceTarget.Disabled = target == null;
        if (target != previous)
        {
            _targetCanFollow = true;
            _targetCalls.Clear();
            _targetQueryGrid = null;
            CloseCallMenu();
            UpdateTargetButtons();
        }

        // -- following and calls are the server's to decide; ask again now and then, a holopad may free up
        if (target is { } grid && (_targetQueryGrid != grid || _timing.RealTime >= _targetQueryAt))
        {
            _targetQueryGrid = grid;
            _targetQueryAt = _timing.RealTime + TargetQueryInterval;
            OnRadarMenuRequest?.Invoke(_entManager.GetNetEntity(grid));
        }
    }

    // -- the server's answer to the block's own question; true if it was not a menu the pilot opened
    private bool TakeTargetAnswer(ShuttleRadarMenuMessage msg)
    {
        if (_targetQueryGrid is not { } grid || _entManager.GetNetEntity(grid) != msg.Grid)
            return false;

        _targetCanFollow = msg.CanFollow;
        _targetCalls.Clear();
        _targetCalls.AddRange(msg.Calls);
        UpdateTargetButtons();
        return msg.Grid != _radarMenuGrid;
    }

    private void UpdateTargetButtons()
    {
        var target = NavTargetBlock.Entity;
        _followButton.Pressed = target != null && _following == target;
        _followButton.Disabled = target == null || !_targetCanFollow;
        _dismissButton.Disabled = target == null;

        _callButton.Visible = _holoCommsAvailable;
        var reachable = target != null && _targetCalls.Exists(call => !call.Busy);
        _callButton.Disabled = !reachable;
        _callButton.ToolTip = reachable ? null : Loc.GetString("shuttle-radar-menu-unreachable");
    }

    private void CallFocus()
    {
        CloseCallMenu();
        var free = 0;
        HoloCommsContact? only = null;
        foreach (var call in _targetCalls)
        {
            if (call.Busy)
                continue;
            free++;
            only = call;
        }

        if (free == 0)
            return;

        if (_targetCalls.Count == 1 && only is { Kind: HoloCommsContactKind.Ship } single)
        {
            OnRadarCall?.Invoke(single.Target);
            return;
        }

        var menu = new RadarContextMenu();
        foreach (var call in _targetCalls)
        {
            var target = call.Target;
            menu.AddItem(call.Name, call.Busy ? null : () =>
                {
                    OnRadarCall?.Invoke(target);
                    CloseCallMenu();
                },
                call.Busy ? Loc.GetString("shuttle-radar-menu-unreachable") : null);
        }

        _callMenu = menu;
        menu.OpenAt(_callButton.GlobalPosition + new System.Numerics.Vector2(0f, _callButton.Size.Y));
    }

    private void CloseCallMenu()
    {
        if (_callMenu == null)
            return;

        _callMenu.Close();
        _callMenu.Orphan();
        _callMenu = null;
    }
}
