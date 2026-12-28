using System.Numerics;
using System.Text;
using Robust.Client.Graphics;
using Robust.Client.UserInterface.RichText;
using Robust.Shared.Utility;

namespace Content.Client._SCM.UserInterface.RichText;

public sealed class CutTag : PaperFormattingTag
{
    public override string Name => "cut";
}

public sealed class UnderlineTag : PaperFormattingTag
{
    public override string Name => "uline";
}

public sealed class ShiftTag : PaperFormattingTag
{
    public override string Name => "shift";
}

public sealed class ConfusionTag : PaperFormattingTag
{
    public override string Name => "conf";
}

public sealed class CyrillicConfusionTag : PaperFormattingTag
{
    public override string Name => "\u0441onf";
}

public sealed partial class SmallTag : PaperFormattingTag
{
    [Dependency] private MarkupTagManager _tags = default!;

    // Only the clamped size reaches the engine's font handler, never user-supplied font attributes.
    private static readonly MarkupNode[] Sizes = CreateSizes();

    public override string Name => "small";

    private static MarkupNode[] CreateSizes()
    {
        var sizes = new MarkupNode[6];
        for (var i = 0; i < sizes.Length; i++)
        {
            sizes[i] = new MarkupNode("font", null, new()
            {
                ["size"] = new MarkupParameter(FontTag.DefaultSize - i - 1),
            });
        }
        return sizes;
    }

    public override void PushDrawContext(MarkupNode node, MarkupDrawingContext context)
    {
        if (!context.Font.TryPeek(out var current))
            return;

        var reduction = (int) Math.Clamp(node.Value.LongValue ?? 1, 1, Sizes.Length);
        _tags.GetMarkupTagHandler("font")!.PushDrawContext(Sizes[reduction - 1], context);

        // Nested bold, italic and mono read their size directly from the engine font.
        if (current is PaperFont effects)
        {
            var resized = context.Font.Pop();
            context.Font.Push(new PaperFont(effects, this, reduction, resized));
        }
    }
}

public abstract class PaperFormattingTag : IMarkupTagHandler
{
    public abstract string Name { get; }

    public virtual void PushDrawContext(MarkupNode node, MarkupDrawingContext context)
    {
        if (context.Font.TryPeek(out var current))
            context.Font.Push(new PaperFont(current, this, node.Value.LongValue ?? 1));
    }

    public void PopDrawContext(MarkupNode node, MarkupDrawingContext context)
    {
        if (context.Font.Count > 1 && (this is SmallTag || context.Font.Peek() is PaperFont))
            context.Font.Pop();
    }
}

internal sealed class PaperFont : Font
{
    private readonly Font _face;
    private readonly bool _strike;
    private readonly bool _underline;
    private readonly bool _tight;
    private readonly int _strength;
    private readonly Positions? _positions;

    // Each pass walks the same run independently, including its nested paper tags.
    private sealed class Positions
    {
        public int Measure;
        public int Outline;
        public int Fill;
    }

    public PaperFont(Font current, PaperFormattingTag tag, long value, Font? face = null)
    {
        var parent = current as PaperFont;
        _face = face ?? parent?._face ?? current;
        _strike = tag is CutTag || parent?._strike == true;
        _underline = tag is UnderlineTag || parent?._underline == true;
        _tight = tag is ShiftTag || parent?._tight == true;
        _strength = tag is ConfusionTag or CyrillicConfusionTag
            ? (int) Math.Clamp(value, 1, 10)
            : parent?._strength ?? 0;
        if (_strength > 0)
            _positions = parent?._positions ?? new Positions();
    }

    public override int GetAscent(float scale) => _face.GetAscent(scale);
    public override int GetDescent(float scale) => _face.GetDescent(scale);
    public override int GetHeight(float scale) => _face.GetHeight(scale);
    public override int GetLineHeight(float scale) => _tight ? GetAscent(scale) : _face.GetLineHeight(scale);

    public override CharMetrics? GetCharMetrics(Rune rune, float scale, bool fallback = true)
    {
        var metrics = _face.GetCharMetrics(rune, scale, fallback);
        if (_positions == null || rune.Value is '\r' or '\n')
            return metrics;

        var index = _positions.Measure++;
        if (metrics is not { Advance: > 0 } glyph)
            return metrics;

        var ink = new Handwriting(rune, index, _strength);
        return new CharMetrics(
            (int) MathF.Round(glyph.BearingX * ink.Width),
            (int) MathF.Round(glyph.BearingY * ink.Height),
            ink.Advance(glyph.Advance, scale),
            (int) MathF.Round(glyph.Width * ink.Width),
            (int) MathF.Round(glyph.Height * ink.Height));
    }

    public override float DrawCharOutline(DrawingHandleBase handle, Rune rune, Vector2 baseline, float scale,
        TextOutline outline, bool fallback = true)
    {
        return DrawGlyph(handle, rune, baseline, scale, outline.Color, outline, fallback);
    }

    public override float DrawChar(DrawingHandleBase handle, Rune rune, Vector2 baseline, float scale,
        Color color, bool fallback = true)
    {
        var advance = DrawGlyph(handle, rune, baseline, scale, color, null, fallback);
        if (advance <= 0)
            return advance;

        if (_strike)
            LineAt(baseline.Y - 0.35f * GetAscent(scale));
        if (_underline)
            LineAt(baseline.Y + MathF.Max(1f, 0.5f * GetDescent(scale)));

        return advance;

        void LineAt(float y)
        {
            var start = new Vector2(baseline.X, MathF.Round(y));
            handle.DrawLine(start, start + new Vector2(advance, 0), color);
        }
    }

    private float DrawGlyph(DrawingHandleBase handle, Rune rune, Vector2 baseline, float scale,
        Color color, TextOutline? outline, bool fallback)
    {
        if (_positions == null || rune.Value is '\r' or '\n')
            return Render(baseline);

        var index = outline.HasValue ? _positions.Outline++ : _positions.Fill++;
        var ink = new Handwriting(rune, index, _strength);
        var pivot = baseline + ink.Offset(scale);
        var previous = handle.GetTransform();
        try
        {
            handle.SetTransform(Matrix3x2.CreateScale(ink.Width, ink.Height, pivot)
                * Matrix3x2.CreateRotation(ink.Angle, pivot) * previous);
            var advance = Render(pivot);
            return advance > 0 ? ink.Advance(advance, scale) : advance;
        }
        finally
        {
            handle.SetTransform(previous);
        }

        float Render(Vector2 position) => outline is { } stroke
            ? _face.DrawCharOutline(handle, rune, position, scale, stroke, fallback)
            : _face.DrawChar(handle, rune, position, scale, color, fallback);
    }

    // A glyph's shape depends only on the Unicode scalar, position in the run and pen strength.
    private readonly struct Handwriting
    {
        private const uint Step = 0x9E3779B9;
        private readonly uint _seed;
        private readonly int _index;
        private readonly int _strength;

        public readonly float Width;
        public readonly float Height;
        public float Angle => Sample(0x27D4EB2F, 2 * _strength) * MathF.PI / 1800f;

        public Handwriting(Rune rune, int index, int strength)
        {
            _index = index;
            _strength = strength;
            _seed = Mix(unchecked((uint) rune.Value * 0x85EBCA6B ^ (uint) (index + 1) * Step));
            Width = (1000 + Sample(0x1B56C4E9, 4 * strength)) / 1000f;
            Height = (1000 + Sample(0xC2B2AE35, 5 * strength)) / 1000f;
        }

        public int Advance(float original, float scale)
        {
            var spacing = Sample(0xB5297A4D, _strength / 4) - (_strength + 1) / 6;
            return Math.Max(1, (int) MathF.Round(original * Width) + (int) MathF.Round(spacing * scale));
        }

        public Vector2 Offset(float scale)
        {
            var jitter = _strength / 5;
            var limit = (_strength + 1) / 2;
            var x = Sample(0x68E31DA4, jitter);
            var y = Math.Clamp(Drift() + Signed(_seed, jitter), -limit, limit);
            return new Vector2(MathF.Round(x * scale), MathF.Round(y * scale));
        }

        private int Drift()
        {
            // Interpolate the baseline between anchors three glyphs apart.
            var amplitude = (_strength + 2) / 3;
            var anchor = unchecked((uint) (_index / 3) * Step + 0xA511E9B3);
            var left = Signed(Mix(anchor), amplitude);
            var right = Signed(Mix(unchecked(anchor + Step)), amplitude);
            var t = _index % 3;
            return ((3 - t) * left + t * right) / 3;
        }

        private int Sample(uint channel, int amplitude) => Signed(Mix(unchecked(_seed + channel)), amplitude);

        private static int Signed(uint sample, int amplitude) => (int) (sample % (uint) (2 * amplitude + 1)) - amplitude;

        private static uint Mix(uint value)
        {
            value = unchecked((value ^ (value >> 16)) * 0x7FEB352D);
            value = unchecked((value ^ (value >> 15)) * 0x846CA68B);
            return value ^ (value >> 16);
        }
    }
}
