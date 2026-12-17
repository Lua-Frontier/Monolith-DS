/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Content.Shared._LuaM.Watcher;
using Content.Shared.CCVar;
using Robust.Client.Graphics;
using Robust.Client.GameObjects;
using Robust.Client.UserInterface;
using Robust.Client.UserInterface.Controls;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Content.Client._LuaM.Watcher;

public sealed partial class WatcherScareSystem : EntitySystem
{
    private static readonly ProtoId<ShaderPrototype> InterferenceShader = "LuaMWatcherInterference";
    private static readonly SpriteSpecifier Portrait = new SpriteSpecifier.Rsi(new ResPath("/Textures/_LuaM/Mobs/Watcher/watcher.rsi"), "front");
    private static readonly SoundPathSpecifier Hum = new("/Audio/_LuaM/Mobs/Watcher/static1.ogg",
        AudioParams.Default.WithLoop(true));

    private const float MinHumGain = 0.01f;

    // -- Громкость гула меняем, только когда она сдвинулась заметнее этого, в децибелах
    private const float HumVolumeStep = 0.25f;

    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IEyeManager _eye = default!; // LuaM
    [Dependency] private IOverlayManager _overlays = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;
    [Dependency] private SpriteSystem _sprite = default!;
    [Dependency] private SharedAudioSystem _audio = default!;
    [Dependency] private IUserInterfaceManager _ui = default!;

    private ScareOverlay? _overlay;
    private ScareScreen? _screen;
    private EntityUid? _hum;
    private float _humVolume;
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
        var scaring = overlay.ScareTime > 0f;
        overlay.ScareTime = MathF.Max(0f, overlay.ScareTime - frameTime);
        overlay.BlindTime = scaring && overlay.ScareTime == 0f
            ? ScareOverlay.BlindDuration
            : MathF.Max(0f, overlay.BlindTime - frameTime);
        UpdateHum(overlay.Interference);
        if (overlay.Interference < 0.005f && _desiredInterference == 0f && overlay.Appearance == 0f
            && overlay.ScareTime == 0f && overlay.BlindTime == 0f)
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

            var texture = _sprite.Frame0(Portrait);
            var shader = _prototypes.Index(InterferenceShader);
            _overlay = new ScareOverlay(texture, shader.InstanceUnique(), shader.InstanceUnique(), _eye) // LuaM
            {
                ZIndex = 40,
                ReducedMotion = _config.GetCVar(CCVars.ReducedMotion),
            };
            _overlays.AddOverlay(_overlay);

            // -- Скример и слепота рисуются поверх всего интерфейса: оверлей экрана лежит под чатом и HUD
            _screen = new ScareScreen(_overlay);
            _ui.PopupRoot.AddChild(_screen);
            LayoutContainer.SetAnchorPreset(_screen, LayoutContainer.LayoutPreset.Wide);
        }

        _screen?.SetPositionLast();

        if (ev.Appeared)
            _overlay.Appearance = 1f;
        if (ev.Scare)
            _overlay.ScareTime = ScareOverlay.ScareDuration;
    }

    // -- Гул помех: громче, чем ближе он, и молчит, когда помех нет
    private void UpdateHum(float interference)
    {
        var gain = MathF.Pow(interference, 1.5f);
        if (gain < MinHumGain)
        {
            StopHum();
            return;
        }

        var volume = SharedAudioSystem.GainToVolume(gain);
        if (TerminatingOrDeleted(_hum))
        {
            _hum = _audio.PlayGlobal(Hum, Filter.Local(), false, Hum.Params.WithVolume(volume))?.Entity;
            _humVolume = volume;
        }
        else if (MathF.Abs(volume - _humVolume) >= HumVolumeStep)
        {
            _audio.SetVolume(_hum, volume);
            _humVolume = volume;
        }
    }

    // -- Не через _audio.Stop: тот молча ничего не делает вне первого предсказания (смена тела приходит
    // -- при применении состояния), а ссылку мы бы потеряли, и гул играл бы бесконечно
    private void StopHum()
    {
        if (_hum is { } hum && !TerminatingOrDeleted(hum))
            QueueDel(hum);

        _hum = null;
    }

    private void Clear()
    {
        StopHum();
        _screen?.Orphan();
        _screen = null;
        if (_overlay == null)
            return;

        _overlays.RemoveOverlay(_overlay);
        _overlay.Dispose();
        _overlay = null;
    }

    private sealed class ScareScreen(ScareOverlay overlay) : Control
    {
        protected override void Draw(DrawingHandleScreen handle)
        {
            overlay.DrawScreen(handle, PixelSizeBox);
        }
    }

    private sealed class ScareOverlay(Texture portrait, ShaderInstance shader, ShaderInstance screenShader, IEyeManager eye) : Overlay // LuaM
    {
        public const float ScareDuration = WatcherScareEvent.ScareDuration;

        /// <summary>
        /// How long the screen stays dark after the screamer while sight comes back.
        /// </summary>
        public const float BlindDuration = 3f;

        // -- Две склейки всё ближе: далеко во весь рост, потом по грудь. Точка спрайта 32x64 в центре экрана
        private static readonly (float Start, float End, float Scale, Vector2 Anchor)[] Shots =
        {
            (0.00f, 0.12f, 0.75f, new Vector2(16f, 32f)),
            (0.25f, 0.37f, 2.2f, new Vector2(15.5f, 20f)),
        };

        // -- Затем лицо вплотную и рвётся до обрыва в черноту
        private const float AssaultStart = 0.5f;
        private const float AssaultEnd = 1.6f;

        // -- Лицо на спрайте: центр головы и глазницы в пикселях текстуры
        private static readonly Vector2 FaceCenter = new(15.5f, 9.5f);
        private static readonly Vector2 EyeOffset = new(2f, -0.6f);

        // -- Глазницы в пикселях спрайта: клетка, радиус с разбросом, рваный край, светлый край, тень сверху,
        // -- как бегает далёкая точка, длина потёков и насколько провал стекает вниз к концу
        private const float EyeCell = 0.5f;
        private const float EyeRadius = 1.53f;
        private const float EyeRadiusSpread = 0.51f;
        private const float EyeRough = 0.35f;
        private const float EyeRim = 0.4f;
        private const float EyeBrow = 0.4f;
        private const float EyeLook = 0.6f;
        private const float EyeDrip = 2.6f;
        private const float EyeMelt = 0.5f;
        private const int Strips = 16;
        private const float GlitchFrame = 0.04f;
        private static readonly Color Backdrop = new(22, 24, 26);

        public float Interference;
        public float Appearance;
        public float ScareTime;
        public float BlindTime;
        public bool ReducedMotion;

        // LuaM-start
        public override OverlaySpace Space => OverlaySpace.WorldSpace;
        public override bool RequestScreenTexture => true;

        protected override bool BeforeDraw(in OverlayDrawArgs args)
        {
            return ScareTime <= 0f && (Interference > 0f || Appearance > 0f)
                && args.Viewport.Eye != null && args.Viewport.Eye == eye.CurrentEye;
        }
        // LuaM-end

        protected override void DisposeBehavior()
        {
            shader.Dispose();
            screenShader.Dispose();
            base.DisposeBehavior();
        }

        protected override void Draw(in OverlayDrawArgs args)
        {
            // LuaM-start
            if (ScreenTexture == null)
                return;

            SetInterference(shader, MathF.Max(Interference, Appearance * 0.54f));
            shader.SetParameter("staticOnly", 0f);
            shader.SetParameter("SCREEN_TEXTURE", ScreenTexture);
            var handle = args.WorldHandle;
            handle.UseShader(shader);
            handle.DrawRect(args.WorldBounds, Color.White);
            handle.UseShader(null);
            // LuaM-end
        }

        public void DrawScreen(DrawingHandleScreen handle, UIBox2 bounds)
        {
            float scareStatic;
            if (ScareTime > 0f)
                scareStatic = DrawScare(handle, bounds);
            else if (BlindTime > 0f)
                scareStatic = DrawBlind(handle, bounds);
            else
                return;

            // LuaM-start: the UI layer only adds static over the portrait or blackout.
            if (scareStatic <= 0f)
                return;

            SetInterference(screenShader, MathF.Max(Interference, scareStatic));
            screenShader.SetParameter("staticOnly", 1f);
            screenShader.SetParameter("SCREEN_TEXTURE", Texture.White);
            handle.UseShader(screenShader);
            handle.DrawRect(bounds, Color.White);
            handle.UseShader(null);
        }

        private void SetInterference(ShaderInstance instance, float strength)
        {
            instance.SetParameter("intensity", strength);
            instance.SetParameter("motion", ReducedMotion ? 0f : 1f);
            instance.SetParameter("tracking", ReducedMotion ? 0f : Appearance);
        }
        // LuaM-end

        // -- Ослеплён: чернота держится, потом сквозь затухающие помехи проступает мир, где он уже лежит
        private float DrawBlind(DrawingHandleScreen handle, UIBox2 bounds)
        {
            var passed = 1f - BlindTime / BlindDuration;
            var dark = 1f - passed * passed * passed;
            handle.DrawRect(bounds, Color.Black.WithAlpha(dark));
            return dark * 0.7f;
        }

        /// <returns>How strong the static over the screamer is.</returns>
        private float DrawScare(DrawingHandleScreen handle, UIBox2 bounds)
        {
            var elapsed = ScareDuration - ScareTime;
            var frame = (int) (elapsed / GlitchFrame);
            handle.DrawRect(bounds, Color.Black);

            foreach (var shot in Shots)
            {
                if (elapsed < shot.Start || elapsed >= shot.End)
                    continue;

                handle.DrawRect(bounds, Backdrop);
                var shotPixel = bounds.Height * shot.Scale / 64f;
                var twitch = ReducedMotion
                    ? Vector2.Zero
                    : new Vector2(Hash(frame, 12) - 0.5f, Hash(frame, 13) - 0.5f) * shotPixel * 0.6f;
                handle.DrawTextureRect(portrait,
                    UIBox2.FromDimensions(bounds.Center - shot.Anchor * shotPixel + twitch, new Vector2(32f, 64f) * shotPixel));
                return 0.35f;
            }

            if (elapsed < AssaultStart)
                return 0.15f;

            if (elapsed >= AssaultEnd)
                return 0f;

            DrawAssault(handle, bounds, elapsed - AssaultStart, frame);
            return 1f;
        }

        private void DrawAssault(DrawingHandleScreen handle, UIBox2 bounds, float elapsed, int frame)
        {
            var glitch = !ReducedMotion;

            // -- Негатив: белый экран и чёрное лицо на отдельных кадрах
            var invert = glitch && elapsed > 0.08f && Hash(frame, 1) < 0.22f;
            handle.DrawRect(bounds, invert ? new Color(214, 220, 216) : new Color(3, 4, 6));

            var approach = glitch ? Math.Clamp(elapsed / 0.1f, 0f, 1f) : 1f;
            var scale = 4.5f + 4f * (1f - (1f - approach) * (1f - approach));
            if (glitch)
                scale *= 1f + 0.18f * (Hash(frame, 2) - 0.3f);

            var pixel = bounds.Height * scale / 64f;
            var shake = glitch
                ? new Vector2(Hash(frame, 3) - 0.5f, Hash(frame, 4) - 0.5f) * bounds.Height * 0.06f
                : Vector2.Zero;
            var face = bounds.Center + shake;
            var left = face - FaceCenter * pixel;
            var tear = glitch && Hash(frame, 11) < 0.4f;

            if (glitch)
            {
                var split = pixel * (0.35f + 0.6f * Hash(frame, 5));
                DrawPortrait(handle, left + new Vector2(split, 0f), pixel, new Color(150, 20, 30).WithAlpha(0.8f), frame, tear);
                DrawPortrait(handle, left - new Vector2(split, 0f), pixel, new Color(30, 160, 150).WithAlpha(0.7f), frame, tear);
            }

            DrawPortrait(handle, left, pixel, invert ? new Color(10, 10, 12) : new Color(210, 222, 218), frame, tear);

            // -- Пустое лицо проступает глазницами не сразу и не на каждом кадре
            var hollow = invert ? new Color(235, 235, 235) : Color.Black;
            if (elapsed > 0.2f && (!glitch || Hash(frame, 6) < 0.6f))
                DrawSockets(handle, left, pixel, elapsed, frame, invert, glitch);

            // -- Рот распахивается на поздних кадрах
            if (glitch && elapsed > 0.45f && Hash(frame, 8) < 0.45f)
            {
                var mouth = new Vector2(1.6f, 1.6f + 1.6f * Hash(frame, 9)) * pixel;
                handle.DrawRect(UIBox2.FromDimensions(face + new Vector2(-mouth.X / 2f, 1.3f * pixel), mouth), hollow);
            }

            if (glitch)
                handle.DrawRect(bounds, new Color(120, 0, 0).WithAlpha(0.3f * Hash(frame, 10)));
        }

        // -- Глазницы клетками в полпикселя спрайта: рваный край, светлее к краю, тень сверху, стекают вниз потёками.
        // -- Внутри пусто, лишь изредка в глубине видна далёкая точка
        private static void DrawSockets(DrawingHandleScreen handle, Vector2 left, float pixel, float elapsed, int frame, bool invert, bool glitch)
        {
            var hollow = invert ? new Color(235, 235, 235) : Color.Black;
            var glint = (invert ? new Color(20, 20, 20) : new Color(200, 205, 200)).WithAlpha(0.5f);
            var radius = EyeRadius + EyeRadiusSpread * Hash(frame, 7);
            var melt = 1f + EyeMelt * Math.Min(1f, elapsed / 1.1f);
            var look = glitch ? (Hash(frame, 14) - 0.5f) * EyeLook : 0f;
            var cell = pixel * EyeCell;

            for (var side = -1; side <= 1; side += 2)
            {
                var eye = FaceCenter + new Vector2(EyeOffset.X * side, EyeOffset.Y);
                var top = (int) MathF.Floor((eye.Y - radius - EyeCell) / EyeCell);
                var bottom = (int) MathF.Ceiling((eye.Y + radius * melt) / EyeCell);
                var from = (int) MathF.Floor((eye.X - radius - EyeCell) / EyeCell);
                var to = (int) MathF.Ceiling((eye.X + radius) / EyeCell);
                for (var y = top; y <= bottom; y++)
                {
                    for (var x = from; x <= to; x++)
                    {
                        var offset = new Vector2((x + 0.5f) * EyeCell, (y + 0.5f) * EyeCell) - eye;
                        var distance = new Vector2(offset.X, offset.Y > 0f ? offset.Y / melt : offset.Y).Length() / radius
                            + (Hash(x * 73 + y * 151 + 4096, 30) - 0.5f) * EyeRough;
                        if (distance >= 1f)
                            continue;

                        var shade = 1f - EyeRim * distance * distance
                            + EyeBrow * MathF.Max(0f, -offset.Y / radius)
                            - EyeBrow * 0.5f * MathF.Max(0f, offset.Y / radius);
                        DrawCell(handle, left, cell, x, y, hollow, shade);
                    }
                }

                for (var drip = 0; drip < 2; drip++)
                {
                    var column = (int) MathF.Floor((eye.X + (Hash(side + 3, 40 + drip) - 0.5f) * radius) / EyeCell);
                    var length = EyeDrip * Math.Min(1f, elapsed / 0.8f) * (0.4f + 0.6f * Hash(side + 3, 42 + drip)) / EyeCell;
                    var start = (int) MathF.Floor((eye.Y + radius * 0.7f) / EyeCell);
                    for (var i = 0; i < length; i++)
                        DrawCell(handle, left, cell, column, start + i, hollow, 0.9f * (1f - i / MathF.Max(1f, length)));
                }

                if (glitch && Hash(frame, 17 + side) < 0.45f)
                    continue;

                var far = new Vector2(MathF.Floor((eye.X + look * 0.4f) / EyeCell), MathF.Floor((eye.Y + 0.15f) / EyeCell)) * cell;
                handle.DrawRect(UIBox2.FromDimensions(left + far + new Vector2(cell * 0.3f), new Vector2(cell * 0.4f)), glint);
            }
        }

        private static void DrawCell(DrawingHandleScreen handle, Vector2 left, float cell, int x, int y, Color color, float alpha)
        {
            if (alpha <= 0.01f)
                return;

            handle.DrawRect(UIBox2.FromDimensions(left + new Vector2(x, y) * cell, new Vector2(cell + 0.5f)),
                color.WithAlpha(MathF.Min(1f, alpha)));
        }

        // -- Портрет полосами: на кадрах разрыва каждая полоса уезжает вбок
        private void DrawPortrait(DrawingHandleScreen handle, Vector2 left, float pixel, Color color, int frame, bool tear)
        {
            if (!tear)
            {
                handle.DrawTextureRect(portrait, UIBox2.FromDimensions(left, new Vector2(32f, 64f) * pixel), color);
                return;
            }

            const float height = 64f / Strips;
            for (var strip = 0; strip < Strips; strip++)
            {
                var top = strip * height;
                var shift = (Hash(frame, 20 + strip) - 0.5f) * pixel * 6f;
                var rect = UIBox2.FromDimensions(left + new Vector2(shift, top * pixel), new Vector2(32f, height) * pixel);
                handle.DrawTextureRectRegion(portrait, rect, new UIBox2(0f, top, 32f, top + height), color);
            }
        }

        private static float Hash(int frame, int salt)
        {
            var h = (uint) frame * 374761393u + (uint) salt * 668265263u;
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / 16777216f;
        }
    }
}
