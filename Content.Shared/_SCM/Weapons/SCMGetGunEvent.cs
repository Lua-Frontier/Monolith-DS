/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

namespace Content.Shared._SCM.Weapons;

// -- Позволяет подменить оружие стрелка (например, турель машины) до проверки рук
[ByRefEvent]
public record struct SCMGetGunEvent(EntityUid? Gun = null, bool BlockFallback = false); // SCM
