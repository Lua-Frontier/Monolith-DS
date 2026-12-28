using Content.Client.Message;
using Content.Client.Stylesheets;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.FixedPoint;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Timing;

namespace Content.Client.Chemistry.UI;

public sealed class HyposprayStatusControl : Control
{
    private readonly Entity<HyposprayComponent> _parent;
    private readonly RichTextLabel _label;
    // SCM-start
    private readonly SharedHypospraySystem _hypospray;
    private FixedPoint2 _prevDose;
    private bool _missingVial;
    // SCM-end

    private FixedPoint2 PrevVolume;
    private FixedPoint2 PrevMaxVolume;
    private bool PrevOnlyAffectsMobs;

    public HyposprayStatusControl(Entity<HyposprayComponent> parent, SharedHypospraySystem hypospray) // SCM
    {
        _parent = parent;
        _hypospray = hypospray; // SCM
        _label = new RichTextLabel { StyleClasses = { StyleNano.StyleClassItemStatus } };
        AddChild(_label);
    }

    protected override void FrameUpdate(FrameEventArgs args)
    {
        base.FrameUpdate(args);

        // SCM-start
        if (!_hypospray.TryGetSolution(_parent, out _, out var solution))
        {
            if (_parent.Comp.VialSlot != null && !_missingVial)
            {
                _missingVial = true;
                _label.SetMessage(Loc.GetString("viper-hypospray-no-vial"));
            }

            return;
        }
        // SCM-end

        // only updates the UI if any of the details are different than they previously were
        if (PrevVolume == solution.Volume
            && PrevMaxVolume == solution.MaxVolume
            && !_missingVial && _prevDose == _parent.Comp.TransferAmount // SCM
            && PrevOnlyAffectsMobs == _parent.Comp.OnlyAffectsMobs)
            return;

        PrevVolume = solution.Volume;
        PrevMaxVolume = solution.MaxVolume;
        PrevOnlyAffectsMobs = _parent.Comp.OnlyAffectsMobs;

        // SCM-start
        _missingVial = false;
        _prevDose = _parent.Comp.TransferAmount;
        if (_parent.Comp.VialSlot != null)
        {
            _label.SetMarkup(Loc.GetString("viper-hypospray-status",
                ("volume", solution.Volume), ("max", solution.MaxVolume), ("dose", _prevDose)));
            return;
        }
        // SCM-end

        var modeStringLocalized = Loc.GetString(_parent.Comp.OnlyAffectsMobs switch
        {
            false => "hypospray-all-mode-text",
            true => "hypospray-mobs-only-mode-text",
        });

        _label.SetMarkup(Loc.GetString("hypospray-volume-label",
            ("currentVolume", solution.Volume),
            ("totalVolume", solution.MaxVolume),
            ("modeString", modeStringLocalized)));
    }
}
