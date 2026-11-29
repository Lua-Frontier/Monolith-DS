/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Watcher;
using Content.Shared.CCVar;
using Robust.Client.Graphics;
using Robust.Client.ResourceManagement;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Watcher;

public sealed partial class WatcherScareSystem : EntitySystem
{
    private static readonly ProtoId<ShaderPrototype> InterferenceShader = "LuaMWatcherInterference";

    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private IResourceCache _resources = default!;

    private ScareOverlay? _overlay;
    private TimeSpan _lastUpdate;
    private float _desiredInterference;

    public override void Initialize()
    {
        SubscribeNetworkEvent<WatcherScareEvent>(OnScare);
        SubscribeLocalEvent<LocalPlayerDetachedEvent>(_ => Clear());
    }

    public override void Shutdown()
    {
        Clear();
        base.Shutdown();
    }

    public override void FrameUpdate(float frameTime)
    {
        if (_overlay is not { } overlay)
            return;

        if (_timing.RealTime - _lastUpdate > TimeSpan.FromSeconds(14))
            _desiredInterference = 0f;

        overlay.Interference += (_desiredInterference - overlay.Interference) * (1f - MathF.Exp(-frameTime * 6f));
        overlay.Appearance = MathF.Max(0f, overlay.Appearance - frameTime * 3.8f);
        overlay.ScareTime = MathF.Max(0f, overlay.ScareTime - frameTime);
        if (overlay.Interference < 0.005f && _desiredInterference == 0f && overlay.Appearance == 0f && overlay.ScareTime == 0f)
            Clear();
    }

    private void OnScare(WatcherScareEvent ev)
    {
        _lastUpdate = _timing.RealTime;
        _desiredInterference = ev.Interference;
        if (_overlay == null)
        {
            if (_desiredInterference <= 0f && !ev.Appeared && !ev.Scare)
                return;

            var texture = _resources.GetResource<TextureResource>("/Textures/_LuaM/Mobs/Watcher/watcher.rsi/front.png").Texture;
            _overlay = new ScareOverlay(texture, _prototypes.Index(InterferenceShader).InstanceUnique())
            {
                ZIndex = 40,
                ReducedMotion = _config.GetCVar(CCVars.ReducedMotion),
            };
            _overlays.AddOverlay(_overlay);
        }

        if (ev.Appeared)
            _overlay.Appearance = 1f;
        if (ev.Scare)
            _overlay.ScareTime = ScareOverlay.ScareDuration;
    }

    private void Clear()
    {
        if (_overlay == null)
            return;

        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
        _overlay = null;
    }

    private sealed class ScareOverlay(Texture portrait, ShaderInstance shader) : Overlay
    {
        public const float ScareDuration = 0.74f;

        public float Interference;
        public float Appearance;
        public float ScareTime;
        public bool ReducedMotion;

        public override OverlaySpace Space => OverlaySpace.ScreenSpace;

        protected override void DisposeBehavior()
        {
            shader.Dispose();
            base.DisposeBehavior();
        }

        protected override void Draw(in OverlayDrawArgs args)
        {
            var bounds = (UIBox2) args.ViewportBounds;
            var impact = Math.Clamp(ScareTime / 0.24f, 0f, 1f);
            if (ScareTime > 0f)
                DrawScare(args.ScreenHandle, bounds, impact);

            var strength = MathF.Max(Interference, MathF.Max(Appearance * 0.54f, impact * 0.9f));
            shader.SetParameter("intensity", strength);
            shader.SetParameter("motion", ReducedMotion ? 0f : 1f);
            shader.SetParameter("tracking", Appearance);
            args.ScreenHandle.UseShader(shader);
            args.ScreenHandle.DrawRect(bounds, Color.White);
            args.ScreenHandle.UseShader(null);
        }

        private void DrawScare(DrawingHandleScreen handle, UIBox2 bounds, float impact)
        {
            var elapsed = ScareDuration - ScareTime;
            var approach = ReducedMotion ? 1f : Math.Clamp(elapsed / 0.075f, 0f, 1f);
            var height = bounds.Height * (2.6f + 2.8f * approach);
            var size = new Vector2(height / 2f, height);
            var left = new Vector2(bounds.Center.X - size.X / 2f, bounds.Top - height * 0.125f);

            handle.DrawRect(bounds, new Color(6, 9, 12).WithAlpha(impact * 0.92f));
            if (!ReducedMotion)
            {
                var split = bounds.Width * (0.003f + 0.009f * (1f - elapsed / ScareDuration));
                handle.DrawTextureRect(portrait, UIBox2.FromDimensions(left + new Vector2(split, 0), size),
                    new Color(125, 27, 44).WithAlpha(impact * 0.8f));
                handle.DrawTextureRect(portrait, UIBox2.FromDimensions(left - new Vector2(split, 0), size),
                    new Color(37, 158, 151).WithAlpha(impact * 0.7f));
            }

            handle.DrawTextureRect(portrait, UIBox2.FromDimensions(left, size),
                new Color(203, 217, 213).WithAlpha(impact));
        }
    }
}
