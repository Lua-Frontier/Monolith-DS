using Content.Shared.DoAfter;
using Robust.Shared.Audio;
using Robust.Shared.GameStates;

namespace Content.Shared._Mono.PlantAnalyzer;

// LuaM: gene engineering removed, the analyzer only scans.
[RegisterComponent, NetworkedComponent]
public sealed partial class PlantAnalyzerComponent : Component
{
    [DataRecord]
    public partial struct PlantAnalyzerSettings
    {
        public TimeSpan ScanDelay = TimeSpan.FromSeconds(0.8);

        public PlantAnalyzerSettings()
        {
        }
    }

    [DataField]
    public PlantAnalyzerSettings Settings = new();

    public DoAfterId? DoAfter;

    [DataField]
    public SoundSpecifier? ScanningEndSound;

    public EntityUid? ScannedEntity;

    [DataField]
    public float MaxScanRange = 2.5f;

    public TimeSpan NextUpdate;
}
