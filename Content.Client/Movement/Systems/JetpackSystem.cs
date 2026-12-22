using Content.Shared._WG.Planets.Jetpack; // LuaM
using Content.Shared._LuaM.Movement; // LuaM
using Robust.Client.Player; // LuaM
using Content.Shared._LuaM.Clothing.ModsuitModules; // LuaM
using Content.Shared.Clothing; // LuaM
using Content.Shared.Clothing.Components;
using Content.Shared.Clothing.EntitySystems;
using Content.Shared.Item.ItemToggle; // LuaM
using Content.Shared.Movement.Components;
using Content.Shared.Movement.Systems;
using Robust.Client.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Client.Movement.Systems;

public sealed partial class JetpackSystem : SharedJetpackSystem
{
    [Dependency] private IPlayerManager _player = default!; // LuaM
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private ClothingSystem _clothing = default!;
    [Dependency] private ItemToggleSystem _toggle = default!; // LuaM
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private SharedMapSystem _mapSystem = default!;
    [Dependency] private SpriteSystem _sprite = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<JetpackComponent, AppearanceChangeEvent>(OnJetpackAppearance);
    }

    protected override bool CanEnable(EntityUid uid, EntityUid user, JetpackComponent component)
    {
        // LuaM-start: only welding-fuel packs expose their fuel through a replicated
        // solution. Ordinary gas packs still wait for server-side tank validation.
        return HasComp<WGAtmosphericJetpackComponent>(uid) && base.CanEnable(uid, user, component);
        // LuaM-end
    }

    private void OnJetpackAppearance(EntityUid uid, JetpackComponent component, ref AppearanceChangeEvent args)
    {
        // LuaM-start: modsuits use their own control and sealed sprites.
        if (HasComp<ModsuitControllerComponent>(uid))
            return;
        // LuaM-end

        Appearance.TryGetData<bool>(uid, JetpackVisuals.Enabled, out var enabled, args.Component);
        enabled |= HasComp<MagbootsComponent>(uid) && _toggle.IsActivated(uid); // LuaM

        var state = "icon" + (enabled ? "-on" : "");
        if (args.Sprite != null)
            _sprite.LayerSetRsiState((uid, args.Sprite), 0, state);

        if (TryComp<ClothingComponent>(uid, out var clothing))
            _clothing.SetEquippedPrefix(uid, enabled ? "on" : null, clothing);
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // LuaM-start: replay movement on every prediction pass, particles only once.
        if (_player.LocalEntity is { } wearer &&
            TryComp<ArmedJetpackComponent>(wearer, out var armed) &&
            TryComp<PhysicsComponent>(wearer, out var physics) && physics.Predict)
            UpdateThrust(wearer, armed, prediction: true);
        // LuaM-end

        if (!_timing.IsFirstTimePredicted)
            return;

        // TODO: Please don't copy-paste this I beg
        // make a generic particle emitter system / actual particles instead.
        var query = EntityQueryEnumerator<ActiveJetpackComponent>();

        while (query.MoveNext(out var uid, out var comp))
        {
            if (_timing.CurTime < comp.TargetTime)
                continue;

            comp.TargetTime = _timing.CurTime + TimeSpan.FromSeconds(comp.EffectCooldown);

            CreateParticles(uid);
        }
    }

    private void CreateParticles(EntityUid uid)
    {
        var uidXform = Transform(uid);
        // Don't show particles unless the user is moving.
        if (Container.TryGetContainingContainer((uid, uidXform, null), out var container) &&
            TryComp<PhysicsComponent>(container.Owner, out var body) &&
            body.LinearVelocity.LengthSquared() < 1f)
        {
            return;
        }

        var coordinates = uidXform.Coordinates;
        var gridUid = _transform.GetGrid(coordinates);

        if (TryComp<MapGridComponent>(gridUid, out var grid))
        {
            coordinates = new EntityCoordinates(gridUid.Value, _mapSystem.WorldToLocal(gridUid.Value, grid, _transform.ToMapCoordinates(coordinates).Position));
        }
        else if (uidXform.MapUid != null)
        {
            coordinates = new EntityCoordinates(uidXform.MapUid.Value, _transform.GetWorldPosition(uidXform));
        }
        else
        {
            return;
        }

        Spawn("JetpackEffect", coordinates);
    }
}
