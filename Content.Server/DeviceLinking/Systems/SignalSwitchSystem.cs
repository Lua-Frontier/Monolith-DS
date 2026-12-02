using Content.Server.DeviceLinking.Components;
using Content.Server.DeviceNetwork;
using Content.Server.Popups; // LuaM
using Content.Shared.Access.Systems; // LuaM
using Content.Shared.Interaction;
using Content.Shared.Lock; // LuaM
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;

namespace Content.Server.DeviceLinking.Systems;

public sealed partial class SignalSwitchSystem : EntitySystem
{
    [Dependency] private DeviceLinkSystem _deviceLink = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private AccessReaderSystem _accessReader = default!; // LuaM
    [Dependency] private PopupSystem _popup = default!; // LuaM

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SignalSwitchComponent, ComponentInit>(OnInit);
        // LuaM: before the lock, so a click on a locked button presses it for those with access instead of unlocking it
        SubscribeLocalEvent<SignalSwitchComponent, ActivateInWorldEvent>(OnActivated, before: [typeof(LockSystem)]);
    }

    private void OnInit(EntityUid uid, SignalSwitchComponent comp, ComponentInit args)
    {
        _deviceLink.EnsureSourcePorts(uid, comp.OnPort, comp.OffPort, comp.StatusPort);
    }

    private void OnActivated(EntityUid uid, SignalSwitchComponent comp, ActivateInWorldEvent args)
    {
        if (args.Handled || !args.Complex)
            return;

        // LuaM-start: a locked switch only works for those its access reader lets through
        if (TryComp<LockComponent>(uid, out var lockComp) && lockComp.Locked && !_accessReader.IsAllowed(args.User, uid))
        {
            _popup.PopupEntity(Loc.GetString("lock-comp-has-user-access-fail"), uid, args.User);
            args.Handled = true;
            return;
        }
        // LuaM-end

        comp.State = !comp.State;
        _deviceLink.InvokePort(uid, comp.State ? comp.OnPort : comp.OffPort);

        // only send status if it's a toggle switch and not a button
        if (comp.OnPort != comp.OffPort)
        {
            _deviceLink.SendSignal(uid, comp.StatusPort, comp.State);
        }

        _audio.PlayPvs(comp.ClickSound, uid, AudioParams.Default.WithVariation(0.125f).WithVolume(8f));

        args.Handled = true;
    }
}
