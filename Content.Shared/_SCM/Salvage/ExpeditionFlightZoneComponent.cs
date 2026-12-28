using System.Numerics;
using Robust.Shared.GameStates;

namespace Content.Shared._SCM.Salvage;

/// <summary>Flight area for expedition hulls. The crew can leave the pad on foot.</summary>
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState, UnsavedComponent]
public sealed partial class ExpeditionFlightZoneComponent : Component
{
    public const float Radius = 50f;

    [AutoNetworkedField]
    public Vector2 Center;

    public bool Contains(Vector2 position) => Vector2.DistanceSquared(Center, position) <= Radius * Radius;
}
