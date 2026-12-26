namespace Content.Client.Graphics;

public static class ContentPostShaderIds
{
    public const string Stealth = "stealth";
    public const string FloorOcclusion = "floor-occlusion";
    public const string WaterSubmersion = "scm-water-submersion"; // SCM
    public const string HitFlash = "scm-hit-flash"; // SCM
    public const string Holopad = "holopad";
    public const string InteractionOutline = "interaction-outline";
    public const string TargetOutline = "target-outline";
    public const string DragDropOutline = "drag-drop-outline";
    public const string Blocking = "blocking"; // SCM: Mono shield blocking visuals
    public const string BerserkShadow = "berserk-shadow"; // SCM: creatures seen by a berserk in frenzy

    public static readonly string[] BeforeOutlines =
    {
        InteractionOutline,
        TargetOutline,
        DragDropOutline,
    };

    public static readonly string[] AfterBaseEffects =
    {
        Stealth,
        FloorOcclusion,
        WaterSubmersion, // SCM
        Holopad,
    };
}
