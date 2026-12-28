/*
 * SCM - This file is licensed under AGPLv3
 * Copyright (c) 2026 SCM Contributors
 * See AGPLv3.txt for details.
 */
#nullable enable
using System.Collections;
using System.Linq;
using System.Reflection;
using Content.Client._FarHorizons.StarSystem;
using ServerStarSystem = Content.Server._FarHorizons.StarSystem.StarSystemMapSystem;
using Content.Shared._FarHorizons.StarSystem.Helpers;
using Content.Shared._FarHorizons.StarSystem.Prototypes;
using Robust.Client.Graphics;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._SCM;

[TestFixture]
public sealed class StellarVariantsTest
{
    private static readonly ProtoId<StarSystemPrototype> SystemKyphrus = "SystemKyphrus";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly (string Id, string Name)[] Variants =
    {
        ("StarKyphrus", "Кипрус"), ("TypeKStar", "Поллукс"), ("TypeGStar", "Центаври"),
        ("TypeMStar", "Арктур"), ("TypeFStar", "Эридани"),
        ("StarProteus", "Протеус"), ("BlackHoleG", "Гаргантюа"), ("BlackHoleB", "Ральджин"), ("BlackHoleC", "Це-Кваринус"),
        ("BlackHoleDebris", "Тартар"), ("StarPulsar", "Вела"), ("StarPulsarRentgen", "Даедалус"),
        ("StarSupernova", "Супернова"), ("StarGalaxy", "Галактика") // SCM
    };

    [Test]
    public async Task VariantsKeepNamesAndSupportTheirRenderers()
    {
        await using var pair = await PoolManager.GetServerClient();
        await pair.Server.WaitAssertion(() =>
        {
            var prototypes = pair.Server.ResolveDependency<IPrototypeManager>();
            var definition = prototypes.Index(SystemKyphrus);
            Assert.That(definition.RandomStars.Select(id => id.Id),
                Is.EquivalentTo(Variants.Select(variant => variant.Id)));
            foreach (var removed in new[] { "TypeAStar", "TypeBStar" })
                Assert.That(prototypes.HasIndex<StarTypePrototype>(removed), Is.False);
            var stars = pair.Server.System<ServerStarSystem>();
            foreach (var variant in Variants)
            {
                foreach (var layout in new[] { "SystemKyphrus", "WGSystemKyphrus" })
                {
                    var system = stars.BuildPlanetarySystem(layout, variant.Id);
                    Assert.That(system, Is.Not.Null);
                    Assert.That(system!.Star.Name, Is.EqualTo(variant.Name));
                    if (variant.Id == "StarProteus")
                    {
                        Assert.That(system.AsteroidBelt, Is.Not.Null);
                        Assert.That(system.AsteroidBelt!.Shader, Is.EqualTo("ProteusAsteroidBelt"));
                    }
                }
            }
        });
        var map = await pair.CreateTestMap();
        await pair.Server.WaitAssertion(() =>
        {
            var stars = pair.Server.System<ServerStarSystem>();
            var sector = pair.Server.EntMan.EnsureComponent<Content.Shared._FarHorizons.StarSystem.StarSystemMapComponent>(map.MapUid);
            stars.SetSystem((map.MapUid, sector), SystemKyphrus);
            var planets = sector.StarSystem!.Planets;
            var count = pair.Server.EntMan.Count<Content.Server.Shuttles.Components.FTLBeaconComponent>();
            Assert.That(stars.SetStar((map.MapUid, sector), "StarProteus"), Is.True);
            var proteusRadius = sector.StarSystem.Star.VisualRadius; // SCM
            Assert.That(sector.StarSystem.AsteroidBelt, Is.Not.Null);
            Assert.That(sector.StarSystem.Planets, Is.SameAs(planets));
            Assert.That(stars.SetStar((map.MapUid, sector), "BlackHoleB"), Is.True);
            Assert.That(sector.StarSystem.AsteroidBelt, Is.Null);
            Assert.That(sector.StarSystem.Star.Name, Is.EqualTo("Ральджин"));
            var reference = sector.StarSystem.Star;
            Assert.That(stars.SetStar((map.MapUid, sector), "BlackHoleDebris"), Is.True);
            Assert.That(sector.StarSystem.Star.Name, Is.EqualTo("Тартар"));
            Assert.That(sector.StarSystem.Star.VisualRadius, Is.EqualTo(reference.VisualRadius * 0.5f));
            Assert.That(sector.StarSystem.Star.SolarMass, Is.EqualTo(reference.SolarMass));
            // SCM-start
            Assert.That(stars.SetStar((map.MapUid, sector), "StarGalaxy"), Is.True);
            Assert.That(sector.StarSystem.Star.VisualRadius, Is.EqualTo(proteusRadius));
            Assert.That(sector.StarSystem.AsteroidBelt, Is.Null);
            // SCM-end
            Assert.That(pair.Server.EntMan.Count<Content.Server.Shuttles.Components.FTLBeaconComponent>(), Is.EqualTo(count));
        });
        await pair.Client.WaitAssertion(() =>
        {
            var prototypes = pair.Client.ResolveDependency<IPrototypeManager>();
            ProtoId<ShaderPrototype> diskShader = "ProteusAsteroidBelt";
            AssertUniforms(prototypes.Index(diskShader),
                ("parallaxCenter", "Vec2"), ("parallaxFactor", "Float"), ("axialScale", "Float"),
                ("rotationAngle", "Float"), ("useFov", "Bool"), ("fovDepth", "Sampler2D"),
                ("protostarGlowStrength", "Float"), ("protostarFlowSpeed", "Float"),
                ("starRadius", "Float"), ("protostarCoreScale", "Float"));
            foreach (var variant in Variants)
            {
                var star = new Star(prototypes.Index<StarTypePrototype>(variant.Id), prototypes);
                var lensing = variant.Id.StartsWith("BlackHole", StringComparison.Ordinal);
                var prototype = prototypes.Index<ShaderPrototype>(star.Shader);
                AssertUniforms(prototype,
                    ("starWorldPos", "Vec2"), ("starRadius", "Float"), ("starColor", "Vec3"),
                    ("starLuminosity", "Float"), ("rotationAngle", "Float"),
                    ("viewportMin", "Vec2"), ("viewportSize", "Vec2"), ("parallaxCenter", "Vec2"),
                    ("hasRings", "Bool"), ("ringsRadiusInner", "Float"), ("ringsRadiusOuter", "Float"),
                    ("ringsBandFrequency", "Float"), ("ringsColor1", "Vec3"), ("ringsColor2", "Vec3"),
                    ("ringsColor3", "Vec3"), ("useFov", "Bool"), ("fovDepth", "Sampler2D"));
                // SCM-start
                if (variant.Id == "StarGalaxy")
                    AssertUniforms(prototype, ("scopePixelWidth", "Float"), ("fovOrigin", "Vec2"),
                        ("parallaxFactor", "Float"), ("solarRadiusFactor", "Float"), ("noise_tex", "Sampler2D"));
                // SCM-end
                if (lensing)
                    AssertUniforms(prototype,
                        ("SCREEN_TEXTURE", "Sampler2D"), ("hasBackground", "Bool"),
                        ("worldToScreenX", "Vec2"), ("worldToScreenY", "Vec2"),
                        ("parallaxFactor", "Float"), ("solarRadiusFactor", "Float"), ("effectRadius", "Float"),
                        ("diskOuterColor", "Vec3"), ("diskInnerColor", "Vec3"),
                        ("debrisField", "Bool"), ("scopePixelWidth", "Float"));
                var overlay = new StarOverlay(pair.Client.EntMan, prototypes);
                using var shader = (ShaderInstance?) typeof(StarOverlay)
                    .GetMethod("SetupStarShader", PrivateInstance)!.Invoke(overlay, new object[] { star });
                Assert.That(shader, Is.Not.Null);
                typeof(StarOverlay).GetField("_star", PrivateInstance)!.SetValue(overlay, star);
                // Supernova copies the screen only during its moving pulse.
                if (variant.Id != "StarSupernova")
                    Assert.That(overlay.RequestScreenTexture, Is.EqualTo(lensing));
                overlay.ResetShader();
                Assert.That(overlay.RequestScreenTexture, Is.False);
                overlay.Dispose();
            }
        });
        await pair.CleanReturnAsync();
    }

    // Headless rendering accepts unknown parameters; inspect parsed shader declarations instead.
    private static void AssertUniforms(ShaderPrototype prototype, params (string Name, string Type)[] expected)
    {
        var parsed = typeof(ShaderPrototype).GetProperty("_parsed", PrivateInstance)!.GetValue(prototype);
        Assert.That(parsed, Is.Not.Null);
        var uniforms = (IDictionary) parsed!.GetType().GetProperty("Uniforms")!.GetValue(parsed)!;
        foreach (var (name, type) in expected)
        {
            Assert.That(uniforms.Contains(name), Is.True, $"{prototype.ID} is missing {name}");
            var uniform = uniforms[name]!;
            var fullType = uniform.GetType().GetProperty("Type")!.GetValue(uniform)!;
            Assert.That(fullType.GetType().GetProperty("Type")!.GetValue(fullType)!.ToString(), Is.EqualTo(type));
        }
    }
}
