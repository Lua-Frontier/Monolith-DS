using JetBrains.Annotations;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Utility; // LuaM

namespace Content.Client.IconSmoothing
{
    /// <summary>
    ///     Makes sprites of other grid-aligned entities like us connect.
    /// </summary>
    /// <remarks>
    ///     The system is based on Baystation12's smoothwalling, and thus will work with those.
    ///     To use, set <c>base</c> equal to the prefix of the corner states in the sprite base RSI.
    ///     Any objects with the same <c>key</c> will connect.
    /// </remarks>
    [RegisterComponent]
    public sealed partial class IconSmoothComponent : Component
    {
        [ViewVariables(VVAccess.ReadWrite), DataField("enabled")]
        public bool Enabled = true;

        public (EntityUid?, Vector2i)? LastPosition;

        /// <summary>
        ///     We will smooth with other objects with the same key.
        /// </summary>
        [ViewVariables(VVAccess.ReadWrite), DataField("key")]
        public string? SmoothKey { get; private set; }

        // LuaM-start
        /// <summary>
        ///     We also smooth with objects that have one of these keys, and they smooth with us in turn.
        ///     Unlike a shared key, we can still tell them apart from our own kind, see <see cref="JointBase"/>.
        /// </summary>
        [DataField]
        public List<string> AdditionalKeys = new();

        /// <summary>
        ///     Corners mode: on each side joined through <see cref="AdditionalKeys"/> rather than our own key, draws the
        ///     state <c>{JointBase}{side}{a}{b}</c>, e.g. a window's frame post where it meets a wall.
        ///     Side is n/e/s/w; a and b are 1 when the object goes on past the two ends of that side
        ///     (north and south for e/w, west and east for n/s), so the post runs to the tile edge instead of the frame.
        /// </summary>
        [DataField]
        public string? JointBase;

        /// <summary>
        ///     The RSI the sprite had before <see cref="Content.Client._LuaM.Shuttles.WallStyleSystem"/> replaced it.
        /// </summary>
        [ViewVariables]
        public ResPath? UnstyledRsi;
        // LuaM-end

        /// <summary>
        ///     Prepended to the RSI state.
        /// </summary>
        [ViewVariables(VVAccess.ReadWrite), DataField("base")]
        public string StateBase { get; set; } = string.Empty;

        [DataField("shader")]
        public ProtoId<ShaderPrototype>? Shader;

        /// <summary>
        ///     Mode that controls how the icon should be selected.
        /// </summary>
        [ViewVariables(VVAccess.ReadWrite), DataField("mode")]
        public IconSmoothingMode Mode = IconSmoothingMode.Corners;

        /// <summary>
        ///     Used by <see cref="IconSmoothSystem"/> to reduce redundant updates.
        /// </summary>
        internal int UpdateGeneration { get; set; }
    }

    /// <summary>
    ///     Controls the mode with which icon smoothing is calculated.
    /// </summary>
    [PublicAPI]
    public enum IconSmoothingMode : byte
    {
        /// <summary>
        ///     Each icon is made up of 4 corners, each of which can get a different state depending on
        ///     adjacent entities clockwise, counter-clockwise and diagonal with the corner.
        /// </summary>
        Corners,

        /// <summary>
        ///     There are 16 icons, only one of which is used at once.
        ///     The icon selected is a bit field made up of the cardinal direction flags that have adjacent entities.
        /// </summary>
        CardinalFlags,

        /// <summary>
        ///     The icon represents a triangular sprite with only 2 states, representing South / East being occupied or not.
        /// </summary>
        Diagonal,

        /// <summary>
        ///     Where this component contributes to our neighbors being calculated but we do not update our own sprite.
        /// </summary>
        NoSprite,

        // Frontier: pretty diagonal windows
        /// <summary>
        ///     The icon represents a triangular sprite with 5 states, representing which combinations of South and East are being occupied or not.
        /// </summary>
        DiagonalNF,
        // End Frontier

        // WOLFGATE(BitmaskWalls) START: walls drawn from tg's baked bitmask states
        /// <summary>
        ///     One state per tg junction of all eight neighbours, named the state base plus the junction number.
        /// </summary>
        Bitmask,
        // WOLFGATE END
    }
}
