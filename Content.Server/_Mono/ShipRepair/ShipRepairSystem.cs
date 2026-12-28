using Content.Server._NF.Shipyard;
using Content.Server.Shuttles.Components;
using Content.Shared._Mono.ShipRepair;
// SCM-start
using Content.Server.Cargo.Systems;
using Content.Shared._Mono.ShipRepair.Components;
// SCM-end

namespace Content.Server._Mono.ShipRepair;

public sealed partial class ShipRepairSystem : SharedShipRepairSystem
{
    [Dependency] private SharedEyeSystem _eye = default!;
    [Dependency] private SharedMapSystem _map = default!;

    public override void Initialize()
    {
        base.Initialize();

        SubscribeLocalEvent<ShuttleComponent, ShipBoughtEvent>(OnShipBought);
        SubscribeLocalEvent<InitRepairSnapshotComponent, MapInitEvent>(OnInitSnapshot);
        SubscribeLocalEvent<EntitySoldEvent>(OnSold); // SCM

        InitCommands();
        InitGhosts();
    }

    // SCM-start
    private void OnSold(ref EntitySoldEvent args)
    {
        foreach (var uid in args.SoldWithContents)
        {
            if (!TryComp<ShipRepairableComponent>(uid, out var item) || !item.Blueprint.Grid.IsValid())
                continue;

            var original = GetNetEntity(uid);
            RemoveSoldItem(item.Blueprint.Grid, item.Blueprint.Tile, original);
            if (item.OtherBlueprints != null)
            {
                foreach (var (grid, tile) in item.OtherBlueprints)
                    RemoveSoldItem(grid, tile, original);
            }
        }
    }

    private void RemoveSoldItem(EntityUid grid, Vector2i tile, NetEntity original)
    {
        if (!TryComp<ShipRepairDataComponent>(grid, out var data) || !TryGetChunk(data, tile, out var chunk))
            return;

        // A resaved blueprint may now have a different item in the same slot.
        foreach (var (id, spec) in chunk.Entities)
        {
            if (spec.OriginalEntity != original)
                continue;

            chunk.Entities.Remove(id);
            Dirty(grid, data);
            return;
        }
    }
    // SCM-end

    private void OnShipBought(Entity<ShuttleComponent> ent, ref ShipBoughtEvent ev)
    {
        GenerateRepairData(ent);
    }

    private void OnInitSnapshot(Entity<InitRepairSnapshotComponent> ent, ref MapInitEvent ev)
    {
        GenerateRepairData(ent);
    }
}
