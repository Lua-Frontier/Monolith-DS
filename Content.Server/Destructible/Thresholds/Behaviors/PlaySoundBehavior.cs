using Content.Shared._SCM.Vehicles; // SCM
using Content.Shared._SCM.Vehicles.Components; // SCM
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
            // SCM-start
            var audio = system.EntityManager.System<SharedAudioSystem>();
            if (cause is { } vehicle && system.EntityManager.HasComponent<GridVehicleMoverComponent>(vehicle) &&
                system.EntityManager.System<GridVehicleMoverSystem>().PredictedBreakDriver(vehicle, owner, Sound) is { } driver)
            {
                audio.PlayPredicted(Sound, pos, driver);
                return;
            }
            // SCM-end

            audio.PlayPvs(Sound, pos);
        }
    }
}
