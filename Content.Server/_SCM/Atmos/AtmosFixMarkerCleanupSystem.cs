using Content.Server.Atmos.Components;
using Robust.Shared.Map.Events;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Atmos;

/// <summary>
/// Atmos fix markers loaded from map and grid files only matter to the fixgridatmos command while mapping.
/// In a round they are dead weight (tens of thousands of entities across POIs and ships, all sent through PVS),
/// so they go away on map init. Maps opened for mapping are not map-initialized, so saved maps keep them.
/// Markers spawned during a round stay, so admins can still mark up a live grid for fixgridatmos.
/// </summary>
public sealed partial class AtmosFixMarkerCleanupSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;

    private readonly HashSet<EntityUid> _loaded = new();
    private GameTick _readTick = GameTick.Zero;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BeforeEntityReadEvent>(_ => _readTick = _timing.CurTick);
        SubscribeLocalEvent<AtmosFixMarkerComponent, ComponentInit>(OnInit);
        SubscribeLocalEvent<AtmosFixMarkerComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<AtmosFixMarkerComponent, ComponentShutdown>((Entity<AtmosFixMarkerComponent> ent, ref ComponentShutdown _) => _loaded.Remove(ent)); // SCM
    }

    private void OnInit(Entity<AtmosFixMarkerComponent> ent, ref ComponentInit args)
    {
        // -- Загрузка файла идёт целиком в одном тике, поэтому маркер, созданный в тик чтения, пришёл из файла
        if (_timing.CurTick == _readTick)
            _loaded.Add(ent);
    }

    private void OnMapInit(Entity<AtmosFixMarkerComponent> ent, ref MapInitEvent args)
    {
        if (_loaded.Remove(ent))
            QueueDel(ent);
    }
}
