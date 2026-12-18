/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Boombox;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Verbs;
using Robust.Server.GameObjects;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Containers;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Boombox;

public sealed partial class BoomboxSystem : EntitySystem
{
    [Dependency] private SharedVehicleRadioSystem _radio = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedAppearanceSystem _appearance = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private ItemSlotsSystem _slots = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<VehicleRadioComponent, GetVerbsEvent<Verb>>(OnRadioVerbs);
        SubscribeLocalEvent<BoomboxComponent, EntInsertedIntoContainerMessage>(OnInserted);
        SubscribeLocalEvent<BoomboxComponent, EntRemovedFromContainerMessage>(OnRemoved);
        SubscribeLocalEvent<BoomboxComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<BoomboxComponent, EntityUnpausedEvent>(OnUnpaused);
        Subs.BuiEvents<BoomboxComponent>(BoomboxUiKey.Key, subs =>
        {
            subs.Event<BoundUIOpenedEvent>(OnOpened);
            subs.Event<BoomboxMessage>(OnControl);
        });
    }

    private void OnRadioVerbs(Entity<VehicleRadioComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        var user = args.User;
        if (!args.CanAccess || !args.CanInteract || !_radio.CanAccess(ent, user))
            return;

        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString("luam-vehicle-radio-title"),
            Act = () => _ui.TryOpenUi(ent.Owner, BoomboxUiKey.Key, user),
        });
    }

    private void OnInserted(EntityUid uid, BoomboxComponent box, EntInsertedIntoContainerMessage args)
    {
        if (args.Container.ID != BoomboxComponent.Slot ||
            !TryComp<BoomboxChipComponent>(args.Entity, out var chip))
            return;

        var playlist = _prototypes.Index(chip.Playlist);
        Reset(box);
        box.Chip = args.Entity;
        box.Playlist = playlist.ID;
        box.Tracks = playlist.GetTracks(_prototypes);
        Refresh((uid, box));
    }

    private void OnRemoved(EntityUid uid, BoomboxComponent box, EntRemovedFromContainerMessage args)
    {
        if (args.Container.ID != BoomboxComponent.Slot || box.Chip != args.Entity)
            return;

        Reset(box);
        if (!TerminatingOrDeleted(uid))
            Refresh((uid, box));
    }

    private void Reset(BoomboxComponent box)
    {
        Stop(box);
        box.Chip = null;
        box.Playlist = null;
        box.Tracks = Array.Empty<BoomboxTrack>();
        box.Index = 0;
        box.Mode = BoomboxMode.Single;
        box.Duration = TimeSpan.Zero;
        box.Revision++;
    }

    private void OnShutdown(EntityUid uid, BoomboxComponent box, ComponentShutdown args)
    {
        Stop(box);
    }

    private void OnUnpaused(Entity<BoomboxComponent> ent, ref EntityUnpausedEvent args)
    {
        if (ent.Comp.Stream != null && !ent.Comp.Paused)
        {
            ent.Comp.Start += args.PausedTime;
            Refresh(ent);
        }
    }

    private void OnOpened(Entity<BoomboxComponent> ent, ref BoundUIOpenedEvent args)
    {
        Refresh(ent);
    }

    private void OnControl(Entity<BoomboxComponent> ent, ref BoomboxMessage args)
    {
        var box = ent.Comp;
        var now = _timing.CurTime;
        if (args.Revision != box.Revision || box.Chip == null ||
            HasComp<VehicleRadioComponent>(ent) && !_radio.CanAccess(ent, args.Actor))
            return;

        if (args.Action == BoomboxAction.Eject)
        {
            if (_slots.TryGetSlot(ent.Owner, BoomboxComponent.Slot, out var slot))
                _slots.TryEjectToHands(ent.Owner, slot, args.Actor);
            return;
        }

        if (box.Tracks.Count == 0)
            return;

        // Throttle new streams without delaying stop, pause or eject.
        if (args.Action == BoomboxAction.Select || (args.Action == BoomboxAction.PlayPause && box.Stream == null))
        {
            if (now < box.NextInput)
                return;
            box.NextInput = now + TimeSpan.FromMilliseconds(200);
        }

        switch (args.Action)
        {
            case BoomboxAction.Select:
                if (args.Value < 0 || args.Value >= box.Tracks.Count)
                    return;
                box.Index = args.Value;
                Play(ent);
                break;
            case BoomboxAction.PlayPause:
                if (box.Stream == null)
                    Play(ent);
                else
                {
                    box.Paused = !box.Paused;
                    box.Start = now - box.Start;
                }
                break;
            case BoomboxAction.Stop:
                Stop(box);
                break;
            case BoomboxAction.CycleMode:
                box.Mode = box.Mode switch
                {
                    BoomboxMode.Single => BoomboxMode.Playlist,
                    BoomboxMode.Playlist => BoomboxMode.RepeatOne,
                    _ => BoomboxMode.Single,
                };
                break;
            case BoomboxAction.Volume:
                box.Volume = Math.Clamp(args.Value, 0, 100);
                break;
            case BoomboxAction.Seek:
                if (box.Stream == null || args.Value < 0 || args.Value >= box.Duration.TotalSeconds)
                    return;
                var position = TimeSpan.FromSeconds(args.Value);
                box.Start = box.Paused ? position : now - position;
                break;
            default:
                return;
        }

        Refresh(ent);
    }

    private void Stop(BoomboxComponent box)
    {
        if (box.Stream is { } stream && !TerminatingOrDeleted(stream))
            QueueDel(stream);
        box.Stream = null;
        box.Paused = false;
        box.Start = TimeSpan.Zero;
    }

    // Other clients need not see the contents of the carrier's hands or backpack.
    private EntityUid Anchor(EntityUid uid)
        => _containers.TryGetOuterContainer(uid, Transform(uid), out var outer) ? outer.Owner : uid;

    private void Play(Entity<BoomboxComponent> ent)
    {
        var box = ent.Comp;
        Stop(box);
        var track = box.Tracks[box.Index];
        box.Duration = _audio.GetAudioLength(new ResolvedPathSpecifier(track.Sound.Path.ToString()));
        if (box.Duration <= TimeSpan.Zero)
            return;

        var stream = Spawn(null, new EntityCoordinates(Anchor(ent.Owner), Vector2.Zero));
        box.Stream = stream;
        box.Start = _timing.CurTime;
        var playback = AddComp<BoomboxPlaybackComponent>(stream);
        playback.Path = track.Sound.Path.ToString();
        playback.Start = box.Start;
        playback.Duration = box.Duration;
        playback.Volume = box.Volume;
        playback.Vehicle = HasComp<VehicleRadioComponent>(ent);
        Dirty(stream, playback);
    }

    private void Refresh(Entity<BoomboxComponent> ent)
    {
        var box = ent.Comp;
        var playing = box.Stream != null && !box.Paused;
        if (TryComp<BoomboxPlaybackComponent>(box.Stream, out var playback) &&
            (playback.Start != box.Start || playback.Paused != box.Paused || playback.Volume != box.Volume))
        {
            playback.Start = box.Start;
            playback.Paused = box.Paused;
            playback.Volume = box.Volume;
            Dirty(box.Stream.Value, playback);
        }

        if (!HasComp<VehicleRadioComponent>(ent))
        {
            _appearance.SetData(ent.Owner, BoomboxVisuals.Playing, playing);
            _appearance.SetData(ent.Owner, BoomboxVisuals.Chip, box.Playlist ?? "empty");
            _appearance.SetData(ent.Owner, BoomboxVisuals.Light, playing ? box.Playlist ?? "empty" : "empty");
        }

        if (box.Tracks.Count > 0 && box.Duration == TimeSpan.Zero)
            box.Duration = _audio.GetAudioLength(new ResolvedPathSpecifier(box.Tracks[box.Index].Sound.Path.ToString()));

        var name = box.Chip is { } chip ? MetaData(chip).EntityName : string.Empty;
        _ui.SetUiState(ent.Owner, BoomboxUiKey.Key,
            new BoomboxUiState(box.Playlist, name, box.Index, box.Mode, box.Volume, playing,
                box.Paused, box.Start, box.Duration, box.Revision));
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<BoomboxComponent>();
        while (query.MoveNext(out var uid, out var box))
        {
            if (box.Stream is not { } stream)
                continue;

            if (!box.Paused && now - box.Start >= box.Duration)
            {
                if (box.Mode == BoomboxMode.Playlist && box.Index + 1 < box.Tracks.Count)
                {
                    box.Index++;
                    Play((uid, box));
                }
                else if (box.Mode == BoomboxMode.RepeatOne)
                    Play((uid, box));
                else
                    Stop(box);

                Refresh((uid, box));
                continue;
            }

            // Reparent only the audio source, preserving playback when any outer container moves.
            if (now < box.NextAnchorCheck)
                continue;
            box.NextAnchorCheck = now + TimeSpan.FromMilliseconds(150);
            if (!TryComp(stream, out TransformComponent? transform) || TerminatingOrDeleted(stream))
            {
                Stop(box);
                Refresh((uid, box));
                continue;
            }

            var anchor = Anchor(uid);
            if (transform.ParentUid != anchor)
                _transform.SetCoordinates(stream, new EntityCoordinates(anchor, Vector2.Zero));
        }
    }
}
