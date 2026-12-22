/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared.Light.Components;
using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Planets;

/// <summary>
/// On layers with projected city shadows, only the roofs of single-storey buildings
/// and tunnels can support a body without a floor above. Same 8x8 packing as RoofComponent.
/// </summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(true), UnsavedComponent]
public sealed partial class LuaMPhysicalRoofComponent : Component
{
    [ViewVariables, AutoNetworkedField]
    public Dictionary<Vector2i, ulong> Chunks = new();

    public bool Contains(Vector2i tile) => Contains(Chunks, tile);

    public static bool Contains(Dictionary<Vector2i, ulong> chunks, Vector2i tile)
    {
        var chunk = SharedMapSystem.GetChunkIndices(tile, RoofComponent.ChunkSize);
        return chunks.TryGetValue(chunk, out var bits) && (bits & Bit(tile)) != 0;
    }

    public static ulong Bit(Vector2i tile)
    {
        var relative = SharedMapSystem.GetChunkRelative(tile, RoofComponent.ChunkSize);
        return 1UL << (relative.X + relative.Y * RoofComponent.ChunkSize);
    }
}
