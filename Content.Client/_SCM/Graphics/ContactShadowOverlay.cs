/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Client.GameObjects; // SCM
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Graphics; // SCM
using Robust.Shared.Prototypes;

namespace Content.Client._SCM.Graphics;

internal sealed partial class ContactShadowOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> ShadowShader = "SCMContactShadow";
    private static readonly ProtoId<ShaderPrototype> SilhouetteShader = "SCMShadowSilhouette"; // SCM

    [Dependency] private IPrototypeManager _prototypes = default!;
    private readonly ObjectEffectSources _sources;
    private readonly ShaderInstance _shader;
    // SCM-start
    private const int Cell = 64;
    private const int Columns = 16;
    private const int Rows = 12;
    private const int Capacity = Columns * Rows;
    private const int Border = 4;
    [Dependency] private IClyde _clyde = default!;
    private readonly ShaderInstance _silhouette;
    private readonly ShaderInstance _unshaded;
    private readonly Action _fill;
    private readonly (UIBox2 Region, Box2 Quad)[] _cells = new (UIBox2, Box2)[Capacity];
    private IRenderTexture? _atlas;
    private DrawingHandleScreen? _screen;
    private int _page;
    // SCM-end

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public ContactShadowOverlay(ObjectEffectSources sources)
    {
        IoCManager.InjectDependencies(this);
        _sources = sources;
        // SCM-start
        _shader = _prototypes.Index(ShadowShader).Instance();
        _unshaded = _prototypes.Index(SpriteSystem.UnshadedId).Instance();
        _silhouette = _prototypes.Index(SilhouetteShader).InstanceUnique();
        _silhouette.SetParameter("fadeStrength", 0f);
        _silhouette.SetParameter("blurPixels", 1.25f);
        _fill = FillAtlas;
        // SCM-end
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.Puddles;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
        => _sources.Prepare(args) && (_sources.Contacts.Count != 0 || _sources.Silhouettes.Count != 0); // SCM

    protected override void Draw(in OverlayDrawArgs args)
    {
        var world = args.WorldHandle;
        // SCM-start
        if (_sources.Silhouettes.Count > 0)
            DrawSilhouettes(args);
        world.UseShader(_shader);
        foreach (var (quad, alpha, toWorld) in _sources.Contacts)
        {
            world.SetTransform(toWorld);
            world.DrawTextureRect(Texture.White, quad, Color.White.WithAlpha(alpha));
        }
        // SCM-end
        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    // SCM-start
    private void DrawSilhouettes(in OverlayDrawArgs args)
    {
        _atlas ??= _clyde.CreateRenderTarget(new Vector2i(Columns * Cell, Rows * Cell),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8),
            new TextureSampleParameters { Filter = true }, "scm-contact-shadows");

        var world = args.WorldHandle;
        var shapes = _sources.Silhouettes;
        for (_page = 0; _page < shapes.Count; _page += Capacity)
        {
            _screen = args.RenderHandle.DrawingHandleScreen;
            try
            {
                args.RenderHandle.RenderInRenderTarget(_atlas, _fill, new Color(0f, 0f, 0f, 0f));
            }
            finally
            {
                _screen = null;
            }

            world.UseShader(_silhouette);
            for (var i = 0; i < Math.Min(Capacity, shapes.Count - _page); i++)
            {
                var shape = shapes[_page + i];
                world.SetTransform(shape.ToWorld);
                world.DrawTextureRectRegion(_atlas.Texture, _cells[i].Quad, Color.White.WithAlpha(shape.Alpha), _cells[i].Region);
            }
            world.UseShader(null);
            world.SetTransform(Matrix3x2.Identity);
        }
    }

    private void FillAtlas()
    {
        var screen = _screen!;
        var shapes = _sources.Silhouettes;
        var toMeters = Matrix3x2.CreateScale(1f / EyeManager.PixelsPerMeter, -1f / EyeManager.PixelsPerMeter);
        screen.UseShader(_unshaded);
        for (var i = 0; i < Math.Min(Capacity, shapes.Count - _page); i++)
        {
            var shape = shapes[_page + i];
            var bounds = shape.Bounds;
            // Fit all layers inside the guard band. Keep small sprites at their native resolution.
            var scale = MathF.Min(EyeManager.PixelsPerMeter, (Cell - 2 * Border) / MathF.Max(bounds.Width, bounds.Height));
            var center = new Vector2(i % Columns * Cell + Cell / 2, i / Columns * Cell + Cell / 2);
            var half = bounds.Size * (scale * 0.5f) + new Vector2(Border - 0.5f);
            _cells[i] = (new UIBox2(center - half, center + half), Box2.CenteredAround(bounds.Center, half * (2f / scale)));
            var toCell = Matrix3x2.CreateTranslation(-bounds.Center) * Matrix3x2.CreateScale(scale, -scale) *
                         Matrix3x2.CreateTranslation(center);
            for (var j = shape.Start; j < shape.End; j++)
            {
                var (texture, local, alpha) = _sources.ShadowLayers[j];
                screen.SetTransform(toMeters * local * toCell);
                screen.DrawTexture(texture, (Vector2) texture.Size * -0.5f, Color.White.WithAlpha(alpha));
            }
        }
        screen.SetTransform(Matrix3x2.Identity);
        screen.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _atlas?.Dispose();
        _silhouette.Dispose();
        base.DisposeBehavior();
    }
    // SCM-end
}
