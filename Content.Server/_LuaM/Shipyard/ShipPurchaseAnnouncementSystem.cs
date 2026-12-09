using Content.Server.Chat.Systems;
using Content.Server.Station.Systems;
using Content.Shared._Mono.Shipyard;

namespace Content.Server._LuaM.Shipyard;

/// <summary>
/// Sends a sector-wide faction announcement when a vessel with <see cref="ShipPurchaseAnnouncementComponent"/> is bought.
/// </summary>
public sealed partial class ShipPurchaseAnnouncementSystem : EntitySystem
{
    [Dependency] private ChatSystem _chat = default!;
    [Dependency] private StationSystem _station = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ShipyardShuttlePurchaseEvent>(OnShuttlePurchase);
    }

    private void OnShuttlePurchase(ShipyardShuttlePurchaseEvent ev)
    {
        if (!TryComp<ShipPurchaseAnnouncementComponent>(ev.Shuttle, out var announcement))
            return;

        var vesselName = _station.GetOwningStation(ev.Shuttle) is { } station
            ? Name(station)
            : Name(ev.Shuttle);

        _chat.DispatchGlobalAnnouncement(
            Loc.GetString(announcement.Message, ("vessel", vesselName)),
            Loc.GetString(announcement.Sender),
            announcementSound: announcement.Sound,
            colorOverride: announcement.Color,
            style: announcement.Style,
            speaker: announcement.ShowPurchaser ? ev.Purchaser : null,
            includeDefaultSound: true);
    }
}
