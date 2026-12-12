using System.Numerics;
using Content.Client.Viewport;
using Robust.Client.Graphics;
using Robust.Shared.Graphics;
using Robust.Shared.Prototypes;
using Robust.Shared.Timing;

namespace Content.Client._LuaM.Parallax;

/// <summary>
///     Draws procedural parallax layers once into a texture that matches the screen density,
///     so that every next frame costs as much as an ordinary textured layer.
/// </summary>
public sealed partial class ParallaxBakeSystem : EntitySystem
{
    [Dependency] private IClyde _clyde = default!;
    [Dependency] private IEyeManager _eye = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IPrototypeManager _proto = default!;

    private const int MinSize = 256;
    private const int MaxSize = 6144;
    private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(0.3);
    private static readonly TimeSpan KeepTime = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, Baked> _baked = new();
    private readonly List<string> _expired = new();

    private float _density;
    private TimeSpan _densityChanged;

    public override void Shutdown()
    {
        base.Shutdown();

        foreach (var baked in _baked.Values)
        {
            baked.Target.Dispose();
        }

        _baked.Clear();
    }

    public override void FrameUpdate(float frameTime)
    {
        base.FrameUpdate(frameTime);

        var now = _timing.RealTime;
        var density = GetDensity();
        if (!MathHelper.CloseTo(density, _density))
        {
            _density = density;
            _densityChanged = now;
        }

        _expired.Clear();
        foreach (var (id, baked) in _baked)
        {
            if (now - baked.LastUsed > KeepTime)
                _expired.Add(id);
        }

        foreach (var id in _expired)
        {
            _baked[id].Target.Dispose();
            _baked.Remove(id);
        }
    }

    /// <param name="handle">Handle of the overlay that is being drawn right now.</param>
    /// <param name="shader">Shader prototype that paints the tile.</param>
    /// <param name="source">Texture that is handed to the shader.</param>
    /// <param name="tile">Side of the tile in meters.</param>
    public Texture GetTexture(DrawingHandleWorld handle, string shader, Texture source, float tile)
    {
        var now = _timing.RealTime;
        var size = Math.Clamp((int) MathF.Round(tile * _density), MinSize, MaxSize);

        if (_baked.TryGetValue(shader, out var baked))
        {
            baked.LastUsed = now;
            if (baked.Target.Size.X == size || now - _densityChanged < SettleTime)
                return baked.Target.Texture;
        }

        var target = _clyde.CreateRenderTarget(
            new Vector2i(size, size),
            new RenderTargetFormatParameters(RenderTargetColorFormat.Rgba8Srgb),
            new TextureSampleParameters { Filter = true, WrapMode = TextureWrapMode.Repeat },
            "luam-parallax-bake");

        var instance = _proto.Index<ShaderPrototype>(shader).Instance();
        handle.RenderInRenderTarget(target,
            () =>
            {
                handle.SetTransform(Matrix3x2.Identity);
                handle.UseShader(instance);
                handle.DrawTextureRect(source, Box2.FromDimensions(Vector2.Zero, new Vector2(size, size)));
            },
            Color.Black);

        baked?.Target.Dispose();
        _baked[shader] = new Baked(target) { LastUsed = now };
        return target.Texture;
    }

    /// <summary>
    ///     Pixels per meter in the main viewport.
    /// </summary>
    private float GetDensity()
    {
        var scale = _eye.MainViewport is ScalingViewport viewport ? Math.Max(viewport.CurrentRenderScale, 1) : 2;
        return EyeManager.PixelsPerMeter * scale / MathF.Max(_eye.CurrentEye.Zoom.X, 0.01f);
    }

    private sealed class Baked(IRenderTexture target)
    {
        public readonly IRenderTexture Target = target;
        public TimeSpan LastUsed;
    }
}
