using Content.Shared._LuaM.Announcements;
using Robust.Shared.Audio;

namespace Content.Server._LuaM.Shipyard;

/// <summary>
/// Announces to the whole sector, on behalf of the buying faction, that this vessel was bought at a shipyard.
/// Looks like an announcement from that faction's communications console.
/// Goes into <c>gridComponents</c> of the vessel's game map.
/// </summary>
[RegisterComponent]
public sealed partial class ShipPurchaseAnnouncementComponent : Component
{
    /// <summary>
    /// Announcement text. Gets the vessel name as <c>vessel</c>.
    /// </summary>
    [DataField(required: true)]
    public LocId Message;

    /// <summary>
    /// Announcement heading, the faction name as on its communications console.
    /// </summary>
    [DataField(required: true)]
    public LocId Sender;

    [DataField]
    public Color Color = Color.Gold;

    [DataField]
    public ScreenAnnouncementStyle Style = ScreenAnnouncementStyle.System;

    [DataField]
    public SoundSpecifier? Sound;

    /// <summary>
    /// Whether the buyer is shown as the speaker of the announcement.
    /// </summary>
    [DataField]
    public bool ShowPurchaser = true;
}
