using Robust.Shared.GameStates;
using Robust.Shared.Player;
using Robust.Shared.Serialization; // SCM

namespace Content.Shared._RMC14.Weapons.Ranged.Prediction;

[RegisterComponent, NetworkedComponent] // SCM
public sealed partial class PredictedProjectileServerComponent : Component
{
    public ICommonSession? Shooter;

    // SCM-start
    [DataField]
    public int ClientId;

    [DataField]
    public EntityUid? ClientEnt;
    // SCM-end

    [DataField]
    public bool Hit;

    // SCM-start
    // Keep the generated state's wire name and fields for existing clients and replays.
    [Serializable, NetSerializable]
    public sealed class PredictedProjectileServerComponent_AutoState : IComponentState
    {
        public int ClientId;
        public NetEntity? ClientEnt;
    }
    // SCM-end
}

