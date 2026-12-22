/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Graphics;

internal sealed partial class ItemGlowOverlay : Overlay
{
    // Keep 32px RSI frames at native resolution, with a black border for the glow kernel.
    private const int Columns = 16;
    private const int Rows = 8;
    private const int Inner = 32;
    private const int Border = 4;
    private const int Cell = Inner + 2 * Border;
    public const int Capacity = Columns * Rows;

    [Dependency] private IClyde _clyde = default!;
    private static readonly ProtoId<ShaderPrototype> SourceShader = "LuaMItemGlowSource";
    private static readonly ProtoId<ShaderPrototype> GlowShader = "LuaMItemGlow";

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

    private static UIBox2 Region(int index, Texture texture)
    {
        var start = new Vector2(index % Columns * Cell + Border, index / Columns * Cell + Border);
        var size = new Vector2(Math.Min(Inner, texture.Width), Math.Min(Inner, texture.Height));
        return UIBox2.FromDimensions(start, size);
    }

    // LuaM-start
    internal static Vector2 GlowPadding(Texture texture)
        => Vector2.Max(Vector2.One, (Vector2) texture.Size / Inner) * Border;
    // LuaM-end

    private void FillAtlas()
    {
        var handle = _handle!;
        var screen = handle.DrawingHandleScreen;
        screen.SetTransform(Matrix3x2.Identity);
        screen.UseShader(_source);
        for (var i = 0; i < _sources.Emitters.Count; i++)
        {
            var texture = _sources.Emitters[i].Texture;
            screen.DrawTextureRect(texture, Region(i, texture));
        }

        if (_sources.Masks.Count > 0)
            MaskCoveredPixels(handle, screen);
        screen.UseShader(null);
    }

    // LuaM-start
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
                if (index != current)
                {
                    var light = _sources.Emitters[index];
                    if (!Matrix3x2.Invert(light.Transform, out var inverse))
                        continue;

                    var region = Region(index, light.Texture);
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
            new TextureSampleParameters { Filter = true }, "luam-item-glow");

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

        var world = args.WorldHandle;
        world.UseShader(_glow);
        var padding = new Vector2(Border);
        for (var i = 0; i < _sources.Emitters.Count; i++)
        {
            var (texture, transform, tint) = _sources.Emitters[i];
            var region = Region(i, texture);
            var outer = new UIBox2(region.TopLeft - padding, region.BottomRight + padding);
            var size = ((Vector2) texture.Size + 2f * GlowPadding(texture)) / EyeManager.PixelsPerMeter;
            world.SetTransform(transform);
            world.DrawTextureRectRegion(_atlas.Texture, Box2.CenteredAround(Vector2.Zero, size), tint, outer);
        }

        world.UseShader(null);
        world.SetTransform(Matrix3x2.Identity);
    }
    // LuaM-end

    protected override void DisposeBehavior()
    {
        _atlas?.Dispose();
        base.DisposeBehavior();
    }
}
