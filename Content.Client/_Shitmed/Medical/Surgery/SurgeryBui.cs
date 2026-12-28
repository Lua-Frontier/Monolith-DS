// SCM: surgery window rework - doll part picker + operation list with required tools, in the look of the shuttle console
using Content.Shared._SCM.Surgery; // SCM
using Content.Shared.Corvax.TTS; // SCM
using System.Linq;
using System.Numerics;
using Content.Client._SCM.Surgery;
using Content.Client._SCM.UserInterface.Hud;
using Content.Client.Stylesheets;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared.Body.Part;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using JetBrains.Annotations;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Client.ResourceManagement;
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
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;

    private readonly SurgerySystem _system;

    [ViewVariables]
    private SurgeryOperationWindow? _window;
    private EntityUid? _part;
    private EntProtoId? _expanded;
    private Dictionary<NetEntity, List<EntProtoId>> _choices = new();
    private readonly List<(Button Button, EntityUid Part)> _extraButtons = new();
    private readonly List<EntityUid> _started = new();

    private Font? _nameFont;
    private Font? _monoFont;

    public SurgeryBui(EntityUid owner, Enum uiKey) : base(owner, uiKey) => _system = _entities.System<SurgerySystem>();

    private Font NameFont => _nameFont ??= LobbyHudStyles.UiFont(_resources, 11, "Medium");
    private Font MonoFont => _monoFont ??= LobbyHudStyles.MonoFont(_resources, 8);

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
            var patient = _entities.GetComponent<MetaDataComponent>(Owner).EntityName;
            _window = new SurgeryOperationWindow();
            _window.OnClose += Close;
            _window.Title = Loc.GetString("scm-surgery-ui-window-title-patient", ("patient", patient)).ToUpperInvariant();
            _window.PatientName.Text = patient;
            _window.PatientInfo.Text = PatientInfo().ToUpperInvariant();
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
        _extraButtons.Clear();
        foreach (var part in parts)
        {
            if (_window.Doll.HasZone(part))
                continue;

            var button = new Button
            {
                Text = (_window.Doll.ShortName(part) ?? PartName(part)).ToUpperInvariant(),
                ToolTip = PartName(part),
                ToggleMode = true,
                Pressed = part == _part,
                MinHeight = 22,
                StyleClasses = { ConsoleStyles.StickToggle },
            };
            button.OnPressed += _ => SelectPart(part);
            _window.ExtraParts.AddChild(button);
            _extraButtons.Add((button, part));
        }
        _window.ExtraBox.Visible = _extraButtons.Count > 0;

        UpdatePartLabel();
        RebuildOperations();

        if (!_window.IsOpen)
            _window.OpenCentered();
    }

    private string PatientInfo()
    {
        if (_entities.TryGetComponent(Owner, out HumanoidAppearanceComponent? humanoid)
            && _prototypes.TryIndex(humanoid.Species, out var species))
            return Loc.GetString("scm-surgery-ui-patient-species", ("species", Loc.GetString(species.Name)));

        return Loc.GetString("scm-surgery-ui-patient");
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
        foreach (var (button, buttonPart) in _extraButtons)
        {
            button.Pressed = buttonPart == part;
        }

        UpdatePartLabel();
        RebuildOperations();
    }

    private void UpdatePartLabel()
    {
        if (_window == null)
            return;

        var shown = _window.Doll.Hovered ?? _part;
        _window.PartLabel.Text = (shown != null ? PartName(shown.Value) : Loc.GetString("scm-surgery-ui-doll-hint")).ToUpperInvariant();
        _window.PartLabel.FontColorOverride = shown != null ? HudPalette.Fg : HudPalette.TextDim;
    }

    private (int Done, SurgeryProgress Progress) Progress(EntityUid part, Entity<SurgeryComponent> surgery)
    {
        var next = _system.GetNextStep(Owner, part, surgery);
        if (next == null)
            return (surgery.Comp.Steps.Count, SurgeryProgress.Finished);

        if (next.Value.Surgery.Owner != surgery.Owner)
            return (0, SurgeryProgress.None);

        return (next.Value.Step, next.Value.Step > 0 ? SurgeryProgress.Started : SurgeryProgress.None);
    }

    private void UpdateStarted()
    {
        if (_window == null)
            return;

        _started.Clear();
        foreach (var (netPart, surgeryIds) in _choices)
        {
            if (!_entities.TryGetEntity(netPart, out var part))
                continue;

            foreach (var surgeryId in surgeryIds)
            {
                if (_system.GetSingleton(surgeryId) is not { } surgery
                    || !_entities.TryGetComponent(surgery, out SurgeryComponent? comp)
                    || Progress(part.Value, (surgery, comp)).Progress != SurgeryProgress.Started)
                    continue;

                _started.Add(part.Value);
                break;
            }
        }

        _window.Doll.SetStarted(_started);
    }

    private void RebuildOperations()
    {
        if (_window == null)
            return;

        UpdateStarted();

        var list = _window.Operations;
        list.RemoveAllChildren();

        if (_part is not { } part
            || !_entities.TryGetNetEntity(part, out var netPart)
            || !_choices.TryGetValue(netPart.Value, out var surgeryIds))
        {
            _window.OperationsHeader.Text = Loc.GetString("scm-surgery-ui-no-part").ToUpperInvariant();
            _window.OperationsHeader.FontColorOverride = HudPalette.TextDim;
            _window.AvailableLabel.Visible = false;
            list.AddChild(Notice(Loc.GetString("scm-surgery-ui-pick-part")));
            return;
        }

        _window.OperationsHeader.Text = PartName(part).ToUpperInvariant();
        _window.OperationsHeader.FontColorOverride = null;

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

        _window.AvailableLabel.Visible = true;
        _window.AvailableLabel.Text = Loc.GetString("scm-surgery-ui-available", ("count", surgeries.Count)).ToUpperInvariant();

        if (surgeries.Count == 0)
        {
            list.AddChild(Notice(Loc.GetString("scm-surgery-ui-no-operations")));
            return;
        }

        foreach (var surgery in surgeries)
        {
            var expanded = _expanded == surgery.Id;
            var (done, progress) = Progress(part, surgery.Ent);
            var accent = expanded
                ? HudPalette.Fg
                : progress switch
                {
                    SurgeryProgress.Finished => HudPalette.Good,
                    SurgeryProgress.Started => HudPalette.Caution,
                    _ => HudPalette.Offline,
                };

            var header = new ContainerButton
            {
                ToggleMode = true,
                Pressed = expanded,
                HorizontalExpand = true,
                MinHeight = 32,
                StyleClasses = { ConsoleStyles.Thin },
            };
            var headerBox = new BoxContainer
            {
                Orientation = BoxContainer.LayoutOrientation.Horizontal,
                SeparationOverride = 8,
                VerticalAlignment = Control.VAlignment.Center,
            };
            headerBox.AddChild(Lamp(accent, 14));
            headerBox.AddChild(new Label
            {
                Text = surgery.Name,
                FontOverride = NameFont,
                FontColorOverride = expanded ? HudPalette.Cream : HudPalette.Text,
                HorizontalExpand = true,
                ClipText = true,
                VAlign = Label.VAlignMode.Center,
            });
            headerBox.AddChild(new Label
            {
                Text = $"{done}/{surgery.Ent.Comp.Steps.Count}",
                FontOverride = MonoFont,
                FontColorOverride = progress == SurgeryProgress.None && !expanded ? HudPalette.TextDim : accent,
                VAlign = Label.VAlignMode.Center,
            });
            headerBox.AddChild(ToolStrip(part, surgery.Ent.Comp.Steps)); // SCM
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
                Margin = new Thickness(8, 1, 0, 6),
            };
            AddSurgerySteps(body, part, netPart.Value, surgery.Ent, surgery.Id, 0);
            list.AddChild(body);
        }
    }

    private Label Notice(string text)
    {
        return new Label
        {
            Text = text,
            FontOverride = NameFont,
            FontColorOverride = HudPalette.TextDim,
            Margin = new Thickness(6, 8),
        };
    }

    private static PanelContainer Lamp(Color color, float height)
    {
        return new PanelContainer
        {
            SetSize = new Vector2(4, height),
            VerticalAlignment = Control.VAlignment.Center,
            PanelOverride = new StyleBoxFlat { BackgroundColor = color },
        };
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

            var line = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 6 };
            line.AddChild(new SurgeryTimelineMarker());
            if (!requirementDone)
                line.AddChild(new HudShape { Status = HudStatus.Caution, SetSize = new Vector2(9, 9) });
            line.AddChild(new Label
            {
                Text = (requirementDone
                    ? Loc.GetString("scm-surgery-ui-requirement-done", ("surgery", requirementName))
                    : Loc.GetString("scm-surgery-ui-requirement", ("surgery", requirementName))).ToUpperInvariant(),
                FontOverride = MonoFont,
                FontColorOverride = requirementDone ? HudPalette.Good : HudPalette.Caution,
                ClipText = true,
                HorizontalExpand = true,
                Margin = new Thickness(0, 5),
            });
            container.AddChild(line);

            if (!requirementDone)
            {
                var nested = new BoxContainer
                {
                    Orientation = BoxContainer.LayoutOrientation.Vertical,
                    Margin = new Thickness(14, 0, 0, 2),
                };
                AddSurgerySteps(nested, part, netPart, (requirement, requirementComp), requirementId, depth + 1);
                container.AddChild(nested);
            }
        }

        var total = surgery.Comp.Steps.Count;
        for (var i = 0; i < total; i++)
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

            // SCM-start
            if (status == StepStatus.Next && _entities.TryGetComponent<SCMVocalCordsComponent>(part, out var cords)
                && cords.Operation == SCMVocalOperation.TuneCords && cords.Step == 2
                && _entities.TryGetComponent<SCMVocalSurgeryComponent>(surgery.Owner, out var operation)
                && operation.Operation == SCMVocalOperation.TuneCords)
            {
                var selector = new OptionButton { HorizontalExpand = true };
                selector.AddItem(Loc.GetString("scm-surgery-select-voice"));
                var voices = _prototypes.EnumeratePrototypes<TTSVoicePrototype>()
                    .Where(v => v.RoundStart).OrderBy(v => Loc.GetString(v.Name)).ToList();
                for (var j = 0; j < voices.Count; j++)
                {
                    selector.AddItem(Loc.GetString(voices[j].Name));
                    if (voices[j].ID == cords.Voice)
                        selector.SelectId(j + 1);
                }

                selector.OnItemSelected += item =>
                {
                    if (item.Id > 0)
                        SendMessage(new SCMChooseVoiceMessage(netPart, voices[item.Id - 1].ID));
                };
                container.AddChild(selector);
            }
            // SCM-end
            container.AddChild(StepRow(step, stepId, i + 1, total, status, part, netPart, surgeryId));
        }
    }

    private Control StepRow(EntityUid step, EntProtoId stepId, int number, int total, StepStatus status, EntityUid part, NetEntity netPart, EntProtoId surgeryId)
    {
        var (accent, text, border, background) = status switch
        {
            StepStatus.Complete => (HudPalette.Good, HudPalette.Good, StyleBoxLamp.Mix(HudPalette.Good, HudPalette.LineDim, 0.35f), HudPalette.Background),
            StepStatus.Next => (HudPalette.Fg, HudPalette.Cream, StyleBoxLamp.Mix(HudPalette.Fg, HudPalette.Border, 0.45f), StyleBoxLamp.Mix(HudPalette.Fg, HudPalette.Background, 0.08f)),
            _ => (HudPalette.Offline, HudPalette.TextDim, HudPalette.LineDim, HudPalette.Background),
        };

        var panel = new PanelContainer
        {
            HorizontalExpand = true,
            MinHeight = 38,
            Margin = new Thickness(0, 2),
            PanelOverride = new StyleBoxFlat
            {
                BackgroundColor = background,
                BorderColor = border,
                BorderThickness = new Thickness(1),
            },
        };

        var row = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 8 };
        row.AddChild(new PanelContainer
        {
            SetWidth = 2,
            VerticalExpand = true,
            PanelOverride = new StyleBoxFlat { BackgroundColor = status == StepStatus.Next ? HudPalette.Fg : Color.Transparent },
        });
        row.AddChild(new Label
        {
            Text = status == StepStatus.Complete ? "✓" : $"{number:00}/{total:00}",
            FontOverride = MonoFont,
            FontColorOverride = text,
            MinWidth = 34,
            VAlign = Label.VAlignMode.Center,
        });
        row.AddChild(new TextureRect
        {
            Texture = StepIcon(part, step), // SCM
            Stretch = TextureRect.StretchMode.KeepAspectCentered,
            SetSize = new Vector2(32, 32),
            VerticalAlignment = Control.VAlignment.Center,
            Modulate = status == StepStatus.Incomplete ? new Color(1f, 1f, 1f, 0.55f) : Color.White,
        });
        row.AddChild(new Label
        {
            // SCM-start
            Text = _system.GetEngineeringStepTool(Owner, part, step) is { } tool
                ? Loc.GetString($"scm-ipc-surgery-{tool.ToLowerInvariant()}")
                : _entities.GetComponent<MetaDataComponent>(step).EntityName,
            // SCM-end
            FontOverride = NameFont,
            FontColorOverride = text,
            HorizontalExpand = true,
            ClipText = true,
            VAlign = Label.VAlignMode.Center,
        });
        row.AddChild(new Label
        {
            Text = ToolName(part, step).ToUpperInvariant(), // SCM
            FontOverride = MonoFont,
            FontColorOverride = status == StepStatus.Incomplete ? HudPalette.Offline : HudPalette.TextDim,
            SetWidth = 118,
            ClipText = true,
            VAlign = Label.VAlignMode.Center,
            Margin = new Thickness(0, 0, status == StepStatus.Next ? 0 : 8, 0),
        });

        if (status == StepStatus.Next)
        {
            var perform = new Button
            {
                Text = Loc.GetString("scm-surgery-ui-perform").ToUpperInvariant(),
                ToggleMode = true,
                Pressed = true,
                VerticalAlignment = Control.VAlignment.Center,
                Margin = new Thickness(0, 0, 6, 0),
                StyleClasses = { ConsoleStyles.Button, ConsoleStyles.Green },
            };

            if (_player.LocalEntity is { } player
                && !_system.CanPerformStep(player, Owner, part, step, false, out var popup, out _, out _))
                perform.ToolTip = popup;

            // SCM-start
            if (stepId.Id == "SCMFixCords" &&
                (!_entities.TryGetComponent<SCMVocalCordsComponent>(part, out var cords) || cords.Voice == null))
                perform.Disabled = true;
            // SCM-end
            perform.OnPressed += _ =>
            {
                perform.Pressed = true;
                SendMessage(new SurgeryStepChosenBuiMsg(netPart, surgeryId, stepId, false));
            };
            row.AddChild(perform);
        }

        panel.AddChild(row);

        var line = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, SeparationOverride = 6 };
        line.AddChild(new SurgeryTimelineMarker { Marker = accent });
        line.AddChild(panel);
        return line;
    }

    private Control ToolStrip(EntityUid part, List<EntProtoId> steps) // SCM
    {
        var strip = new BoxContainer { Orientation = BoxContainer.LayoutOrientation.Horizontal, VerticalAlignment = Control.VAlignment.Center };
        foreach (var stepId in steps)
        {
            if (_system.GetSingleton(stepId) is not { } step || StepIcon(part, step) is not { } icon) // SCM
                continue;

            strip.AddChild(new TextureRect
            {
                Texture = icon,
                Stretch = TextureRect.StretchMode.KeepAspectCentered,
                SetSize = new Vector2(22, 22),
                ToolTip = ToolName(part, step), // SCM
                MouseFilter = Control.MouseFilterMode.Pass,
            });
        }
        return strip;
    }

    // SCM-start
    private Texture? StepIcon(EntityUid part, EntityUid step)
    {
        if (_system.GetEngineeringStepTool(Owner, part, step) is { } tool)
            return _entities.System<SpriteSystem>().GetPrototypeIcon(tool).Default;
        // SCM-end
        return _entities.TryGetComponent(step, out SpriteComponent? sprite) ? sprite.Icon?.Default : null;
    }

    private string ToolName(EntityUid part, EntityUid step) // SCM
    {
        if (!_entities.TryGetComponent(step, out SurgeryStepComponent? comp) || comp.Tool == null || comp.Tool.Count == 0)
            return Loc.GetString("scm-surgery-tool-none");

        // SCM-start
        var names = comp.Tool.Keys.Select(key => _system.GetEngineeringTool(Owner, part, step, key) is { } tool
            ? _prototypes.Index<EntityPrototype>(tool).Name
            : _loc.TryGetString($"scm-surgery-tool-{key.ToLowerInvariant()}", out var name) ? name : key);
        // SCM-end
        return string.Join(" / ", names);
    }

    private enum StepStatus
    {
        Next,
        Complete,
        Incomplete
    }

    private enum SurgeryProgress
    {
        None,
        Started,
        Finished,
    }
}
