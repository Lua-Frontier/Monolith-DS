using Content.Shared._LuaM.Vehicles.Components; // LuaM
using Content.Server.Atmos.Piping.Components;
using Content.Server.Atmos.Piping.EntitySystems;
using Content.Shared.DoAfter;
using Content.Shared.Interaction;
using Content.Shared.SprayPainter;
using Content.Shared.SprayPainter.Components;

namespace Content.Server.SprayPainter;

/// <summary>
/// Handles spraying pipes using a spray painter.
/// Airlocks are handled in shared.
/// </summary>
public sealed partial class SprayPainterSystem : SharedSprayPainterSystem
{
    [Dependency] private AtmosPipeColorSystem _pipeColor = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<SprayPainterComponent, SprayPainterPipeDoAfterEvent>(OnPipeDoAfter);

        // LuaM-start
        SubscribeLocalEvent<VehiclePaintComponent, InteractUsingEvent>(OnVehicleInteract);
        SubscribeLocalEvent<SprayPainterComponent, PaintVehicleDoAfterEvent>(OnVehiclePainted);
        // LuaM-end
        SubscribeLocalEvent<AtmosPipeColorComponent, InteractUsingEvent>(OnPipeInteract);
        SubscribeLocalEvent<SprayPainterComponent, AfterInteractEvent>(OnFloorAfterInteract); // LuaM
    }

    // LuaM-start
    private void OnVehicleInteract(Entity<VehiclePaintComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled || !TryComp<SprayPainterComponent>(args.Used, out var painter))
            return;

        args.Handled = true;
        if (painter.VehicleColor is not { } tint)
        {
            _popup.PopupEntity(Loc.GetString("spray-painter-vehicle-unset"), ent, args.User);
            return;
        }

        if (ent.Comp.Tint == tint)
        {
            _popup.PopupEntity(Loc.GetString("spray-painter-vehicle-same"), ent, args.User);
            return;
        }

        if (!HasPaint(args.Used, painter.VehicleChargeCost, args.User, predicted: false))
            return;

        DoAfter.TryStartDoAfter(new DoAfterArgs(EntityManager, args.User, painter.VehicleSprayTime,
            new PaintVehicleDoAfterEvent { Tint = tint }, args.Used, target: ent, used: args.Used)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            NeedHand = true,
        });
    }

    private void OnVehiclePainted(Entity<SprayPainterComponent> ent, ref PaintVehicleDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled || args.Args.Target is not { } target ||
            !TryComp<VehiclePaintComponent>(target, out var paint) || paint.Tint == args.Tint ||
            !TryUsePaint(ent, ent.Comp.VehicleChargeCost))
            return;

        args.Handled = true;
        paint.Tint = args.Tint;
        Dirty(target, paint);
        Audio.PlayPvs(ent.Comp.SpraySound, ent);
    }
    // LuaM-end

    private void OnPipeDoAfter(Entity<SprayPainterComponent> ent, ref SprayPainterPipeDoAfterEvent args)
    {
        if (args.Handled || args.Cancelled)
            return;

        if (args.Args.Target is not {} target)
            return;

        if (!TryComp<AtmosPipeColorComponent>(target, out var color))
            return;

        if (!TryUsePaint(ent, ent.Comp.PipeChargeCost)) // LuaM
            return;

        Audio.PlayPvs(ent.Comp.SpraySound, ent);

        _pipeColor.SetColor(target, color, args.Color);

        args.Handled = true;
    }

    private void OnPipeInteract(Entity<AtmosPipeColorComponent> ent, ref InteractUsingEvent args)
    {
        if (args.Handled)
            return;

        if (!TryComp<SprayPainterComponent>(args.Used, out var painter) || painter.PickedColor is not {} colorName)
            return;

        if (!painter.ColorPalette.TryGetValue(colorName, out var color))
            return;

        // LuaM-start
        if (!HasPaint(args.Used, painter.PipeChargeCost, args.User, predicted: false))
        {
            args.Handled = true;
            return;
        }
        // LuaM-end

        var doAfterEventArgs = new DoAfterArgs(EntityManager, args.User, painter.PipeSprayTime, new SprayPainterPipeDoAfterEvent(color), args.Used, target: ent, used: args.Used)
        {
            BreakOnMove = true,
            BreakOnDamage = true,
            // multiple pipes can be sprayed at once just not the same one
            DuplicateCondition = DuplicateConditions.SameTarget,
            NeedHand = true,
        };

        args.Handled = DoAfter.TryStartDoAfter(doAfterEventArgs);
    }
}
