/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System.Threading.Tasks;
using Content.Server._WG.PlanetPois;
using Content.Server._WG.Planets;
using Content.Server.Chat.Systems;
using Content.Server.GameTicking;
using Content.Server.GameTicking.Rules;
using Content.Server.StationEvents;
using Content.Shared.GameTicking;
using Content.Shared.GameTicking.Components;
using Robust.Server.Player;
using Robust.Shared.Player;
using Robust.Shared.Random;

namespace Content.Server._LuaM.Planets;

public sealed partial class LuaMPlanetWreckRuleSystem : GameRuleSystem<LuaMPlanetWreckRuleComponent>
{
    [Dependency] private WGPlanetPoiSystem _pois = default!;
    [Dependency] private EventManagerSystem _events = default!;
    [Dependency] private IPlayerManager _players = default!;
    [Dependency] private LuaMPlanetRadioSystem _planets = default!;
    [Dependency] private ChatSystem _chat = default!;

    // Shared across rule instances. Restarting a rule must not reset the round limit.
    private Schedule _schedule = new();
    private EntityUid? _loading;

    internal sealed class Schedule
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
        private TimeSpan? _next;
        private int _launched;

        public void Start(TimeSpan now) => _next ??= now + Interval;

        public bool TryAttempt(TimeSpan now)
        {
            if (_launched >= 3 || _next is not { } next || now < next)
                return false;
            _next = now + Interval;
            return true;
        }

        public void Launched(TimeSpan now)
        {
            _launched++;
            _next = now + TimeSpan.FromHours(1);
        }
    }

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RoundRestartCleanupEvent>(_ =>
        {
            _schedule = new();
            _loading = null;
        });
    }

    protected override void Started(EntityUid uid, LuaMPlanetWreckRuleComponent component, GameRuleComponent gameRule, GameRuleStartedEvent args)
    {
        _schedule.Start(Timing.CurTime);
    }

    protected override void ActiveTick(EntityUid uid, LuaMPlanetWreckRuleComponent component, GameRuleComponent gameRule, float frameTime)
    {
        if (_loading != null || GameTicker.RunLevel != GameRunLevel.InRound || !_schedule.TryAttempt(Timing.CurTime)
            || !_events.EventsEnabled || !RobustRandom.Prob(component.Chance))
            return;

        var worlds = EntityQueryEnumerator<WGPlanetNetworkComponent>();
        while (worlds.MoveNext(out var world, out var network))
        {
            if (network.Surface != component.Surface || network.GenerationState != WGPlanetGenerationState.Ready
                || !TryComp<WGPlanetPoiComponent>(network.GroundMap, out var sites) || !sites.NetworkReady || sites.WreckTable == null)
                continue;

            _loading = uid;
            _ = DropAsync(uid, (world, network));
            break;
        }
    }

    private async Task DropAsync(EntityUid rule, Entity<WGPlanetNetworkComponent> network)
    {
        bool Active() => _loading == rule && !TerminatingOrDeleted(rule) && GameTicker.IsGameRuleActive(rule)
                         && GameTicker.RunLevel == GameRunLevel.InRound && _events.EventsEnabled;
        try
        {
            if (await _pois.TryDropWreckAsync(network, Active) is not { } spot)
                return;

            _schedule.Launched(Timing.CurTime);
            var filter = Filter.Empty();
            foreach (var session in _players.Sessions)
            {
                if (session.AttachedEntity is { } player && _planets.GetPlanet(Transform(player).MapUid) == network.Owner)
                    filter.AddPlayer(session);
            }

            _chat.DispatchFilteredAnnouncement(filter,
                Loc.GetString("luam-planet-wreck-falling", ("x", spot.X), ("y", spot.Y)),
                sender: Loc.GetString("luam-planet-wreck-sender"));
        }
        catch (Exception error)
        {
            Log.Error($"Failed to drop a shuttle on {ToPrettyString(network.Owner)}: {error}");
        }
        finally
        {
            if (_loading == rule)
                _loading = null;
        }
    }
}
