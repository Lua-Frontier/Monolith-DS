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
using Robust.Shared.Utility; // LuaM

namespace Content.Client.Overlays;

// LuaM-start
// Values are persisted in the client configuration.
internal enum MedicalHudStyle
{
    Thread = 0,
    Pulse = 1,
    Capsules = 2,
    Edge = 3,
    Sections = 4,
    Reticle = 5,
    Hearts = 6,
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

    // LuaM-start
    private sealed record BarSkin(Texture Frame, Texture Fill, Texture? Accent, Color Healthy,
        int Left, int Width, int JobIconLeft, int Top);

    private readonly BarSkin[] _skins;
    private readonly Texture _criticalMarker;
    // LuaM-end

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

        // LuaM-start
        Texture Load(string state) =>
            _sprite.Frame0(new SpriteSpecifier.Rsi(new("/Textures/_LuaM/Interface/Hud/medical.rsi"), state));

        BarSkin Skin(string name, string color, int left, int width, int iconLeft, int top, bool accent = false) =>
            new(Load(name), Load(name + "-fill"), accent ? Load(name + "-accent") : null,
                Color.FromHex(color), left, width, iconLeft, top);

        // Indexed by the saved MedicalHudStyle. Width counts lit pixels, excluding separators.
        _skins =
        [
            Skin("thread",   "#68F868", -11, 22, 12, 1),
            Skin("pulse",    "#55E1AE",  -2, 14, 14, 4, true),
            Skin("capsules", "#B6DF57", -10, 16, 12, 2),
            Skin("edge",     "#76D1DC", -11, 17, 13, 2, true),
            Skin("sections", "#67DB82",  -4, 12, 13, 3, true),
            Skin("reticle",  "#97BFF0", -10, 20, 15, 4, true),
            Skin("hearts",   "#FF719C", -12, 20, 14, 4),
        ];
        _criticalMarker = Load("critical");
        // LuaM-end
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
            DrawHealthBar(handle, center, ratio, state == MobState.Critical, state == MobState.Dead);
            // LuaM-end
        }

        handle.SetTransform(Matrix3x2.Identity);
    }

    // LuaM-start
    private static readonly Color CriticalFill = Color.FromHex("#FF3845");
    private static readonly Color LowHealth = Color.FromHex("#FF6034");
    private static readonly Color HalfHealth = Color.FromHex("#FFBC39");

    internal MedicalHudStyle Style { get; set; }
    private BarSkin CurrentSkin => _skins[(uint) Style < _skins.Length ? (int) Style : 0];
    internal int JobIconLeft => CurrentSkin.JobIconLeft;

    // Keep the bar and job icon at the same height for all player sizes.
    internal static float BarCenterY(Box2? fixedBounds, Box2 bounds)
        => fixedBounds != null ? 20f : bounds.Height * EyeManager.PixelsPerMeter / 2 - 2f;

    internal bool ShowsBar(EntityUid uid, MetaDataComponent meta) => ShowsBar(uid, meta, out _);

    internal bool ShowsBar(EntityUid uid, MetaDataComponent meta, out int heightAboveCenter)
    {
        heightAboveCenter = 0;
        if (!_entManager.TryGetComponent<DamageableComponent>(uid, out var damage) ||
            damage.DamageContainerID == null || !DamageContainers.Contains(damage.DamageContainerID) ||
            !_entManager.TryGetComponent<MobStateComponent>(uid, out var state) ||
            !_entManager.HasComponent<MobThresholdsComponent>(uid) || !MeetsThreshold(state, damage))
            return false;

        // The shared critical marker reaches six pixels above the frame center.
        heightAboveCenter = state.CurrentState == MobState.Critical ? 6 : CurrentSkin.Top;
        return !_prototype.TryIndex(StatusIcon, out var icon) || _statusIconSystem.IsVisible((uid, meta), icon);
    }

    private static bool MeetsThreshold(MobStateComponent state, DamageableComponent damage)
    {
        return state.CurrentState != MobState.Alive || damage.HealthBarThreshold is not { } threshold ||
               damage.TotalDamage >= threshold;
    }

    private void DrawHealthBar(DrawingHandleWorld handle, float center, float ratio, bool critical, bool dead)
    {
        const float pixel = 1f / EyeManager.PixelsPerMeter;
        var skin = CurrentSkin;
        var position = new Vector2(-skin.Frame.Width / 2f, center - skin.Frame.Height / 2f) * pixel;
        handle.DrawTexture(skin.Frame, position);
        if (dead)
            return;

        ratio = Math.Clamp(ratio, 0f, 1f);
        var color = GetProgressColor(ratio, critical);
        if (skin.Accent != null)
            handle.DrawTexture(skin.Accent, position, color);

        // Clip the two shaded rows without stretching the gradient or the gaps between cells.
        void DrawStrip(int x, int width, int row = 0, int height = 2)
        {
            var left = skin.Fill.Width / 2 + x;
            var top = skin.Fill.Height / 2 - 1 + row;
            var source = new UIBox2(left, top, left + width, top + height);
            var y = center + 1 - row;
            var bounds = new Box2(x * pixel, (y - height) * pixel, (x + width) * pixel, y * pixel);
            handle.DrawTextureRectRegion(skin.Fill, bounds, color, source);
        }

        int Length(int width) => Math.Max(1, (int) MathF.Round(width * ratio));

        var length = Length(skin.Width);
        switch (Style)
        {
            case MedicalHudStyle.Capsules:
                // Five cells with 3, 3, 4, 3 and 3 lit columns.
                var gaps = length switch { <= 3 => 0, <= 6 => 1, <= 10 => 2, <= 13 => 3, _ => 4 };
                DrawStrip(skin.Left, length + gaps);
                break;
            case MedicalHudStyle.Hearts:
                DrawStrip(skin.Left, length + (length - 1) / 5, -2, 5);
                break;
            case MedicalHudStyle.Sections:
                DrawStrip(skin.Left, length + (length - 1) / 3);
                break;
            case MedicalHudStyle.Edge:
                DrawStrip(skin.Left, length, 0, 1);
                DrawStrip(skin.Left + 1, length, 1, 1);
                break;
            case MedicalHudStyle.Reticle:
                var radius = Length(skin.Width / 2);
                DrawStrip(-radius, radius * 2);
                break;
            default:
                DrawStrip(skin.Left, length);
                break;
        }

        if (critical)
            handle.DrawTexture(_criticalMarker, position);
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

        return progress < 0.5f
            ? Color.InterpolateBetween(LowHealth, HalfHealth, progress * 2)
            : Color.InterpolateBetween(HalfHealth, CurrentSkin.Healthy, progress * 2 - 1);
    }
    // LuaM-end
}
