/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */

using Content.Server.Popups;
using Content.Server.Power.Components; // SCM
using Content.Server.Radio;
using Content.Shared._CE.ZLevels.Core.Components;
using Content.Shared._WG.Caverns;
using Content.Shared._WG.Planets;
using Content.Shared.Popups;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Planets;

// SCM-start
[RegisterComponent]
public sealed partial class SCMPlanetTransceiverComponent : Component;

// Сектор слышен всегда. Для передачи из атмосферы за пределами ближнего канала нужна рабочая мачта.
// SCM-end
public sealed partial class SCMPlanetRadioSystem : EntitySystem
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
        // SCM-start
        if (args.Cancelled || args.Channel.ID == PlanetChannel.Id ||
            GetPlanet(Transform(args.RadioSource).MapUid) is not { } planet || HasUplink(planet))
            return;
        // SCM-end

        args.Cancelled = true;
        NotifySpeaker(args.RadioSource);
    }

    // SCM-start
    private bool HasUplink(EntityUid planet)
    {
        var masts = EntityQueryEnumerator<SCMPlanetTransceiverComponent, ApcPowerReceiverComponent, TransformComponent>();
        while (masts.MoveNext(out var uid, out _, out var power, out var transform))
        {
            if (power.Powered && transform.Anchored && !EntityManager.IsQueuedForDeletion(uid) &&
                GetPlanet(transform.MapUid) == planet)
                return true;
        }

        return false;
    }
    // SCM-end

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
        _popup.PopupEntity(Loc.GetString("scm-planet-radio-blocked"), holder, holder, PopupType.MediumCaution);
    }
}
