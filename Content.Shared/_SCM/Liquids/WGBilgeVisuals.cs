/*
 * Wolfgate - Liquids and Water World, adapted for Monolith-DS.
 * Copyright (c) 2026 Wolfgate and Monolith-DS Contributors
 * SPDX-License-Identifier: AGPL-3.0-only
 */
using Robust.Shared.Serialization;

namespace Content.Shared._WG.Liquids;

/// <summary>Drive the impeller only when liquid crosses the pump.</summary>
[Serializable, NetSerializable]
public enum WGBilgeVisuals : byte
{
    Pumping,
}
