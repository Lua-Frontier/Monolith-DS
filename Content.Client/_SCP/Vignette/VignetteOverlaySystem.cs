using Content.Shared._Scp.ScpCCVars; // SCM
using Robust.Client.Graphics;
using Robust.Shared.Configuration; // SCM
using Robust.Shared.Player;

namespace Content.Client._Scp.Vignette;

// TODO: Коммон оверлей систем
public sealed partial class VignetteOverlaySystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlayManager = default!;
    [Dependency] private IConfigurationManager _cfg = default!; // SCM

    private VignetteOverlay _overlay = default!;

    public override void Initialize()
    {
        base.Initialize();

        _overlay = new ();
        Subs.CVar(_cfg, ScpCCVars.VignetteEnabled, enabled => _overlay.Enabled = enabled, true); // SCM

        SubscribeLocalEvent<LocalPlayerAttachedEvent>(OnPlayerAttached);
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(OnPlayerDetached);
    }

    private void OnPlayerAttached(LocalPlayerAttachedEvent args)
    {
        AddOverlay();
    }

    private void OnPlayerDetached(LocalPlayerDetachedEvent args)
    {
        RemoveOverlay();
    }

    #region Public API

    public void ToggleOverlay()
    {
        if (_overlayManager.HasOverlay<VignetteOverlay>())
            _overlayManager.RemoveOverlay(_overlay);
        else
            _overlayManager.AddOverlay(_overlay);
    }

    public void AddOverlay()
    {
        if (!_overlayManager.HasOverlay<VignetteOverlay>())
            _overlayManager.AddOverlay(_overlay);
    }

    public void RemoveOverlay()
    {
        if (_overlayManager.HasOverlay<VignetteOverlay>())
            _overlayManager.RemoveOverlay(_overlay); // SCM: AddOverlay > RemoveOverlay, the overlay was never removed
    }

    public void SetStrength(float strength) // SCM
    {
        _overlay.Strength = strength;
    }

    #endregion
}
