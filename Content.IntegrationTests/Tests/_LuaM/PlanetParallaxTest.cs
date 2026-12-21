/*
 * Monolith-DS - This file is licensed under AGPLv3
 * Copyright (c) 2026 Monolith-DS Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable
using System.Numerics;
using Content.Client._FarHorizons.StarSystem;
using Content.Client._WG.Planets;
using Content.Shared._WG.PlanetScan;
using Content.Shared._WG.Planets;
using Robust.Shared.Maths;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class PlanetParallaxTest
{
    [Test]
    public async Task OrbitApproachMatchesSectorWithoutScalingTheScope()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        await pair.Client.WaitAssertion(() =>
        {
            var client = pair.Client;
            var stars = client.System<StarSystemMapSystem>();
            var overlay = new PlanetOverlay(client.EntMan, client.ResolveDependency<IPrototypeManager>());
            var view = new Vector2(32f, 18f);
            var cameraOffset = new Vector2(2f, -1f);
            foreach (var layout in new[] { "SystemKyphrus", "WGSystemKyphrus" })
            {
                var system = stars.BuildPlanetarySystem(layout);
                Assert.That(system, Is.Not.Null);
                Assert.That(system!.Planets, Is.Not.Empty);
                foreach (var planet in system.Planets)
                {
                    var radius = planet.Radius;
                    var scope = WGPlanetScanReader.ScopeRadius(planet, null);
                    using var sector = overlay.SetupWorldShader(planet, system.Star);
                    using var plot = overlay.SetupPlanetShader(planet, system.Star);
                    Assert.That(sector, Is.Not.Null, planet.Name);
                    Assert.That(plot, Is.Not.Null.And.Not.SameAs(sector));
                    Assert.That(planet.Radius, Is.EqualTo(radius));
                    Assert.That(WGPlanetScanReader.ScopeRadius(planet, null), Is.EqualTo(scope));

                    // At both sector boundaries the observer sits off-centre on a turned hull.
                    var hop = new WGPlanetApproachComponent
                    {
                        ShipPosition = planet.Position - new Vector2(200f, 400f),
                        SectorRotation = Angle.FromDegrees(90),
                    };
                    var eye = hop.SectorEye(new Vector2(4f, -2f));
                    var start = WGPlanetApproachOverlay.ApproachFrame(planet, eye, cameraOffset, view, 0f);
                    var middle = WGPlanetApproachOverlay.ApproachFrame(planet, eye, cameraOffset, view, 0.5f);
                    var end = WGPlanetApproachOverlay.ApproachFrame(planet, eye, cameraOffset, view, 1f);
                    var expected = new Vector2(198f, 396f) * 0.05f + cameraOffset;
                    Assert.That(start.Radius, Is.EqualTo(radius * 10f));
                    Assert.That(Vector2.Distance(start.Offset, expected), Is.LessThan(0.001f));
                    Assert.That(middle.Radius, Is.GreaterThan(start.Radius).And.LessThan(end.Radius));
                    Assert.That(middle.Offset.Length(), Is.LessThan(start.Offset.Length()));
                    Assert.That(end.Offset, Is.EqualTo(Vector2.Zero));
                    Assert.That(end.Radius, Is.GreaterThan(view.Length()));
                }
            }
            overlay.Dispose();
        });
        await pair.CleanReturnAsync();
    }
}
