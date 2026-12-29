using System.Numerics; // SCM
using Robust.Shared.GameStates;

namespace Content.Shared._Crescent.ShipShields;

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ShipShieldVisualsComponent : Component
{
    /// <summary>
    /// The color of this shield.
    /// </summary>
    [DataField, AutoNetworkedField]
    public Color ShieldColor = Color.FromHex("#00AAFF").WithAlpha(0.92f); // SCM: Color.White > translucent blue

    /// <summary>
    /// The extra padding of this shield.
    /// </summary>
    [DataField, AutoNetworkedField]
    public float Padding = 50f;

    // SCM-start: animated shader parameters ported from Sector Frontier.
    [ViewVariables, AutoNetworkedField]
    public float Form;

    [ViewVariables, AutoNetworkedField]
    public float Shatter;

    [DataField]
    public float SpinupTime = 1.25f;

    [DataField]
    public float ShatterTime = 1.0f;

    [DataField]
    public float Brightness = 1.15f;

    [DataField]
    public float PixelGrid = 1f;

    [DataField]
    public float HexDensity = 14f;

    [DataField]
    public float FillLevel = 0.12f;

    [DataField]
    public float LineLevel = 0.48f;

    [DataField]
    public float RimLevel = 0.8f;

    [DataField]
    public float BreathDepth = 0.1f;

    [DataField]
    public Vector2 FormOrigin = Vector2.Zero;

    [DataField]
    public float ShardScale = 5f;

    // -- Наименьшая ширина светящейся полосы у края щита в тайлах; у больших щитов полоса шире, 10% полуоси
    [DataField]
    public float EdgeDepth = 6f;
}

public static class ShipShieldVisualsProgress
{
    public static bool IsVisible(ShipShieldVisualsComponent visuals) =>
        visuals.Form > 0f || visuals.Shatter > 0f;

    public static float GetShaderProgress(ShipShieldVisualsComponent visuals) =>
        visuals.Shatter > 0f ? 1f + MathF.Min(visuals.Shatter, 1f) : visuals.Form;
}
// SCM-end
