using System.Linq;
using Content.Server.Body.Systems;
using Content.Server.Chat.Systems;
using Content.Shared._LuaM.Autodoc;
using Content.Shared.Bed.Sleep;
using Content.Shared.Body.Components;
using Content.Shared.Chat;
using Content.Shared.DoAfter;
using Content.Shared.Power.EntitySystems;

namespace Content.Server._LuaM.Autodoc;

public sealed partial class AutodocSystem : SharedAutodocSystem
{
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private InternalsSystem _internals = default!;
    [Dependency] private SharedPowerReceiverSystem _power = default!;
    [Dependency] private SharedDoAfterSystem _doAfter = default!;
    [Dependency] private SleepingSystem _sleeping = default!;

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        var query = EntityQueryEnumerator<ActiveAutodocComponent, AutodocComponent>();
        var now = Timing.CurTime;
        while (query.MoveNext(out var uid, out var active, out var comp))
        {
            if (now < active.NextUpdate)
                continue;

            active.NextUpdate = now + comp.UpdateDelay;
            if (HasComp<ActiveDoAfterComponent>(uid) || !_power.IsPowered(uid))
                continue;

            if (Proceed((uid, comp, active)))
                RemCompDeferred<ActiveAutodocComponent>(uid);
        }
    }

    protected override void OnProgramStopped(Entity<AutodocComponent> ent)
    {
        if (TryComp<DoAfterComponent>(ent, out var doAfters))
        {
            foreach (var id in doAfters.DoAfters.Keys.ToList())
            {
                _doAfter.Cancel(ent, id, doAfters);
            }
        }

        if (GetPatient(ent) is not { } patient)
            return;

        if (TryComp<InternalsComponent>(patient, out var internals) && _internals.AreInternalsWorking(patient, internals))
            _internals.DisconnectTank((patient, internals));

        _sleeping.TryWaking(patient);
    }

    public override void Say(EntityUid uid, string msg)
    {
        _chat.TrySendInGameICMessage(uid, msg, InGameICChatType.Speak, hideChat: false, hideLog: true, checkRadioPrefix: false);
    }
}
