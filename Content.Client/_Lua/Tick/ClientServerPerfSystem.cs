using Content.Shared._Lua.Performance;

namespace Content.Client._Lua.Tick;

public sealed class ClientServerPerfSystem : EntitySystem
{
    // SCM-start
    public float ServerFps { get; private set; }
    public float ServerRealTps { get; private set; }
    public ushort ServerTickRate { get; private set; }
    public float ServerTickLoad { get; private set; }
    public bool HasData { get; private set; }
    // SCM-end

    public override void Initialize()
    {
        base.Initialize();
        SubscribeNetworkEvent<ServerPerfUpdateEvent>(OnPerfUpdate);
    }

    private void OnPerfUpdate(ServerPerfUpdateEvent ev)
    {
        // SCM-start
        ServerFps = ev.ServerFps;
        ServerRealTps = ev.ServerRealTps;
        ServerTickRate = ev.ServerTickRate;
        ServerTickLoad = ev.ServerTickLoad;
        HasData = true;
        // SCM-end
    }
}
