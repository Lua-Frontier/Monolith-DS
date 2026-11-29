using Content.Shared._LuaM.Shipyard;
using Content.Shared._Mono.ShipRepair.Components;
using Content.Shared._NF.Bank;
using Content.Shared._NF.Bank.Components;
using Content.Shared._NF.Shipyard;
using Content.Shared._NF.Shipyard.Components;
using Content.Shared.Database;
using Content.Shared.Maps;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Server._NF.Shipyard.Systems;

/// <summary>
/// Instant repair at the shipyard: everything a ship repair device could restore from the repair blueprint
/// is restored at once, for a multiple of the estimated price of what was lost.
/// </summary>
public sealed partial class ShipyardSystem
{
    [Dependency] private ITileDefinitionManager _tileDefs = default!;

    /// <summary>
    /// How many times the price of the lost tiles and entities the instant repair costs.
    /// </summary>
    private const float InstantRepairCostMultiplier = 2f;

    private void InitializeInstantRepair()
    {
        SubscribeLocalEvent<ShipyardConsoleComponent, ShipyardConsoleInstantRepairMessage>(OnInstantRepairMessage);
    }

    /// <summary>
    /// The instant repair price for the shuttle on the deed in the given card, 0 if there is nothing to restore.
    /// </summary>
    private int GetInstantRepairCost(EntityUid? targetId)
    {
        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed)
            || deed.ShuttleUid is not { } shuttleUid
            || TerminatingOrDeleted(shuttleUid))
            return 0;

        return CollectRepairLosses(shuttleUid, null, null);
    }

    /// <summary>
    /// Goes over the repair blueprint and sums up the estimated price of every tile and entity that is missing.
    /// The lists, when given, receive what has to be restored.
    /// </summary>
    /// <returns>The instant repair price, 0 if nothing is missing or the grid has no blueprint.</returns>
    private int CollectRepairLosses(EntityUid gridUid,
        List<(Vector2i Indices, Tile Tile)>? tiles,
        List<ShipRepairEntitySpecifier>? entities)
    {
        if (!TryComp<ShipRepairDataComponent>(gridUid, out var data)
            || !TryComp<MapGridComponent>(gridUid, out var grid))
            return 0;

        var lost = 0.0;
        var priceCache = new Dictionary<EntProtoId, double>();

        foreach (var (chunkPos, chunk) in data.Chunks)
        {
            for (var x = 0; x < data.ChunkSize; x++)
            {
                for (var y = 0; y < data.ChunkSize; y++)
                {
                    var stored = chunk.Tiles[x + y * data.ChunkSize];
                    if (stored == Tile.Empty.TypeId)
                        continue;

                    var indices = chunkPos * data.ChunkSize + new Vector2i(x, y);
                    if (_map.GetTileRef(gridUid, grid, indices).Tile.TypeId == stored)
                        continue;

                    if (_tileDefs.TryGetDefinition(stored, out var def) && def is ContentTileDefinition contentDef)
                        lost += GetCachedPrice(contentDef.ItemDropPrototypeName, priceCache);

                    tiles?.Add((indices, new Tile(stored)));
                }
            }

            foreach (var spec in chunk.Entities.Values)
            {
                if (spec.ProtoIndex < 0 || spec.ProtoIndex >= data.EntityPalette.Count)
                    continue;

                var protoId = data.EntityPalette[spec.ProtoIndex];
                if (!_prototypeManager.TryIndex(protoId, out var proto)
                    || !proto.TryComp<ShipRepairableComponent>(out _, Factory))
                    continue;

                // the same rule as the repair device: an original still on some grid is not lost
                if (spec.OriginalEntity is { } netOrig
                    && TryGetEntity(netOrig, out var orig)
                    && !TerminatingOrDeleted(orig.Value)
                    && Transform(orig.Value).GridUid != null)
                    continue;

                lost += GetCachedPrice(protoId, priceCache);
                entities?.Add(spec);
            }
        }

        if (lost <= 0)
            return tiles is { Count: > 0 } || entities is { Count: > 0 } ? 1 : 0;

        return (int) Math.Ceiling(lost * InstantRepairCostMultiplier);
    }

    private double GetCachedPrice(EntProtoId protoId, Dictionary<EntProtoId, double> cache)
    {
        if (cache.TryGetValue(protoId, out var price))
            return price;

        price = _prototypeManager.TryIndex(protoId, out var proto) ? _pricing.GetEstimatedPrice(proto) : 0;
        cache[protoId] = price;
        return price;
    }

    private void OnInstantRepairMessage(EntityUid uid, ShipyardConsoleComponent component, ShipyardConsoleInstantRepairMessage args)
    {
        if (args.Actor is not { Valid: true } player)
            return;

        if (component.TargetIdSlot.ContainerSlot?.ContainedEntity is not { Valid: true } targetId)
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-idcard"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryComp<ShuttleDeedComponent>(targetId, out var deed)
            || deed.ShuttleUid is not { Valid: true } shuttleUid
            || TerminatingOrDeleted(shuttleUid))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-deed"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!HasComp<ShipRepairDataComponent>(shuttleUid))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-repair-no-blueprint"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!IsDockedToConsoleGrid(uid, shuttleUid))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-repair-not-docked"));
            PlayDenySound(player, uid, component);
            return;
        }

        var tiles = new List<(Vector2i Indices, Tile Tile)>();
        var entities = new List<ShipRepairEntitySpecifier>();
        var cost = CollectRepairLosses(shuttleUid, tiles, entities);
        if (cost <= 0)
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-repair-nothing"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryComp<BankAccountComponent>(player, out var bank))
        {
            ConsolePopup(player, Loc.GetString("shipyard-console-no-bank"));
            PlayDenySound(player, uid, component);
            return;
        }

        if (!TryPayWithCashAndBank(uid, player, bank, cost, out var paidCash))
        {
            ConsolePopup(player, Loc.GetString("cargo-console-insufficient-funds", ("cost", cost)));
            PlayDenySound(player, uid, component);
            return;
        }

        RestoreFromBlueprint(shuttleUid, tiles, entities);

        ConsolePopup(player, Loc.GetString("shipyard-console-repair-done",
            ("cost", BankSystemExtensions.ToSpesoString(cost)),
            ("tiles", tiles.Count),
            ("entities", entities.Count)));
        PlayConfirmSound(player, uid, component);

        _adminLogger.Add(LogType.ShipYardUsage, LogImpact.Low,
            $"{ToPrettyString(player):actor} instantly repaired {ToPrettyString(shuttleUid)} ({tiles.Count} tiles, {entities.Count} entities) for {cost} credits ({paidCash} in cash) via {ToPrettyString(uid)}");

        var sellValue = CalculateShipResaleValue((uid, component), (int) _pricing.AppraiseGrid(shuttleUid, LacksPreserveOnSaleComp));
        RefreshState(uid,
            bank.Balance,
            true,
            GetFullName(deed),
            sellValue,
            targetId,
            (ShipyardConsoleUiKey) args.UiKey,
            HasComp<ShipyardVoucherComponent>(targetId));
    }

    /// <summary>
    /// Lays the missing tiles first, then spawns the missing entities on them, like the repair device does.
    /// </summary>
    private void RestoreFromBlueprint(EntityUid gridUid,
        List<(Vector2i Indices, Tile Tile)> tiles,
        List<ShipRepairEntitySpecifier> entities)
    {
        if (!TryComp<ShipRepairDataComponent>(gridUid, out var data)
            || !TryComp<MapGridComponent>(gridUid, out var grid))
            return;

        if (tiles.Count > 0)
            _map.SetTiles(gridUid, grid, tiles);

        foreach (var spec in entities)
        {
            // an original drifting off any grid is replaced, the same as with the repair device
            if (spec.OriginalEntity is { } netOrig
                && TryGetEntity(netOrig, out var orig)
                && !TerminatingOrDeleted(orig.Value))
                QueueDel(orig.Value);

            var spawned = Spawn(data.EntityPalette[spec.ProtoIndex], new EntityCoordinates(gridUid, spec.LocalPosition));
            _transform.SetLocalRotation(spawned, spec.Rotation);
            spec.OriginalEntity = GetNetEntity(spawned);
        }

        Dirty(gridUid, data);
    }
}
