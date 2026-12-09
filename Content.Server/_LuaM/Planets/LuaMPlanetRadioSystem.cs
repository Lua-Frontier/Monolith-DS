/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server.Popups;
using Content.Server.Radio;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.Caverns;
using Content.Shared._WG.Planets;
using Content.Shared.Popups;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Planets;

// -- Связь под небом планеты, как на экспедициях: рации слышат сектор, но передать можно только по ближнему каналу,
// -- и слышат его только на этой же планете (на любом её слое). Масс-трансивер, который это снимет, ещё не доделан
public sealed partial class LuaMPlanetRadioSystem : EntitySystem
{
    public static readonly ProtoId<Content.Shared.Radio.RadioChannelPrototype> PlanetChannel = "Traffic";
    private static readonly TimeSpan PopupCooldown = TimeSpan.FromSeconds(3);

    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private PopupSystem _popup = default!;

    private readonly Dictionary<EntityUid, TimeSpan> _nextPopup = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RadioSendAttemptEvent>(OnSendAttempt);
    }

    private void OnSendAttempt(ref RadioSendAttemptEvent args)
    {
        if (args.Cancelled || args.Channel.ID == PlanetChannel.Id || GetPlanet(Transform(args.RadioSource).MapUid) == null)
            return;

        args.Cancelled = true;
        NotifySpeaker(args.RadioSource);
    }

    /// <summary>Сеть планеты, под небом которой лежит карта; null для космоса, орбиты и обычных карт.</summary>
    public EntityUid? GetPlanet(EntityUid? map)
    {
        for (var depth = 0; depth < 4 && map is { } uid; depth++)
        {
            if (HasComp<WGOrbitLayerComponent>(uid))
                return null;

            if (TryComp<WGPlanetLayerComponent>(uid, out var layer))
                return GetEntity(layer.Network);

            if (TryComp<WGCavernLayerComponent>(uid, out var cavern))
                map = cavern.Ground;
            else if (TryComp<CEZTransitMapComponent>(uid, out var transit))
                map = transit.LowerMap;
            else
                return null;
        }

        return null;
    }

    // -- Рация обычно надета или в руке: подсказку получает тот, кто её держит
    private void NotifySpeaker(EntityUid radio)
    {
        var holder = radio;
        for (var i = 0; i < 3 && !HasComp<ActorComponent>(holder); i++)
        {
            var parent = Transform(holder).ParentUid;
            if (!parent.IsValid())
                return;
            holder = parent;
        }

        if (!HasComp<ActorComponent>(holder))
            return;

        var now = _timing.CurTime;
        if (_nextPopup.TryGetValue(holder, out var next) && now < next)
            return;

        // -- Просроченные кулдауны больше не нужны: словарь не копит всех, кто когда-то пытался говорить
        if (_nextPopup.Count > 64)
        {
            foreach (var (uid, until) in _nextPopup)
            {
                if (until <= now)
                    _nextPopup.Remove(uid);
            }
        }

        _nextPopup[holder] = now + PopupCooldown;
        _popup.PopupEntity(Loc.GetString("luam-planet-radio-blocked"), holder, holder, PopupType.MediumCaution);
    }
}
