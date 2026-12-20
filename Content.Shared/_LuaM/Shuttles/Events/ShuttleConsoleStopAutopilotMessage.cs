using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Shuttles.Events;

// LuaM: the autopilot block's stop button: cancels the autopilot and any following, whatever it flies to.
[Serializable, NetSerializable]
public sealed class ShuttleConsoleStopAutopilotMessage : BoundUserInterfaceMessage;
