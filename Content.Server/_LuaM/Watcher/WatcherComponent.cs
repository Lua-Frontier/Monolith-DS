/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server._LuaM.Watcher;

[RegisterComponent]
public sealed partial class WatcherComponent : Component
{
    internal EntityUid? Target;
    internal ICommonSession? Player;
    internal int Sightings;
    internal bool Visible;
    internal bool Repelled;
    internal TimeSpan NextAction;
    internal TimeSpan DisappearsAt;
    internal TimeSpan NextDamage;
    internal float Interference;
    internal EntityCoordinates HuntOrigin;
}
