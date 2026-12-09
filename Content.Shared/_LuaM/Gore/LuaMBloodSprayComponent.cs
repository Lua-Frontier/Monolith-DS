using Robust.Shared.GameStates;

namespace Content.Shared._LuaM.Gore;

// -- Брызги крови от попадания: сервер задаёт угол, дальность, цвет и кадр, клиент ведёт спрайт вдоль угла
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(raiseAfterAutoHandleState: true)]
public sealed partial class LuaMBloodSprayComponent : Component
{
    [DataField, AutoNetworkedField]
    public float Angle;

    [DataField, AutoNetworkedField]
    public float Distance = 1f;

    [DataField, AutoNetworkedField]
    public Color Color = Color.White;

    [DataField, AutoNetworkedField]
    public string State = "hitsplatter1_free";

    [DataField, AutoNetworkedField]
    public float Travel = 0.35f;

    public TimeSpan StartedAt;
}

// -- Пятно крови на стене: декаль под стеной не видна, поэтому это сущность
[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(raiseAfterAutoHandleState: true)]
public sealed partial class LuaMBloodSplatComponent : Component
{
    [DataField, AutoNetworkedField]
    public Color Color = Color.White;

    [DataField, AutoNetworkedField]
    public string State = "splatter1";
}
