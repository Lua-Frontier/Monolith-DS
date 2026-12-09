using System.Linq;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared.Administration.Logs;
using Content.Shared.Bed.Sleep;
using Content.Shared.Body.Part;
using Content.Shared.Body.Systems;
using Content.Shared.Buckle.Components;
using Content.Shared.Database;
using Content.Shared.DeviceLinking.Events;
using Content.Shared.Hands.Components;
using Content.Shared.Hands.EntitySystems;
using Content.Shared.Labels.EntitySystems;
using Content.Shared.Mobs.Systems;
using Content.Shared.Storage;
using Content.Shared.Storage.EntitySystems;
using Content.Shared.Whitelist;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Shared._LuaM.Autodoc;

public abstract partial class SharedAutodocSystem : EntitySystem
{
    [Dependency] protected IGameTiming Timing = default!;
    [Dependency] private ISharedAdminLogManager _adminLogger = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private EntityWhitelistSystem _whitelist = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedBodySystem _body = default!;
    [Dependency] private SharedHandsSystem _hands = default!;
    [Dependency] private SharedLabelSystem _label = default!;
    [Dependency] private SharedStorageSystem _storage = default!;
    [Dependency] private SharedSurgerySystem _surgery = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private List<EntProtoId<SurgeryComponent>>? _allSurgeries;

    public IReadOnlyList<EntProtoId<SurgeryComponent>> AllSurgeries => _allSurgeries ??= CollectSurgeries();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);

        SubscribeLocalEvent<AutodocComponent, NewLinkEvent>(OnNewLink);
        SubscribeLocalEvent<AutodocComponent, PortDisconnectedEvent>(OnPortDisconnected);
        Subs.BuiEvents<AutodocComponent>(AutodocUiKey.Key, s =>
        {
            s.Event<AutodocCreateProgramMessage>(OnCreateProgram);
            s.Event<AutodocToggleProgramSafetyMessage>(OnToggleProgramSafety);
            s.Event<AutodocRemoveProgramMessage>(OnRemoveProgram);
            s.Event<AutodocAddStepMessage>(OnAddStep);
            s.Event<AutodocRemoveStepMessage>(OnRemoveStep);
            s.Event<AutodocStartMessage>(OnStart);
            s.Event<AutodocStopMessage>(OnStop);
        });

        SubscribeLocalEvent<ActiveAutodocComponent, SurgeryStepPerformedEvent>(OnSurgeryStep);
        SubscribeLocalEvent<ActiveAutodocComponent, SurgeryStepFailedEvent>(OnSurgeryStepFailed);
        SubscribeLocalEvent<ActiveAutodocComponent, ComponentShutdown>(OnActiveShutdown);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<EntityPrototype>())
            _allSurgeries = null;
    }

    private List<EntProtoId<SurgeryComponent>> CollectSurgeries()
    {
        var list = new List<EntProtoId<SurgeryComponent>>();
        foreach (var proto in ProtoMan.EnumeratePrototypes<EntityPrototype>())
        {
            if (proto.Abstract || !proto.HasComp<SurgeryComponent>(EntityManager.ComponentFactory))
                continue;

            list.Add(new EntProtoId<SurgeryComponent>(proto.ID));
        }

        return list;
    }

    private void OnNewLink(Entity<AutodocComponent> ent, ref NewLinkEvent args)
    {
        if (args.SinkPort != ent.Comp.OperatingTablePort || !HasComp<OperatingTableComponent>(args.Source))
            return;

        ent.Comp.OperatingTable = args.Source;
        Dirty(ent);
    }

    private void OnPortDisconnected(Entity<AutodocComponent> ent, ref PortDisconnectedEvent args)
    {
        if (args.Port != ent.Comp.OperatingTablePort)
            return;

        ent.Comp.OperatingTable = null;
        Dirty(ent);
    }

    private void OnCreateProgram(Entity<AutodocComponent> ent, ref AutodocCreateProgramMessage args)
    {
        CreateProgram(ent, args.Title);
    }

    private void OnToggleProgramSafety(Entity<AutodocComponent> ent, ref AutodocToggleProgramSafetyMessage args)
    {
        if (IsActive(ent) || args.Program < 0 || args.Program >= ent.Comp.Programs.Count)
            return;

        var program = ent.Comp.Programs[args.Program];
        program.SkipFailed ^= true;
        Dirty(ent);

        _adminLogger.Add(LogType.InteractActivate, LogImpact.Low, $"{ToPrettyString(args.Actor):user} toggled safety of autodoc program {program.Title}");
    }

    private void OnRemoveProgram(Entity<AutodocComponent> ent, ref AutodocRemoveProgramMessage args)
    {
        RemoveProgram(ent, args.Program);
    }

    private void OnAddStep(Entity<AutodocComponent> ent, ref AutodocAddStepMessage args)
    {
        if (!args.Step.Validate(ent, this))
        {
            Log.Warning($"User {ToPrettyString(args.Actor)} tried to add an invalid autodoc step!");
            return;
        }

        AddStep(ent, args.Program, args.Step, args.Index, args.Actor);
    }

    private void OnRemoveStep(Entity<AutodocComponent> ent, ref AutodocRemoveStepMessage args)
    {
        RemoveStep(ent, args.Program, args.Step);
    }

    private void OnStart(Entity<AutodocComponent> ent, ref AutodocStartMessage args)
    {
        StartProgram(ent, args.Program, args.Actor);
    }

    private void OnStop(Entity<AutodocComponent> ent, ref AutodocStopMessage args)
    {
        RemComp<ActiveAutodocComponent>(ent);
    }

    private void OnSurgeryStep(Entity<ActiveAutodocComponent> ent, ref SurgeryStepPerformedEvent args)
    {
        if (args.Complete || !args.Repeatable)
            ent.Comp.Waiting = false;
    }

    private void OnSurgeryStepFailed(Entity<ActiveAutodocComponent> ent, ref SurgeryStepFailedEvent args)
    {
        if (ent.Comp.LifeStage >= ComponentLifeStage.Stopping || !TryComp<AutodocComponent>(ent, out var comp) || ent.Comp.CurrentProgram >= comp.Programs.Count)
            return;

        var program = comp.Programs[ent.Comp.CurrentProgram];
        var error = Loc.GetString("autodoc-error-surgery-failed");
        ent.Comp.CurrentSurgery = null;
        ent.Comp.Final = false;
        ent.Comp.Waiting = false;
        if (program.SkipFailed)
        {
            Say(ent, Loc.GetString("autodoc-error", ("error", error)));
            ent.Comp.ProgramStep++;
        }
        else
        {
            Say(ent, Loc.GetString("autodoc-fatal-error", ("error", error)));
            RemCompDeferred<ActiveAutodocComponent>(ent);
        }
    }

    private void OnActiveShutdown(Entity<ActiveAutodocComponent> ent, ref ComponentShutdown args)
    {
        if (TryComp<AutodocComponent>(ent, out var comp))
            OnProgramStopped((ent.Owner, comp));
    }

    protected virtual void OnProgramStopped(Entity<AutodocComponent> ent)
    {
    }

    public bool IsSurgery(EntProtoId<SurgeryComponent> id)
    {
        return AllSurgeries.Contains(id);
    }

    public EntityUid? FindItem(EntityUid uid, string name)
    {
        if (!TryComp<StorageComponent>(uid, out var storage))
            return null;

        foreach (var item in storage.Container.ContainedEntities)
        {
            if (string.Equals(Name(item), name, StringComparison.OrdinalIgnoreCase))
                return item;
        }

        return null;
    }

    public EntityUid? FindItem(EntityUid uid, EntityWhitelist? whitelist)
    {
        if (!TryComp<StorageComponent>(uid, out var storage))
            return null;

        foreach (var item in storage.Container.ContainedEntities)
        {
            if (_whitelist.IsWhitelistPassOrNull(whitelist, item))
                return item;
        }

        return null;
    }

    public void GrabItemOrThrow(Entity<AutodocComponent, HandsComponent> ent, EntityUid item)
    {
        if (!_hands.TryPickup(ent, item, ent.Comp1.ItemSlot, checkActionBlocker: false, animate: false, handsComp: ent.Comp2))
            throw new AutodocError("hand-full");
    }

    public void StoreItemOrThrow(Entity<AutodocComponent, HandsComponent> ent)
    {
        var item = GetHeldOrThrow(ent);
        if (!_storage.Insert(ent, item, out _, playSound: false))
            throw new AutodocError("storage-full");
    }

    public EntityUid GetHeldOrThrow(Entity<AutodocComponent, HandsComponent> ent)
    {
        if (!_hands.TryGetHand(ent, ent.Comp1.ItemSlot, out var hand, ent.Comp2) || hand.HeldEntity is not { } item)
            throw new AutodocError("item-unavailable");

        return item;
    }

    public void LabelItem(EntityUid item, string label)
    {
        _label.Label(item, label);
    }

    public void DelayUpdate(EntityUid uid, TimeSpan delay)
    {
        if (TryComp<ActiveAutodocComponent>(uid, out var active))
            active.NextUpdate += delay;
    }

    public EntityUid? GetOperatingTable(Entity<AutodocComponent> ent)
    {
        if (ent.Comp.OperatingTable is { } linked && !TerminatingOrDeleted(linked))
            return linked;

        var xform = Transform(ent);
        if (!xform.Anchored)
            return null;

        EntityUid? best = null;
        var bestDistance = float.MaxValue;
        var coords = _transform.GetMapCoordinates(ent, xform);
        foreach (var table in _lookup.GetEntitiesInRange<OperatingTableComponent>(coords, ent.Comp.TableSearchRange, LookupFlags.Static))
        {
            var distance = (_transform.GetMapCoordinates(table).Position - coords.Position).LengthSquared();
            if (distance >= bestDistance)
                continue;

            best = table;
            bestDistance = distance;
        }

        return best;
    }

    public EntityUid? GetPatient(Entity<AutodocComponent> ent)
    {
        if (!TryComp<StrapComponent>(GetOperatingTable(ent), out var strap))
            return null;

        foreach (var buckled in strap.BuckledEntities)
        {
            if (HasComp<SurgeryTargetComponent>(buckled))
                return buckled;
        }

        return null;
    }

    public EntityUid GetPatientOrThrow(Entity<AutodocComponent> ent)
    {
        if (GetPatient(ent) is not { } patient)
            throw new AutodocError("missing-patient");

        return patient;
    }

    public EntityUid? FindPart(EntityUid patient, BodyPartType type, BodyPartSymmetry? symmetry)
    {
        foreach (var (part, _) in _body.GetBodyChildrenOfType(patient, type, symmetry: symmetry))
        {
            return part;
        }

        return null;
    }

    public bool StartSurgeryOrThrow(Entity<AutodocComponent> ent, EntityUid patient, EntityUid part, EntProtoId surgery)
    {
        if (ent.Comp.RequireSleeping && IsAwake(patient))
            throw new AutodocError("patient-unsedated");

        if (_surgery.GetSingleton(surgery) is not { } singleton)
            throw new AutodocError("reality-breaking");

        var comp = Comp<ActiveAutodocComponent>(ent);
        if (comp.Final || _surgery.GetNextStep(patient, part, singleton) is not { } pair)
            return false;

        var nextSurgery = pair.Surgery;
        if (MetaData(nextSurgery).EntityPrototype?.ID is not { } surgeryId)
            throw new AutodocError("reality-breaking");

        var index = pair.Step;
        var nextStep = nextSurgery.Comp.Steps[index];
        if (!_surgery.TryDoSurgeryStep(patient, part, ent, surgeryId, nextStep, out var error))
            throw new AutodocError($"step-invalid-{error}");

        comp.CurrentSurgery = (patient, part, surgery);
        comp.Waiting = true;
        comp.Final = surgeryId == surgery.Id && index == Comp<SurgeryComponent>(singleton).Steps.Count - 1;
        return true;
    }

    public bool IsAwake(EntityUid uid)
    {
        return _mobState.IsAlive(uid) && !HasComp<SleepingComponent>(uid);
    }

    public int? CreateProgram(Entity<AutodocComponent> ent, string title)
    {
        var index = ent.Comp.Programs.Count;
        if (IsActive(ent) || index >= ent.Comp.MaxPrograms)
            return null;

        title = title.Trim();
        if (string.IsNullOrEmpty(title) || title.Length > ent.Comp.MaxProgramTitleLength)
            return null;

        ent.Comp.Programs.Add(new AutodocProgram { Title = title });
        Dirty(ent);
        return index;
    }

    public bool RemoveProgram(Entity<AutodocComponent> ent, int index)
    {
        if (IsActive(ent) || index < 0 || index >= ent.Comp.Programs.Count)
            return false;

        ent.Comp.Programs.RemoveAt(index);
        Dirty(ent);
        return true;
    }

    public bool AddStep(Entity<AutodocComponent> ent, int programIndex, IAutodocStep step, int index, EntityUid user)
    {
        if (IsActive(ent) || programIndex < 0 || programIndex >= ent.Comp.Programs.Count)
            return false;

        var program = ent.Comp.Programs[programIndex];
        if (program.Steps.Count >= ent.Comp.MaxProgramSteps || index < 0 || index > program.Steps.Count)
            return false;

        program.Steps.Insert(index, step);
        Dirty(ent);

        _adminLogger.Add(LogType.InteractActivate, LogImpact.Low, $"{ToPrettyString(user):user} added step '{step.Title(ProtoMan)}' to autodoc program '{program.Title}'");
        return true;
    }

    public bool RemoveStep(Entity<AutodocComponent> ent, int programIndex, int step)
    {
        if (IsActive(ent) || programIndex < 0 || programIndex >= ent.Comp.Programs.Count)
            return false;

        var program = ent.Comp.Programs[programIndex];
        if (step < 0 || step >= program.Steps.Count)
            return false;

        program.Steps.RemoveAt(step);
        Dirty(ent);
        return true;
    }

    public bool IsActive(EntityUid uid)
    {
        return HasComp<ActiveAutodocComponent>(uid);
    }

    public bool StartProgram(Entity<AutodocComponent> ent, int index, EntityUid user)
    {
        if (IsActive(ent) || index < 0 || index >= ent.Comp.Programs.Count || GetPatient(ent) is not { } patient)
            return false;

        var active = EnsureComp<ActiveAutodocComponent>(ent);
        active.CurrentProgram = index;
        active.NextUpdate = Timing.CurTime + ent.Comp.UpdateDelay;

        _adminLogger.Add(LogType.InteractActivate, LogImpact.High, $"{ToPrettyString(user):user} started autodoc program '{ent.Comp.Programs[index].Title}' on {ToPrettyString(patient):patient}");
        return true;
    }

    public bool Proceed(Entity<AutodocComponent, ActiveAutodocComponent> ent)
    {
        if (ent.Comp2.Waiting)
            return false;

        if (ent.Comp2.CurrentProgram >= ent.Comp1.Programs.Count)
            return true;

        var program = ent.Comp1.Programs[ent.Comp2.CurrentProgram];
        try
        {
            if (ent.Comp2.CurrentSurgery is { } current)
            {
                if (StartSurgeryOrThrow((ent.Owner, ent.Comp1), current.Body, current.Part, current.Surgery))
                    return false;

                ent.Comp2.CurrentSurgery = null;
                ent.Comp2.Final = false;
                ent.Comp2.ProgramStep++;
            }

            var index = ent.Comp2.ProgramStep;
            if (index >= program.Steps.Count)
            {
                Say(ent, Loc.GetString("autodoc-program-completed"));
                return true;
            }

            var step = program.Steps[index];
            if (step.Run((ent.Owner, ent.Comp1, Comp<HandsComponent>(ent)), this))
                ent.Comp2.ProgramStep++;
            else
                ent.Comp2.Waiting = ent.Comp2.CurrentSurgery != null;
        }
        catch (AutodocError e)
        {
            ent.Comp2.CurrentSurgery = null;
            ent.Comp2.Final = false;
            ent.Comp2.Waiting = false;
            var error = Loc.GetString("autodoc-error-" + e.Message);
            if (program.SkipFailed)
            {
                Say(ent, Loc.GetString("autodoc-error", ("error", error)));
                ent.Comp2.ProgramStep++;
            }
            else
            {
                Say(ent, Loc.GetString("autodoc-fatal-error", ("error", error)));
                return true;
            }
        }

        return false;
    }

    public virtual void Say(EntityUid uid, string msg)
    {
    }

    public void SetSafety(Entity<AutodocComponent> ent, bool enabled)
    {
        if (enabled == ent.Comp.RequireSleeping)
            return;

        ent.Comp.RequireSleeping = enabled;
        Dirty(ent);
    }
}

public sealed class AutodocError(string message) : Exception(message);
