using System.Numerics;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Timing;
// SCM-start: configurable announcement position shared with the HUD preview.
using Content.Client._SCM.Hud;
using Content.Shared._SCM.Announcements; // SCM
using Content.Shared._SCM.CCVar;
using Robust.Shared.Configuration;
using Robust.Client.UserInterface;
using Content.Client.UserInterface.Screens;
// SCM-end

namespace Content.Client._Crescent.SpaceBiomes;

/// <summary>
/// this system handles the actual drawing of grid names, descriptions, and biome overlays & descriptions
/// </summary>
public sealed partial class SpaceBiomeTextOverlay : Control // SCM: HUD layer avoids viewport clipping.
{
    [Dependency] private IResourceCache _cache = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IConfigurationManager _cfg = default!; // SCM
    private readonly LocationAnnouncementRenderer _renderer; // SCM

    // SCM: rendered as a full-window HUD control rather than a viewport overlay.
    // SCM: fonts and text measurement belong to LocationAnnouncementRenderer.

    public string? Text;
    public int Index;
    public bool Reverse;
    // SCM: position is read from the archived client layout settings.
    public TimeSpan CharInterval;
    private TimeSpan _nextUpd = TimeSpan.Zero;

    public string? TextDescription;
    public TimeSpan CharIntervalDescription;
    public int IndexDescription;
    public bool ReverseDescription;
    private TimeSpan _nextUpdDescription = TimeSpan.Zero;

    public SpaceBiomeTextOverlay()
    {
        IoCManager.InjectDependencies(this);
        _renderer = new LocationAnnouncementRenderer(_cache); // SCM
    }

    public void Reset()
    {
        Text = null;
        Index = 0;
        Reverse = false;
        _nextUpd = TimeSpan.Zero;
    }
    public void ResetDescription()
    {
        TextDescription = null;
        IndexDescription = 0;
        ReverseDescription = false;
        _nextUpdDescription = TimeSpan.Zero;
    }

    protected override void Draw(DrawingHandleScreen handle) // SCM
    {
        if (UserInterfaceManager.ActiveScreen is not InGameScreen) // SCM
            return;
        if (Text == null || Text == string.Empty)
            return;

        DrawDescription(); // SCM: retain the description animation.

        // SCM-start: use full HUD pixels, independent of the clipped render viewport.
        // Recalculate for current window size/configuration even while an announcement is animating.
        var screen = (Vector2) PixelSize;
        _renderer.Draw(handle, screen,
            new Vector2(_cfg.GetCVar(SCMCVars.LocationAnnouncementX), _cfg.GetCVar(SCMCVars.LocationAnnouncementY)),
            Text, TextDescription ?? string.Empty, Math.Min(Index, Text.Length),
            Math.Min(IndexDescription, TextDescription?.Length ?? 0),
            (HudHorizontalAlignment) _cfg.GetCVar(SCMCVars.LocationAnnouncementAlignment),
            _cfg.GetCVar(SCMCVars.LocationAnnouncementScale));
        // SCM-end

        if (_nextUpd > _timing.CurTime)
            return;

        if (!Reverse && Index == Text.Length)
        {
            Reverse = true;

            //delay before text is erased
            _nextUpd += TimeSpan.FromSeconds(2);
            Index++;
        }

        if (Reverse && Index == 0)
        {
            Reset();
            return;
        }

        Index = Reverse ? Index - 1 : Index + 1;

        if (_nextUpd == TimeSpan.Zero)
            _nextUpd = _timing.CurTime;
        _nextUpd += CharInterval;
    }

    private void DrawDescription() // SCM
    {
        if (TextDescription == null || TextDescription == string.Empty)
            return;


        // SCM: description is drawn together with the title by the shared renderer.

        if (_nextUpdDescription > _timing.CurTime)
            return;

        if (!ReverseDescription && IndexDescription == TextDescription.Length)
        {
            ReverseDescription = true;

            //delay before description is erased
            _nextUpdDescription += TimeSpan.FromSeconds(2);
            IndexDescription++;
        }

        if (ReverseDescription && IndexDescription == 0)
        {
            ResetDescription();
            return;
        }

        IndexDescription = ReverseDescription ? IndexDescription - 1 : IndexDescription + 1;

        if (_nextUpdDescription == TimeSpan.Zero)
            _nextUpdDescription = _timing.CurTime;
        _nextUpdDescription += CharIntervalDescription;
    }

    // SCM: legacy fixed-coordinate calculations replaced by HudLayout.
}
