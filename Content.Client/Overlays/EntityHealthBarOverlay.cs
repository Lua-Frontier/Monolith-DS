using System.Numerics;
using Content.Client.StatusIcon;
using Content.Client.UserInterface.Systems;
using Content.Shared.Damage;
using Content.Shared.FixedPoint;
using Content.Shared.Mobs;
using Content.Shared.Mobs.Components;
using Content.Shared.Mobs.Systems;
using Content.Shared.StatusIcon;
using Content.Shared.StatusIcon.Components;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Shared.Enums;
using Robust.Shared.Prototypes;

namespace Content.Client.Overlays;

/// <summary>
/// Overlay that shows a health bar on mobs.
/// </summary>
public sealed class EntityHealthBarOverlay : Overlay
{
    private readonly IEntityManager _entManager;
    private readonly IPrototypeManager _prototype;

    private readonly SharedTransformSystem _transform;
    private readonly SpriteSystem _sprite;
    private readonly MobStateSystem _mobStateSystem;
    private readonly MobThresholdSystem _mobThresholdSystem;
    private readonly StatusIconSystem _statusIconSystem;
    private readonly ProgressColorSystem _progressColor;


    public override OverlaySpace Space => OverlaySpace.WorldSpaceBelowFOV;
    public HashSet<string> DamageContainers = new();
    public ProtoId<HealthIconPrototype>? StatusIcon;

    public EntityHealthBarOverlay(IEntityManager entManager, IPrototypeManager prototype)
    {
        _entManager = entManager;
        _prototype = prototype;
        _transform = _entManager.System<SharedTransformSystem>();
        _sprite = _entManager.System<SpriteSystem>();
        _mobStateSystem = _entManager.System<MobStateSystem>();
        _mobThresholdSystem = _entManager.System<MobThresholdSystem>();
        _statusIconSystem = _entManager.System<StatusIconSystem>();
        _progressColor = _entManager.System<ProgressColorSystem>();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var showJobs = _entManager.System<ShowJobIconsSystem>().ShowsJobIcons; // LuaM
        var rotation = args.Viewport.Eye?.Rotation ?? Angle.Zero;
        var xformQuery = _entManager.GetEntityQuery<TransformComponent>();

        const float scale = 1f;
        var scaleMatrix = Matrix3Helpers.CreateScale(new Vector2(scale, scale));
        var rotationMatrix = Matrix3Helpers.CreateRotation(-rotation);
        _prototype.TryIndex(StatusIcon, out var statusIcon);

        var query = _entManager.AllEntityQueryEnumerator<MobThresholdsComponent, MobStateComponent, DamageableComponent, SpriteComponent>();
        while (query.MoveNext(out var uid,
            out var mobThresholdsComponent,
            out var mobStateComponent,
            out var damageableComponent,
            out var spriteComponent))
        {
            if (statusIcon != null && !_statusIconSystem.IsVisible((uid, _entManager.GetComponent<MetaDataComponent>(uid)), statusIcon))
                continue;

            // We want the stealth user to still be able to see his health bar himself
            if (!xformQuery.TryGetComponent(uid, out var xform) ||
                xform.MapID != args.MapId)
                continue;

            if (damageableComponent.DamageContainerID == null || !DamageContainers.Contains(damageableComponent.DamageContainerID))
                continue;

            // we use the status icon component bounds if specified otherwise use sprite
            var statusIcons = _entManager.GetComponentOrNull<StatusIconComponent>(uid); // LuaM
            var bounds = statusIcons?.Bounds ?? _sprite.GetLocalBounds((uid, spriteComponent));
            var worldPos = _transform.GetWorldPosition(xform, xformQuery);

            if (!bounds.Translated(worldPos).Intersects(args.WorldAABB))
                continue;

            // we are all progressing towards death every day
            if (CalcProgress(uid, mobStateComponent, damageableComponent, mobThresholdsComponent) is not { } deathProgress)
                continue;

            var worldPosition = _transform.GetWorldPosition(xform);
            var worldMatrix = Matrix3Helpers.CreateTranslation(worldPosition);

            var scaledWorld = Matrix3x2.Multiply(scaleMatrix, worldMatrix);
            var matty = Matrix3x2.Multiply(rotationMatrix, scaledWorld);

            handle.SetTransform(matty);

            var yOffset = bounds.Height * EyeManager.PixelsPerMeter / 2 - 3f;

            // LuaM-start
            var xOffset = 0f;
            if (showJobs && statusIcons != null)
            {
                // Match StatusIconOverlay's right edge and leave a pixel before the 8px job icon.
                var right = (bounds.Width + spriteComponent.Offset.X) * EyeManager.PixelsPerMeter / 2f;
                xOffset = MathF.Min(0f, MathF.Floor(right) - 8 - 1 - (BarWidth / 2 + 1));
            }

            DrawHealthBar(handle, xOffset, yOffset, deathProgress.ratio, deathProgress.inCrit,
                _mobStateSystem.IsDead(uid, mobStateComponent));
            // LuaM-end
        }

        handle.SetTransform(Matrix3x2.Identity);
    }

    // LuaM-start
    private static readonly Color MedicalFrame = Color.FromHex("#080E18");
    private static readonly Color MedicalTrack = Color.FromHex("#465368");
    private static readonly Color CriticalFill = Color.FromHex("#FF385D");
    private static readonly Color LowHealth = Color.FromHex("#FF6043");
    private static readonly Color HalfHealth = Color.FromHex("#FFD579");
    private static readonly Color FullHealth = Color.FromHex("#85F6DC");

    private const int BarWidth = 22;

    private void DrawHealthBar(DrawingHandleWorld handle, float xOffset, float y, float ratio, bool critical, bool dead)
    {
        const int width = BarWidth;
        const int left = -width / 2;
        void Rect(int x, int bottom, int w, int h, Color color)
        {
            const float pixel = 1f / EyeManager.PixelsPerMeter;
            handle.DrawRect(new Box2((xOffset + x) * pixel, (y + bottom) * pixel,
                (xOffset + x + w) * pixel, (y + bottom + h) * pixel), color);
        }

        Rect(left - 1, -1, width + 2, 4, MedicalFrame);
        Rect(left, 0, width, 2, MedicalTrack);

        if (dead)
            return;

        ratio = Math.Clamp(ratio, 0f, 1f);
        var fill = GetProgressColor(ratio, critical);
        var length = Math.Max(1, (int) MathF.Round(width * ratio));
        Rect(left, 0, length, 2, fill);

        if (critical)
        {
            Rect(-3, 5, 5, 1, CriticalFill);
            Rect(-2, 4, 3, 1, CriticalFill);
            Rect(-1, 3, 1, 1, CriticalFill);
        }
    }
    // LuaM-end

    /// <summary>
    /// Returns a ratio between 0 and 1, and whether the entity is in crit.
    /// </summary>
    private (float ratio, bool inCrit)? CalcProgress(EntityUid uid, MobStateComponent component, DamageableComponent dmg, MobThresholdsComponent thresholds)
    {
        if (_mobStateSystem.IsAlive(uid, component))
        {
            if (dmg.HealthBarThreshold != null && dmg.TotalDamage < dmg.HealthBarThreshold)
                return null;

            if (!_mobThresholdSystem.TryGetThresholdForState(uid, MobState.Critical, out var threshold, thresholds) &&
                !_mobThresholdSystem.TryGetThresholdForState(uid, MobState.Dead, out threshold, thresholds))
                return (1, false);

            var ratio = 1 - ((FixedPoint2) (dmg.TotalDamage / threshold)).Float();
            return (ratio, false);
        }

        if (_mobStateSystem.IsCritical(uid, component))
        {
            if (!_mobThresholdSystem.TryGetThresholdForState(uid, MobState.Critical, out var critThreshold, thresholds) ||
                !_mobThresholdSystem.TryGetThresholdForState(uid, MobState.Dead, out var deadThreshold, thresholds))
            {
                return (1, true);
            }

            var ratio = 1 - ((dmg.TotalDamage - critThreshold) / (deadThreshold - critThreshold)).Value.Float();

            return (ratio, true);
        }

        return (0, true);
    }

    // LuaM-start
    public Color GetProgressColor(float progress, bool crit)
    {
        if (_progressColor.ColorBlindFriendly)
            return _progressColor.GetProgressColor(crit ? 0f : progress);

        if (crit)
            return CriticalFill;

        return progress < 0.5f
            ? Color.InterpolateBetween(LowHealth, HalfHealth, progress * 2)
            : Color.InterpolateBetween(HalfHealth, FullHealth, progress * 2 - 1);
    }
    // LuaM-end
}
