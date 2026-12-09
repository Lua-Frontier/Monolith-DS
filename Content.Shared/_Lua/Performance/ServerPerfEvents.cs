using Robust.Shared.Serialization;

namespace Content.Shared._Lua.Performance;

[Serializable, NetSerializable]
public sealed class ServerPerfUpdateEvent : EntityEventArgs
{
    // LuaM-start
    // -- ServerFps: сколько тиков в секунду сервер успел бы при нынешнем среднем времени тика; ServerTickLoad: время тика / период тика
    public float ServerFps { get; init; }
    public float ServerRealTps { get; init; }
    public ushort ServerTickRate { get; init; }
    public float ServerTickLoad { get; init; }
    // LuaM-end
}
