/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Watcher;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Explosion;
using Content.Shared.Interaction;
using Content.Shared.Maps;
using Content.Shared.Mobs.Systems;
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Watcher;

public sealed partial class WatcherSystem : EntitySystem
{
    private const float InterferenceRange = 14f;
    private const float PressureRange = 8f;
    private const float ScareRange = 2.4f;
    private const float AcquisitionRange = 16f;
    private const float EscapeRange = 100f;

    private static readonly SoundPathSpecifier Knock = new("/Audio/_LuaM/Mobs/Watcher/distant_knock.ogg");
    private static readonly SoundPathSpecifier Static = new("/Audio/_LuaM/Mobs/Watcher/static_burst.ogg");
    private static readonly SoundPathSpecifier Scare = new("/Audio/_LuaM/Mobs/Watcher/jumpscare.ogg");
    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private TurfSystem _turf = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<WatcherComponent, BeforeDamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<WatcherComponent, GetExplosionResistanceEvent>(OnExplosion);
    }

    private void FindTarget(EntityUid uid, WatcherComponent watcher, TimeSpan now)
    {
        watcher.NextAction = now + TimeSpan.FromSeconds(2);
        var origin = _transform.GetMapCoordinates(uid);
        if (origin.MapId == MapId.Nullspace || MetaData(uid).EntityPaused)
            return;

        var nearest = AcquisitionRange * AcquisitionRange;
        var players = EntityQueryEnumerator<ActorComponent>();
        while (players.MoveNext(out var candidate, out _))
        {
            var position = _transform.GetMapCoordinates(candidate);
            var distance = Vector2.DistanceSquared(origin.Position, position.Position);
            if (position.MapId != origin.MapId || distance > nearest || GetPlayer(candidate) is not { } player
                || IsBeingHunted(candidate))
                continue;

            nearest = distance;
            watcher.Target = candidate;
            watcher.Player = player;
        }

        if (watcher.Target == null)
            return;

        watcher.HuntOrigin = Transform(uid).Coordinates;
        Retreat(uid, watcher, now + TimeSpan.FromSeconds(8));
    }

    private bool IsBeingHunted(EntityUid target)
    {
        var watchers = AllEntityQuery<WatcherComponent>();
        while (watchers.MoveNext(out var watcher))
        {
            if (watcher.Target == target)
                return true;
        }

        return false;
    }

    private void LoseTarget(EntityUid uid, WatcherComponent watcher, TimeSpan now)
    {
        ClearInterference(watcher);
        _transform.SetCoordinates(uid, watcher.HuntOrigin);
        watcher.Target = null;
        watcher.Player = null;
        watcher.Sightings = 0;
        watcher.Visible = false;
        watcher.Repelled = false;
        watcher.NextAction = now + TimeSpan.FromSeconds(2);
    }

    public override void Update(float frameTime)
    {
        var now = _timing.CurTime;
        var watchers = AllEntityQuery<WatcherComponent>();
        while (watchers.MoveNext(out var uid, out var watcher))
        {
            if (now < watcher.NextAction && !watcher.Repelled)
                continue;

            if (watcher.Target is not { } target)
            {
                FindTarget(uid, watcher, now);
                continue;
            }

            if (TerminatingOrDeleted(watcher.HuntOrigin.EntityId))
            {
                ClearInterference(watcher);
                QueueDel(uid);
                continue;
            }

            if (GetPlayer(target) is not { } player || player != watcher.Player
                || !_transform.ToMapCoordinates(watcher.HuntOrigin).InRange(_transform.GetMapCoordinates(target), EscapeRange))
            {
                LoseTarget(uid, watcher, now);
                continue;
            }

            if (watcher.Repelled)
            {
                watcher.Repelled = false;
                Retreat(uid, watcher, now + TimeSpan.FromSeconds(22));
                continue;
            }

            if (watcher.Visible)
            {
                UpdateManifestation(uid, watcher, target, player, now);
                continue;
            }

            var ambush = watcher.Sightings >= 3;
            var coordinates = default(EntityCoordinates);
            var foundAmbush = ambush && TryFindAppearance(target, 1.4f, 2.1f, out coordinates);
            if (!foundAmbush && !TryFindAppearance(target, 9f, 13f, out coordinates)
                && !TryFindAppearance(target, 4f, 8f, out coordinates))
            {
                watcher.NextAction = now + TimeSpan.FromSeconds(5);
                continue;
            }

            _transform.SetCoordinates(uid, coordinates);
            watcher.Visible = true;
            watcher.Sightings = foundAmbush ? 0 : Math.Min(watcher.Sightings + 1, 3);
            watcher.NextAction = now + TimeSpan.FromSeconds(0.25);
            watcher.NextDamage = now + TimeSpan.FromSeconds(0.8);
            watcher.DisappearsAt = now + TimeSpan.FromSeconds(_random.NextFloat(8f, 11f));
            watcher.Interference = GetInterference(_transform.GetMapCoordinates(uid), _transform.GetMapCoordinates(target));
            RaiseNetworkEvent(new WatcherScareEvent(watcher.Interference, appeared: true), Filter.SinglePlayer(player));
            _audio.PlayStatic(watcher.Sightings == 1 ? Knock : Static, player, coordinates, AudioParams.Default.WithVolume(-5));
        }
    }

    private ICommonSession? GetPlayer(EntityUid target)
    {
        if (TerminatingOrDeleted(target) || HasComp<GodmodeComponent>(target)
            || !_mobState.IsAlive(target)
            || !TryComp<ActorComponent>(target, out var actor)
            || actor.PlayerSession is not { Status: SessionStatus.InGame } player
            || player.AttachedEntity != target)
            return null;

        return player;
    }

    private void UpdateManifestation(EntityUid uid, WatcherComponent watcher, EntityUid target, ICommonSession player, TimeSpan now)
    {
        var position = _transform.GetMapCoordinates(uid);
        var targetPosition = _transform.GetMapCoordinates(target);
        if (now >= watcher.DisappearsAt || !position.InRange(targetPosition, InterferenceRange + 4f))
        {
            Retreat(uid, watcher, now + TimeSpan.FromSeconds(_random.NextFloat(12f, 18f)));
            return;
        }

        watcher.NextAction = now + TimeSpan.FromSeconds(0.25);
        var interference = GetInterference(position, targetPosition);
        if (interference != watcher.Interference)
        {
            watcher.Interference = interference;
            RaiseNetworkEvent(new WatcherScareEvent(interference), Filter.SinglePlayer(player));
        }

        if (now < watcher.NextDamage || MetaData(target).EntityPaused
            || !_interaction.InRangeUnobstructed(position, target, PressureRange))
            return;

        if (position.InRange(targetPosition, ScareRange))
        {
            RaiseNetworkEvent(new WatcherScareEvent(0f, scare: true), Filter.SinglePlayer(player));
            _audio.PlayGlobal(Scare, player, AudioParams.Default.WithVolume(-2));
            DealDamage(uid, target, 50);
            watcher.Sightings = 0;
            watcher.Interference = 0f;
            if (TryFindAppearance(target, 9f, 13f, out var far))
            {
                _transform.SetCoordinates(uid, far);
                watcher.DisappearsAt = now + TimeSpan.FromSeconds(5);
                watcher.NextDamage = watcher.DisappearsAt;
            }
            else
            {
                Retreat(uid, watcher, now + TimeSpan.FromSeconds(_random.NextFloat(12f, 18f)));
            }
            return;
        }

        watcher.NextDamage = now + TimeSpan.FromSeconds(2.5);
        DealDamage(uid, target, 2);
    }

    private static float GetInterference(MapCoordinates position, MapCoordinates target)
    {
        var distance = Vector2.Distance(position.Position, target.Position);
        return MathF.Round(Math.Clamp(1f - distance / InterferenceRange, 0f, 1f) * 16f) / 16f;
    }

    private void DealDamage(EntityUid origin, EntityUid target, int amount)
    {
        var damage = new DamageSpecifier(_prototypes.Index(Blunt), amount);
        _damage.TryChangeDamage(target, damage, ignoreResistances: true, interruptsDoAfters: amount >= 50,
            origin: origin, ignoreGlobalModifiers: true, canSever: false);
    }

    private bool TryFindAppearance(EntityUid target, float minRange, float maxRange, out EntityCoordinates coordinates)
    {
        coordinates = default;
        var origin = _transform.GetMapCoordinates(target);
        if (origin.MapId == MapId.Nullspace || MetaData(target).EntityPaused)
            return false;

        for (var attempt = 0; attempt < 12; attempt++)
        {
            var candidate = new MapCoordinates(origin.Position + _random.NextVector2(minRange, maxRange), origin.MapId);
            if (!_map.TryFindGridAt(candidate, out var gridUid, out var grid)
                || !_map.TryGetTileRef(gridUid, grid, _map.TileIndicesFor(gridUid, grid, candidate), out var tile)
                || tile.Tile.IsEmpty || _turf.IsTileBlocked(tile, CollisionGroup.MobMask))
                continue;

            var center = _map.GridTileToLocal(gridUid, grid, tile.GridIndices);
            var position = _transform.ToMapCoordinates(center);
            if (Vector2.DistanceSquared(origin.Position, position.Position) < minRange * minRange
                || !_interaction.InRangeUnobstructed(position, target, maxRange))
                continue;

            coordinates = center;
            return true;
        }

        return false;
    }

    private void Retreat(EntityUid uid, WatcherComponent watcher, TimeSpan nextAction)
    {
        ClearInterference(watcher);
        watcher.Visible = false;
        watcher.NextAction = nextAction;
        _transform.DetachEntity(uid);
    }

    private void ClearInterference(WatcherComponent watcher)
    {
        if (watcher.Interference > 0f && watcher.Player is { Status: SessionStatus.InGame } player)
            RaiseNetworkEvent(new WatcherScareEvent(0f), Filter.SinglePlayer(player));

        watcher.Interference = 0f;
    }

    private void OnDamage(Entity<WatcherComponent> watcher, ref BeforeDamageChangedEvent args)
    {
        args.Cancelled = true;
        if (watcher.Comp.Visible && (HasComp<ProjectileComponent>(args.Tool)
            || HasComp<HitscanBasicDamageComponent>(args.Tool) || HasComp<GunComponent>(args.Tool)))
            watcher.Comp.Repelled = true;
    }

    private void OnExplosion(Entity<WatcherComponent> watcher, ref GetExplosionResistanceEvent args)
    {
        args.DamageCoefficient = 0;
        if (watcher.Comp.Visible)
            watcher.Comp.Repelled = true;
    }
}
