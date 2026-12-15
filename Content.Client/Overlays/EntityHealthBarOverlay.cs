using System.Numerics;
using Content.Client.StatusIcon;
using Content.Client.UserInterface.Systems;
using Content.Shared.Damage;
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

// LuaM-start
// Values are persisted in the client configuration.
internal enum MedicalHudStyle
{
    Thread = 0,
    Pulse = 1,
    Capsules = 2,
    Edge = 3,
    Hearts = 4,
    Reticle = 5,
}
// LuaM-end

/// <summary>
/// Overlay that shows a health bar on mobs.
/// </summary>
public sealed class EntityHealthBarOverlay : Overlay
{
    private readonly IEntityManager _entManager;
    private readonly IPrototypeManager _prototype;

    private readonly SharedTransformSystem _transform;
    private readonly SpriteSystem _sprite;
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
        _mobThresholdSystem = _entManager.System<MobThresholdSystem>();
        _statusIconSystem = _entManager.System<StatusIconSystem>();
        _progressColor = _entManager.System<ProgressColorSystem>();
    }

    protected override void Draw(in OverlayDrawArgs args)
    {
        var handle = args.WorldHandle;
        var rotation = args.Viewport.Eye?.Rotation ?? Angle.Zero;
        var xformQuery = _entManager.GetEntityQuery<TransformComponent>();

        var rotationMatrix = Matrix3Helpers.CreateRotation(-rotation);
        _prototype.TryIndex(StatusIcon, out var statusIcon);

        var query = _entManager.AllEntityQueryEnumerator<MobThresholdsComponent, MobStateComponent, DamageableComponent, SpriteComponent>();
        while (query.MoveNext(out var uid,
            out var mobThresholdsComponent,
            out var mobStateComponent,
            out var damageableComponent,
            out var spriteComponent))
        {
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

            // LuaM-start: cull off-screen targets before resolving status visibility.
            if (!MeetsThreshold(mobStateComponent, damageableComponent))
                continue;

            if (statusIcon != null && !_statusIconSystem.IsVisible((uid, _entManager.GetComponent<MetaDataComponent>(uid)), statusIcon))
                continue;

            var state = mobStateComponent.CurrentState;
            var ratio = CalcProgress(uid, state, damageableComponent, mobThresholdsComponent);
            handle.SetTransform(rotationMatrix * Matrix3x2.CreateTranslation(worldPos));
            var center = BarCenterY(statusIcons?.Bounds, bounds);
            DrawHealthBar(handle, center - 1f, ratio, state == MobState.Critical, state == MobState.Dead);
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
    internal MedicalHudStyle Style { get; set; }
    internal int JobIconLeft => Style switch
    {
        MedicalHudStyle.Pulse or MedicalHudStyle.Reticle => 14,
        MedicalHudStyle.Edge or MedicalHudStyle.Capsules => 12,
        _ => BarWidth / 2 + 2,
    };

    private static readonly Color PulseColor = Color.FromHex("#59CAFF");
    private static readonly Color CapsuleColor = Color.FromHex("#B1EE78");
    private static readonly Color EdgeColor = Color.FromHex("#E6FBFF");
    private static readonly Color HeartColor = Color.FromHex("#FF719C");
    private static readonly Color ReticleColor = Color.FromHex("#74E2FC");

    // Keep the bar and job icon at the same height for all player sizes.
    internal static float BarCenterY(Box2? fixedBounds, Box2 bounds)
        => fixedBounds != null ? 20f : bounds.Height * EyeManager.PixelsPerMeter / 2 - 2f;

    private int BarTop => Style switch
    {
        MedicalHudStyle.Pulse or MedicalHudStyle.Reticle => 5,
        MedicalHudStyle.Hearts => 4,
        _ => 3,
    };

    internal bool ShowsBar(EntityUid uid, MetaDataComponent meta) => ShowsBar(uid, meta, out _);

    internal bool ShowsBar(EntityUid uid, MetaDataComponent meta, out int heightAboveCenter)
    {
        heightAboveCenter = 0;
        if (!_entManager.TryGetComponent<DamageableComponent>(uid, out var damage) ||
            damage.DamageContainerID == null || !DamageContainers.Contains(damage.DamageContainerID) ||
            !_entManager.TryGetComponent<MobStateComponent>(uid, out var state) ||
            !_entManager.HasComponent<MobThresholdsComponent>(uid) || !MeetsThreshold(state, damage))
            return false;

        // Drawing starts one pixel below center. The critical marker adds three rows.
        heightAboveCenter = BarTop - 1 + (state.CurrentState == MobState.Critical ? 3 : 0);
        return !_prototype.TryIndex(StatusIcon, out var icon) || _statusIconSystem.IsVisible((uid, meta), icon);
    }

    private static bool MeetsThreshold(MobStateComponent state, DamageableComponent damage)
    {
        return state.CurrentState != MobState.Alive || damage.HealthBarThreshold is not { } threshold ||
               damage.TotalDamage >= threshold;
    }

    private void DrawHealthBar(DrawingHandleWorld handle, float y, float ratio, bool critical, bool dead)
    {
        ratio = Math.Clamp(ratio, 0f, 1f);
        var fill = dead ? MedicalTrack : GetProgressColor(ratio, critical);

        int Length(int width) => dead ? 0 : Math.Max(1, (int) MathF.Round(width * ratio));

        void Rect(int x, int bottom, int w, int h, Color color)
        {
            if (w <= 0)
                return;

            const float pixel = 1f / EyeManager.PixelsPerMeter;
            handle.DrawRect(new Box2(x * pixel, (y + bottom) * pixel,
                (x + w) * pixel, (y + bottom + h) * pixel), color);
        }

        void Track(int left, int width)
        {
            Rect(left - 1, -1, width + 2, 4, MedicalFrame);
            var length = Length(width);
            Rect(left, 0, length, 2, fill);
            Rect(left + length, 0, width - length, 2, MedicalTrack);
        }

        switch (Style)
        {
            case MedicalHudStyle.Pulse:
                Track(-2, 14);
                Rect(-13, -1, 10, 3, MedicalFrame);
                if (dead)
                {
                    Rect(-13, 0, 10, 1, MedicalTrack);
                    break;
                }

                // Outline the ECG trace against bright backgrounds.
                Rect(-11, 0, 3, 3, MedicalFrame);
                Rect(-10, 1, 3, 4, MedicalFrame);
                Rect(-9, -2, 3, 5, MedicalFrame);
                Rect(-8, -3, 3, 4, MedicalFrame);
                Rect(-7, -1, 3, 4, MedicalFrame);
                Rect(-13, 0, 3, 1, fill);
                Rect(-10, 1, 1, 1, fill);
                Rect(-9, 2, 1, 2, fill);
                Rect(-8, 0, 1, 2, fill);
                Rect(-7, -2, 1, 2, fill);
                Rect(-6, 0, 1, 2, fill);
                Rect(-5, 0, 2, 1, fill);
                break;

            case MedicalHudStyle.Capsules:
                Rect(-11, -1, 22, 4, MedicalFrame);
                var remaining = Length(16);
                var start = -10;
                for (var i = 0; i < 5; i++)
                {
                    // One extra pixel in the middle keeps the five cells centered.
                    var cellWidth = i == 2 ? 4 : 3;
                    var filled = Math.Clamp(remaining, 0, cellWidth);
                    Rect(start, 0, filled, 2, fill);
                    Rect(start + filled, 0, cellWidth - filled, 2, MedicalTrack);
                    start += cellWidth + 1;
                    remaining -= cellWidth;
                }
                break;

            case MedicalHudStyle.Edge:
                for (var row = 0; row < 2; row++)
                {
                    var x = -11 + row;
                    Rect(x, 2 * row - 1, 18, 2, MedicalFrame);
                    Rect(x + 19, 2 * row - 1, 2, 2, fill);
                    Rect(x + 1, row, 16, 1, MedicalTrack);
                    Rect(x + 1, row, Length(16), 1, fill);
                }
                break;

            case MedicalHudStyle.Hearts:
                var units = Length(20);
                Rect(-13, 0, 25, 3, MedicalFrame);
                for (var i = 0; i < 4; i++)
                {
                    // Five colored columns per heart, with a shared outline between neighbors.
                    var x = -12 + i * 6;
                    var amount = Math.Clamp(units - i * 5, 0, 5);
                    Rect(x, 3, 2, 1, MedicalFrame);
                    Rect(x + 3, 3, 2, 1, MedicalFrame);
                    Rect(x, -1, 5, 1, MedicalFrame);
                    Rect(x + 1, -2, 3, 1, MedicalFrame);
                    if (amount is 0 or 5)
                    {
                        var color = amount == 0 ? MedicalTrack : fill;
                        Rect(x, 1, 2, 2, color);
                        Rect(x + 3, 1, 2, 2, color);
                        Rect(x + 1, 0, 3, 1, color);
                        Rect(x + 2, -1, 1, 3, color);
                        continue;
                    }

                    for (var col = 0; col < 5; col++)
                    {
                        var bottom = Math.Abs(col - 2) - 1;
                        var topPixel = col == 2 ? 1 : 2;
                        Rect(x + col, bottom, 1, topPixel - bottom + 1, col < amount ? fill : MedicalTrack);
                    }
                }
                break;

            case MedicalHudStyle.Reticle:
                Rect(-11, -1, 22, 4, MedicalFrame);
                Rect(-10, 0, 20, 2, MedicalTrack);
                var radius = Length(10);
                Rect(-radius, 0, radius * 2, 2, fill);
                for (var side = -1; side <= 1; side += 2)
                {
                    var x = side < 0 ? -13 : 9;
                    Rect(x, -3, 4, 1, fill);
                    Rect(x, 4, 4, 1, fill);
                    Rect(side < 0 ? -13 : 12, -2, 1, 6, fill);
                }
                break;

            default:
                Track(-BarWidth / 2, BarWidth);
                break;
        }

        if (critical && !dead)
        {
            var top = BarTop;
            Rect(-3, top + 2, 5, 1, CriticalFill);
            Rect(-2, top + 1, 3, 1, CriticalFill);
            Rect(-1, top, 1, 1, CriticalFill);
        }
    }
    // LuaM-end

    // LuaM-start
    private float CalcProgress(EntityUid uid, MobState state, DamageableComponent damage, MobThresholdsComponent thresholds)
    {
        if (state == MobState.Alive)
        {
            if (!_mobThresholdSystem.TryGetIncapThreshold(uid, out var limit, thresholds) || limit.Value <= 0)
                return 1f;

            return 1f - (damage.TotalDamage / limit.Value).Float();
        }

        if (state != MobState.Critical)
            return 0f;

        if (!_mobThresholdSystem.TryGetThresholdForState(uid, MobState.Critical, out var crit, thresholds) ||
            !_mobThresholdSystem.TryGetThresholdForState(uid, MobState.Dead, out var dead, thresholds) ||
            dead.Value <= crit.Value)
            return 1f;

        return 1f - ((damage.TotalDamage - crit.Value) / (dead.Value - crit.Value)).Float();
    }

    public Color GetProgressColor(float progress, bool crit)
    {
        if (_progressColor.ColorBlindFriendly)
            return _progressColor.GetProgressColor(crit ? 0f : progress);

        if (crit)
            return CriticalFill;

        var healthy = Style switch
        {
            MedicalHudStyle.Pulse => PulseColor,
            MedicalHudStyle.Capsules => CapsuleColor,
            MedicalHudStyle.Edge => EdgeColor,
            MedicalHudStyle.Hearts => HeartColor,
            MedicalHudStyle.Reticle => ReticleColor,
            _ => FullHealth,
        };

        return progress < 0.5f
            ? Color.InterpolateBetween(LowHealth, HalfHealth, progress * 2)
            : Color.InterpolateBetween(HalfHealth, healthy, progress * 2 - 1);
    }
    // LuaM-end
}
