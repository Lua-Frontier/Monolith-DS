using Content.Server._NF.Construction.Components;
using Content.Server._NF.Tools.Components;
using Content.Server.Construction;
using Content.Server.Construction.Components;
using Content.Server.Stack;
using Content.Server.Storage.EntitySystems;
using Content.Shared.DoAfter;
using Content.Shared.Construction.Components;
using Content.Shared.Exchanger;
using Content.Shared.Examine; // SCM
using Content.Shared.Interaction;
using Content.Shared.Popups;
using Content.Shared.Storage;
using Robust.Shared.Containers;
using Robust.Shared.Utility;
using Content.Shared.Wires;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Collections;
using Robust.Shared.Prototypes;
using Content.Shared.Stacks;
using Content.Shared.Construction.Prototypes;
using Content.Server.Shuttles.Components; // SCM
using Content.Shared._SCM.PartExchanger; // SCM

namespace Content.Server._NF.Construction;

public sealed partial class PartExchangerSystem : EntitySystem
{
    [Dependency] private ExamineSystemShared _examine = default!; // SCM
    [Dependency] private SharedInteractionSystem _interaction = default!; // SCM
    [Dependency] private ConstructionSystem _construction = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private StorageSystem _storage = default!;
    [Dependency] private RpedPickupModeSystem _rpedPickupMode = default!; // SCM
    [Dependency] private StackSystem _stack = default!;
    [Dependency] private EntityManager _entity = default!;

    /// <inheritdoc/>
    public override void Initialize()
    {
        SubscribeLocalEvent<PartExchangerComponent, ThrusterExchangeEvent>(OnThrusterExchange); // SCM
        SubscribeLocalEvent<PartExchangerComponent, AfterInteractEvent>(OnAfterInteract);
        SubscribeLocalEvent<PartExchangerComponent, ExchangerDoAfterEvent>(OnDoAfter);
    }

    private struct UpgradePartState
    {
        public MachinePartComponent Part;
        public StackComponent? Stack;
        public bool InContainer;
    }

    private void OnDoAfter(EntityUid uid, PartExchangerComponent component, DoAfterEvent args)
    {
        if (args.Cancelled)
        {
            component.AudioStream = _audio.Stop(component.AudioStream);
            return;
        }

        if (args.Handled || args.Args.Target == null)
            return;

        if (!TryComp<StorageComponent>(uid, out var storage) || storage.Container == null)
            return;

        var partsByType = CollectParts(storage); // SCM

        // Exchange machine parts with the machine or frame.
        if (TryComp<MachineComponent>(args.Args.Target.Value, out var machine))
            TryExchangeMachineParts(machine, args.Args.Target.Value, uid, partsByType);
        else if (TryComp<MachineFrameComponent>(args.Args.Target.Value, out var machineFrame))
            TryConstructMachineParts(machineFrame, args.Args.Target.Value, uid, partsByType);

        args.Handled = true;
    }

    // SCM-start
    private Dictionary<ProtoId<MachinePartPrototype>, List<(EntityUid part, UpgradePartState state)>> CollectParts(StorageComponent storage)
    {
        var partsByType = new Dictionary<ProtoId<MachinePartPrototype>, List<(EntityUid, UpgradePartState)>>();

        // Insert the contained parts into a dictionary for indexing.
        // Note: these parts remain in the starting container.
        foreach (var item in storage.Container.ContainedEntities)
        {
            if (_construction.GetMachinePartState(item, out var partState))
            {
                UpgradePartState upgrade;
                upgrade.Part = partState.Part;
                upgrade.Stack = partState.Stack;
                upgrade.InContainer = true;

                var partType = upgrade.Part.PartType;
                if (!partsByType.ContainsKey(partType))
                    partsByType[partType] = new List<(EntityUid, UpgradePartState)>();
                partsByType[partType].Add((item, upgrade));
            }
        }

        return partsByType;
    }
    // SCM-end

    private void TryExchangeMachineParts(MachineComponent machine, EntityUid uid, EntityUid storageUid, Dictionary<ProtoId<MachinePartPrototype>, List<(EntityUid part, UpgradePartState state)>> partsByType)
    {
        var board = machine.BoardContainer.ContainedEntities.FirstOrNull();

        if (board == null || !TryComp<MachineBoardComponent>(board, out var macBoardComp))
            return;

        // Add all components in the machine to form a complete set of available components.
        foreach (var item in new ValueList<EntityUid>(machine.PartContainer.ContainedEntities)) //clone so don't modify during enumeration
        {
            if (_construction.GetMachinePartState(item, out var partState))
            {
                UpgradePartState upgrade;
                upgrade.Part = partState.Part;
                upgrade.Stack = partState.Stack;
                upgrade.InContainer = false;

                var partType = upgrade.Part.PartType;
                if (!partsByType.ContainsKey(partType))
                    partsByType[partType] = new List<(EntityUid, UpgradePartState)>();
                partsByType[partType].Add((item, upgrade));

                _container.RemoveEntity(uid, item);
            }
        }

        // Sort by rating in descending order (highest rated parts first)
        foreach (var (partKey, partList) in partsByType)
            partList.Sort((x, y) => y.state.Part.Rating.CompareTo(x.state.Part.Rating));

        var updatedParts = new List<(EntityUid id, MachinePartState state, int index)>();
        foreach (var (type, amount) in macBoardComp.Requirements)
        {
            if (partsByType.ContainsKey(type))
            {
                var partsNeeded = amount;
                int index = 0;
                foreach ((var part, var state) in partsByType[type])
                {
                    // No more space for components
                    if (partsNeeded <= 0)
                        break;

                    if (state.Stack is not null)
                    {
                        var count = state.Stack.Count;
                        // Entire stack is needed, add it to the things to bring over.
                        if (count <= partsNeeded)
                        {
                            MachinePartState partState;
                            partState.Part = state.Part;
                            partState.Stack = state.Stack;

                            updatedParts.Add((part, partState, index));
                            partsNeeded -= count;
                        }
                        else
                        {
                            // Partial stack is needed, split off what we need, ensure the new entry is moved.
                            EntityUid splitStack = _stack.Split(part, partsNeeded, Transform(uid).Coordinates, state.Stack) ?? EntityUid.Invalid;

                            if (splitStack == EntityUid.Invalid)
                                continue;

                            // Create a new MachinePartState out of our new entity
                            if (_construction.GetMachinePartState(splitStack, out var splitState))
                            {
                                updatedParts.Add((splitStack, splitState, -1)); // Use -1 for index, nothing to remove
                                partsNeeded = 0;
                            }
                        }
                    }
                    else
                    {
                        // Not a stack, move the single part.
                        MachinePartState partState;
                        partState.Part = state.Part;
                        partState.Stack = state.Stack;

                        updatedParts.Add((part, partState, index));
                        partsNeeded--;
                    }
                    // Adjust the index for parts being removed from the container.
                    index++;
                }
            }
        }

        // Move selected parts to the machine, removing them from the dictionary of contained parts.
        // Iterate through list backwards, remove later entries first (maintain validity of earlier indices).
        for (int i = updatedParts.Count - 1; i >= 0; i--)
        {
            var part = updatedParts[i];
            bool inserted = _container.Insert(part.id, machine.PartContainer);
            if (part.index >= 0)
                partsByType[part.state.Part.PartType].RemoveAt(part.index);
        }

        //Put the unused parts back into the container (if they aren't already there)
        foreach (var (partType, partSet) in partsByType)
        {
            foreach (var partState in partSet)
            {
                if (!partState.state.InContainer)
                {
                    _rpedPickupMode.IgnoreFilters = true; // SCM: replaced parts always go back into the RPED
                    _storage.Insert(storageUid, partState.part, out _, playSound: false);
                    _rpedPickupMode.IgnoreFilters = false; // SCM
                }
            }
        }
        _construction.RefreshParts(uid, machine);
    }

    private void TryConstructMachineParts(MachineFrameComponent machine, EntityUid uid, EntityUid storageEnt, Dictionary<ProtoId<MachinePartPrototype>, List<(EntityUid part, UpgradePartState state)>> partsByType)
    {
        var board = machine.BoardContainer.ContainedEntities.FirstOrNull();

        if (!machine.HasBoard || !TryComp<MachineBoardComponent>(board, out var macBoardComp))
            return;

        // Add all components in the machine to form a complete set of available components.
        foreach (var item in new ValueList<EntityUid>(machine.PartContainer.ContainedEntities)) //clone so don't modify during enumeration
        {
            if (_construction.GetMachinePartState(item, out var partState))
            {
                // Construct our entry
                UpgradePartState upgrade;
                upgrade.Part = partState.Part;
                upgrade.Stack = partState.Stack;
                upgrade.InContainer = false;

                // Add it to the table
                var partType = upgrade.Part.PartType;
                if (!partsByType.ContainsKey(partType))
                    partsByType[partType] = new List<(EntityUid, UpgradePartState)>();
                partsByType[partType].Add((item, upgrade));

                // Make sure the construction status is consistent with the removed parts.
                machine.Progress[partType] -= partState.Quantity();
                machine.Progress[partType] = int.Max(0, machine.Progress[partType]); // Ensure progress isn't negative.

                _container.RemoveEntity(uid, item);
            }
        }

        // Sort parts in descending order of rating (highest rated parts first)
        foreach (var partList in partsByType.Values)
            partList.Sort((x, y) => y.state.Part.Rating.CompareTo(x.state.Part.Rating));

        var updatedParts = new List<(EntityUid id, MachinePartState state, int index)>();
        foreach (var (type, amount) in macBoardComp.Requirements)
        {
            if (partsByType.ContainsKey(type))
            {
                var partsNeeded = amount;
                var index = 0;
                foreach ((var part, var state) in partsByType[type])
                {
                    // No more space for components
                    if (partsNeeded <= 0)
                        break;

                    if (state.Stack is not null)
                    {
                        var count = state.Stack.Count;
                        // Entire stack is needed, add it to the things to bring over.
                        if (count <= partsNeeded)
                        {
                            MachinePartState partState;
                            partState.Part = state.Part;
                            partState.Stack = state.Stack;

                            updatedParts.Add((part, partState, index));
                            partsNeeded -= count;
                        }
                        else
                        {
                            // Partial stack is needed, split off what we need, ensure the new entry is moved.
                            EntityUid splitStack = _stack.Split(part, partsNeeded, Transform(uid).Coordinates, state.Stack) ?? EntityUid.Invalid;

                            if (splitStack == EntityUid.Invalid)
                                continue;

                            // Create a new MachinePartState out of our new entity
                            if (_construction.GetMachinePartState(splitStack, out var splitState))
                            {
                                updatedParts.Add((splitStack, splitState, -1)); // New entity, nothing to remove, set index to -1 to flag this.
                                partsNeeded = 0;
                            }
                        }
                    }
                    else
                    {
                        // Not a stack, move the single part.
                        MachinePartState partState;
                        partState.Part = state.Part;
                        partState.Stack = state.Stack;

                        updatedParts.Add((part, partState, index));
                        partsNeeded--;
                    }
                    // Adjust the index for parts being removed from the container.
                    index++;
                }
            }
        }

        // Move selected parts to the machine, removing them from the dictionary of contained parts.
        // Iterate through list backwards, remove later entries first (maintain validity of earlier indices).
        for (int i = updatedParts.Count - 1; i >= 0; i--)
        {
            var part = updatedParts[i];
            _container.Insert(part.id, machine.PartContainer, force: true);
            if (part.index >= 0)
                partsByType[part.state.Part.PartType].RemoveAt(part.index);
            machine.Progress[part.state.Part.PartType] += part.state.Quantity();
        }

        //Put the unused parts back into the container (if they aren't already there)
        foreach (var (partType, partSet) in partsByType)
        {
            foreach (var partState in partSet)
            {
                if (!partState.state.InContainer)
                {
                    _rpedPickupMode.IgnoreFilters = true; // SCM: replaced parts always go back into the RPED
                    _storage.Insert(storageEnt, partState.part, out _, playSound: false); // SCM
                    _rpedPickupMode.IgnoreFilters = false; // SCM
                }
            }
        }
    }

    // SCM-start
    private int BestCapacitor(StorageComponent storage)
    {
        var rating = 0;
        foreach (var item in storage.Container.ContainedEntities)
        {
            if (_construction.GetMachinePartState(item, out var state) && state.Part.PartType == "Capacitor")
                rating = Math.Max(rating, state.Part.Rating);
        }

        return rating;
    }

    private bool CanUpgrade(EntityUid engine, EntityUid grid, int rating, out bool large)
    {
        large = false;
        if (!TryComp<ThrusterComponent>(engine, out var thruster) || thruster.Type != ThrusterType.Linear ||
            !TryComp<MachineComponent>(engine, out var machine) || machine.Sealed ||
            !Transform(engine).Anchored || Transform(engine).GridUid != grid ||
            machine.BoardContainer.ContainedEntities.FirstOrNull() is not { } board ||
            MetaData(board).EntityPrototype?.ID == "SmallThrusterMachineCircuitboard" ||
            !TryComp<MachineBoardComponent>(board, out var circuit))
            return false;

        large = circuit.FrameSize == "2x2";
        foreach (var item in machine.PartContainer.ContainedEntities)
        {
            if (_construction.GetMachinePartState(item, out var state) &&
                state.Part.PartType == "Capacitor" && state.Part.Rating < rating)
                return true;
        }

        return false;
    }

    private Queue<EntityUid> GetEngines(EntityUid grid, EntityUid console, int rating)
    {
        var children = Transform(grid).ChildEnumerator;
        var groups = new Queue<EntityUid>[4, 2];
        var screen = Transform(console).LocalRotation;
        while (children.MoveNext(out var uid))
        {
            if (!CanUpgrade(uid, grid, rating, out var large))
                continue;

            // Rotation points along thrust. The nozzle faces the opposite way.
            var relative = Transform(uid).LocalRotation.Opposite() - screen;
            var direction = (int) relative.GetCardinalDir() / 2;
            (groups[direction, large ? 0 : 1] ??= new()).Enqueue(uid);
        }

        var result = new Queue<EntityUid>();
        foreach (var direction in new[] { 0, 2 })
        {
            for (var size = 0; size < 2; size++)
            {
                if (groups[direction, size] is { } group)
                {
                    foreach (var uid in group)
                        result.Enqueue(uid);
                }
            }
        }

        for (var size = 0; size < 2; size++)
        {
            var left = groups[1, size];
            var right = groups[3, size];
            while (left?.Count > 0 || right?.Count > 0)
            {
                if (left != null && left.TryDequeue(out var a))
                    result.Enqueue(a);
                if (right != null && right.TryDequeue(out var b))
                    result.Enqueue(b);
            }
        }

        return result;
    }

    private void StartExchange(EntityUid uid, PartExchangerComponent component, EntityUid user, EntityUid console)
    {
        if (Transform(console).GridUid is not { } grid || !TryComp<StorageComponent>(uid, out var storage))
            return;

        if (component.Exchange is { } active && _doAfter.GetStatus(active.Id) == DoAfterStatus.Running)
        {
            _doAfter.Cancel(active.Id);
            return;
        }

        var rating = BestCapacitor(storage);
        var engines = rating > 0 ? GetEngines(grid, console, rating) : new Queue<EntityUid>();
        if (engines.Count == 0)
        {
            _popup.PopupEntity(Loc.GetString(rating == 0 ? "rped-no-capacitors" : "rped-no-engines"), console, user);
            return;
        }

        var job = new ThrusterExchange(grid, engines);
        component.Exchange = job;
        if (!_doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, user, component.ExchangeDuration,
                new ThrusterExchangeEvent(), uid, target: console, used: uid)
            {
                DistanceThreshold = component.RemoteRange,
                DuplicateCondition = DuplicateConditions.SameTool,
                NeedHand = true,
                BreakOnDamage = true,
                BreakOnMove = true,
            }, out job.Id))
        {
            component.Exchange = null;
            return;
        }

        if (component.Exchange == job)
            ShowProgress(uid, component, job, user, console);
    }

    private void ShowProgress(EntityUid uid, PartExchangerComponent component, ThrusterExchange job,
        EntityUid user, EntityUid console)
    {
        component.AudioStream = _audio.PlayPvs(component.ExchangeSound, uid)?.Entity;
        _popup.PopupEntity(Loc.GetString("rped-engine-progress", ("done", job.Completed), ("total", job.Total)), console, user);
    }

    private void OnThrusterExchange(EntityUid uid, PartExchangerComponent component, ThrusterExchangeEvent args)
    {
        if (component.Exchange is not { } job || job.Id is { } id && !id.Equals(args.DoAfter.Id))
            return;

        component.AudioStream = _audio.Stop(component.AudioStream);
        component.Exchange = null;
        if (args.Cancelled || args.Handled || args.Target is not { } console ||
            !HasComp<ShuttleConsoleComponent>(console) || Transform(console).GridUid != job.Grid ||
            !_interaction.InRangeUnobstructed(args.User, console, component.RemoteRange ?? SharedInteractionSystem.InteractionRange) ||
            !TryComp<StorageComponent>(uid, out var storage))
            return;

        args.Handled = true;
        var engine = job.Engines.Dequeue();
        if (CanUpgrade(engine, job.Grid, BestCapacitor(storage), out _))
        {
            TryExchangeMachineParts(Comp<MachineComponent>(engine), engine, uid, CollectParts(storage));
            job.Completed++;
        }

        // Returned capacitors can still upgrade another engine.
        var rating = BestCapacitor(storage);
        while (job.Engines.TryPeek(out var next) && !CanUpgrade(next, job.Grid, rating, out _))
            job.Engines.Dequeue();

        if (job.Engines.Count == 0)
        {
            var key = job.Completed == job.Total ? "rped-engine-complete" : "rped-engine-partial";
            _popup.PopupEntity(Loc.GetString(key, ("done", job.Completed), ("total", job.Total)), console, args.User);
            return;
        }

        component.Exchange = job;
        args.Repeat = true;
        ShowProgress(uid, component, job, args.User, console);
    }
    // SCM-end

    private void OnAfterInteract(EntityUid uid, PartExchangerComponent component, AfterInteractEvent args)
    {
        // SCM-start
        if (args.Target is not { } target)
            return;

        if (component.RemoteRange is { } range
            ? !_examine.InRangeUnOccluded(args.User, target, range)
            : !args.CanReach)
            return;

        if (HasComp<ShuttleConsoleComponent>(target))
        {
            StartExchange(uid, component, args.User, target);
            args.Handled = true;
            return;
        }
        // SCM-end
        if (!HasComp<MachineComponent>(args.Target) && !HasComp<MachineFrameComponent>(args.Target))
            return;

        if (!component.BypassPanel && // SCM
            !HasComp<DisableToolUseComponent>(args.Target) && TryComp<WiresPanelComponent>(args.Target, out var panel) && !panel.Open) // Mono: Check DisableToolUse
        {
            _popup.PopupEntity(Loc.GetString("construction-step-condition-wire-panel-open"),
                args.Target.Value);
            return;
        }

        var audioStream = _audio.PlayPvs(component.ExchangeSound, uid);
        if (audioStream != null)
        {
            component.AudioStream = audioStream.Value.Entity;
        }

        _doAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, component.ExchangeDuration, new ExchangerDoAfterEvent(), uid, target: args.Target, used: uid)
        {
            // SCM-start
            DistanceThreshold = component.RemoteRange,
            UseTargetLineOfSight = component.RemoteRange != null,
            // SCM-end
            BreakOnDamage = true,
            BreakOnMove = true
        });
    }
}
