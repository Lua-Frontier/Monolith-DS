using System.Linq;
using Content.Server.Body.Components;
using Content.Server.Body.Systems;
using Content.Server.Polymorph.Components;
using Content.Server.Polymorph.Systems;
using Content.Server.Popups;
using Content.Server.Speech;
using Content.Server.Speech.Components;
using Content.Server.Speech.EntitySystems;
using Content.Shared.Chat.Prototypes;
using Content.Shared.Chemistry.EntitySystems;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Markings;
using Content.Shared.Implants;
using Content.Shared.Implants.Components;
using Content.Shared.Polymorph;
using Content.Shared.Speech;
using Content.Shared.Speech.Components;
using Content.Shared.Verbs;
using Robust.Shared.Containers;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._SCM.Chemistry;

public sealed partial class SCMAnimalMutationSystem : EntitySystem
{
    [Dependency] private BloodstreamSystem _blood = default!;
    [Dependency] private SharedSolutionContainerSystem _solutions = default!;
    [Dependency] private SharedContainerSystem _containers = default!;
    [Dependency] private SharedHumanoidAppearanceSystem _appearance = default!;
    [Dependency] private SharedSubdermalImplantSystem _implants = default!;
    [Dependency] private PolymorphSystem _polymorph = default!;
    [Dependency] private PopupSystem _popup = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IRobustRandom _random = default!;

    private static readonly ProtoId<EmotePrototype>[] CatEmotes = ["Hiss", "Meow", "Mew", "Growl", "Purr"];
    private static readonly ProtoId<EmotePrototype>[] DogEmotes =
        ["Bark", "Snarl", "Whine", "Howl", "Awoo", "Growl", "Yip", "Whimper", "fox_trill"];

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<BloodstreamComponent, SolutionContainerChangedEvent>(OnChanged);
        SubscribeLocalEvent<SCMAnimalMutationComponent, AccentGetEvent>(OnAccent, before: [typeof(OwOAccentSystem)]);
        SubscribeLocalEvent<SCMAnimalMutationComponent, GetVerbsEvent<Verb>>(OnVerbs);
    }

    private void OnChanged(Entity<BloodstreamComponent> ent, ref SolutionContainerChangedEvent args)
    {
        var uid = ent.Owner;
        if (args.SolutionId != ent.Comp.ChemicalSolutionName)
            return;

        var solution = args.Solution;
        var cat = solution.GetTotalPrototypeQuantity("SCMFelinase");
        var dog = solution.GetTotalPrototypeQuantity("SCMCaninase");
        if (!TryComp<SCMAnimalMutationComponent>(uid, out var state))
        {
            if (cat == dog || !TryComp<HumanoidAppearanceComponent>(uid, out var human) || human.Species != "Human")
                return;

            state = AddComp<SCMAnimalMutationComponent>(uid);
            state.Feline = cat > dog;
        }

        var light = state.Feline ? cat : dog;
        var medium = solution.GetTotalPrototypeQuantity(state.Feline ? "SCMProtofenidite" : "SCMProtocanizite");
        var heavy = solution.GetTotalPrototypeQuantity(state.Feline ? "SCMKoshafedride" : "SCMWufakendride");

        // An antidote must not let the same dose immediately lock the stage again.
        state.BlockTraits &= medium > 0;
        state.BlockSpeech &= light >= 50;
        if (solution.GetTotalPrototypeQuantity("SCMDemutator") >= 20)
        {
            state.PermanentTraits = false;
            state.BlockTraits = medium > 0;
        }
        if (!state.PermanentTraits && solution.GetTotalPrototypeQuantity("SCMDecodrite") >= 20)
        {
            state.PermanentSpeech = false;
            state.BlockSpeech = true;
        }

        state.PermanentSpeech |= light >= 50 && !state.BlockSpeech;
        state.PermanentTraits |= state.PermanentSpeech && medium >= 30 && !state.BlockTraits;
        var traits = state.PermanentTraits ||
            !state.BlockTraits && medium > 0 && (state.PermanentSpeech || light >= 20);
        if (traits != state.Traits)
            SetTraits(uid, state, traits);

        if (!state.PermanentSpeech && light == 0)
        {
            RemComp<SCMAnimalMutationComponent>(uid);
            return;
        }

        // Latch the threshold so metabolism does not close the menu after one tick.
        var ready = state.PermanentTraits && (heavy >= 40 || state.Ready && heavy > 0);
        if (ready && !state.Ready)
            _popup.PopupEntity(Loc.GetString("scm-mutation-ready"), uid, uid);
        state.Ready = ready;
    }

    private static Color Hair(HumanoidAppearanceComponent human)
    {
        if (human.MarkingSet.TryGetCategory(MarkingCategories.Hair, out var hair) &&
            hair.Count > 0 && hair[0].MarkingColors.Count > 0)
            return hair[0].MarkingColors[0];

        return human.CachedHairColor ?? human.SkinColor;
    }

    private void SetTraits(EntityUid uid, SCMAnimalMutationComponent state, bool enable)
    {
        state.Traits = enable;
        var human = Comp<HumanoidAppearanceComponent>(uid);
        var set = human.MarkingSet;
        Swap(MarkingCategories.HeadTop, state.OriginalEars, state.Feline ? "FelinidEarsBasic" : "VulpEar");
        Swap(MarkingCategories.Tail, state.OriginalTail, state.Feline ? "FelinidTailBasic" : "VulpTail");
        Dirty(uid, human);

        void Swap(MarkingCategories category, List<Marking> original, string id)
        {
            if (enable && set.TryGetCategory(category, out var markings))
                original.AddRange(markings);
            set.RemoveCategory(category);
            if (enable)
                _appearance.AddMarking(uid, id, Hair(human), sync: false, forced: true);
            else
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

    private void OnAccent(EntityUid uid, SCMAnimalMutationComponent state, AccentGetEvent args)
    {
        var cat = state.Feline;
        var word = cat ? "мяу" : "гав";
        var text = args.Message;
        if (!HasComp<OwOAccentComponent>(uid))
            text = cat
                ? text.Replace("р", "в").Replace("Р", "В").Replace("л", "в").Replace("Л", "В")
                : text.Replace("р", "ррр").Replace("Р", "Ррр");

        if (state.Traits && _random.Prob(0.25f))
        {
            var spaces = Enumerable.Range(0, text.Length)
                .Where(i => i > 0 && i < text.Length - 1 && text[i] == ' ' && char.IsLetter(text[i + 1])).ToList();
            if (spaces.Count > 0)
                text = text.Insert(_random.Pick(spaces), $", {word},");
        }

        if (text.EndsWith('!'))
            text = text.TrimEnd('!') + (cat ? ", МЯУ!" : ", ГАВ!");
        else if (state.Traits && text.EndsWith('.') && !text.EndsWith(".."))
            text = text[..^1] + (cat ? ", мрр." : ", грр.");
        args.Message = text;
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
            !TryComp<HumanoidAppearanceComponent>(uid, out var human) || human.Species != "Human")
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

        _appearance.SetSpecies(body, species);
        if (!state.Feline)
            _appearance.SetSkinColor(body, Hair(human));
        TransferBloodstream(uid, body);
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

        RemComp<PolymorphedEntityComponent>(body);
        QueueDel(uid);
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
        }

        _blood.TryModifyBleedAmount(target, oldBlood.BleedAmount - newBlood.BleedAmount);
        if (_solutions.ResolveSolution(source, oldBlood.ChemicalSolutionName, ref oldBlood.ChemicalSolution, out var chemicals))
            _blood.TryAddToChemicals(target, chemicals.Clone());
    }
}
