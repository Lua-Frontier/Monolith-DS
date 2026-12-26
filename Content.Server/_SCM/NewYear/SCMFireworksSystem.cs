using Content.Server.Tools;
using Content.Shared.Construction.Components;
using Content.Shared.Interaction;
using Robust.Shared.Map;

namespace Content.Server._SCM.NewYear;

[RegisterComponent]
public sealed partial class SCMFireworksComponent : Component
{
    [DataField]
    public bool Started;

    [DataField]
    public EntityUid? Salvo;
}

public sealed partial class SCMFireworksSystem : EntitySystem
{
    [Dependency] private ToolSystem _tools = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<SCMFireworksComponent, ActivateInWorldEvent>(OnActivate);
        SubscribeLocalEvent<SCMFireworksComponent, InteractUsingEvent>(OnTool);
        SubscribeLocalEvent<SCMFireworksComponent, UnanchorAttemptEvent>(OnUnanchor);
    }

    private void OnActivate(EntityUid uid, SCMFireworksComponent component, ActivateInWorldEvent args)
    {
        if (args.Handled || component.Started || !Transform(uid).Anchored)
            return;

        args.Handled = true;
        component.Started = true;
        component.Salvo = Spawn("SCMNewYearSalvo", new EntityCoordinates(uid, 0, 0));
    }

    private void OnUnanchor(EntityUid uid, SCMFireworksComponent component, UnanchorAttemptEvent args)
    {
        if (Exists(component.Salvo))
            args.Cancel();
    }

    private void OnTool(EntityUid uid, SCMFireworksComponent component, InteractUsingEvent args)
    {
        if (args.Handled || !component.Started || Exists(component.Salvo) ||
            EntityManager.IsQueuedForDeletion(uid) || !_tools.HasQuality(args.Used, "Screwing"))
            return;

        args.Handled = true;
        var coords = Transform(uid).Coordinates;
        Spawn("SheetSteel1", coords);
        Spawn("SheetSteel1", coords);
        Spawn("SheetPlastic1", coords);
        QueueDel(uid);
    }
}
