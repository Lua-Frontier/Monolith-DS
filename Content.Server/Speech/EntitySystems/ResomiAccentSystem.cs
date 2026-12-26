using System.Text.RegularExpressions;
using Content.Server.Speech.Components;
using Robust.Shared.Random;

namespace Content.Server.Speech.EntitySystems;

public sealed partial class ResomiAccentSystem : EntitySystem
{

    [Dependency] private IRobustRandom _random = default!;

// SCM-start
    private static readonly Regex RegexLowerRussianSilly = new Regex("глупый");
    private static readonly Regex RegexFirstCapRussianSilly = new Regex("Глупый");
    private static readonly Regex RegexUpperRussianSilly = new Regex("ГЛУПЫЙ");
// SCM-end

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ResomiAccentComponent, AccentGetEvent>(OnAccent);
    }

    private void OnAccent(EntityUid uid, ResomiAccentComponent component, AccentGetEvent args)
    {
        var message = args.Message;

        if (_random.Prob(component.BawkChance))
        {

            // bawk
// SCM-start
            message = RegexLowerRussianSilly.Replace(message, "глупый... бяк");
            message = RegexFirstCapRussianSilly.Replace(message, "Глупый... Бяк");
            message = RegexUpperRussianSilly.Replace(message, "ГЛУПЫЙ... БЯК");
// SCM-end
        }

        args.Message = message;
    }
}