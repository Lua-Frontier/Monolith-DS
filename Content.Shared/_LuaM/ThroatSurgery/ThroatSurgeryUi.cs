/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.ThroatSurgery;

[Serializable, NetSerializable]
public enum ThroatSurgeryUiKey : byte
{
    Voice,
}

[Serializable, NetSerializable]
public sealed class ThroatSurgerySelectVoiceMessage(string voice) : BoundUserInterfaceMessage
{
    public string Voice { get; } = voice;
}
