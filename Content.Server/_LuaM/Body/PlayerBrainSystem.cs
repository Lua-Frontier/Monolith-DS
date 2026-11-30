using Content.Server.Body.Components;
using Content.Server.Kitchen.Components;
using Content.Server.Morgue.Components;
using Content.Server.Singularity.Events;
using Content.Shared.Damage;
using Content.Shared.Examine;
using Content.Shared.Kitchen.Components;
using Content.Shared.Mind;
using Content.Shared.Mind.Components;
using Robust.Shared.Containers;
using Robust.Shared.Map;

namespace Content.Server._LuaM.Body;

// -- Мозг с сознанием игрока: помечается при осмотре, не получает урон, не съедается (FoodSystem),
// -- не кладётся в гриндер, микроволновку и крематорий, а при удалении того, в чём он лежит, выпадает наружу
public sealed partial class PlayerBrainSystem : EntitySystem
{
    [Dependency] private SharedContainerSystem _container = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    private readonly HashSet<EntityUid> _brains = new();
    private readonly List<EntityUid> _rescue = new();

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BrainComponent, MindAddedMessage>(OnMindAdded);
        SubscribeLocalEvent<BrainComponent, MindRemovedMessage>(OnMindRemoved);

        SubscribeLocalEvent<PlayerBrainComponent, ComponentStartup>(OnStartup);
        SubscribeLocalEvent<PlayerBrainComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<PlayerBrainComponent, ExaminedEvent>(OnExamined);
        SubscribeLocalEvent<PlayerBrainComponent, BeforeDamageChangedEvent>(OnBeforeDamage);
        SubscribeLocalEvent<PlayerBrainComponent, ContainerGettingInsertedAttemptEvent>(OnInsertAttempt);
        SubscribeLocalEvent<PlayerBrainComponent, EventHorizonAttemptConsumeEntityEvent>(OnConsumeAttempt);

        SubscribeLocalEvent<EntityTerminatingEvent>(OnEntityTerminating);
    }

    private void OnMindAdded(Entity<BrainComponent> ent, ref MindAddedMessage args)
    {
        if (args.Mind.Comp.UserId != null)
            EnsureComp<PlayerBrainComponent>(ent);
    }

    private void OnMindRemoved(Entity<BrainComponent> ent, ref MindRemovedMessage args)
    {
        RemComp<PlayerBrainComponent>(ent);
    }

    private void OnStartup(Entity<PlayerBrainComponent> ent, ref ComponentStartup args)
    {
        _brains.Add(ent);
    }

    private void OnShutdown(Entity<PlayerBrainComponent> ent, ref ComponentShutdown args)
    {
        _brains.Remove(ent);
    }

    private void OnExamined(Entity<PlayerBrainComponent> ent, ref ExaminedEvent args)
    {
        args.PushMarkup($"[color=lightblue]{Loc.GetString("player-brain-examine")}[/color]");
    }

    private void OnBeforeDamage(Entity<PlayerBrainComponent> ent, ref BeforeDamageChangedEvent args)
    {
        foreach (var value in args.Damage.DamageDict.Values)
        {
            if (value <= 0)
                continue;

            args.Cancelled = true;
            return;
        }
    }

    private void OnInsertAttempt(Entity<PlayerBrainComponent> ent, ref ContainerGettingInsertedAttemptEvent args)
    {
        var owner = args.Container.Owner;
        if (HasComp<ReagentGrinderComponent>(owner)
            || HasComp<MicrowaveComponent>(owner)
            || HasComp<CrematoriumComponent>(owner))
        {
            args.Cancel();
        }
    }

    private void OnConsumeAttempt(Entity<PlayerBrainComponent> ent, ref EventHorizonAttemptConsumeEntityEvent args)
    {
        args.Cancelled = true;
    }

    // -- Удаляется то, внутри чего лежит мозг (тело, голова, шкаф, грид): выносим мозг на карту до того,
    // -- как движок пометит на удаление детей
    private void OnEntityTerminating(ref EntityTerminatingEvent args)
    {
        if (_brains.Count == 0)
            return;

        var dying = args.Entity.Owner;
        _rescue.Clear();
        foreach (var brain in _brains)
        {
            if (brain != dying && IsAncestor(dying, brain))
                _rescue.Add(brain);
        }

        foreach (var brain in _rescue)
        {
            Rescue(brain, dying);
        }
    }

    private bool IsAncestor(EntityUid ancestor, EntityUid uid)
    {
        var parent = Transform(uid).ParentUid;
        while (parent.IsValid())
        {
            if (parent == ancestor)
                return true;

            parent = Transform(parent).ParentUid;
        }

        return false;
    }

    private void Rescue(EntityUid brain, EntityUid dying)
    {
        var xform = Transform(brain);
        if (xform.MapUid is not { } mapUid || mapUid == dying || TerminatingOrDeleted(mapUid))
            return;

        var coords = new EntityCoordinates(mapUid, _transform.GetWorldPosition(xform));
        if (_container.TryGetContainingContainer((brain, xform, null), out var container))
            _container.Remove((brain, xform, null), container, force: true, destination: coords);
        else
            _transform.SetCoordinates(brain, xform, coords);

        // -- На грид кладём, только если удаляется не он сам
        if (xform.GridUid is not { } grid || grid == dying || TerminatingOrDeleted(grid))
            return;

        _transform.AttachToGridOrMap(brain, xform);
    }
}
