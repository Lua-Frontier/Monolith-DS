using System.Linq;
using System.Numerics;
using Content.Shared._Mono.Company; // LuaM: check TSF biocode before the awakened sword blink
using Content.Shared._White.Standing;
using Content.Shared.Interaction.Events;
using Content.Shared.Item.ItemToggle.Components; // LuaM
using Content.Shared.Physics;
using Content.Shared.Popups;
using Content.Shared.Timing;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Network;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Systems;

namespace Content.Shared._White.Blink;

public abstract partial class SharedBlinkSystem : EntitySystem
{
    [Dependency] private INetManager _net = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedPhysicsSystem _physics = default!;
    [Dependency] private TelefragSystem _telefrag = default!;
    [Dependency] private UseDelaySystem _useDelay = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private CompanyAccessReaderSystem _companyAccess = default!; // LuaM

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<BlinkComponent, UseInHandEvent>(OnUseInHand);
        SubscribeLocalEvent<BlinkComponent, ItemToggledEvent>(OnItemToggled); // LuaM: link blink state to sword activation
        SubscribeAllEvent<BlinkEvent>(OnBlink);
    }

    private void OnUseInHand(Entity<BlinkComponent> ent, ref UseInHandEvent args)
    {
        if (args.Handled)
            return;

        if (ent.Comp.DisableWhenToggleActivated) // LuaM: let the sword's ItemToggle handle the input
            return;

        ent.Comp.IsActive = !ent.Comp.IsActive;
        var message = ent.Comp.IsActive ? "blink-activated-message" : "blink-deactivated-message";
        _popup.PopupClient(Loc.GetString(message), args.User);
        Dirty(ent);
        args.Handled = true;
    }

    // LuaM-start: disable the awakened sword's blink while its blades are active
    private void OnItemToggled(Entity<BlinkComponent> ent, ref ItemToggledEvent args)
    {
        if (!ent.Comp.DisableWhenToggleActivated)
            return;

        ent.Comp.IsActive = !args.Activated;
        Dirty(ent);
    }
    // LuaM-end

    private void OnBlink(BlinkEvent msg, EntitySessionEventArgs args)
    {
        if (args.SenderSession.AttachedEntity == null)
            return;

        var user = args.SenderSession.AttachedEntity.Value;

        if (!TryComp(user, out TransformComponent? xform))
            return;

        var weapon = GetEntity(msg.Weapon);

        if (!TryComp(weapon, out BlinkComponent? blink))
            return;

        if (!blink.IsActive || !TryComp(weapon, out UseDelayComponent? delay) ||
            _useDelay.IsDelayed((weapon, delay), blink.BlinkDelay))
            return;

        // LuaM-start: deny blink for users outside the sword's company and apply its cooldown
        if (blink.DisableWhenToggleActivated &&
            (!TryComp(weapon, out CompanyAccessReaderComponent? access) || !_companyAccess.HasCompanyAccess(user, access)))
        {
            // LuaM: several blink events may arrive while RMB is held; only the first denied attempt starts cooldown and shows a popup.
            if (!_useDelay.TryResetDelay((weapon, delay), checkDelayed: true, id: blink.BlinkDelay))
                return;

            _popup.PopupClient(Loc.GetString("company-tsf-access-denied"), user, user);
            return;
        }
        // LuaM-end

        var coords = _transform.GetWorldPosition(xform);
        var dir = msg.Direction.Normalized();
        var range = MathF.Min(blink.Distance, msg.Direction.Length());

        var ray = new CollisionRay(coords, dir, (int) (CollisionGroup.Impassable | CollisionGroup.InteractImpassable));
        var rayResults = _physics.IntersectRay(xform.MapID, ray, range, user, false).ToList();

        Vector2 targetPos;
        if (rayResults.Count > 0)
            targetPos = rayResults.MinBy(x => (x.HitPos - coords).Length()).HitPos - dir;
        else
            targetPos = coords + (msg.Direction.Length() > blink.Distance ? dir * blink.Distance : msg.Direction);

        _useDelay.TryResetDelay((weapon, delay), id: blink.BlinkDelay);
        _transform.SetWorldPosition(user, targetPos);
        _audio.PlayPredicted(blink.BlinkSound, user, user);
        if (_net.IsServer) // Prediction issues
            _telefrag.DoTelefrag(user, xform.Coordinates, blink.KnockdownTime);
    }
}
