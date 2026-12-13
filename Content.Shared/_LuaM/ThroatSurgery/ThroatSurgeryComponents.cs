/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._Shitmed.Medical.Surgery.Tools;
using Content.Shared.Corvax.TTS;
using Robust.Shared.GameStates;
using Robust.Shared.Prototypes;

namespace Content.Shared._LuaM.ThroatSurgery;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThroatSurgeryConditionComponent : Component
{
    [DataField]
    public bool Tuning;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class SurgicalTongueComponent : Component, ISurgeryToolComponent
{
    public string ToolName => "a tongue";
    public bool? Used { get; set; }
    public float Speed { get; set; } = 1f;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class TongueIncisionComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class TongueBleedersClampedComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThroatIncisionComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThroatRetractedComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class ThroatBleedersClampedComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class VocalCordsDamagedComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class VocalCordsRepairIncisionComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class VocalCordsTuningIncisionComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class VocalCordsVoiceSelectedComponent : Component
{
    public ProtoId<TTSVoicePrototype> Voice;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class VocalCordsSelectVoiceStepComponent : Component;

[RegisterComponent, NetworkedComponent]
public sealed partial class VocalCordsFixVoiceStepComponent : Component;

[RegisterComponent]
public sealed partial class VocalCordsTunedComponent : Component;

[RegisterComponent]
public sealed partial class VocalCordsVoiceUiComponent : Component
{
    public EntityUid Surgeon;
    public EntityUid Head;
}
