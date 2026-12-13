using Content.Shared._LuaM.Clothing;
using Content.Server.Body.Systems;
using Content.Shared.Chemistry.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.Popups;
using Robust.Shared.Audio.Systems;

namespace Content.Server._LuaM.Clothing;

public sealed partial class RegenerationClothingSystem : EntitySystem
{
    [Dependency] private BloodstreamSystem _bloodstream = default!;
    [Dependency] private MobStateSystem _mobState = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private SharedPopupSystem _popup = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RegenerationClothingComponent, ActivateClothingRegenerationEvent>(OnActivate);
    }

    private void OnActivate(Entity<RegenerationClothingComponent> ent, ref ActivateClothingRegenerationEvent args)
    {
        if (args.Handled || _mobState.IsDead(args.Performer))
            return;

        var dose = new Solution(ent.Comp.Reagent, ent.Comp.Amount);
        if (!_bloodstream.TryAddToChemicals(args.Performer, dose))
            return;

        args.Handled = true;
        _audio.PlayPvs(ent.Comp.ActivateSound, args.Performer);
        _popup.PopupEntity(Loc.GetString(ent.Comp.StartPopup), args.Performer, args.Performer);
    }
}
