/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using System.Numerics;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Content.Shared._LuaM.Vehicles.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Prototypes;
using Robust.Shared.Random;

namespace Content.Server._LuaM.Vehicles;

[RegisterComponent]
public sealed partial class VehicleParkingSpawnerComponent : Component
{
    [DataField(required: true)]
    public List<EntProtoId> Vehicles = new();

    [DataField]
    public List<Vector2> Spaces = new() { Vector2.Zero };

    [DataField]
    public int Count = 1;

    [DataField]
    public List<Color> Colors = new();
}

public sealed partial class VehicleParkingSpawnerSystem : EntitySystem
{
    [Dependency] private IRobustRandom _random = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private EntityLookupSystem _lookup = default!;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<VehicleParkingSpawnerComponent, MapInitEvent>(OnMapInit);
    }

    private void OnMapInit(Entity<VehicleParkingSpawnerComponent> ent, ref MapInitEvent args)
    {
        var marker = Transform(ent);
        var (origin, rotation) = _transform.GetWorldPositionRotation(marker);
        var spaces = new List<Vector2>(ent.Comp.Spaces);
        var remaining = ent.Comp.Count;
        var obstacles = new HashSet<Entity<PhysicsComponent>>();
        while (remaining > 0 && spaces.Count > 0 && ent.Comp.Vehicles.Count > 0)
        {
            // Места 2×3 тайла заданы относительно маркера, здание может повернуться при загрузке.
            var offset = _random.PickAndTake(spaces);
            var center = origin + rotation.RotateVec(offset);
            var bounds = Box2.CenteredAround(center, new Vector2(1.95f, 2.95f));
            obstacles.Clear();
            _lookup.GetEntitiesIntersecting(marker.MapID, new Box2Rotated(bounds, rotation, center), obstacles,
                LookupFlags.Dynamic | LookupFlags.Static);
            if (obstacles.Any(e => e.Owner != marker.GridUid && e.Comp.CanCollide && e.Comp.Hard))
                continue;

            var car = Spawn(_random.Pick(ent.Comp.Vehicles), marker.Coordinates.Offset(marker.LocalRotation.RotateVec(offset)));
            _transform.SetLocalRotation(car, marker.LocalRotation);
            if (ent.Comp.Colors.Count > 0 && TryComp<VehiclePaintComponent>(car, out var paint))
            {
                paint.Tint = _random.Pick(ent.Comp.Colors);
                Dirty(car, paint);
            }

            remaining--;
        }

        QueueDel(ent);
    }
}
