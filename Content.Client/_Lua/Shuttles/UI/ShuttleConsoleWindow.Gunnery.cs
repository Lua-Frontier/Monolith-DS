using Content.Shared._Mono.FireControl; // LuaM
using Robust.Shared.Map;

namespace Content.Client.Shuttles.UI;

public sealed partial class ShuttleConsoleWindow
{
    public event Action? OnFireControlRefresh;
    public event Action<List<NetEntity>, NetCoordinates>? OnGunneryFire;

    // LuaM-start
    public void UpdateWeapons(FireControllableEntry[]? weapons)
    {
        NavContainer.UpdateWeapons(weapons != null, weapons);
    }
    // LuaM-end

    private void InitializeGunnery()
    {
        NavContainer.OnFireControlRefresh += () => OnFireControlRefresh?.Invoke();
        NavContainer.OnGunneryFire += (selected, coordinates) => OnGunneryFire?.Invoke(selected, coordinates);
    }
}
