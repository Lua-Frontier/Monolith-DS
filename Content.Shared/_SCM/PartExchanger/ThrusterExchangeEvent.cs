using Content.Shared.DoAfter;
using Robust.Shared.Serialization;

namespace Content.Shared._SCM.PartExchanger;

[Serializable, NetSerializable]
public sealed partial class ThrusterExchangeEvent : SimpleDoAfterEvent
{
}
