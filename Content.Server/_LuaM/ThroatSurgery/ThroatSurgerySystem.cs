/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Server.Chat.Systems;
using Content.Server.Speech.EntitySystems;
using Content.Shared._LuaM.ThroatSurgery;
using Content.Shared._Shitmed.Medical.Surgery;
using Content.Shared.Body.Part;
using Content.Shared.CCVar;
using Content.Shared.Corvax.TTS;
using Content.Shared.Popups;
using Robust.Shared.Configuration;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._LuaM.ThroatSurgery;

public sealed partial class ThroatSurgerySystem : SharedThroatSurgerySystem
{
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedPopupSystem _popup = default!;
    [Dependency] private SharedUserInterfaceSystem _ui = default!;

    private const float ScreamInjuryChance = 0.02f;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<VocalCordsSelectVoiceStepComponent, SurgeryStepEvent>(OnVoiceStep);
        SubscribeLocalEvent<VocalCordsFixVoiceStepComponent, SurgeryStepEvent>(OnFixVoice);
        SubscribeLocalEvent<ThroatRetractedComponent, ComponentShutdown>(OnThroatRetractedShutdown);
        SubscribeLocalEvent<VocalCordsDamagedComponent, EmoteEvent>(OnDamagedEmote,
            before: [typeof(VocalSystem), typeof(MumbleAccentSystem)]);
        SubscribeLocalEvent<VocalCordsTunedComponent, EmoteEvent>(OnTunedEmote,
            before: [typeof(VocalSystem), typeof(MumbleAccentSystem)]);
        Subs.BuiEvents<VocalCordsVoiceUiComponent>(ThroatSurgeryUiKey.Voice,
            subs => subs.Event<ThroatSurgerySelectVoiceMessage>(OnVoiceSelected));
    }

    private void OnVoiceStep(Entity<VocalCordsSelectVoiceStepComponent> ent, ref SurgeryStepEvent args)
    {
        _ui.CloseUi(args.Body, ThroatSurgeryUiKey.Voice);

        var session = EnsureComp<VocalCordsVoiceUiComponent>(args.Body);
        session.Surgeon = args.User;
        session.Head = args.Part;

        if (!_ui.HasUi(args.Body, ThroatSurgeryUiKey.Voice))
        {
            _ui.SetUi(args.Body, ThroatSurgeryUiKey.Voice,
                new InterfaceData(clientType: "Content.Client._LuaM.ThroatSurgery.ThroatSurgeryBoundUserInterface"));
        }

        _ui.TryOpenUi(args.Body, ThroatSurgeryUiKey.Voice, args.User);
    }

    private void OnThroatRetractedShutdown(Entity<ThroatRetractedComponent> ent, ref ComponentShutdown args)
    {
        if (TryComp<BodyPartComponent>(ent, out var head) && head.Body is { } body)
            _ui.CloseUi(body, ThroatSurgeryUiKey.Voice);
    }

    private void OnVoiceSelected(Entity<VocalCordsVoiceUiComponent> ent, ref ThroatSurgerySelectVoiceMessage args)
    {
        var head = ent.Comp.Head;
        if (args.Actor != ent.Comp.Surgeon ||
            !_ui.IsUiOpen(ent.Owner, SurgeryUIKey.Key, args.Actor) ||
            !TryComp<BodyPartComponent>(head, out var part) ||
            part.Body != ent.Owner ||
            !HasComp<ThroatRetractedComponent>(head) ||
            !HasComp<VocalCordsTuningIncisionComponent>(head) ||
            HasComp<VocalCordsDamagedComponent>(ent) ||
            HasComp<VocalCordsVoiceSelectedComponent>(head) ||
            !_config.GetCVar(CCVars.TTSEnabled) ||
            !_prototypes.TryIndex<TTSVoicePrototype>(args.Voice, out var voice) ||
            !voice.RoundStart)
            return;

        EnsureComp<VocalCordsVoiceSelectedComponent>(head).Voice = voice.ID;
        _ui.CloseUi(ent.Owner, ThroatSurgeryUiKey.Voice, args.Actor);
    }

    private void OnFixVoice(Entity<VocalCordsFixVoiceStepComponent> ent, ref SurgeryStepEvent args)
    {
        if (!TryComp<VocalCordsVoiceSelectedComponent>(args.Part, out var selected) ||
            !TryComp<TTSComponent>(args.Body, out var tts))
            return;

        tts.VoicePrototypeId = selected.Voice;
        EnsureComp<VocalCordsTunedComponent>(args.Body);
        RemComp<VocalCordsVoiceSelectedComponent>(args.Part);
        RemComp<VocalCordsTuningIncisionComponent>(args.Part);
    }

    private void OnDamagedEmote(Entity<VocalCordsDamagedComponent> ent, ref EmoteEvent args)
    {
        if (args.Emote.ID == "Scream")
            args.Handled = true;
    }

    private void OnTunedEmote(Entity<VocalCordsTunedComponent> ent, ref EmoteEvent args)
    {
        if (args.Handled ||
            args.Emote.ID != "Scream" ||
            HasComp<VocalCordsDamagedComponent>(ent) ||
            !_random.Prob(ScreamInjuryChance))
            return;

        args.Handled = true;
        EnsureComp<VocalCordsDamagedComponent>(ent);
        _popup.PopupEntity(Loc.GetString("throat-surgery-voice-strain"), ent, ent, PopupType.MediumCaution);
    }
}
