using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Graphics;

// -- Гироскоп — тоже двигатель (вращательный), но выхлопа у него нет. Тип двигателя клиенту не приходит, поэтому узнаём по родителю прототипа
public sealed partial class LuaMGyroscopeSystem : EntitySystem
{
    private static readonly string[] Roots = { "Gyroscope", "DebugGyroscope" };

    [Dependency] private IPrototypeManager _prototypes = default!;

    private readonly Dictionary<string, bool> _known = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PrototypesReloadedEventArgs>(_ => _known.Clear());
    }

    public bool Is(EntityUid uid)
    {
        if (MetaData(uid).EntityPrototype is not { } proto)
            return false;

        if (_known.TryGetValue(proto.ID, out var known))
            return known;

        var result = false;
        foreach (var (id, _) in _prototypes.EnumerateAllParents<EntityPrototype>(proto.ID, includeSelf: true))
        {
            if (Array.IndexOf(Roots, id) >= 0)
            {
                result = true;
                break;
            }
        }

        _known[proto.ID] = result;
        return result;
    }
}
