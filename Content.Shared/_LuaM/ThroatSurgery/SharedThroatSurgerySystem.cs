/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._Shitmed.Medical.Surgery.Conditions;
using Content.Shared._Shitmed.Medical.Surgery.Steps;
using Content.Shared.Body.Part;
using Content.Shared.CCVar;
using Content.Shared.Corvax.TTS;
using Robust.Shared.Configuration;

namespace Content.Shared._LuaM.ThroatSurgery;

public abstract partial class SharedThroatSurgerySystem : EntitySystem
{
    [Dependency] private IConfigurationManager _config = default!;

    public override void Initialize()
    {
        SubscribeLocalEvent<ThroatSurgeryConditionComponent, SurgeryValidEvent>(OnValidateSurgery);
        SubscribeLocalEvent<VocalCordsSelectVoiceStepComponent, SurgeryStepCompleteCheckEvent>(OnVoiceCheck);
        SubscribeLocalEvent<VocalCordsFixVoiceStepComponent, SurgeryStepCompleteCheckEvent>(OnFixVoiceCheck);
    }

    private void OnValidateSurgery(Entity<ThroatSurgeryConditionComponent> ent, ref SurgeryValidEvent args)
    {
        args.Cancelled |= !TryComp<BodyPartComponent>(args.Part, out var part) ||
            part.Body != args.Body ||
            ent.Comp.Tuning && (!HasComp<TTSComponent>(args.Body) || !_config.GetCVar(CCVars.TTSEnabled));
    }

    private void OnFixVoiceCheck(Entity<VocalCordsFixVoiceStepComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        args.Cancelled |= HasComp<VocalCordsTuningIncisionComponent>(args.Part);
    }

    private void OnVoiceCheck(Entity<VocalCordsSelectVoiceStepComponent> ent, ref SurgeryStepCompleteCheckEvent args)
    {
        args.Cancelled |= !HasComp<VocalCordsVoiceSelectedComponent>(args.Part);
    }
}
