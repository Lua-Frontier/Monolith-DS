using Content.Server._SCM.Chemistry; // SCM
using Content.Server.Speech.Components;
using Content.Shared.Speech; // SCM
using Robust.Shared.Random;

namespace Content.Server.Speech.EntitySystems
{
    public sealed partial class OwOAccentSystem : EntitySystem // SCM: public partial sealed class > public sealed partial class
    {
        [Dependency] private IRobustRandom _random = default!; // SCM: private > private readonly

        private static readonly IReadOnlyList<string> Faces = new List<string>{
            " (•`ω´•)", " ;;w;;", " owo", " UwU", " >w<", " ^w^"
        }.AsReadOnly();

        private static readonly IReadOnlyDictionary<string, string> SpecialWords = new Dictionary<string, string>()
        {
            { "you", "wu" },
            { "ты", "ти" }, // SCM
        };

        public override void Initialize()
        {
            SubscribeLocalEvent<OwOAccentComponent, AccentGetEvent>(OnAccent);
        }

        public string Accentuate(string message)
        {
            foreach (var (word, repl) in SpecialWords)
            {
                message = message.Replace(word, repl);
            }

            return message.Replace("!", _random.Pick(Faces))
                .Replace("r", "w").Replace("R", "W")
                .Replace("l", "w").Replace("L", "W")
                // SCM-start
                .Replace("р", "в").Replace("Р", "В")
                .Replace("л", "в").Replace("Л", "В");
                // SCM-end
        }

        private void OnAccent(EntityUid uid, OwOAccentComponent component, AccentGetEvent args)
        {
            // SCM-start
            if (HasComp<SCMAnimalTransformationComponent>(uid) ||
                TryComp<SCMAnimalMutationComponent>(uid, out var mutation) && mutation.SpeechActive)
                return;
            // SCM-end

            args.Message = Accentuate(args.Message);
        }
    }
}
