using Robust.Shared.Prototypes;
using Robust.Shared.Utility;

namespace Content.Shared._LuaM.Shuttles.WallStyle;

/// <summary>
/// The look of the walls, windows and blast doors on a faction's shuttles. Only the sprites change, the entities stay the same.
/// </summary>
[Prototype]
public sealed partial class WallStylePrototype : IPrototype
{
    /// <inheritdoc/>
    [IdDataField]
    public string ID { get; private set; } = default!;

    /// <summary>
    /// Base RSI of an entity to the RSI drawn instead of it. The replacement must have every state the entity uses,
    /// and the entity needs an <c>IconSmooth</c> component, with the <c>NoSprite</c> mode if its sprite doesn't smooth.
    /// </summary>
    [DataField(required: true)]
    public Dictionary<ResPath, ResPath> Walls { get; private set; } = new();
}
