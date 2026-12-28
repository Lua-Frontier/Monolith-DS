using Content.Shared.CrewManifest;
using Robust.Shared.Serialization;

namespace Content.Shared.CartridgeLoader.Cartridges;

[Serializable, NetSerializable]
public sealed class CrewManifestUiState : BoundUserInterfaceState
{
    // SCM-start
    public string FactionKey = string.Empty;
    public CrewManifestEntry[] Active = Array.Empty<CrewManifestEntry>();
    public CrewManifestEntry[] Cryo = Array.Empty<CrewManifestEntry>();
}

[Serializable, NetSerializable]
public sealed class PersonalManifestMessage(CrewManifestUiState state) : BoundUserInterfaceMessage
{
    public readonly CrewManifestUiState State = state;
    // SCM-end
}
