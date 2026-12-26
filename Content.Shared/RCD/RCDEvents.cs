using Content.Shared.Atmos.Components; // SCM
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
    public readonly AtmosPipeLayer PipeLayer; // SCM

    public RCDConstructionGhostRotationEvent(NetEntity netEntity, Direction direction, AtmosPipeLayer pipeLayer = AtmosPipeLayer.Primary) // SCM
    {
        NetEntity = netEntity;
        Direction = direction;
        PipeLayer = pipeLayer; // SCM
    }
}

[Serializable, NetSerializable]
public enum RcdUiKey : byte
{
    Key
}
