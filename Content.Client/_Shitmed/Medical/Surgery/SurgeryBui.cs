// LuaM: surgery window rework - doll part picker + operation list with required tools
using System.Linq;
using System.Numerics;
using Content.Client._LuaM.Surgery;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared.Body.Part;
using JetBrains.Annotations;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Prototypes;

namespace Content.Client._Shitmed.Medical.Surgery;

[UsedImplicitly]
public sealed partial class SurgeryBui : BoundUserInterface
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private ILocalizationManager _loc = default!;

    private static readonly Color CompleteColor = Color.FromHex("#7bd36f");
    private static readonly Color PendingColor = Color.FromHex("#8a8a94");
    private static readonly Color RequirementColor = Color.FromHex("#e0b45a");

    private readonly SurgerySystem _system;

    [ViewVariables]
    private SurgeryOperationWindow? _window;
    private EntityUid? _part;
    private EntProtoId? _expanded;
    private Dictionary<NetEntity, List<EntProtoId>> _choices = new();

    public SurgeryBui(EntityUid owner, Enum uiKey) : base(owner, uiKey) => _system = _entities.System<SurgerySystem>();

    protected override void ReceiveMessage(BoundUserInterfaceMessage message)
    {
        if (_window is null || message is not SurgeryBuiRefreshMessage)
            return;

        RebuildOperations();
    }

    protected override void UpdateState(BoundUserInterfaceState state)
    {
        if (state is not SurgeryBuiState s)
            return;

        Update(s);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
            _window?.Orphan();
    }

    private bool CanOperate()
    {
        return _entities.TryGetComponent(_player.LocalEntity, out SurgeryTargetComponent? target) && target.CanOperate;
    }

    private void Update(SurgeryBuiState state)
    {
        if (!CanOperate())
            return;

        _choices = state.Choices;

        if (_window == null)
        {
            _window = new SurgeryOperationWindow();
            _window.OnClose += Close;
            _window.Title = Loc.GetString("luam-surgery-ui-window-title-patient", ("patient", _entities.GetComponent<MetaDataComponent>(Owner).EntityName));
            _window.Doll.PartClicked += SelectPart;
            _window.Doll.HoverChanged += _ => UpdatePartLabel();
        }

        var parts = new List<EntityUid>();
        foreach (var netPart in _choices.Keys)
        {
            if (_entities.TryGetEntity(netPart, out var part) && _entities.HasComponent<BodyPartComponent>(part))
                parts.Add(part.Value);
        }
        parts.Sort((a, b) => PartScore(a) - PartScore(b));

        if (_part != null && !parts.Contains(_part.Value))
        {
            _part = null;
            _expanded = null;
        }

        _window.Doll.Rebuild(Owner, parts);
        _window.Doll.Selected = _part;

        _window.ExtraParts.RemoveAllChildren();
        foreach (var part in parts)
        {
            if (_window.Doll.HasZone(part))
                continue;

            var button = new Button
            {
                Text = PartName(part),
                ToggleMode = true,
                Pressed = part == _part,
                StyleClasses = { "OpenBoth" },
            };
            button.OnPressed += _ => SelectPart(part);
            _window.ExtraParts.AddChild(button);
        }

        UpdatePartLabel();
        RebuildOperations();

        if (!_window.IsOpen)
            _window.OpenCentered();
    }

    private int PartScore(EntityUid part)
    {
        var comp = _entities.GetComponent<BodyPartComponent>(part);
        return comp.PartType switch
        {
            BodyPartType.Head => 1,
            BodyPartType.Torso => 2,
            BodyPartType.Arm => 3,
            BodyPartType.Hand => 4,
            BodyPartType.Leg => 5,
            BodyPartType.Foot => 6,
            BodyPartType.Tail => 7,
            _ => 8,
        } * 3 + (int) comp.Symmetry;
    }

    private string PartName(EntityUid part) => _entities.GetComponent<MetaDataComponent>(part).EntityName;

    private void SelectPart(EntityUid part)
    {
        if (_window == null)
            return;

        if (_part != part)
            _expanded = null;

        _part = part;
        _window.Doll.Selected = part;
        foreach (var child in _window.ExtraParts.Children)
        {
            if (child is Button button)
                button.Pressed = button.Text == PartName(part);
        }

        UpdatePartLabel();
        RebuildOperations();
    }

    private void UpdatePartLabel()
    {
        if (_window == null)
            return;

        var shown = _window.Doll.Hovered ?? _part;
        _window.PartLabel.Text = shown != null ? PartName(shown.Value) : Loc.GetString("luam-surgery-ui-no-part");
        _window.HintLabel.Visible = _part == null;
    }

    private void RebuildOperations()
    {
        if (_window == null)
            return;

        var list = _window.Operations;
        list.RemoveAllChildren();

        if (_part is not { } part
            || !_entities.TryGetNetEntity(part, out var netPart)
            || !_choices.TryGetValue(netPart.Value, out var surgeryIds))
        {
            _window.OperationsHeader.Text = Loc.GetString("luam-surgery-ui-operations");
            list.AddChild(new Label
            {
                Text = Loc.GetString("luam-surgery-ui-pick-part"),
                FontColorOverride = PendingColor,
                Margin = new Thickness(4, 8),
            });
            return;
        }

        _window.OperationsHeader.Text = Loc.GetString("luam-surgery-ui-operations-part", ("part", PartName(part)));

        var surgeries = new List<(Entity<SurgeryComponent> Ent, EntProtoId Id, string Name)>();
        foreach (var surgeryId in surgeryIds)
        {
            if (_system.GetSingleton(surgeryId) is not { } surgery
                || !_entities.TryGetComponent(surgery, out SurgeryComponent? comp))
                continue;

            surgeries.Add(((surgery, comp), surgeryId, _entities.GetComponent<MetaDataComponent>(surgery).EntityName));
        }

        surgeries.Sort((a, b) =>
        {
            var priority = a.Ent.Comp.Priority.CompareTo(b.Ent.Comp.Priority);
            return priority != 0 ? priority : string.Compare(a.Name, b.Name, StringComparison.Ordinal);
        });

        if (surgeries.Count == 0)
        {
            list.AddChild(new Label
            {
                Text = Loc.GetString("luam-surgery-ui-no-operations"),
                FontColorOverride = PendingColor,
                Margin = new Thickness(4, 8),
            });
            return;
        }

        foreach (var surgery in surgeries)
        {
            var expanded = _expanded == surgery.Id;
            var header = new Button
            {
                ToggleMode = true,
                Pressed = expanded,
                HorizontalExpand = true,
                Margin = new Thickness(0, 1),
                StyleClasses = { "OpenBoth" },
            };
            var headerBox = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
            headerBox.AddChild(new Label { Text = expanded ? "▾" : "▸", MinWidth = 16 });
            headerBox.AddChild(new Label { Text = surgery.Name, HorizontalExpand = true, ClipText = true });
            headerBox.AddChild(ToolStrip(surgery.Ent.Comp.Steps));
            header.AddChild(headerBox);

            var id = surgery.Id;
            header.OnPressed += _ =>
            {
                _expanded = _expanded == id ? (EntProtoId?) null : id;
                RebuildOperations();
            };
            list.AddChild(header);

            if (!expanded)
                continue;

            var body = new BoxContainer
            {
                Orientation = BoxContainer.LayoutOrientation.Vertical,
                Margin = new Thickness(16, 2, 0, 6),
            };
            AddSurgerySteps(body, part, netPart.Value, surgery.Ent, surgery.Id, 0);
            list.AddChild(body);
        }
    }

    private void AddSurgerySteps(BoxContainer container, EntityUid part, NetEntity netPart, Entity<SurgeryComponent> surgery, EntProtoId surgeryId, int depth)
    {
        var next = _system.GetNextStep(Owner, part, surgery);

        if (depth < 4
            && surgery.Comp.Requirement is { } requirementId
            && _system.GetSingleton(requirementId) is { } requirement
            && _entities.TryGetComponent(requirement, out SurgeryComponent? requirementComp))
        {
            var requirementName = _entities.GetComponent<MetaDataComponent>(requirement).EntityName;
            var requirementDone = _system.GetNextStep(Owner, part, requirement) == null;

            container.AddChild(new Label
            {
                Text = requirementDone
                    ? Loc.GetString("luam-surgery-ui-requirement-done", ("surgery", requirementName))
                    : Loc.GetString("luam-surgery-ui-requirement", ("surgery", requirementName)),
                FontColorOverride = requirementDone ? CompleteColor : RequirementColor,
                Margin = new Thickness(0, 2, 0, 2),
            });

            if (!requirementDone)
            {
                var nested = new BoxContainer
                {
                    Orientation = BoxContainer.LayoutOrientation.Vertical,
                    Margin = new Thickness(12, 0, 0, 4),
                };
                AddSurgerySteps(nested, part, netPart, (requirement, requirementComp), requirementId, depth + 1);
                container.AddChild(nested);
            }
        }

        for (var i = 0; i < surgery.Comp.Steps.Count; i++)
        {
            var stepId = surgery.Comp.Steps[i];
            if (_system.GetSingleton(stepId) is not { } step)
                continue;

            var status = StepStatus.Incomplete;
            if (next == null)
                status = StepStatus.Complete;
            else if (next.Value.Surgery.Owner != surgery.Owner)
                status = StepStatus.Incomplete;
            else if (next.Value.Step == i)
                status = StepStatus.Next;
            else if (i < next.Value.Step)
                status = StepStatus.Complete;

            container.AddChild(StepRow(step, stepId, i + 1, status, part, netPart, surgeryId));
        }
    }

    private Control StepRow(EntityUid step, EntProtoId stepId, int number, StepStatus status, EntityUid part, NetEntity netPart, EntProtoId surgeryId)
    {
        var button = new Button
        {
            HorizontalExpand = true,
            Disabled = status != StepStatus.Next,
            Margin = new Thickness(0, 1),
            StyleClasses = { "OpenBoth" },
        };

        var color = status switch
        {
            StepStatus.Complete => CompleteColor,
            StepStatus.Next => Color.White,
            _ => PendingColor,
        };

        var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 6 };
        row.AddChild(new Label
        {
            Text = status == StepStatus.Complete ? "✓" : $"{number}.",
            FontColorOverride = color,
            MinWidth = 20,
            VerticalAlignment = Control.VAlignment.Center,
        });
        row.AddChild(new Label
        {
            Text = _entities.GetComponent<MetaDataComponent>(step).EntityName,
            FontColorOverride = color,
            HorizontalExpand = true,
            ClipText = true,
            VerticalAlignment = Control.VAlignment.Center,
        });
        row.AddChild(new TextureRect
        {
            Texture = StepIcon(step),
            Stretch = TextureRect.StretchMode.KeepAspectCentered,
            SetSize = new Vector2(32, 32),
            Modulate = status == StepStatus.Incomplete ? new Color(1f, 1f, 1f, 0.6f) : Color.White,
        });
        row.AddChild(new Label
        {
            Text = ToolName(step),
            FontColorOverride = color,
            MinWidth = 140,
            VerticalAlignment = Control.VAlignment.Center,
        });
        button.AddChild(row);

        if (status == StepStatus.Next
            && _player.LocalEntity is { } player
            && !_system.CanPerformStep(player, Owner, part, step, false, out var popup, out _, out _))
            button.ToolTip = popup;

        button.OnPressed += _ => SendMessage(new SurgeryStepChosenBuiMsg(netPart, surgeryId, stepId, false));
        return button;
    }

    private Control ToolStrip(List<EntProtoId> steps)
    {
        var strip = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal };
        foreach (var stepId in steps)
        {
            if (_system.GetSingleton(stepId) is not { } step || StepIcon(step) is not { } icon)
                continue;

            strip.AddChild(new TextureRect
            {
                Texture = icon,
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                SetSize = new Vector2(20, 20),
                ToolTip = ToolName(step),
                MouseFilter = Control.MouseFilterMode.Pass,
            });
        }
        return strip;
    }

    private Texture? StepIcon(EntityUid step)
    {
        return _entities.TryGetComponent(step, out SpriteComponent? sprite) ? sprite.Icon?.Default : null;
    }

    private string ToolName(EntityUid step)
    {
        if (!_entities.TryGetComponent(step, out SurgeryStepComponent? comp) || comp.Tool == null || comp.Tool.Count == 0)
            return Loc.GetString("luam-surgery-tool-none");

        var names = comp.Tool.Keys.Select(key =>
            _loc.TryGetString($"luam-surgery-tool-{key.ToLowerInvariant()}", out var name) ? name : key);
        return string.Join(" / ", names);
    }

    private enum StepStatus
    {
        Next,
        Complete,
        Incomplete
    }
}
