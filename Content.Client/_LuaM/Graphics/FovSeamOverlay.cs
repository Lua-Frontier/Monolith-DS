/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Map.Components;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Graphics;

public sealed partial class FovSeamOverlay : Overlay
{
    [Dependency] private IEntityManager _entities = default!;
    [Dependency] private ILightManager _lights = default!;
    [Dependency] private IConfigurationManager _config = default!;
    [Dependency] private IPrototypeManager _prototypes = default!;

    private static readonly ProtoId<ShaderPrototype> ShaderId = "LuaMFovSeam";

    private readonly ShaderInstance _shader;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;

    public FovSeamOverlay()
    {
        IoCManager.InjectDependencies(this);
        _shader = _prototypes.Index(ShaderId).InstanceUnique();
        ZIndex = int.MaxValue;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args) =>
        _lights.Enabled && _lights.DrawHardFov && args.Viewport.Eye is { DrawFov: true, DrawLight: true }
        && _entities.TryGetComponent<MapComponent>(args.MapUid, out var map) && map.LightingEnabled;

    protected override void Draw(in OverlayDrawArgs args)
    {
        // Match Clyde.FovSetTransformAndBlit, including zoom, eye offset and viewport rotation.
        var vp = args.Viewport;
        var half = vp.Size / 2f;
        var center = vp.LocalToWorld(half).Position;
        var dx = vp.LocalToWorld(half + new Vector2(half.X, 0)).Position - center;
        var dy = vp.LocalToWorld(half - new Vector2(0, half.Y)).Position - center;
        var offset = center - vp.Eye!.Position.Position;
        _shader.SetParameter("clipToDiff", new Matrix3x2(dx.X, dx.Y, dy.X, dy.Y, offset.X, offset.Y));
        _shader.SetParameter("angularStep", 1f / vp.FovRenderTarget.Size.X);
        if (!Color.TryParse(_config.GetCVar(CVars.RenderFOVColor), out var color))
            color = Color.Black;
        _shader.SetParameter("occludeColor", new Vector4(color.R, color.G, color.B, 1));
        var handle = args.WorldHandle;
        handle.UseShader(_shader);
        handle.DrawTextureRect(vp.FovRenderTarget.Texture, new Box2(0, 0, 1, 1));
        handle.UseShader(null);
    }

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        base.DisposeBehavior();
    }
}
