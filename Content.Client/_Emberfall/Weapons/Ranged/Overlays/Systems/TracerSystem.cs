using System.Numerics;
using Content.Client._Emberfall.Weapons.Ranged.Overlays;
using Content.Shared._Emberfall.Weapons.Ranged;
using Robust.Client.Graphics;
using Robust.Shared.Map;
using Robust.Shared.Timing;

namespace Content.Client._Emberfall.Weapons.Ranged.Systems;

public sealed partial class TracerSystem : EntitySystem
{
    [Dependency] private Content.Client._LuaM.Vehicles.VehicleVisualsSystem _vehicles = default!; // LuaM
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private IOverlayManager _overlay = default!;
    [Dependency] private SharedTransformSystem _transform = default!;

    public override void Initialize()
    {
        base.Initialize();
        _overlay.AddOverlay(new TracerOverlay(this));

        SubscribeLocalEvent<TracerComponent, ComponentStartup>(OnTracerStart);
    }

    // LuaM-start: the overlay manager outlives a reconnect, the overlay must not keep the old system
    public override void Shutdown()
    {
        base.Shutdown();
        _overlay.RemoveOverlay<TracerOverlay>();
    }
    // LuaM-end

    private void OnTracerStart(Entity<TracerComponent> ent, ref ComponentStartup args)
    {
        var xform = Transform(ent);
        var pos = _transform.GetWorldPosition(xform);

        ent.Comp.Data = new TracerData(
            new List<Vector2> { pos },
            _timing.CurTime + TimeSpan.FromSeconds(ent.Comp.Lifetime)
        );
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);

        // LuaM: re-predicted ticks would add the same positions again
        if (!_timing.IsFirstTimePredicted)
            return;

        var curTime = _timing.CurTime;
        var query = EntityQueryEnumerator<TracerComponent, TransformComponent>();

        while (query.MoveNext(out var uid, out var tracer, out var xform))
        {
            if (curTime > tracer.Data.EndTime)
            {
                RemCompDeferred<TracerComponent>(uid);
                continue;
            }

            var currentPos = _transform.GetWorldPosition(xform);
            tracer.Data.PositionHistory.Add(currentPos);

            // LuaM-start: the length is summed once, not again after every removed point
            var history = tracer.Data.PositionHistory;
            var length = GetTrailLength(history);
            var drop = 0;
            while (history.Count - drop > 2 && length > tracer.Length)
            {
                length -= Vector2.Distance(history[drop], history[drop + 1]);
                drop++;
            }

            if (drop > 0)
                history.RemoveRange(0, drop);
            // LuaM-end
        }
    }

    private static float GetTrailLength(List<Vector2> positions)
    {
        var length = 0f;
        for (var i = 1; i < positions.Count; i++)
        {
            length += Vector2.Distance(positions[i - 1], positions[i]);
        }
        return length;
    }

    public void Draw(DrawingHandleWorld handle, MapId currentMap)
    {
        var query = EntityQueryEnumerator<TracerComponent, TransformComponent>();

        while (query.MoveNext(out var uid, out var tracer, out var xform)) // LuaM
        {
            if (xform.MapID != currentMap)
                continue;

            // LuaM-start
            // Штатный трассер виден и при отключённом TrailOverlay. Начало и голова у них общие.
            var shift = _vehicles.GetTracerShift(uid, out var start);
            if (start is { } muzzle)
            {
                var head = _transform.GetWorldPosition(xform) + shift;
                var travel = head - muzzle;
                if (travel.LengthSquared() > tracer.Length * tracer.Length)
                    muzzle = head - Vector2.Normalize(travel) * tracer.Length;

                handle.SetTransform(Matrix3x2.Identity);
                handle.DrawLine(muzzle, head, tracer.Color);
                continue;
            }
            // LuaM-end

            var positions = tracer.Data.PositionHistory;

            if (positions.Count < 2)
                continue;

            handle.SetTransform(Matrix3x2.Identity);

            for (var i = 1; i < positions.Count; i++)
            {
                handle.DrawLine(positions[i - 1], positions[i], tracer.Color);
            }
        }
    }
}
