/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._SCM.Graphics;

internal sealed partial class ItemGlowOverlay : Overlay
{
    // SCM-start
    // Keep normal and large RSI frames at native resolution, with a black border for the glow kernel.
    private const int Columns = 16;
    private const int Rows = 10;
    private const int MaxFrame = 64;
    private const int Border = 4;
    private const int Cell = 32 + 2 * Border;
    private const int PageSize = Columns * Rows;
    public const int MaxEmitters = 2 * PageSize;
    private readonly UIBox2[] _regions = new UIBox2[PageSize];
    private int _start;
    private int _end;
    // SCM-end

    [Dependency] private IClyde _clyde = default!;
    private static readonly ProtoId<ShaderPrototype> SourceShader = "SCMItemGlowSource";
    private static readonly ProtoId<ShaderPrototype> GlowShader = "SCMItemGlow";

    [Dependency] private IPrototypeManager _prototypes = default!;
    private readonly ObjectEffectSources _sources;
    private readonly ShaderInstance _source;
    private readonly ShaderInstance _glow;
    private readonly Action _fill;
    private readonly ShaderInstance _mask;
    private IRenderHandle? _handle;
    private IRenderTexture? _atlas;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public ItemGlowOverlay(ObjectEffectSources sources)
    {
        IoCManager.InjectDependencies(this);
        _sources = sources;
        _source = _prototypes.Index(SourceShader).Instance();
        _glow = _prototypes.Index(GlowShader).Instance();
        _mask = _prototypes.Index(SpriteSystem.UnshadedId).Instance();
        _fill = FillAtlas;
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.BelowMobs;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
        => _sources.Prepare(args) && _sources.Emitters.Count != 0;

    // SCM-start
    private void PackPage()
    {
        var x = 0;
        var y = 0;
        var rowHeight = 0;
        for (_end = _start; _end < _sources.Emitters.Count && _end - _start < PageSize; _end++)
        {
            var texture = _sources.Emitters[_end].Texture;
            var width = Math.Min(MaxFrame, texture.Width);
            var height = Math.Min(MaxFrame, texture.Height);
            if (x + width + 2 * Border > Columns * Cell)
            {
                x = 0;
                y += rowHeight;
                rowHeight = 0;
            }
            if (y + height + 2 * Border > Rows * Cell)
                break;

            _regions[_end - _start] = UIBox2.FromDimensions(new Vector2(x + Border, y + Border), new Vector2(width, height));
            x += width + 2 * Border;
            rowHeight = Math.Max(rowHeight, height + 2 * Border);
        }
    }

    internal static Vector2 GlowPadding(Texture texture)
        => Vector2.Max(Vector2.One, (Vector2) texture.Size / MaxFrame) * Border;
    // SCM-end

    private void FillAtlas()
    {
        var handle = _handle!;
        var screen = handle.DrawingHandleScreen;
        screen.SetTransform(Matrix3x2.Identity);
        // SCM-start
        screen.UseShader(_source);
        for (var i = _start; i < _end; i++)
            screen.DrawTextureRect(_sources.Emitters[i].Texture, _regions[i - _start]);
        // SCM-end

        if (_sources.Masks.Count > 0)
            MaskCoveredPixels(handle, screen);
        screen.UseShader(null);
    }

    // SCM-start
    private void MaskCoveredPixels(IRenderHandle handle, DrawingHandleScreen screen)
    {
        // The normal blend attenuates RGB and accumulates foreground opacity in A.
        // Include the guard band so the blurred halo also stops at the foreground.
        screen.UseShader(_mask);
        var current = -1;
        var worldToCell = Matrix3x2.Identity;
        var toLocal = Matrix3x2.CreateScale(1f / EyeManager.PixelsPerMeter, -1f / EyeManager.PixelsPerMeter);
        try
        {
            foreach (var (index, texture, transform, alpha) in _sources.Masks)
            {
                if (index < _start || index >= _end)
                    continue;

                if (index != current)
                {
                    var light = _sources.Emitters[index];
                    if (!Matrix3x2.Invert(light.Transform, out var inverse))
                        continue;

                    var region = _regions[index - _start];
                    handle.SetScissor(new UIBox2i((int) region.Left - Border, (int) region.Top - Border,
                        (int) region.Right + Border, (int) region.Bottom + Border));
                    var scale = region.Size / (Vector2) light.Texture.Size * EyeManager.PixelsPerMeter;
                    worldToCell = inverse * Matrix3x2.CreateScale(scale.X, -scale.Y) * Matrix3x2.CreateTranslation(region.Center);
                    current = index;
                }

                screen.SetTransform(toLocal * transform * worldToCell);
                screen.DrawTexture(texture, (Vector2) texture.Size * -0.5f, Color.Black.WithAlpha(alpha));
            }
        }
        finally
        {
            handle.SetScissor(null);
            screen.SetTransform(Matrix3x2.Identity);
        }
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        _atlas ??= _clyde.CreateRenderTarget(new Vector2i(Columns * Cell, Rows * Cell),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
            new TextureSampleParameters { Filter = true }, "scm-item-glow");

        var world = args.WorldHandle;
        for (_start = 0; _start < _sources.Emitters.Count; _start = _end)
        {
            PackPage();
            _handle = args.RenderHandle;
            try
            {
                // Color.Transparent is white in Robust. Both emission and coverage must start at zero.
                _handle.RenderInRenderTarget(_atlas, _fill, new Color(0f, 0f, 0f, 0f));
            }
            finally
            {
                _handle = null;
            }

            DrawGlow(world, _atlas.Texture);
            world.UseShader(null);
            world.SetTransform(Matrix3x2.Identity);
        }
    }

    private void DrawGlow(DrawingHandleWorld world, Texture atlas)
    {
        world.UseShader(_glow);
        var padding = new Vector2(Border);
        for (var i = _start; i < _end; i++)
        {
            var (texture, transform, tint) = _sources.Emitters[i];
            var region = _regions[i - _start];
            var outer = new UIBox2(region.TopLeft - padding, region.BottomRight + padding);
            var size = ((Vector2) texture.Size + 2f * GlowPadding(texture)) / EyeManager.PixelsPerMeter;
            world.SetTransform(transform);
            world.DrawTextureRectRegion(atlas, Box2.CenteredAround(Vector2.Zero, size), tint, outer);
        }
    }
    // SCM-end

    protected override void DisposeBehavior()
    {
        _atlas?.Dispose();
        base.DisposeBehavior();
    }
}
