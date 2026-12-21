using Content.Shared._LuaM.Vehicles; // LuaM
using Content.Shared._LuaM.Vehicles.Components; // LuaM
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Player;

namespace Content.Server.Destructible.Thresholds.Behaviors
{
    [Serializable]
    [DataDefinition]
    public sealed partial class PlaySoundBehavior : IThresholdBehavior
    {
        /// <summary>
        ///     Sound played upon destruction.
        /// </summary>
        [DataField("sound", required: true)] public SoundSpecifier Sound { get; set; } = default!;

        public void Execute(EntityUid owner, DestructibleSystem system, EntityUid? cause = null)
        {
            var pos = system.EntityManager.GetComponent<TransformComponent>(owner).Coordinates;
            // LuaM-start
            var audio = system.EntityManager.System<SharedAudioSystem>();
            if (cause is { } vehicle && system.EntityManager.HasComponent<GridVehicleMoverComponent>(vehicle) &&
                system.EntityManager.System<GridVehicleMoverSystem>().PredictedBreakDriver(vehicle, owner, Sound) is { } driver)
            {
                audio.PlayPredicted(Sound, pos, driver);
                return;
            }
            // LuaM-end

            audio.PlayPvs(Sound, pos);
        }
    }
}
