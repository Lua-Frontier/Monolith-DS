using Robust.Shared.Map;
using Robust.Shared.Serialization;
using Content.Shared.Shuttles.Components; // Frontier

namespace Content.Shared.Shuttles.BUIStates;

/// <summary>
/// State of each individual docking port for interface purposes
/// </summary>
[Serializable, NetSerializable]
public sealed class DockingPortState
{
    public string Name = string.Empty;

    public NetCoordinates Coordinates;
    public Angle Angle;
    public NetEntity Entity;
    public bool Connected => GridDockedWith != null;

    public NetEntity? GridDockedWith;

    // Frontier: label, colors, type, receive only
    public string? LabelName;
    public Color RadarColor;
    public Color HighlightedRadarColor;
    public bool ReceiveOnly;
    public DockType DockType;
    // End Frontier

    // SCM-start
    public bool SamePort(DockingPortState other)
    {
        return ReferenceEquals(this, other) ||
               Entity == other.Entity && GridDockedWith == other.GridDockedWith &&
               Coordinates.Equals(other.Coordinates) && Angle.Equals(other.Angle) &&
               Name == other.Name && LabelName == other.LabelName && DockType == other.DockType &&
               ReceiveOnly == other.ReceiveOnly && RadarColor == other.RadarColor &&
               HighlightedRadarColor == other.HighlightedRadarColor;
    }

    public static bool SameDocks(List<DockingPortState>? previous, List<DockingPortState>? incoming)
    {
        if (ReferenceEquals(previous, incoming))
            return true;
        if (previous == null || incoming == null || previous.Count != incoming.Count)
            return false;

        for (var i = 0; i < previous.Count; i++)
        {
            if (!previous[i].SamePort(incoming[i]))
                return false;
        }

        return true;
    }
    // SCM-end
}
