/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

using System.Linq;
using Content.Server.Atmos.EntitySystems;
using Content.Server.NodeContainer.EntitySystems;
using Content.Server.NodeContainer.NodeGroups;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Power.Components;
using Content.Shared._Lua.AmbientSpaceEffects;
using Content.Shared._Lua.SpaceHazards;
using Content.Shared._LuaM.Nebula;
using Content.Shared.Atmos;
using Robust.Server.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics.Components;
using Robust.Shared.Timing;

namespace Content.Server._LuaM.Nebula;

public sealed partial class NebulaMiningSystem : EntitySystem
{
    [Dependency] private SharedMapSystem _map = default!;
    [Dependency] private SharedTransformSystem _transform = default!;
    [Dependency] private NodeContainerSystem _nodes = default!;
    [Dependency] private AtmosphereSystem _atmos = default!;
    [Dependency] private UserInterfaceSystem _ui = default!;
    [Dependency] private IGameTiming _timing = default!;

    [Dependency] private SharedAppearanceSystem _appearance = default!;

    private const float PressureLimit = 4500f;
    private const float CompressorRate = 40f;
    private static readonly Vector2i[] Sides = [Vector2i.Up, Vector2i.Down, Vector2i.Left, Vector2i.Right];
    private TimeSpan _next;
    private readonly record struct Unit(EntityUid Id, NebulaMiningComponent Device, ApcPowerReceiverComponent Power);

    public override void Initialize()
    {
        base.Initialize();
        Subs.BuiEvents<NebulaMiningComponent>(NebulaMiningUiKey.Key, subs =>
            subs.Event<NebulaMiningSwitch>(OnSwitch));
    }

    private void OnSwitch(Entity<NebulaMiningComponent> ent, ref NebulaMiningSwitch msg)
    {
        if (ent.Comp.Role != NebulaMachine.Console || !Transform(ent).Anchored ||
            Transform(ent).GridUid is not { } grid || !Comp<ApcPowerReceiverComponent>(ent).Powered)
            return;

        var query = EntityQueryEnumerator<NebulaMiningComponent, TransformComponent>();
        while (query.MoveNext(out var device, out var xform))
        {
            if (xform.GridUid == grid && xform.Anchored && device.Role == NebulaMachine.Compressor)
                device.Enabled = msg.Enabled;
        }
    }

    public override void Update(float frameTime)
    {
        base.Update(frameTime);
        if (_timing.CurTime < _next)
            return;

        _next = _timing.CurTime + TimeSpan.FromSeconds(1);
        var ships = new Dictionary<EntityUid, List<Unit>>();
        var query = EntityQueryEnumerator<NebulaMiningComponent, TransformComponent, ApcPowerReceiverComponent>();
        while (query.MoveNext(out var uid, out var device, out var xform, out var power))
        {
            if (!xform.Anchored || xform.GridUid is not { } grid)
            {
                _appearance.SetData(uid, NebulaMiningVisuals.Active, false);
                continue;
            }

            if (!ships.TryGetValue(grid, out var units))
                ships[grid] = units = new();

            units.Add(new Unit(uid, device, power));
        }

        foreach (var (grid, units) in ships)
        {
            if (TryComp<MapGridComponent>(grid, out var mapGrid))
                Process(grid, mapGrid, units);
        }
    }

    private void Process(EntityUid grid, MapGridComponent mapGrid, List<Unit> units)
    {
        var running = units.Any(u => u.Device.Role == NebulaMachine.Compressor && u.Device.Enabled);
        var speed = TryComp<PhysicsComponent>(grid, out var physics) ? physics.LinearVelocity.Length() : 0f;
        var mix = new GasMixture { Temperature = Atmospherics.T20C };
        var outlets = new List<(EntityUid Id, PipeNet Net, float Rate)>();
        var active = new HashSet<EntityUid>();
        var intakes = 0;
        var clear = 0;
        var load = 0f;
        var pressure = 0f;
        foreach (var unit in units)
        {
            var device = unit.Device;
            if (device.Role == NebulaMachine.Intake)
                unit.Power.Load = running ? 5000 : 0;
            if (device.Role == NebulaMachine.Compressor)
                unit.Power.Load = device.Enabled ? 15000 : 0;
            if (!unit.Power.Powered)
                continue;

            load += unit.Power.Load;
            switch (device.Role)
            {
                case NebulaMachine.Intake:
                    intakes++;
                    var tile = _map.TileIndicesFor(grid, mapGrid, Transform(unit.Id).Coordinates);
                    if (!Sides.Any(side => _map.GetTileRef(grid, mapGrid, tile + side).Tile.IsEmpty))
                        break;

                    clear++;
                    if (running && Scan(unit.Id) is { } sample)
                    {
                        active.Add(unit.Id);
                        sample.Gas.AddTo(mix, NebulaGas.Rate(sample.Density, speed, sample.Weather) * device.ThroughputMultiplier);
                    }
                    break;
                case NebulaMachine.Compressor:
                    if (_nodes.TryGetNode(unit.Id, "outlet", out PipeNode? port) &&
                        port.NodeGroup is PipeNet { NodeCount: > 1 } net)
                    {
                        pressure = MathF.Max(pressure, net.Air.Pressure);
                        if (device.Enabled)
                            outlets.Add((unit.Id, net, CompressorRate * device.ThroughputMultiplier));
                    }
                    break;
                case NebulaMachine.Analyzer:
                    if (_ui.IsUiOpen(unit.Id, NebulaMiningUiKey.Key))
                        Report(unit.Id, Describe(unit.Id), null);
                    break;
            }
        }

        // All outlets share one second's harvest. Re-read pressure even for a shared pipe net.
        var available = mix.TotalMoles;
        var delivered = 0f;
        foreach (var (id, net, rate) in outlets)
        {
            var air = net.Air;
            var amount = NebulaGas.Transfer(available - delivered, air, PressureLimit, rate);
            if (amount < Atmospherics.GasMinMoles)
                continue;

            var batch = new GasMixture(mix);
            batch.Multiply(amount / available);
            _atmos.Merge(air, batch);
            active.Add(id);
            delivered += amount;
            pressure = MathF.Max(pressure, air.Pressure);
        }

        foreach (var unit in units)
        {
            var working = unit.Power.Powered && (unit.Device.Role switch
            {
                NebulaMachine.Analyzer => Scan(unit.Id) != null,
                NebulaMachine.Console => delivered > 0,
                _ => delivered > 0 && active.Contains(unit.Id),
            });
            _appearance.SetData(unit.Id, NebulaMiningVisuals.Active, working);

            if (unit.Device.Role != NebulaMachine.Console || !unit.Power.Powered ||
                !_ui.IsUiOpen(unit.Id, NebulaMiningUiKey.Key))
                continue;

            var status = !units.Any(u => u.Device.Role == NebulaMachine.Compressor) ? "missing" :
                !running ? "off" : intakes == 0 ? "intake" : clear == 0 ? "blocked" :
                outlets.Count == 0 ? "pipe" : available == 0 ? "outside" :
                delivered == 0 ? "full" : "active";
            var report = Loc.GetString("nebula-mining-" + status) + "\n" +
                Loc.GetString("nebula-mining-report", ("clear", clear), ("total", intakes),
                    ("outputs", outlets.Count), ("rate", delivered.ToString("F1")),
                    ("pressure", (int) pressure), ("load", (load / 1000f).ToString("F1")));
            Report(unit.Id, report, status == "missing" ? null : running);
        }
    }

    private void Report(EntityUid uid, string text, bool? running)
    {
        _ui.SetUiState(uid, NebulaMiningUiKey.Key, new NebulaMiningState(text, running));
    }

    private string Describe(EntityUid uid)
    {
        if (Scan(uid) is not { } sample)
            return Loc.GetString("nebula-mining-outside");

        var gas = sample.Gas;
        return Loc.GetString("nebula-mining-scan",
            ("main", Loc.GetString(_atmos.GetGas(gas.Main).Name)), ("major", 100 - gas.Percent),
            ("trace", Loc.GetString(_atmos.GetGas(gas.Trace).Name)), ("minor", gas.Percent),
            ("density", (int) (100 * sample.Density)), ("bonus", sample.Weather ? 2 : 1));
    }

    private (NebulaGas Gas, float Density, bool Weather)? Scan(EntityUid uid)
    {
        var point = _transform.GetMapCoordinates(uid);
        var query = EntityQueryEnumerator<AmbientSpaceFieldComponent, TransformComponent>();
        while (query.MoveNext(out var field, out var xform))
        {
            if (xform.MapID != point.MapId || field.Effect != "Nebula")
                continue;

            var center = _transform.GetWorldPosition(xform);
            if (!NebulaVeilHelpers.IsInMidZone(field, center, point.Position))
                continue;

            var density = field.Form > 0
                ? NebulaForm.Get(field.Seed, field.Radius, field.Shape).Density(point.Position - center)
                : 1f - (point.Position - center).Length() / field.Radius;
            return (NebulaGas.Sample(field.Seed, field.HasWeather), Math.Clamp(density, 0f, 1f), field.HasWeather);
        }

        return null;
    }
}
