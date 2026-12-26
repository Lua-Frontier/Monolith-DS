using Robust.Shared.Serialization;

namespace Content.Shared._SCM.Shuttles.Events;

// SCM: the autopilot block's stop button: cancels the autopilot and any following, whatever it flies to.
[Serializable, NetSerializable]
public sealed class ShuttleConsoleStopAutopilotMessage : BoundUserInterfaceMessage;
