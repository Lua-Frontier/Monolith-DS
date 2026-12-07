/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Server._LuaM.Concussion;
using Content.Server.Body.Systems;
using Content.Server.NPC.Components;
using Content.Server.NPC.Pathfinding;
using Content.Server.NPC.Systems;
using Content.Shared._LuaM.Watcher;
using Content.Shared.Damage;
using Content.Shared.Damage.Components;
using Content.Shared.Damage.Prototypes;
using Content.Shared.Explosion;
using Content.Shared.Interaction;
using Content.Shared.Jittering;
using Content.Shared.Light.Components;
using Content.Shared.Maps;
using Content.Shared.NPC;
using Content.Shared.Mobs.Systems;
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Projectiles;
using Content.Shared.Stunnable;
using Content.Shared.Weapons.Hitscan.Components;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Enums;
using Robust.Shared.Map;
using Robust.Shared.Physics.Components;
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
    private const int HuntedMessages = 10;

    // -- Сколько урона от пуль и лучей он терпит, прежде чем отступить
    private const float RepelThreshold = 100f;
    private const float FlickerRange = 9f;
    private const float StepFlickerRange = 6f;
    private const float ChaseStopRange = 1.2f;

    private static readonly TimeSpan ScareCooldown = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ScareDuration = TimeSpan.FromSeconds(WatcherScareEvent.ScareDuration);
    private static readonly TimeSpan AftershockDelay = ScareDuration - TimeSpan.FromSeconds(0.6);
    private static readonly TimeSpan InterferenceResync = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PressureInterval = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan FlickerTime = TimeSpan.FromSeconds(1.3);
    private static readonly TimeSpan StepFlickerTime = TimeSpan.FromSeconds(0.4);
    private static readonly TimeSpan StepFlickerInterval = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan RepathInterval = TimeSpan.FromSeconds(1.5);

    private static readonly SoundCollectionSpecifier Fact = new("LuaMWatcherFact");
    private static readonly SoundCollectionSpecifier Escape = new("LuaMWatcherEscape");
    private static readonly SoundPathSpecifier Ringing = new("/Audio/_LuaM/Effects/concussion.ogg");
    private static readonly SoundCollectionSpecifier Ambience = new("LuaMWatcherAmbience");
    private static readonly ProtoId<DamageTypePrototype> Blunt = "Blunt";
    private static readonly AudioParams LampClick = AudioParams.Default.WithVolume(-4f).WithVariation(0.15f);

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private BloodstreamSystem _bloodstream = default!;
    [Dependency] private ConcussionSystem _concussion = default!;
    [Dependency] private DamageableSystem _damage = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private NPCSteeringSystem _steering = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedInteractionSystem _interaction = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;
    [Dependency] private SharedJitteringSystem _jitter = default!;
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedStunSystem _stun = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private TurfSystem _turf = default!;

    private readonly Dictionary<ICommonSession, float> _seen = new();
    private readonly List<EntityUid> _expired = new();

    public override void Initialize()
    {
        SubscribeLocalEvent<WatcherComponent, MapInitEvent>(OnMapInit);
        SubscribeLocalEvent<WatcherComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<WatcherComponent, BeforeDamageChangedEvent>(OnDamage);
        SubscribeLocalEvent<WatcherComponent, GetExplosionResistanceEvent>(OnExplosion);
    }

    private void OnMapInit(Entity<WatcherComponent> watcher, ref MapInitEvent args)
    {
        _jitter.AddJitter(watcher, 15f, 18f);
    }

    private void OnShutdown(Entity<WatcherComponent> watcher, ref ComponentShutdown args)
    {
        ClearInterference(watcher.Comp);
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

        // -- Стоит там, где его поставили, пока не решит исчезнуть сам
        watcher.HuntOrigin = Transform(uid).Coordinates;
        watcher.Visible = true;
        watcher.DisappearsAt = now + TimeSpan.FromSeconds(_random.NextFloat(8f, 20f));
        watcher.NextDamage = now + TimeSpan.FromSeconds(0.8);
        watcher.ScareReady = watcher.NextDamage;
        watcher.NextAction = now + TimeSpan.FromSeconds(0.25);
        watcher.NextWhisper = now + TimeSpan.FromSeconds(_random.NextFloat(4f, 8f));
        watcher.NextAmbience = now + TimeSpan.FromSeconds(_random.NextFloat(15f, 30f));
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
        StopChase(uid);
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
            UpdateAftershocks(watcher, now);
            UpdateStepFlicker(uid, watcher, now);

            if (HasComp<ActorComponent>(uid))
            {
                UpdatePossessed(uid, watcher, now);
                continue;
            }

            if (watcher.Target is { } hunted)
                Whisper(watcher, hunted, now);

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
                PlayEscape(uid, watcher);
                Retreat(uid, watcher, now + TimeSpan.FromSeconds(22));
                continue;
            }

            if (watcher.Visible)
            {
                UpdateManifestation(uid, watcher, target, now);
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
            watcher.RepelDamage = 0f;
            FlickerLights(coordinates, FlickerRange, FlickerTime, now);
            watcher.Sightings = foundAmbush ? 0 : Math.Min(watcher.Sightings + 1, 3);
            watcher.NextAction = now + TimeSpan.FromSeconds(0.25);
            watcher.NextDamage = now + TimeSpan.FromSeconds(0.8);
            watcher.ScareReady = watcher.NextDamage;
            watcher.DisappearsAt = now + TimeSpan.FromSeconds(_random.NextFloat(8f, 11f));
            var interference = GetInterference(_transform.GetMapCoordinates(uid), _transform.GetMapCoordinates(target));
            watcher.Interference[player] = interference;
            RaiseNetworkEvent(new WatcherScareEvent(interference, appeared: true), Filter.SinglePlayer(player));
            // -- Звук закреплён за слушателями: убежавший из зоны видимости дослушает его до конца
            _audio.PlayStatic(Fact, Filter.Pvs(coordinates, entityMan: EntityManager).AddPlayer(player), coordinates, true,
                AudioParams.Default.WithMaxDistance(18f).WithRolloffFactor(0.25f));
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

    // -- Админ вселился: никаких телепортов, только аура вокруг
    private void UpdatePossessed(EntityUid uid, WatcherComponent watcher, TimeSpan now)
    {
        StopChase(uid);
        watcher.Target = null;
        watcher.Player = null;
        watcher.Sightings = 0;
        watcher.Repelled = false;
        watcher.RepelDamage = 0f;
        if (!watcher.Visible)
        {
            watcher.Visible = true;
            watcher.ScareReady = now + TimeSpan.FromSeconds(0.8);
        }

        if (now < watcher.NextAction)
            return;

        watcher.NextAction = now + TimeSpan.FromSeconds(0.25);
        Haunt(uid, watcher, now);
    }

    // -- Цель понимает, что за ней охотятся
    private void Whisper(WatcherComponent watcher, EntityUid target, TimeSpan now)
    {
        if (watcher.Player is not { Status: SessionStatus.InGame } player || player.AttachedEntity != target
            || MetaData(target).EntityPaused || !_mobState.IsAlive(target))
            return;

        if (now >= watcher.NextWhisper)
        {
            watcher.NextWhisper = now + TimeSpan.FromSeconds(_random.NextFloat(25f, 55f));
            _popup.PopupEntity(Loc.GetString($"luam-watcher-hunted-{_random.Next(1, HuntedMessages + 1)}"),
                target, target, PopupType.MediumCaution);
        }

        if (now >= watcher.NextAmbience)
        {
            watcher.NextAmbience = now + TimeSpan.FromSeconds(_random.NextFloat(40f, 80f));
            _audio.PlayGlobal(Ambience, player);
        }
    }

    private void UpdateManifestation(EntityUid uid, WatcherComponent watcher, EntityUid target, TimeSpan now)
    {
        var position = _transform.GetMapCoordinates(uid);
        var targetPosition = _transform.GetMapCoordinates(target);
        if (now >= watcher.DisappearsAt || !position.InRange(targetPosition, InterferenceRange + 4f))
        {
            if (now >= watcher.DisappearsAt)
                PlayEscape(uid, watcher);

            Retreat(uid, watcher, now + TimeSpan.FromSeconds(_random.NextFloat(12f, 18f)));
            return;
        }

        watcher.NextAction = now + TimeSpan.FromSeconds(0.25);
        Chase(uid, watcher, target, now);
        if (!Haunt(uid, watcher, now))
            return;

        // -- Сделал своё и пропал, пока жертва ослеплена: вернётся, когда она придёт в себя
        watcher.Sightings = 0;
        Retreat(uid, watcher, now + TimeSpan.FromSeconds(_random.NextFloat(20f, 30f)));
    }

    // -- Помехи, давление и скример всем живым игрокам рядом, а не только цели
    private bool Haunt(EntityUid uid, WatcherComponent watcher, TimeSpan now)
    {
        var position = _transform.GetMapCoordinates(uid);
        if (position.MapId == MapId.Nullspace)
            return false;

        var damageTick = now >= watcher.NextDamage;
        if (damageTick)
            watcher.NextDamage = now + PressureInterval;

        // -- Неизменные помехи тоже повторяем: клиент гасит их, если давно ничего не приходило
        var resync = now >= watcher.NextResync;
        if (resync)
            watcher.NextResync = now + InterferenceResync;

        var scared = false;
        _seen.Clear();
        var players = EntityQueryEnumerator<ActorComponent>();
        while (players.MoveNext(out var victim, out _))
        {
            if (victim == uid || GetPlayer(victim) is not { } player)
                continue;

            var victimPosition = _transform.GetMapCoordinates(victim);
            if (!position.InRange(victimPosition, InterferenceRange))
                continue;

            var interference = GetInterference(position, victimPosition);
            _seen[player] = interference;
            if (resync || !watcher.Interference.TryGetValue(player, out var previous) || previous != interference)
                RaiseNetworkEvent(new WatcherScareEvent(interference), Filter.SinglePlayer(player));

            if (MetaData(victim).EntityPaused || !_interaction.InRangeUnobstructed(position, victim, PressureRange))
                continue;

            if (now >= watcher.ScareReady && position.InRange(victimPosition, ScareRange)
                && (!watcher.ScaredUntil.TryGetValue(victim, out var until) || now >= until))
            {
                ScareVictim(uid, watcher, victim, player, now);
                _seen[player] = 0f;
                scared = true;
                continue;
            }

            // -- Взгляд давит без крови: чем ближе, тем сильнее. Кровь идёт только от скримера
            if (damageTick)
            {
                var amount = (int) MathF.Round(1.5f + 4.5f * interference);
                _bloodstream.WithoutBleeding(victim, () => DealDamage(uid, victim, Blunt, amount));
            }
        }

        foreach (var (player, value) in watcher.Interference)
        {
            if (value > 0f && !_seen.ContainsKey(player) && player.Status == SessionStatus.InGame)
                RaiseNetworkEvent(new WatcherScareEvent(0f), Filter.SinglePlayer(player));
        }

        watcher.Interference.Clear();
        foreach (var (player, value) in _seen)
        {
            watcher.Interference[player] = value;
        }

        return scared;
    }

    private void ScareVictim(EntityUid uid, WatcherComponent watcher, EntityUid victim, ICommonSession player, TimeSpan now)
    {
        RaiseNetworkEvent(new WatcherScareEvent(0f, scare: true), Filter.SinglePlayer(player));
        _audio.PlayGlobal(watcher.ScareSound, player);
        DealDamage(uid, victim, Blunt, 50);
        watcher.ScaredUntil[victim] = now + ScareCooldown;
        watcher.Aftershocks[victim] = now + AftershockDelay;

        // -- Падает сразу, под лицом: когда оно уйдёт с экрана, жертва уже лежит. Слепоту рисует клиент
        // -- Звук падения звучит ещё под лицом, за 0.6 секунды до конца
        if (_mobState.IsAlive(victim))
            _stun.TryKnockdown(victim, TimeSpan.FromSeconds(4) + ScareDuration, true);
    }

    // -- Под конец скримера: звук падения и звон в ушах
    private void UpdateAftershocks(WatcherComponent watcher, TimeSpan now)
    {
        if (watcher.Aftershocks.Count == 0 && watcher.ScaredUntil.Count == 0)
            return;

        _expired.Clear();
        foreach (var (victim, at) in watcher.Aftershocks)
        {
            if (now >= at)
                _expired.Add(victim);
        }

        foreach (var victim in _expired)
        {
            watcher.Aftershocks.Remove(victim);
            if (TerminatingOrDeleted(victim) || !_mobState.IsAlive(victim))
                continue;

            if (TryComp<ActorComponent>(victim, out var actor))
                _audio.PlayGlobal(watcher.DownSound, actor.PlayerSession);

            _concussion.Concuss(victim, 0.85f, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(5), Ringing, blur: true);
            _jitter.DoJitter(victim, TimeSpan.FromSeconds(8), true, 40f, 10f);
            _popup.PopupEntity(Loc.GetString("luam-watcher-aftershock"), victim, victim, PopupType.LargeCaution);
        }

        _expired.Clear();
        foreach (var (victim, until) in watcher.ScaredUntil)
        {
            if (now >= until)
                _expired.Add(victim);
        }

        foreach (var victim in _expired)
        {
            watcher.ScaredUntil.Remove(victim);
        }
    }

    private static float GetInterference(MapCoordinates position, MapCoordinates target)
    {
        var distance = Vector2.Distance(position.Position, target.Position);
        return MathF.Round(Math.Clamp(1f - distance / InterferenceRange, 0f, 1f) * 16f) / 16f;
    }

    private void DealDamage(EntityUid origin, EntityUid target, ProtoId<DamageTypePrototype> type, int amount)
    {
        var damage = new DamageSpecifier(_prototypes.Index(type), amount);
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

    // -- Лампы вокруг моргают раз-другой, а не десять секунд, как от призрака
    // -- Пока он идёт, лампы рядом моргают по разу каждые полторы секунды
    private void UpdateStepFlicker(EntityUid uid, WatcherComponent watcher, TimeSpan now)
    {
        if (now < watcher.NextStepFlicker || !watcher.Visible
            || !TryComp<PhysicsComponent>(uid, out var physics) || physics.LinearVelocity.LengthSquared() < 0.04f)
            return;

        watcher.NextStepFlicker = now + StepFlickerInterval;
        FlickerLights(Transform(uid).Coordinates, StepFlickerRange, StepFlickerTime, now);
    }

    private void FlickerLights(EntityCoordinates coordinates, float range, TimeSpan duration, TimeSpan now)
    {
        foreach (var light in _lookup.GetEntitiesInRange<PoweredLightComponent>(coordinates, range))
        {
            if (HasComp<BlinkingPoweredLightComponent>(light))
                continue;

            var blinking = AddComp<BlinkingPoweredLightComponent>(light);
            blinking.StopBlinkingTime = now + duration;
            Dirty(light, blinking);

            // -- Щелчок лампы: клиентская анимация мигания звучит только на полусекунде, короткая вспышка до неё не доходит
            if (light.Comp.CurrentLit)
                _audio.PlayPvs(light.Comp.TurnOnSound, light, LampClick);
        }
    }

    // -- Медленно идёт к цели: напрямую, пока видит её, путь ищет, только упёршись в преграду.
    // -- Открывает только двери без доступа: доступов у него нет, остальные обходит как стену
    private void Chase(EntityUid uid, WatcherComponent watcher, EntityUid target, TimeSpan now)
    {
        EnsureComp<ActiveNPCComponent>(uid);
        var steering = _steering.Register(uid, new EntityCoordinates(target, Vector2.Zero));
        steering.Range = ChaseStopRange;
        steering.Flags = PathFlags.Interact;

        // -- Без пути steering замирает насовсем: время от времени пробуем снова, вдруг цель вышла или дверь открылась
        if (steering.Status != SteeringStatus.NoPath)
        {
            watcher.NextRepath = now + RepathInterval;
            return;
        }

        if (now < watcher.NextRepath)
            return;

        // -- Сбрасываем и счётчик неудач, и «застревание»: иначе стоявший на месте сразу снова сдаётся
        watcher.NextRepath = now + RepathInterval;
        steering.PathfindToken?.Cancel();
        steering.PathfindToken = null;
        steering.CurrentPath.Clear();
        steering.FailedPathCount = 0;
        steering.LastStuckCoordinates = Transform(uid).Coordinates;
        steering.LastStuckTime = now;
        steering.Status = SteeringStatus.Moving;
    }

    private void StopChase(EntityUid uid)
    {
        _steering.Unregister(uid);
        RemComp<ActiveNPCComponent>(uid);
    }

    // -- Уходит со скрежетом: время вышло или его отогнали. Слышат все рядом и сама цель
    private void PlayEscape(EntityUid uid, WatcherComponent watcher)
    {
        var coordinates = Transform(uid).Coordinates;
        var filter = Filter.Pvs(coordinates, entityMan: EntityManager);
        if (watcher.Player is { Status: SessionStatus.InGame } player)
            filter.AddPlayer(player);

        _audio.PlayStatic(Escape, filter, coordinates, true, AudioParams.Default.WithMaxDistance(18f).WithRolloffFactor(0.25f));
    }

    private void Retreat(EntityUid uid, WatcherComponent watcher, TimeSpan nextAction)
    {
        StopChase(uid);
        ClearInterference(watcher);
        watcher.Visible = false;
        watcher.RepelDamage = 0f;
        watcher.NextAction = nextAction;
        _transform.DetachEntity(uid);
    }

    private void ClearInterference(WatcherComponent watcher)
    {
        foreach (var (player, value) in watcher.Interference)
        {
            if (value > 0f && player.Status == SessionStatus.InGame)
                RaiseNetworkEvent(new WatcherScareEvent(0f), Filter.SinglePlayer(player));
        }

        watcher.Interference.Clear();
    }

    private void OnDamage(Entity<WatcherComponent> watcher, ref BeforeDamageChangedEvent args)
    {
        args.Cancelled = true;
        if (!watcher.Comp.Visible || !(HasComp<ProjectileComponent>(args.Tool)
            || HasComp<HitscanBasicDamageComponent>(args.Tool) || HasComp<GunComponent>(args.Tool)))
            return;

        watcher.Comp.RepelDamage += args.Damage.GetTotal().Float();
        if (watcher.Comp.RepelDamage >= RepelThreshold)
            watcher.Comp.Repelled = true;
    }

    private void OnExplosion(Entity<WatcherComponent> watcher, ref GetExplosionResistanceEvent args)
    {
        args.DamageCoefficient = 0;
        if (watcher.Comp.Visible)
            watcher.Comp.Repelled = true;
    }
}
