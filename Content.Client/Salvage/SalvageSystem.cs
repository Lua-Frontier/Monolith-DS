using Content.Client.Audio;
using Content.Shared.Salvage;
using Content.Shared.Salvage.Expeditions;
using Robust.Client.Player;
using Robust.Shared.GameStates;
// SCM-start
using Content.Client._Crescent.SpaceBiomes;
using Content.Shared._SCM.Salvage;
using Robust.Shared.Player;
// SCM-end

namespace Content.Client.Salvage;

public sealed partial class SalvageSystem : SharedSalvageSystem
{
    [Dependency] private IPlayerManager _playerManager = default!;
    [Dependency] private ContentAudioSystem _audio = default!;

    public override void Initialize()
    {
        base.Initialize();
        // SCM-start
        SubscribeLocalEvent<SpaceBiomeMapChangeMessage>(OnMapChanged);
        SubscribeLocalEvent<LocalPlayerAttachedEvent>(_ => RefreshExpeditionMusic());
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(_ => _audio.SetMusicSuppressed(nameof(SalvageSystem), false));
        // SCM-end
        SubscribeLocalEvent<SalvageExpeditionComponent, ComponentHandleState>(OnExpeditionHandleState);
    }

    private void OnExpeditionHandleState(EntityUid uid, SalvageExpeditionComponent component, ref ComponentHandleState args)
    {
        if (args.Current is not SalvageExpeditionComponentState state)
            return;

        component.Stage = state.Stage;
        RefreshExpeditionMusic(); // SCM
    }

    // SCM-start
    private EntityUid? LocalSurface()
    {
        if (!TryComp(_playerManager.LocalEntity, out TransformComponent? xform))
            return null;

        return TryComp<ExpeditionHudComponent>(xform.MapUid, out var hud) ? hud.Surface ?? xform.MapUid : xform.MapUid;
    }

    private void OnMapChanged(ref SpaceBiomeMapChangeMessage ev)
    {
        var expedition = RefreshExpeditionMusic();
        if (expedition != null)
            ev.Biome = expedition.Biome;
    }

    private SalvageExpeditionComponent? RefreshExpeditionMusic()
    {
        TryComp<SalvageExpeditionComponent>(LocalSurface(), out var expedition);
        _audio.SetMusicSuppressed(nameof(SalvageSystem), expedition?.Stage >= ExpeditionStage.MusicCountdown);
        return expedition;
    }
    // SCM-end
}
