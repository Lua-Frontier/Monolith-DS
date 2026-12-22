/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using Content.Shared._CE.ZLevels.Flight;

namespace Content.Client._LuaM.Planets;

/// <summary>Predict wing controls and lift. Stamina drain and granting actions stay on the server.</summary>
public sealed class LuaMZFlightSystem : CESharedZFlightSystem;
