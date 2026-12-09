/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Robust.Shared.Audio;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Content.Server._LuaM.Watcher;

[RegisterComponent]
public sealed partial class WatcherComponent : Component
{
    /// <summary>
    /// Played to the victim alone when the screamer hits.
    /// </summary>
    [DataField]
    public SoundSpecifier ScareSound = new SoundPathSpecifier("/Audio/_LuaM/Mobs/Watcher/screamer.ogg");

    /// <summary>
    /// Played to the victim alone as it falls at the end of the screamer.
    /// </summary>
    [DataField]
    public SoundSpecifier DownSound = new SoundCollectionSpecifier("LuaMWatcherDown");

    internal EntityUid? Target;
    internal ICommonSession? Player;
    internal int Sightings;
    internal bool Visible;
    internal bool Repelled;
    internal TimeSpan NextAction;
    internal TimeSpan DisappearsAt;
    internal TimeSpan NextDamage;
    internal TimeSpan ScareReady;
    internal TimeSpan NextWhisper;
    internal TimeSpan NextAmbience;
    internal TimeSpan NextResync;
    internal float RepelDamage;
    internal TimeSpan NextRepath;
    internal TimeSpan NextStepFlicker;
    internal EntityCoordinates HuntOrigin;
    internal readonly Dictionary<ICommonSession, float> Interference = new();
    internal readonly Dictionary<EntityUid, TimeSpan> ScaredUntil = new();
    internal readonly Dictionary<EntityUid, TimeSpan> Aftershocks = new();
}
