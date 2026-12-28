using System.Linq;
using Content.Server._NF.CryoSleep;
using Content.Server.CartridgeLoader.Cartridges;
using Content.Server.Mind;
using Content.Server.Roles.Jobs;
using Content.Shared.CartridgeLoader;
using Content.Shared.CartridgeLoader.Cartridges;
using Content.Shared.CrewManifest;
using Content.Shared.GameTicking;
using Content.Shared.Roles;
using Robust.Server.GameObjects;
using Robust.Shared.Prototypes;

namespace Content.Server._SCM.CrewManifest;

public sealed partial class FactionManifestSystem : EntitySystem
{
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private MindSystem _mind = default!;
    [Dependency] private JobSystem _jobs = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private sealed record Employee(ManifestFaction Faction, CrewManifestEntry Entry, bool InCryo);

    // Body IDs distinguish separate spawns, even after cryo storage expires.
    private readonly Dictionary<EntityUid, Employee> _employees = new();
    private readonly HashSet<EntityUid> _openLoaders = new();
    private readonly Dictionary<ManifestFaction, CrewManifestUiState> _cache = new();
    private readonly HashSet<ManifestFaction> _dirty = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PlayerSpawnCompleteEvent>(OnSpawn);
        SubscribeLocalEvent<PlayerJobComponent, CryosleepEnterEvent>((uid, _, _) => SetCryo(uid, true));
        SubscribeLocalEvent<PlayerJobComponent, CryosleepWakeUpEvent>((uid, _, _) => SetCryo(uid, false));
        SubscribeLocalEvent<CrewManifestCartridgeComponent, CartridgeUiReadyEvent>(OnReady);
        SubscribeLocalEvent<CrewManifestCartridgeComponent, CartridgeDeactivatedEvent>((uid, _, _) =>
        {
            if (TryComp<CartridgeComponent>(uid, out var cartridge) && cartridge.LoaderUid is { } loader)
                _openLoaders.Remove(loader);
        });
        SubscribeLocalEvent<CartridgeLoaderComponent, BoundUIClosedEvent>(OnClosed);
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _employees.Clear();
            _openLoaders.Clear();
            _cache.Clear();
            _dirty.Clear();
        });
    }

    private void OnSpawn(PlayerSpawnCompleteEvent ev)
    {
        if (ev.JobId is { } id)
            Register(ev.Mob, ev.Profile.Name, id);
    }

    internal void Register(EntityUid body, string name, string id)
    {
        if (!ManifestJobs.TryGetFaction(id, out var faction))
            return;

        var job = _prototypes.Index<JobPrototype>(id);
        var entry = new CrewManifestEntry(name, job.LocalizedName, job.Icon, id);
        _employees[body] = new Employee(faction, entry, false);
        Invalidate(faction);
    }

    private void SetCryo(EntityUid body, bool inCryo)
    {
        if (!_employees.TryGetValue(body, out var employee) || employee.InCryo == inCryo)
            return;

        _employees[body] = employee with { InCryo = inCryo };
        Invalidate(employee.Faction);
    }

    private void Invalidate(ManifestFaction faction)
    {
        _cache.Remove(faction);
        _dirty.Add(faction);
    }

    private void OnClosed(EntityUid uid, CartridgeLoaderComponent loader, BoundUIClosedEvent ev)
    {
        if (loader.UiKey.Equals(ev.UiKey) && !_ui.GetActors(uid, loader.UiKey).Any(actor => actor != ev.Actor))
            _openLoaders.Remove(uid);
    }

    private void OnReady(EntityUid uid, CrewManifestCartridgeComponent component, CartridgeUiReadyEvent args)
    {
        _openLoaders.Add(args.Loader);
        Refresh(args.Loader, true);
    }

    public override void Update(float frameTime)
    {
        if (_dirty.Count == 0)
            return;

        foreach (var loader in _openLoaders.ToArray())
            Refresh(loader, false);

        _dirty.Clear();
    }

    private void Refresh(EntityUid uid, bool opening)
    {
        if (!TryComp<CartridgeLoaderComponent>(uid, out var loader)
            || !HasComp<CrewManifestCartridgeComponent>(loader.ActiveProgram)
            || !_ui.IsUiOpen(uid, loader.UiKey))
        {
            _openLoaders.Remove(uid);
            return;
        }

        foreach (var actor in _ui.GetActors(uid, loader.UiKey))
        {
            CrewManifestUiState state;
            if (_mind.TryGetMind(actor, out var mind, out _)
                && _jobs.MindTryGetJobId(mind, out var job)
                && job is { } id
                && ManifestJobs.TryGetFaction(id.Id, out var faction))
            {
                if (!opening && !_dirty.Contains(faction))
                    continue;

                state = GetManifest(faction);
            }
            else
            {
                if (!opening)
                    continue;

                state = new CrewManifestUiState();
            }

            // Device-wide UI state would expose the list to other viewers.
            _ui.ServerSendUiMessage(uid, loader.UiKey, new PersonalManifestMessage(state), actor);
        }
    }

    internal CrewManifestUiState GetManifest(ManifestFaction faction)
    {
        if (_cache.TryGetValue(faction, out var cached))
            return cached;

        var entries = _employees.Values
            .Where(employee => employee.Faction == faction)
            .OrderBy(employee => _prototypes.Index<JobPrototype>(employee.Entry.JobPrototype), JobUIComparer.Instance)
            .ThenBy(employee => employee.Entry.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToArray();

        return _cache[faction] = new CrewManifestUiState
        {
            FactionKey = $"scm-manifest-{faction.ToString().ToLowerInvariant()}",
            Active = entries.Where(e => !e.InCryo).Select(e => e.Entry).ToArray(),
            Cryo = entries.Where(e => e.InCryo).Select(e => e.Entry).ToArray(),
        };
    }
}
