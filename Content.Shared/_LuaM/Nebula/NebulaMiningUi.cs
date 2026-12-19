/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Nebula;

[Serializable, NetSerializable]
public enum NebulaMiningVisuals : byte
{
    Active,
}

[Serializable, NetSerializable]
public enum NebulaMiningUiKey : byte
{
    Key,
}

[Serializable, NetSerializable]
public sealed class NebulaMiningState(string report, bool? running) : BoundUserInterfaceState
{
    public readonly string Report = report;
    public readonly bool? Running = running;
}

[Serializable, NetSerializable]
public sealed class NebulaMiningSwitch(bool enabled) : BoundUserInterfaceMessage
{
    public readonly bool Enabled = enabled;
}
