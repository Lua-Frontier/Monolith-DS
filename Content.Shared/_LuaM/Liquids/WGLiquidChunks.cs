/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using System.Numerics;
using Robust.Shared.Serialization;

namespace Content.Shared._WG.Liquids;

/// <summary>One sparse 16 by 16 snapshot. A missing cell has reverted to ordinary terrain.</summary>
[Serializable, NetSerializable]
public sealed class WGLiquidChunkMessage : EntityEventArgs
{
    public NetEntity Grid;
    public Vector2i Chunk;
    /// <summary>Pairs of local tile index and palette index, both in the range 0 to 255.</summary>
    public byte[] Cells = Array.Empty<byte>();

    /// <summary>Each distinct depth, surface, tint and source occurs once.</summary>
    public WGLiquidColumn[] Palette = Array.Empty<WGLiquidColumn>();
}

/// <summary>Request a new snapshot when a grid re-enters client visibility.</summary>
[Serializable, NetSerializable]
public sealed class WGLiquidResyncMessage : EntityEventArgs
{
    public NetEntity Grid;
}

/// <summary>One splash cue per hull entering open water.</summary>
[Serializable, NetSerializable]
public sealed class WGSplashdownEvent : EntityEventArgs
{
    public NetEntity Map;
    public System.Numerics.Vector2 Centre;
    public float Radius;
}

/// <summary>Clipped paths in grid space for a single burst of client-side droplets.</summary>
[Serializable, NetSerializable]
public sealed class WGSplashEvent : EntityEventArgs
{
    public NetEntity Grid;
    public Vector2 Origin;
    public Vector2[] Ends = Array.Empty<Vector2>();
    public Color Tint;
    public bool Mist;
}
/// <summary>One current-driven release, rendered locally without droplet entities.</summary>
[Serializable, NetSerializable]
public sealed class WGPlumeEvent : EntityEventArgs
{
    public NetEntity Grid;
    public Vector2 Origin;
    public Vector2 Flow;
    public Color Tint;
    public float Strength;
}
