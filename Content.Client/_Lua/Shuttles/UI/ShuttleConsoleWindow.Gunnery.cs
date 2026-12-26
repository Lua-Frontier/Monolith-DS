using Content.Shared._Mono.FireControl; // SCM
using Robust.Shared.Map;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleConsoleWindow
{
    public event Action? OnFireControlRefresh;
    public event Action<List<NetEntity>, NetCoordinates>? OnGunneryFire;

    // SCM-start
    public void UpdateWeapons(FireControllableEntry[]? weapons)
    {
        NavContainer.UpdateWeapons(weapons != null, weapons);
    }
    // SCM-end

    private void InitializeGunnery()
    {
        NavContainer.OnFireControlRefresh += () => OnFireControlRefresh?.Invoke();
        NavContainer.OnGunneryFire += (selected, coordinates) => OnGunneryFire?.Invoke(selected, coordinates);
    }
}
