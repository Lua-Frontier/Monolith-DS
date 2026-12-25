using Content.Server.Power.Components;
using Content.Server._Mono.FireControl; // Forge
using Content.Server.Shuttles.Systems; // Forge
using Content.Shared._Crescent.ShipShields;
using Content.Shared._Mono.SpaceArtillery;
using Content.Shared._Mono.Weapons.Ranged.Components; // LuaM
using Content.Shared._WG.Planets; // LuaM
using Content.Shared.Physics;
using Content.Shared.Projectiles;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Robust.Shared.Timing; // LuaM
using System.Numerics;
using Content.Server._Crescent.ShipShields.Components;


namespace Content.Server._Crescent.ShipShields;

public sealed partial class ShipShieldsSystem : EntitySystem
{
    private const string ShipShieldPrototype = "ShipShield";

    //private const float DeflectionSpread = 25f;
    private const float EmitterUpdateRate = 1.5f;
    private const int ShieldChainVertices = 64; // LuaM

    [Dependency] private SharedTransformSystem _transformSystem = default!;
    [Dependency] private FixtureSystem _fixtureSystem = default!;
    [Dependency] private PhysicsSystem _physicsSystem = default!;
    [Dependency] private PvsOverrideSystem _pvsSys = default!;
    [Dependency] private ShuttleConsoleSystem _shuttleConsole = default!; // Forge
    [Dependency] private FireControlSystem _fireControl = default!; // Forge
    [Dependency] private IGameTiming _timing = default!; // LuaM

    private EntityQuery<ProjectileComponent> _projectileQuery;
    private EntityQuery<ShipWeaponProjectileComponent> _shipWeaponProjectileQuery;
    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        UpdateShieldVisuals(frameTime); // LuaM

        var query = EntityQueryEnumerator<ShipShieldEmitterComponent, ApcPowerReceiverComponent>();
        while (query.MoveNext(out var uid, out var emitter, out var power))
        {
            emitter.Accumulator += frameTime;

            if (emitter.Accumulator < EmitterUpdateRate)
                continue;

            if (CalculateLoadDamage(emitter) >= emitter.MaxDraw)
                emitter.Recharging = true;
            if (!power.Powered)
                emitter.Recharging = true;

            emitter.Accumulator -= EmitterUpdateRate;
            if (emitter.OverloadAccumulator > 0)
            {
                emitter.OverloadAccumulator -= EmitterUpdateRate;
            }

            float healed = emitter.HealPerSecond * EmitterUpdateRate;

            if (emitter.Recharging)
                healed *= emitter.UnpoweredBonus;

            emitter.Damage -= healed;

            if (emitter.Damage < 0)
            {
                emitter.Damage = 0;
                if (power.Powered)
                    emitter.Recharging = false;
            }

            AdjustEmitterLoad(uid, emitter, power);

            // LuaM-start: a field belongs to exactly one powered emitter and its own hull.
            var parent = Transform(uid).GridUid;
            if (emitter.Shielded is { } previous && previous != parent)
            {
                DropEmitterShield(uid, emitter);
                RefreshShieldConsoles(previous);
            }

            if (parent == null)
                continue;

            if (emitter.Damage > emitter.DamageLimit)
                emitter.OverloadAccumulator = emitter.DamageOverloadTimePunishment;

            var disabled = ShieldForbidden(parent.Value);
            if (disabled || emitter.Recharging || emitter.OverloadAccumulator > 0)
            {
                if (emitter.Shield != null)
                {
                    DropEmitterShield(uid, emitter);
                    if (!disabled)
                        _audio.PlayGlobal(emitter.PowerDownSound, _station.GetInOwningStation(uid), true, emitter.PowerDownSound.Params);
                }
            }
            else if (emitter.Shield == null)
            {
                var shield = ShieldEntity(parent.Value, uid);
                if (shield != EntityUid.Invalid)
                {
                    emitter.Shield = shield;
                    emitter.Shielded = parent.Value;
                    _audio.PlayGlobal(emitter.PowerUpSound, _station.GetInOwningStation(uid), true, emitter.PowerUpSound.Params);
                }
            }
            // LuaM-end

            // Forge-Change-Start
            // Push fresh shield state to any consoles on this grid so HP %/recharge timer stays current.
            var consoleState = GetConsoleState(parent.Value, emitter); // LuaM
            if (emitter.LastConsoleState != consoleState) // LuaM
            {
                emitter.LastConsoleState = consoleState; // LuaM
                RefreshShieldConsoles(parent.Value); // LuaM
            }
            // Forge-Change-End
        }
    }

    // LuaM-start: animate shuttle shield formation and destruction.
    private void UpdateShieldVisuals(float frameTime)
    {
        var now = _timing.CurTime;
        var query = EntityQueryEnumerator<ShipShieldVisualsComponent, ShipShieldComponent, TransformComponent>();
        while (query.MoveNext(out var uid, out var visuals, out var shield, out var xform))
        {
            if (visuals.ShatterStart != null)
            {
                if (ShipShieldVisualsProgress.IsShatterFinished(visuals, now))
                    TryQueueDel(uid);
                continue;
            }

            // Tile removal detaches every child on that tile, even with GridTraversal off.
            // Reattach outside the transform event to avoid modifying the tile lookup during iteration.
            if (xform.ParentUid == shield.Shielded || TerminatingOrDeleted(uid))
                continue;

            if (TerminatingOrDeleted(shield.Shielded) ||
                !TryComp<MapGridComponent>(shield.Shielded, out var grid) ||
                !TryComp<ShipShieldedComponent>(shield.Shielded, out var owner) || owner.Shield != uid)
            {
                TryQueueDel(uid);
                continue;
            }

            _transformSystem.SetCoordinates(uid, xform,
                new EntityCoordinates(shield.Shielded, grid.LocalAABB.Center), rotation: Angle.Zero);
        }
    }

    private bool ShieldForbidden(EntityUid grid) =>
        HasComp<ShipShieldDisabledGridComponent>(grid) || HasComp<WGPlanetLayerComponent>(grid);

    private void RefreshShieldConsoles(EntityUid grid)
    {
        if (TerminatingOrDeleted(grid))
            return;

        _shuttleConsole.RefreshShuttleConsoles(grid);
        _fireControl.RefreshConsolesOnGrid(grid);
    }

    private void DropEmitterShield(EntityUid uid, ShipShieldEmitterComponent emitter)
    {
        if (emitter.Shielded is { } grid && TryComp<ShipShieldedComponent>(grid, out var active)
            && active.Source == uid && active.Shield == emitter.Shield)
            UnshieldEntity(grid, active);

        emitter.Shielded = null;
        emitter.Shield = null;
    }

    private void OnFieldShutdown(Entity<ShipShieldComponent> ent, ref ComponentShutdown args)
    {
        // Old shatter animations may finish after another generator has taken over.
        var grid = ent.Comp.Shielded;
        if (!TryComp<ShipShieldedComponent>(grid, out var owner) || owner.Shield != ent.Owner)
            return;

        if (TryComp<ShipShieldEmitterComponent>(owner.Source, out var emitter) && emitter.Shield == ent.Owner)
        {
            emitter.Shielded = null;
            emitter.Shield = null;
        }

        if (!TerminatingOrDeleted(grid))
        {
            RemComp<ShipShieldedComponent>(grid);
            RefreshShieldConsoles(grid);
        }
    }
    // LuaM-end

    public override void Initialize()
    {
        base.Initialize();
        _projectileQuery = GetEntityQuery<ProjectileComponent>();
        _shipWeaponProjectileQuery = GetEntityQuery<ShipWeaponProjectileComponent>();

        SubscribeLocalEvent<ShipShieldComponent, PreventCollideEvent>(OnPreventCollide);
        SubscribeLocalEvent<ShipShieldEmitterComponent, ComponentShutdown>(OnEmitterShutdown); // Mono

        SubscribeLocalEvent<ShipShieldComponent, ComponentShutdown>(OnFieldShutdown); // LuaM

        InitializeCommands();
        InitializeEmitters();
        InitializeHitscan(); // LuaM
        InitializeNebulaAbsorption(); // Lua
    }

    private void OnPreventCollide(EntityUid uid, ShipShieldComponent component, ref PreventCollideEvent args)
    {
        // LuaM-start: the field may receive the collision event before the projectile's phase check.
        if (args.Cancelled || !_shipWeaponProjectileQuery.HasComponent(args.OtherEntity) ||
            !_projectileQuery.TryGetComponent(args.OtherEntity, out var projectile) ||
            projectile.ProjectileSpent ||
            TryComp<ProjectileGridPhaseComponent>(args.OtherEntity, out var phase) && phase.SourceGrid == component.Shielded)
        {
            args.Cancelled = true;
            return;
        }
        // LuaM-end

        if (component.Source is { } source)
        {
            RaiseProjectileImpact(uid, args.OtherEntity, projectile); // LuaM
            var ev = new ShieldDeflectedEvent(args.OtherEntity, projectile);
            RaiseLocalEvent(source, ref ev);
        }
    }

    private static (EntityUid Grid, bool Online, int Percent, bool Overloaded) GetConsoleState(EntityUid grid, ShipShieldEmitterComponent emitter) // LuaM
    {
        var limit = emitter.DamageLimit > 0 ? emitter.DamageLimit : 1f;
        var percent = (int) MathF.Round(Math.Clamp(1f - emitter.Damage / limit, 0f, 1f) * 100f);
        return (grid, emitter.Shield != null, percent, emitter.OverloadAccumulator > 0);
    }

    private void OnEmitterShutdown(EntityUid uid, ShipShieldEmitterComponent emitter, ComponentShutdown args) // Mono
    {
        var parent = Transform(uid).GridUid; // Forge-Change

        // LuaM-start
        DropEmitterShield(uid, emitter);
        if (parent is { } grid)
            RefreshShieldConsoles(grid);
        // LuaM-end
    }

    /// <summary>
    /// Produces a shield around a grid entity, if it doesn't already exist.
    /// </summary>
    /// <param name="entity">The entity being shielded.</param>
    /// <param name="mapGrid">The map grid component of the entity being shielded.</param>
    /// <param name="source">A shield generator or similar providing the shield for the entity</param>
    /// <returns>The shield entity.</returns>
    private EntityUid ShieldEntity(EntityUid entity, EntityUid? source = null, MapGridComponent? mapGrid = null)
    {
        if (TryComp<ShipShieldedComponent>(entity, out var existingShielded))
            return source == null || existingShielded.Source == source ? existingShielded.Shield : EntityUid.Invalid; // LuaM

        if (!Resolve(entity, ref mapGrid, false) || ShieldForbidden(entity))
            return EntityUid.Invalid;

        var prototype = ShipShieldPrototype;

        var shield = Spawn(prototype, new EntityCoordinates(entity, mapGrid.LocalAABB.Center)); // LuaM
        var shieldPhysics = EnsureComp<PhysicsComponent>(shield);
        var shieldComp = EnsureComp<ShipShieldComponent>(shield);
        shieldComp.Shielded = entity;
        shieldComp.Source = source;

        // Copy shield color from the generator to the shield visuals
        var shieldVisuals = EnsureComp<ShipShieldVisualsComponent>(shield);
        // LuaM-start: initialize shader animation state.
        shieldVisuals.FormStart = _timing.CurTime; // LuaM
        shieldVisuals.ShatterStart = null; // LuaM
        if (source != null && TryComp<ShipShieldEmitterComponent>(source.Value, out var emitter))
        {
            var color = emitter.ShieldColor;
            if (color.A >= 1f)
                color = color.WithAlpha(0.92f);
            shieldVisuals.ShieldColor = color;
        }
        Dirty(shield, shieldVisuals);
        // LuaM-end

        var chain = GenerateOvalFixture(shield, "shield", shieldPhysics, mapGrid, shieldVisuals.Padding);

        List<Vector2> roughPoly = new();

        var interval = chain.Count / PhysicsConstants.MaxPolygonVertices;

        int i = 0;

        while (i < PhysicsConstants.MaxPolygonVertices)
        {
            roughPoly.Add(chain.Vertices[i * interval]);
            i++;
        }

        var internalPoly = new PolygonShape();
        internalPoly.Set(roughPoly);

        _fixtureSystem.TryCreateFixture(shield, internalPoly, "internalShield",
            hard: true,
            collisionLayer: (int)CollisionGroup.BulletImpassable + (int)CollisionGroup.LaserImpassable, // Mono - Only try to block bullets AND LASERS
            body: shieldPhysics);

        _physicsSystem.WakeBody(shield, body: shieldPhysics);
        _physicsSystem.SetSleepingAllowed(shield, shieldPhysics, false);

        _pvsSys.AddGlobalOverride(shield);

        var shieldedComp = EnsureComp<ShipShieldedComponent>(entity);
        shieldedComp.Shield = shield;
        shieldedComp.Source = source;

        return shield;
    }

    private bool UnshieldEntity(EntityUid uid, ShipShieldedComponent? component = null)
    {
        if (!Resolve(uid, ref component, false))
            return false;

        // LuaM-start: keep the visual entity briefly for the shatter animation.
        var shield = component.Shield;
        if (TryComp<ShipShieldEmitterComponent>(component.Source, out var source) && source.Shield == shield)
        {
            source.Shielded = null;
            source.Shield = null;
        }
        RemComp<ShipShieldedComponent>(uid);

        if (TryComp<ShipShieldVisualsComponent>(shield, out var visuals) && visuals.ShatterStart == null) // LuaM
        {
            visuals.ShatterStart = _timing.CurTime; // LuaM
            Dirty(shield, visuals);
            _physicsSystem.SetCanCollide(shield, false); // Keep the visual fixtures without allowing further hits.
            return true;
        }

        TryQueueDel(shield);
        // LuaM-end
        return true;
    }

    private ChainShape GenerateOvalFixture(EntityUid uid, string name, PhysicsComponent physics, MapGridComponent mapGrid, float padding)
    {
        float radius;
        float scale;
        var scaleX = true;

        var height = mapGrid.LocalAABB.Height + padding;
        var width = mapGrid.LocalAABB.Width + padding;

        if (width > height)
        {
            radius = 0.5f * height;
            scale = width / height;
        }
        else
        {
            radius = 0.5f * width;
            scale = height / width;
            scaleX = false;
        }

        var chain = new ChainShape();

        Span<Vector2> vertices = stackalloc Vector2[ShieldChainVertices + 1]; // LuaM: CreateLoop(radius) > oval vertices with closing edge
        var arcLength = MathF.PI * 2f / ShieldChainVertices;
        for (var i = 0; i < ShieldChainVertices; i++)
        {
            var vertex = new Vector2(MathF.Cos(arcLength * i) * radius, MathF.Sin(arcLength * i) * radius);
            if (scaleX)
                vertex.X *= scale;
            else
                vertex.Y *= scale;

            vertices[i] = vertex;
        }

        vertices[ShieldChainVertices] = vertices[0];
        chain.CreateLoop(vertices);

        _fixtureSystem.TryCreateFixture(uid, chain, name,
            hard: false,
            collisionLayer: (int)CollisionGroup.BulletImpassable, // Mono - Only blocks bullets
            body: physics);

        return chain;
    }

    [ByRefEvent]
    public record struct ShieldDeflectedEvent(EntityUid Deflected, ProjectileComponent Projectile)
    {

    }
}
