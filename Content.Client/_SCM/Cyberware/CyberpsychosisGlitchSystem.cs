/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using Content.Shared._Goobstation.Sandevistan;
using Content.Shared._SCM.Mibosi; // SCM
using Robust.Client.Graphics;

namespace Content.Client._SCM.Cyberware;

public sealed partial class CyberpsychosisGlitchSystem : EntitySystem
{
    [Dependency] private IOverlayManager _overlays = default!;

    private CyberpsychosisGlitchOverlay _screen = default!;
    private SandevistanTrailOverlay _trail = default!;

    public override void Initialize()
    {
        base.Initialize();
        _screen = new CyberpsychosisGlitchOverlay(); // SCM
        _trail = new SandevistanTrailOverlay();
        _overlays.AddOverlay(_screen);
        _overlays.AddOverlay(_trail);
        SubscribeLocalEvent<SandevistanGlitchComponent, ComponentShutdown>(OnShutdown);
        SubscribeLocalEvent<MibosiRageComponent, ComponentRemove>(OnRageRemoved); // SCM
    }

    // SCM-start
    private void OnRageRemoved(Entity<MibosiRageComponent> ent, ref ComponentRemove args)
    {
        _trail.Remove(ent.Owner);
    }
    // SCM-end

    private void OnShutdown(Entity<SandevistanGlitchComponent> ent, ref ComponentShutdown args)
    {
        _screen.FadeOut(ent.Owner, ent.Comp.Intensity); // SCM
        _trail.Remove(ent.Owner);
    }

    public override void Shutdown()
    {
        _overlays.RemoveOverlay(_trail);
        _overlays.RemoveOverlay(_screen);
        _trail.Dispose();
        _screen.Dispose();
        base.Shutdown();
    }
}
