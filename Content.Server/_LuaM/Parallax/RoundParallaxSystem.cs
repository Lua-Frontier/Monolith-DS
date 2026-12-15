using Content.Server.GameTicking;
using Content.Server.GameTicking.Events;
using Content.Shared.Parallax;
using Robust.Server.GameObjects;

namespace Content.Server._LuaM.Parallax;

// -- карта сектора всегда получает зональный фон; зоны и туманности поверх него смешивает клиент
public sealed partial class RoundParallaxSystem : EntitySystem
{
    [Dependency] private GameTicker _gameTicker = default!;
    [Dependency] private MapSystem _map = default!;

    private const string SectorParallax = "LuaMZoneSpaceDeep";

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<RoundStartingEvent>(OnRoundStarting);
    }

    private void OnRoundStarting(RoundStartingEvent args)
    {
        if (!_map.TryGetMap(_gameTicker.DefaultMap, out var map))
            return;

        var parallax = EnsureComp<ParallaxComponent>(map.Value);
        parallax.Parallax = SectorParallax;
        Dirty(map.Value, parallax);
    }
}
