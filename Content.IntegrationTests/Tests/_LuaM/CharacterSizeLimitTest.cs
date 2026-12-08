#nullable enable
using System.Numerics;
using Content.Client.Humanoid;
using Content.Shared.Humanoid;
using Content.Shared.Humanoid.Prototypes;
using Content.Shared.Preferences;
using Robust.Client.GameObjects;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

/// <summary>
/// A profile loaded from a file used to keep any height and width, past the limits of the editor sliders.
/// </summary>
[TestFixture]
public sealed class CharacterSizeLimitTest
{
    [Test]
    public async Task SizeIsClampedOnValidation()
    {
        await using var pair = await PoolManager.GetServerClient();
        var server = pair.Server;

        await server.WaitAssertion(() =>
        {
            var appearance = HumanoidCharacterAppearance.DefaultWithSpecies("Human");

            var huge = HumanoidCharacterAppearance.EnsureValid(appearance.WithHeight(5f).WithWidth(0.1f), "Human", Sex.Male);
            Assert.That(huge.Height, Is.EqualTo(HumanoidCharacterAppearance.MaxSize));
            Assert.That(huge.Width, Is.EqualTo(HumanoidCharacterAppearance.MinSize));

            var broken = HumanoidCharacterAppearance.EnsureValid(appearance.WithHeight(float.NaN).WithWidth(float.PositiveInfinity), "Human", Sex.Male);
            Assert.That(broken.Height, Is.EqualTo(1f));
            Assert.That(broken.Width, Is.EqualTo(1f));

            var normal = HumanoidCharacterAppearance.EnsureValid(appearance.WithHeight(1.1f).WithWidth(0.9f), "Human", Sex.Male);
            Assert.That(normal.Height, Is.EqualTo(1.1f));
            Assert.That(normal.Width, Is.EqualTo(0.9f));
        });

        await pair.CleanReturnAsync();
    }

    [TestCase("Dwarf", 0.9f, 0.72f)]
    [TestCase("Human", 0.9f, 0.9f)]
    [TestCase("Felinid", 0.9f, 0.9f)]
    [TestCase("Avali", 0.9f, 0.9f)]
    [TestCase("Tajaran", 0.9f, 0.9f)]
    [TestCase("Oni", 0.9f, 0.9f)]
    public async Task OnlyDwarfSizeIsRelativeToSpriteScale(string species, float width, float height)
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true });
        var server = pair.Server;
        var client = pair.Client;
        var map = await pair.CreateTestMap();
        var expected = new Vector2(width, height);

        var profile = HumanoidCharacterProfile.DefaultWithSpecies(species);
        profile = profile.WithCharacterAppearance(profile.Appearance.WithHeight(0.9f).WithWidth(0.9f));

        EntityUid mob = default;
        await server.WaitPost(() =>
        {
            var proto = server.ProtoMan.Index<SpeciesPrototype>(species);
            mob = server.EntMan.SpawnEntity(proto.Prototype, map.GridCoords);
            server.System<SharedHumanoidAppearanceSystem>().LoadProfile(mob, profile);
            server.PlayerMan.SetAttachedEntity(pair.Player!, mob);
        });
        await pair.RunTicksSync(10);

        await client.WaitAssertion(() =>
        {
            AssertScale(client.EntMan, client.EntMan.GetEntity(server.EntMan.GetNetEntity(mob)), expected);

            var proto = client.ProtoMan.Index<SpeciesPrototype>(species);
            var doll = client.EntMan.SpawnEntity(proto.DollPrototype, MapCoordinates.Nullspace);
            client.System<HumanoidAppearanceSystem>().LoadProfile(doll, profile);
            AssertScale(client.EntMan, doll, expected);
            client.EntMan.DeleteEntity(doll);
        });

        await server.WaitPost(() => server.PlayerMan.SetAttachedEntity(pair.Player!, null));
        await pair.CleanReturnAsync();
    }

    private static void AssertScale(IEntityManager entMan, EntityUid uid, Vector2 expected)
    {
        var scale = entMan.GetComponent<SpriteComponent>(uid).Scale;
        Assert.That(scale.X, Is.EqualTo(expected.X).Within(0.001f));
        Assert.That(scale.Y, Is.EqualTo(expected.Y).Within(0.001f));
    }
}
