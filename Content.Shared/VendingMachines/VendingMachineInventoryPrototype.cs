using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.VendingMachines
{
    [Serializable, NetSerializable, Prototype]
    #pragma warning disable RA0037, RA0038 // LuaM
    public sealed partial class VendingMachineInventoryPrototype : IPrototype
    #pragma warning restore RA0037, RA0038 // LuaM
    {
        [ViewVariables]
        [IdDataField]
        public string ID { get; private set; } = default!;

        [DataField("startingInventory")]
        public Dictionary<EntProtoId, uint> StartingInventory { get; private set; } = new();

        [DataField("emaggedInventory")]
        public Dictionary<EntProtoId, uint>? EmaggedInventory { get; private set; }

        [DataField("contrabandInventory")]
        public Dictionary<EntProtoId, uint>? ContrabandInventory { get; private set; }
    }
}
