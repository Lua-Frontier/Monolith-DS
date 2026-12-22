/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */
using System.Numerics;
using Robust.Shared.GameStates;
using Robust.Shared.Serialization;

namespace Content.Shared._LuaM.Shuttles;

[NetSerializable, Serializable]
public enum ShuttleCameraView : byte
{
    Helm,
    Front,
    Rear,
    Left,
    Right,
    External,
}

[NetSerializable, Serializable]
public sealed class ShuttleCameraSetMessage(ShuttleCameraView selected) : BoundUserInterfaceMessage
{
    public readonly ShuttleCameraView Selected = selected;
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState]
public sealed partial class ShuttleCameraComponent : Component
{
    public const float MaxZoom = 4f;

    // LuaM-start
    [AutoNetworkedField] public float ZoomLimit = MaxZoom;

    public static float ExternalZoomLimit(Box2 bounds)
        => Math.Clamp(MathF.Ceiling(MathF.Max(bounds.Width, bounds.Height) / 12f), MaxZoom, 8f);
    // LuaM-end
    public override bool SendOnlyToOwner => true;

    [AutoNetworkedField] public EntityUid? Camera;
    [AutoNetworkedField] public ShuttleCameraView View;

    public EntityUid? ReturnTo;
    public EntityUid Vessel;

    public static Vector2 Position(Box2 bounds, ShuttleCameraView mode, float tileSize)
    {
        var offset = tileSize * 0.5f;
        var center = bounds.Center;
        return mode switch
        {
            ShuttleCameraView.Left => new Vector2(bounds.Left - offset, center.Y),
            ShuttleCameraView.Right => new Vector2(bounds.Right + offset, center.Y),
            ShuttleCameraView.Rear => new Vector2(center.X, bounds.Bottom - offset),
            ShuttleCameraView.Front => new Vector2(center.X, bounds.Top + offset),
            _ => center,
        };
    }
}
