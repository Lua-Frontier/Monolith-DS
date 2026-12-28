using System.Diagnostics.CodeAnalysis;
using Content.Shared.Shuttles.BUIStates;

namespace Content.Server.Shuttles.Systems;

public sealed partial class ShuttleConsoleSystem
{
    private static readonly TimeSpan DocksCacheLifetime = TimeSpan.FromSeconds(0.5);

    private Dictionary<NetEntity, List<DockingPortState>>? _cachedDocks;
    private TimeSpan _cachedDocksUntil;

    private bool TryGetCachedDocks([NotNullWhen(true)] out Dictionary<NetEntity, List<DockingPortState>>? docks)
    {
        docks = _cachedDocks;
        return docks != null && _timing.CurTime < _cachedDocksUntil;
    }

    // SCM-start
    private Dictionary<NetEntity, List<DockingPortState>> CacheDocks(Dictionary<NetEntity, List<DockingPortState>> docks)
    {
        _cachedDocksUntil = _timing.CurTime + DocksCacheLifetime;
        // Keep the published snapshot stable across rescans. Gunnery consoles replicate it only on change.
        if (_cachedDocks == null || !SameDocks(_cachedDocks, docks))
            _cachedDocks = docks;

        return _cachedDocks;
    }

    private static bool SameDocks(Dictionary<NetEntity, List<DockingPortState>> previous,
        Dictionary<NetEntity, List<DockingPortState>> incoming)
    {
        if (previous.Count != incoming.Count)
            return false;

        foreach (var (grid, ports) in incoming)
        {
            if (!previous.TryGetValue(grid, out var old) || !DockingPortState.SameDocks(old, ports))
                return false;
        }

        return true;
    }

    public void ForgetCachedDocks()
    {
        _cachedDocksUntil = TimeSpan.Zero;
    }
    // SCM-end
}
