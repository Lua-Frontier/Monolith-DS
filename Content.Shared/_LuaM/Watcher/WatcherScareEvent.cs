/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Watcher;

[Serializable, NetSerializable]
public sealed class WatcherScareEvent(float interference, bool appeared = false, bool scare = false) : EntityEventArgs
{
    public readonly float Interference = interference;
    public readonly bool Appeared = appeared;
    public readonly bool Scare = scare;
}
