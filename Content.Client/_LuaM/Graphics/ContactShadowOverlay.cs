/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client._LuaM.Graphics;

internal sealed partial class ContactShadowOverlay : Overlay
{
    private static readonly ProtoId<ShaderPrototype> ShadowShader = "LuaMContactShadow";

    [Dependency] private IPrototypeManager _prototypes = default!;
    private readonly ObjectEffectSources _sources;
    private readonly ShaderInstance _shader;
    private readonly ShaderInstance _vehicleShader;

    public override OverlaySpace Space => OverlaySpace.WorldSpaceEntities;

    public ContactShadowOverlay(ObjectEffectSources sources)
    {
        IoCManager.InjectDependencies(this);
        _sources = sources;
        var prototype = _prototypes.Index(ShadowShader);
        _shader = prototype.InstanceUnique();
        _shader.SetParameter("vehicle", false);
        _vehicleShader = prototype.InstanceUnique();
        _vehicleShader.SetParameter("vehicle", true);
        ZIndex = (int) Content.Shared.DrawDepth.DrawDepth.Puddles;
    }

    protected override bool BeforeDraw(in OverlayDrawArgs args)
        => _sources.Prepare(args) && (_sources.Contacts.Count != 0 || _sources.VehicleContacts.Count != 0);

    protected override void Draw(in OverlayDrawArgs args)
    {
        var world = args.WorldHandle;
        DrawContacts(world, _shader, _sources.Contacts);
        DrawContacts(world, _vehicleShader, _sources.VehicleContacts);
        world.SetTransform(Matrix3x2.Identity);
        world.UseShader(null);
    }

    private static void DrawContacts(DrawingHandleWorld world, ShaderInstance shader,
        List<(Box2 Quad, float Alpha, Matrix3x2 ToWorld)> contacts)
    {
        if (contacts.Count == 0)
            return;

        world.UseShader(shader);
        foreach (var (quad, alpha, toWorld) in contacts)
        {
            world.SetTransform(toWorld);
            world.DrawTextureRect(Texture.White, quad, Color.White.WithAlpha(alpha));
        }
    }

    protected override void DisposeBehavior()
    {
        _shader.Dispose();
        _vehicleShader.Dispose();
        base.DisposeBehavior();
    }
}
