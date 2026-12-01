using System.Diagnostics.CodeAnalysis;
using System.Linq;
using Content.Shared._NF.Shipyard;
using Content.Shared.NPC.Components;
using Content.Shared.Roles;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.Ghost;

// -- Раскладка ролей по категориям для окон телепорта призрака и гостролей
public sealed partial class GhostCategorySystem : EntitySystem
{
    public static readonly ProtoId<GhostCategoryPrototype> Other = "Other";
    public static readonly ProtoId<GhostCategoryPrototype> Ghosts = "Ghosts";
    public static readonly ProtoId<GhostCategoryPrototype> Locations = "Locations";
    public static readonly ProtoId<GhostCategoryPrototype> Shuttles = "Shuttles";

    [Dependency] private IPrototypeManager _prototype = default!;
    [Dependency] private IComponentFactory _factory = default!;

    private readonly List<GhostCategoryPrototype> _ordered = new();
    private readonly Dictionary<string, int> _order = new();
    private readonly Dictionary<string, string> _jobs = new();
    private readonly Dictionary<string, string> _factions = new();
    private readonly Dictionary<string, string> _mindRoles = new();
    private readonly Dictionary<ShipyardConsoleUiKey, string> _shipGroups = new();
    private readonly List<(string Name, Type Type, string Category)> _components = new();
    private bool _dirty = true;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(OnPrototypesReloaded);
    }

    private void OnPrototypesReloaded(PrototypesReloadedEventArgs args)
    {
        if (args.WasModified<GhostCategoryPrototype>() || args.WasModified<DepartmentPrototype>())
            _dirty = true;
    }

    public IReadOnlyList<GhostCategoryPrototype> Ordered
    {
        get
        {
            EnsureBuilt();
            return _ordered;
        }
    }

    public int GetOrder(string category)
    {
        EnsureBuilt();
        return _order.GetValueOrDefault(category, int.MaxValue);
    }

    public bool TryGetJobCategory(string jobId, [NotNullWhen(true)] out string? category)
    {
        EnsureBuilt();
        return _jobs.TryGetValue(jobId, out category);
    }

    public bool TryGetShipCategory(ShipyardConsoleUiKey group, [NotNullWhen(true)] out string? category)
    {
        EnsureBuilt();
        return _shipGroups.TryGetValue(group, out category);
    }

    public bool TryGetMindRoleCategory(IEnumerable<EntProtoId> mindRoles, [NotNullWhen(true)] out string? category)
    {
        EnsureBuilt();
        return TryPickByOrder(mindRoles.Select(r => r.Id), _mindRoles, out category);
    }

    // -- Сначала NPC-фракция, потом компоненты
    public bool TryGetEntityCategory(EntityUid uid, [NotNullWhen(true)] out string? category)
    {
        EnsureBuilt();

        if (TryComp<NpcFactionMemberComponent>(uid, out var faction)
            && TryPickByOrder(faction.Factions.Select(f => f.Id), _factions, out category))
        {
            return true;
        }

        foreach (var (_, type, candidate) in _components)
        {
            if (!HasComp(uid, type))
                continue;

            category = candidate;
            return true;
        }

        category = null;
        return false;
    }

    // -- То же, что TryGetEntityCategory, но по прототипу: для спавнеров гостролей
    public bool TryGetPrototypeCategory(EntProtoId protoId, [NotNullWhen(true)] out string? category)
    {
        EnsureBuilt();
        category = null;

        if (!_prototype.TryIndex(protoId, out var proto))
            return false;

        if (proto.TryComp<NpcFactionMemberComponent>(out var faction, _factory)
            && TryPickByOrder(faction.Factions.Select(f => f.Id), _factions, out category))
        {
            return true;
        }

        foreach (var (name, _, candidate) in _components)
        {
            if (!proto.Components.ContainsKey(name))
                continue;

            category = candidate;
            return true;
        }

        return false;
    }

    private bool TryPickByOrder(IEnumerable<string> keys, Dictionary<string, string> lookup, [NotNullWhen(true)] out string? category)
    {
        category = null;
        var best = int.MaxValue;
        foreach (var key in keys)
        {
            if (!lookup.TryGetValue(key, out var candidate))
                continue;

            var order = _order.GetValueOrDefault(candidate, int.MaxValue);
            if (category != null && order >= best)
                continue;

            category = candidate;
            best = order;
        }

        return category != null;
    }

    private void EnsureBuilt()
    {
        if (!_dirty)
            return;

        _dirty = false;
        _ordered.Clear();
        _order.Clear();
        _jobs.Clear();
        _factions.Clear();
        _mindRoles.Clear();
        _shipGroups.Clear();
        _components.Clear();

        _ordered.AddRange(_prototype.EnumeratePrototypes<GhostCategoryPrototype>()
            .OrderBy(c => c.Order)
            .ThenBy(c => c.ID, StringComparer.Ordinal));

        foreach (var category in _ordered)
        {
            _order[category.ID] = category.Order;

            foreach (var job in category.Jobs)
            {
                _jobs.TryAdd(job.Id, category.ID);
            }

            foreach (var faction in category.Factions)
            {
                _factions.TryAdd(faction.Id, category.ID);
            }

            foreach (var mindRole in category.MindRoles)
            {
                _mindRoles.TryAdd(mindRole.Id, category.ID);
            }

            foreach (var group in category.ShipyardGroups)
            {
                _shipGroups.TryAdd(group, category.ID);
            }

            foreach (var name in category.Components)
            {
                if (!_factory.TryGetRegistration(name, out var registration))
                {
                    // -- Серверный компонент на клиенте просто пропускаем
                    if (_factory.GetComponentAvailability(name) == ComponentAvailability.Unknown)
                        Log.Error($"Unknown component {name} in ghost category {category.ID}");
                    continue;
                }

                _components.Add((name, registration.Type, category.ID));
            }
        }

        // -- Отделы идут после явных должностей, поэтому TryAdd не перетирает jobs
        foreach (var category in _ordered)
        {
            foreach (var departmentId in category.Departments)
            {
                if (!_prototype.TryIndex(departmentId, out var department))
                    continue;

                foreach (var job in department.Roles)
                {
                    _jobs.TryAdd(job.Id, category.ID);
                }
            }
        }
    }
}
