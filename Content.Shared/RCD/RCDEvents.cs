using Content.Shared.Atmos.Components; // LuaM
using Robust.Shared.Prototypes;
using Robust.Shared.Serialization;

namespace Content.Shared.RCD;

[Serializable, NetSerializable]
public sealed class RCDSystemMessage : BoundUserInterfaceMessage
{
    public ProtoId<RCDPrototype> ProtoId;

    public RCDSystemMessage(ProtoId<RCDPrototype> protoId)
    {
        ProtoId = protoId;
    }
}

[Serializable, NetSerializable]
public sealed class RCDConstructionGhostRotationEvent : EntityEventArgs
{
    public readonly NetEntity NetEntity;
    public readonly Direction Direction;
    public readonly AtmosPipeLayer PipeLayer; // LuaM

    public RCDConstructionGhostRotationEvent(NetEntity netEntity, Direction direction, AtmosPipeLayer pipeLayer = AtmosPipeLayer.Primary) // LuaM
    {
        NetEntity = netEntity;
        Direction = direction;
        PipeLayer = pipeLayer; // LuaM
    }
}

[Serializable, NetSerializable]
public enum RcdUiKey : byte
{
    Key
}
