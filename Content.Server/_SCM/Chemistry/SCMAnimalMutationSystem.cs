using System.Linq;
using System.Text.RegularExpressions;
using Content.Server._Mono.Cleanup;
using Content.Server._SCM.Body;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.Polymorph.Components;
using Content.Server.Polymorph.Systems;
using Content.Server.Popups;
using Content.Server.Speech;
using Content.Shared.Chat.Prototypes;
using Content.Shared.Chemistry.Components;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Content.Shared.Jittering;
using Content.Shared.Polymorph;
using Content.Shared.Rejuvenate;
using Content.Shared.Speech;
using Content.Shared.Speech.Components;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;
using Robust.Shared.Timing;

namespace Content.Server._SCM.Chemistry;

public sealed partial class SCMAnimalMutationSystem : EntitySystem
{
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private SharedJitteringSystem _jitter = default!;
    [Dependency] private BloodstreamSystem _blood = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedHumanoidAppearanceSystem _appearance = default!;
    [Dependency] private SharedSubdermalImplantSystem _implants = default!;
    [Dependency] private PolymorphSystem _polymorph = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;

    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Linger = TimeSpan.FromMinutes(1);
    private TimeSpan _nextRepair;

    private static readonly string[] Mutagens =
    [
        "SCMFelinase", "SCMCaninase", "SCMProtofenidite", "SCMProtocanizite",
        "SCMKoshafedride", "SCMWufakendride", "SCMDecodrite", "SCMDemutator",
    ];

    private static readonly ProtoId<EmotePrototype>[] CatEmotes = ["Hiss", "Meow", "Mew", "Growl", "Purr"];
    private static readonly ProtoId<EmotePrototype>[] DogEmotes =
        ["Bark", "Snarl", "Whine", "Howl", "Awoo", "Growl", "Yip", "Whimper", "fox_trill"];

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<SCMAnimalTransformationComponent, AccentGetEvent>(OnTransformedAccent);
        SubscribeLocalEvent<SCMAnimalTransformationComponent, PolymorphedEvent>(OnRevert);
        SubscribeLocalEvent<BloodstreamComponent, SolutionContainerChangedEvent>(OnChanged);
        SubscribeLocalEvent<SCMAnimalMutationComponent, ReagentMetabolizedEvent>(OnMetabolized);
        SubscribeLocalEvent<SCMAnimalMutationComponent, RejuvenateEvent>(OnRejuvenate);
        SubscribeLocalEvent<SCMAnimalMutationComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<SCMAnimalMutationComponent, AccentGetEvent>(OnAccent);
        SubscribeLocalEvent<SCMAnimalMutationComponent, GetVerbsEvent<Verb>>(OnVerbs);
    }

    private void OnChanged(Entity<BloodstreamComponent> ent, ref SolutionContainerChangedEvent args)
    {
        if (args.SolutionId != ent.Comp.ChemicalSolutionName)
            return;

        var uid = ent.Owner;
        var blood = args.Solution;
        if (TryComp<SCMAnimalTransformationComponent>(uid, out var transformed))
        {
            var antidote = blood.GetTotalPrototypeQuantity("SCMDemutator") > 0 ||
                           blood.GetTotalPrototypeQuantity("SCMDecodrite") > 0;
            if (antidote && !transformed.AntidoteNotified)
                Notify(uid, "scm-mutation-immune");
            transformed.AntidoteNotified = antidote;
            return;
        }

        if (!TryComp<SCMAnimalMutationComponent>(uid, out var state))
        {
            if (!blood.Contents.Any(r => Mutagens.Contains(r.Reagent.Prototype)) ||
                !TryComp<HumanoidAppearanceComponent>(uid, out var human) || human.Species == "IPC" ||
                HasComp<PolymorphedEntityComponent>(uid))
                return;

            state = AddComp<SCMAnimalMutationComponent>(uid);
        }

        Evaluate(uid, state, blood);
    }

    private void OnMetabolized(Entity<SCMAnimalMutationComponent> ent, ref ReagentMetabolizedEvent args)
    {
        var id = args.Reagent.Id;
        if (!Mutagens.Contains(id))
            return;

        var state = ent.Comp;
        if ((state.BlockSpeech || !state.SpeechActive) && id is ("SCMFelinase" or "SCMCaninase") ||
            state.BlockTraits && id is ("SCMProtofenidite" or "SCMProtocanizite"))
            return;

        if (!state.Intake.TryGetValue(id, out var intake))
            state.Intake[id] = intake = new SCMAnimalIntake();

        intake.Doses.Enqueue((state.Age + Window, args.Amount));
        intake.Total += args.Amount;
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        var query = EntityQueryEnumerator<SCMAnimalMutationComponent>();
        while (query.MoveNext(out var uid, out var state))
        {
            state.Age += TimeSpan.FromSeconds(frameTime);
            if (state.Age < state.NextCheck)
                continue;

            state.NextCheck = state.Age + TimeSpan.FromSeconds(1);
            if (!TryComp<BloodstreamComponent>(uid, out var stream) ||
                !_solutions.TryGetSolution(uid, stream.ChemicalSolutionName, out _, out var blood))
                continue;

            Evaluate(uid, state, blood);
            if (state.Traits)
                EnsureFeatures(uid, state.Ears!, state.Tail!, null);
            if (!state.SpeechActive && !state.Traits && state.Intake.Count == 0 &&
                !blood.Contents.Any(r => Mutagens.Contains(r.Reagent.Prototype)))
                RemCompDeferred<SCMAnimalMutationComponent>(uid);
        }

        if (_timing.CurTime < _nextRepair)
            return;
        _nextRepair = _timing.CurTime + TimeSpan.FromSeconds(1);
        var bodies = EntityQueryEnumerator<SCMAnimalTransformationComponent>();
        while (bodies.MoveNext(out var uid, out var form))
            EnsureFeatures(uid, form.Ears, form.Tail, form.Snout);
    }

    private void OnRejuvenate(Entity<SCMAnimalMutationComponent> ent, ref RejuvenateEvent args)
    {
        var state = ent.Comp;
        state.Intake.Clear();
        state.SpeechUntil = state.TraitsUntil = TimeSpan.Zero;
        state.Ready = state.BlockSpeech = state.BlockTraits = false;
    }

    private void OnShutdown(Entity<SCMAnimalMutationComponent> ent, ref ComponentShutdown args)
    {
        if (ent.Comp.Traits && !TerminatingOrDeleted(ent.Owner) && HasComp<HumanoidAppearanceComponent>(ent))
            SetTraits(ent.Owner, ent.Comp, false);
    }

    private void Notify(EntityUid uid, string key)
    {
        _popup.PopupEntity(Loc.GetString(key), uid, uid);
    }

    private bool Reached(EntityUid uid, SCMAnimalMutationComponent state, string id, int threshold, string? warning = null)
    {
        if (!state.Intake.TryGetValue(id, out var intake))
            return false;

        if (intake.Total >= threshold)
            return true;

        var close = intake.Total * 3 >= threshold * 2;
        if (close && !intake.Warned && warning != null)
            Notify(uid, warning);
        intake.Warned = close;
        return false;
    }

    private void Evaluate(EntityUid uid, SCMAnimalMutationComponent state, Solution blood)
    {
        foreach (var (id, intake) in state.Intake)
        {
            while (intake.Doses.TryPeek(out var dose) && dose.Expires <= state.Age)
                intake.Total -= intake.Doses.Dequeue().Amount;
            if (intake.Doses.Count == 0)
                state.Intake.Remove(id);
        }

        var cat = blood.GetTotalPrototypeQuantity("SCMFelinase");
        var dog = blood.GetTotalPrototypeQuantity("SCMCaninase");
        if (!state.PermanentSpeech && !state.SpeechActive && !state.Traits && cat != dog &&
            state.Feline != (cat > dog))
        {
            state.Feline = cat > dog;
            state.Ears = state.Tail = null;
        }

        var light = state.Feline ? "SCMFelinase" : "SCMCaninase";
        var medium = state.Feline ? "SCMProtofenidite" : "SCMProtocanizite";
        var heavy = state.Feline ? "SCMKoshafedride" : "SCMWufakendride";
        // An equal mixture cannot start either line. Once active, keep its identity until it fades.
        var first = state.Feline ? cat : dog;
        if (!state.SpeechActive && cat == dog)
            first = 0;
        var second = blood.GetTotalPrototypeQuantity(medium);
        state.BlockSpeech &= first > 0;
        state.BlockTraits &= second > 0;

        if (Reached(uid, state, "SCMDemutator", 20))
        {
            state.Intake.Remove("SCMDemutator");
            state.Intake.Remove(medium);
            state.Intake.Remove(heavy);
            state.BlockTraits = second > 0;
            if (state.PermanentTraits)
            {
                state.PermanentTraits = false;
                state.TraitsUntil = state.Age + Linger;
                Notify(uid, "scm-mutation-cure-traits");
            }
        }

        if (Reached(uid, state, "SCMDecodrite", 20))
        {
            state.Intake.Remove("SCMDecodrite");
            if (state.PermanentTraits)
                Notify(uid, "scm-mutation-blocked");
            else
            {
                state.Intake.Remove(light);
                state.BlockSpeech = first > 0;
                if (state.PermanentSpeech)
                {
                    state.PermanentSpeech = false;
                    state.SpeechUntil = state.Age + Linger;
                    Notify(uid, "scm-mutation-cure-speech");
                }
            }
        }

        if (!state.PermanentSpeech && !state.BlockSpeech &&
            Reached(uid, state, light, 50, "scm-mutation-warn-speech"))
        {
            state.PermanentSpeech = true;
            Notify(uid, "scm-mutation-lock-speech");
        }
        if (state.PermanentSpeech && !state.PermanentTraits && !state.BlockTraits &&
            Reached(uid, state, medium, 30, "scm-mutation-warn-traits"))
        {
            state.PermanentTraits = true;
            Notify(uid, "scm-mutation-lock-traits");
        }

        var active = state.PermanentSpeech || first > 0 || state.Age < state.SpeechUntil;
        if (active && !state.SpeechActive)
            Notify(uid, state.Feline ? "scm-mutation-speech-cat" : "scm-mutation-speech-dog");
        state.SpeechActive = active;

        var traits = state.PermanentTraits || state.Age < state.TraitsUntil ||
                     !state.BlockTraits && second > 0 && (state.PermanentSpeech || first >= 20);
        if (traits != state.Traits)
        {
            SetTraits(uid, state, traits);
            if (traits)
                _jitter.DoJitter(uid, TimeSpan.FromSeconds(5), true, amplitude: 3);
            Notify(uid, traits ? "scm-mutation-grow" : "scm-mutation-fade");
        }

        var ready = state.PermanentTraits && Reached(uid, state, heavy, 40, "scm-mutation-warn-body");
        if (ready && !state.Ready)
            Notify(uid, "scm-mutation-ready");
        state.Ready = ready;
    }

    private static Color Hair(HumanoidAppearanceComponent human)
    {
        if (human.MarkingSet.TryGetCategory(MarkingCategories.Hair, out var hair) &&
            hair.Count > 0 && hair[0].MarkingColors.Count > 0)
            return hair[0].MarkingColors[0];

        return human.CachedHairColor ?? human.SkinColor;
    }

    private static readonly string[] CatEars =
        ["FelinidEarsBasic", "FelinidEarsCurled", "FelinidEarsDroopy", "FelinidEarsFuzzy", "FelinidEarsTall", "FelinidEarsWide"];
    private static readonly string[] CatTails =
        ["FelinidTailBasic", "FelinidFluffyTail", "FelinidFluffyTailRings", "FelinidAlternativeTail"];
    private static readonly string[] DogEars =
        ["VulpEar", "VulpEarSharp", "VulpEarJackal", "VulpEarWolf", "VulpEarFox", "VulpEarFennec"];
    private static readonly string[] DogTails =
        ["VulpTail", "VulpTailAlt", "VulpTailLong", "VulpTailFox", "VulpTailBushy", "VulpTailCoyote", "VulpTailHusky"];
    private static readonly string[] Snouts = ["VulpSnout", "VulpSnoutSharp", "VulpSnoutVulpine"];

    private void EnsureFeatures(EntityUid uid, string ears, string tail, string? snout)
    {
        if (!TryComp<HumanoidAppearanceComponent>(uid, out var human))
            return;

        var changed = Ensure(MarkingCategories.HeadTop, ears, human.SkinColor);
        changed |= Ensure(MarkingCategories.Tail, tail, Hair(human));
        if (snout != null)
            changed |= Ensure(MarkingCategories.Snout, snout, human.SkinColor);
        if (changed)
            Dirty(uid, human);

        bool Ensure(MarkingCategories category, string id, Color color)
        {
            var set = human.MarkingSet;
            if (set.TryGetCategory(category, out var list) && list.Count == 1 &&
                (list[0].MarkingId == id || category == MarkingCategories.Tail && list[0].MarkingId == id + "Animated"))
                return false;

            set.RemoveCategory(category);
            _appearance.AddMarking(uid, id, color, sync: false, forced: true);
            return true;
        }
    }

    private void SetTraits(EntityUid uid, SCMAnimalMutationComponent state, bool enable)
    {
        state.Traits = enable;
        var human = Comp<HumanoidAppearanceComponent>(uid);
        var set = human.MarkingSet;
        Swap(MarkingCategories.HeadTop, state.OriginalEars);
        Swap(MarkingCategories.Tail, state.OriginalTail);
        if (enable)
        {
            state.Ears ??= _random.Pick(state.Feline ? CatEars : DogEars);
            state.Tail ??= _random.Pick(state.Feline ? CatTails : DogTails);
            EnsureFeatures(uid, state.Ears, state.Tail, null);
        }
        else
            Dirty(uid, human);

        void Swap(MarkingCategories category, List<Marking> original)
        {
            if (enable && set.TryGetCategory(category, out var markings))
                original.AddRange(markings.Select(marking => new Marking(marking)));
            set.RemoveCategory(category);
            if (!enable)
            {
                foreach (var marking in original)
                    set.AddBack(category, marking);
                original.Clear();
            }
        }

        if (TryComp<SpeechComponent>(uid, out var speech))
        {
            if (enable)
            {
                foreach (var emote in state.Feline ? CatEmotes : DogEmotes)
                {
                    if (speech.AllowedEmotes.Contains(emote))
                        continue;
                    speech.AllowedEmotes.Add(emote);
                    state.AddedEmotes.Add(emote);
                }
            }
            else
            {
                foreach (var emote in state.AddedEmotes)
                    speech.AllowedEmotes.Remove(emote);
                state.AddedEmotes.Clear();
            }
            Dirty(uid, speech);
        }

        if (TryComp<VocalComponent>(uid, out var vocal))
        {
            if (enable)
            {
                state.OriginalVoice = vocal.EmoteSounds?.ID;
                var prefix = human.Sex == Sex.Female ? "Female" : "Male";
                vocal.EmoteSounds = _prototypes.Index<EmoteSoundsPrototype>(prefix + (state.Feline ? "Felinid" : "Vulpkanin"));
            }
            else
                vocal.EmoteSounds = state.OriginalVoice is { } sounds ? _prototypes.Index(sounds) : null;
            Dirty(uid, vocal);
        }
    }

    private static readonly string[] Meows = ["МЯУ", "МЯУ-МЯУ", "МЯФ", "МЯ"];
    private static readonly string[] Barks = ["ГАВ", "ГАВ-ГАВ", "ГАФ", "ГФ"];
    private static readonly Regex Letters = new("[рРлЛ]");
    private static readonly Regex Sentences = new(@"([^.!?]*)([.!?]+|$)");
    private static readonly Regex BetweenWords = new(@"(?<=\p{L}) +(?=\p{L})");

    private void OnAccent(EntityUid uid, SCMAnimalMutationComponent state, AccentGetEvent args)
    {
        if (!state.SpeechActive)
            return;

        Accentuate(args, state.Feline, state.Traits);
    }

    private void OnTransformedAccent(EntityUid uid, SCMAnimalTransformationComponent form, AccentGetEvent args)
    {
        Accentuate(args, form.Feline, true);
    }

    private void Accentuate(AccentGetEvent args, bool cat, bool traits)
    {
        var sounds = cat ? Meows : Barks;
        var text = cat
            ? args.Message.Replace('р', 'в').Replace('Р', 'В')
            : Letters.Replace(args.Message, m => m.Value switch
            {
                "л" => "р",
                "Л" => "Р",
                "р" => "ррр",
                _ => m.Index + 1 < args.Message.Length && char.IsUpper(args.Message[m.Index + 1]) ? "РРР" : "Ррр",
            });

        var calls = 3;
        var inserts = 2;
        args.Message = Sentences.Replace(text, match =>
        {
            var body = match.Groups[1].Value;
            var end = match.Groups[2].Value;
            if (traits && inserts > 0 && _random.Prob(0.45f))
            {
                var gaps = BetweenWords.Matches(body);
                if (gaps.Count > 0)
                {
                    body = body.Insert(gaps[_random.Next(gaps.Count)].Index, $", {_random.Pick(sounds).ToLowerInvariant()},");
                    inserts--;
                }
            }

            if (calls > 0 && end.Contains('!'))
            {
                var count = Math.Min(calls, end.Count(ch => ch == '!'));
                calls -= count;
                end = end.Replace("!", "");
                for (var i = 0; i < count; i++)
                    end += " " + _random.Pick(sounds) + "!";
            }
            else if (traits && calls > 0 && end == "." && body.Length > 0 &&
                     char.IsLetter(body[^1]) && (match.Index + match.Length == text.Length ||
                     char.IsWhiteSpace(text[match.Index + match.Length])))
            {
                end += cat ? " Мрр." : " Грр.";
                calls--;
            }

            return body + end;
        });
    }

    private void OnVerbs(Entity<SCMAnimalMutationComponent> ent, ref GetVerbsEvent<Verb> args)
    {
        if (args.User != ent.Owner || !args.CanInteract || !ent.Comp.Ready)
            return;

        args.Verbs.Add(new Verb
        {
            Text = Loc.GetString(ent.Comp.Feline ? "scm-mutation-cat" : "scm-mutation-dog"),
            Act = () => TransformBody(ent.Owner),
        });
    }

    private void TransformBody(EntityUid uid)
    {
        if (!TryComp<SCMAnimalMutationComponent>(uid, out var state) || !state.Ready ||
            !TryComp<HumanoidAppearanceComponent>(uid, out var human) || human.Species == "IPC" ||
            HasComp<PolymorphedEntityComponent>(uid))
            return;

        var species = state.Feline ? "Felinid" : "Vulpkanin";
        var config = new PolymorphConfiguration
        {
            Entity = "Mob" + species,
            Forced = true,
            TransferName = true,
            TransferHumanoidAppearance = true,
            Inventory = PolymorphInventoryChange.Transfer,
            PolymorphTheCritical = false,
            RevertOnCrit = false,
            RevertOnDeath = false,
        };
        if (_polymorph.PolymorphEntity(uid, config) is not { } body)
            return;

        var transformed = AddComp<SCMAnimalTransformationComponent>(body);
        transformed.OriginalSpecies = human.Species;
        transformed.Feline = state.Feline;
        transformed.AddedCleanupImmunity = !HasComp<CleanupImmuneComponent>(uid);
        EnsureComp<CleanupImmuneComponent>(uid);
        if (_polymorph.PausedMap is { } map)
            EnsureComp<CleanupImmuneComponent>(map);

        _appearance.SetSpecies(body, species);
        if (!state.Feline)
            _appearance.SetSkinColor(body, Hair(human));
        else
            _appearance.SetSkinColor(body, human.SkinColor);

        transformed.Ears = state.Ears!;
        transformed.Tail = state.Tail!;
        if (!state.Feline)
            transformed.Snout = _random.Pick(Snouts);
        var appearance = Comp<HumanoidAppearanceComponent>(body);
        appearance.MarkingSet.RemoveCategory(MarkingCategories.HeadTop);
        appearance.MarkingSet.RemoveCategory(MarkingCategories.Tail);
        EnsureFeatures(body, transformed.Ears, transformed.Tail, transformed.Snout);
        _jitter.DoJitter(body, TimeSpan.FromSeconds(8), true, amplitude: 4);
        Notify(body, "scm-mutation-complete");

        SetTraits(uid, state, false);
        RemComp<SCMAnimalMutationComponent>(uid);
        TransferBloodstream(uid, body);
        TransferImplants(uid, body);
    }

    private void OnRevert(Entity<SCMAnimalTransformationComponent> ent, ref PolymorphedEvent args)
    {
        if (!args.IsRevert)
            return;

        var original = args.NewEntity;
        if (ent.Comp.AddedCleanupImmunity)
            RemComp<CleanupImmuneComponent>(original);

        TransferBloodstream(ent.Owner, original);
        TransferImplants(ent.Owner, original);
    }

    private void TransferImplants(EntityUid uid, EntityUid body)
    {
        if (TryComp<ImplantedComponent>(uid, out var implants))
        {
            foreach (var implant in implants.ImplantContainer.ContainedEntities.ToArray())
            {
                if (!TryComp<SubdermalImplantComponent>(implant, out var component))
                    continue;

                // Remove on the new body's map so storage contents cannot end up on the paused map.
                _containers.Remove(implant, implants.ImplantContainer, force: true, destination: Transform(body).Coordinates);
                _implants.ForceImplant(body, implant, component);
                Dirty(implant, component);
            }
        }
    }

    private void TransferBloodstream(EntityUid source, EntityUid target)
    {
        if (!TryComp<BloodstreamComponent>(source, out var oldBlood) ||
            !TryComp<BloodstreamComponent>(target, out var newBlood))
            return;

        if (_solutions.ResolveSolution(target, newBlood.BloodSolutionName, ref newBlood.BloodSolution, out var blood))
        {
            var missing = blood.Volume - newBlood.BloodMaxVolume * _blood.GetBloodLevelPercentage(source);
            if (missing > 0)
                _solutions.SplitSolution(newBlood.BloodSolution.Value, missing);
            else if (missing < 0)
                _blood.TryModifyBloodLevel(target, -missing);
        }

        _blood.TryModifyBleedAmount(target, oldBlood.BleedAmount - newBlood.BleedAmount);
        if (!_solutions.ResolveSolution(source, oldBlood.ChemicalSolutionName, ref oldBlood.ChemicalSolution, out var chemicals) ||
            !_solutions.ResolveSolution(target, newBlood.ChemicalSolutionName, ref newBlood.ChemicalSolution))
            return;

        // The original body is paused. Replace its stale dose on return without restarting the mutation.
        var remaining = chemicals.Clone();
        foreach (var reagent in Mutagens)
            remaining.RemoveReagent(reagent, remaining.Volume, ignoreReagentData: true);

        _solutions.RemoveAllSolution(newBlood.ChemicalSolution.Value);
        if (remaining.Volume > 0)
            _blood.TryAddToChemicals(target, remaining);
    }
}
