#nullable enable
using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server.Radio;
using Content.Server.Radio.EntitySystems;
using Content.Shared._WG.Planets;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Reflection;

namespace Content.IntegrationTests.Tests._LuaM;

/// <summary>
/// Под небом планеты рации слышат сектор, но передают только по ближнему каналу, и слышат его на всех слоях этой планеты.
/// </summary>
[TestFixture]
public sealed class PlanetRadioTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: LuaMPlanetRadioTestSet
  components:
  - type: ActiveRadio
    channels:
    - Traffic
    - Common

- type: entity
  parent: LuaMPlanetRadioTestSet
  id: LuaMPlanetRadioTestExempt
  components:
  - type: TelecomExempt
";

    [Test]
    public async Task ShortBandOnlyUnderThePlanetSky()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entMan = server.EntMan;

        await PlanetFixture.EnableFeature(pair);
        var layers = await PlanetFixture.BuildStandalone(pair);
        var listener = server.System<PlanetRadioTestSystem>();

        try
        {
            await server.WaitAssertion(() =>
            {
                var radio = server.System<RadioSystem>();
                var ground = layers[0];
                var air = layers[1];
                Assert.That(entMan.HasComponent<WGPlanetLayerComponent>(air) && !entMan.HasComponent<WGOrbitLayerComponent>(air),
                    "The second layer should be an air layer under the sky.");

                server.System<SharedMapSystem>().CreateMap(out var sectorId);
                var groundId = entMan.GetComponent<MapComponent>(ground).MapId;
                var airId = entMan.GetComponent<MapComponent>(air).MapId;

                var groundSet = entMan.SpawnEntity("LuaMPlanetRadioTestSet", new MapCoordinates(Vector2.Zero, groundId));
                var groundExempt = entMan.SpawnEntity("LuaMPlanetRadioTestExempt", new MapCoordinates(new Vector2(1f, 0f), groundId));
                var airSet = entMan.SpawnEntity("LuaMPlanetRadioTestSet", new MapCoordinates(new Vector2(3f, 0f), airId));
                var sectorSet = entMan.SpawnEntity("LuaMPlanetRadioTestExempt", new MapCoordinates(Vector2.Zero, sectorId));

                // Ближний канал с земли: без телеком-сервера, слышит и воздушный слой, сектор — нет
                listener.Heard.Clear();
                radio.SendRadioMessage(groundSet, "luam-planet-radio-test-1", "Traffic", groundSet);
                Assert.That(listener.Heard, Does.Contain(airSet), "The air layer of the same planet should hear the short band.");
                Assert.That(listener.Heard, Does.Not.Contain(sectorSet), "The sector should not hear the planet's short band.");

                // Общий канал с планеты не уходит даже с рации, которой не нужен сервер
                listener.Heard.Clear();
                radio.SendRadioMessage(groundExempt, "luam-planet-radio-test-2", "Common", groundExempt);
                Assert.That(listener.Heard, Is.Empty, "Only the short band should transmit under the planet sky.");

                // Общий канал из сектора на планете слышен
                listener.Heard.Clear();
                radio.SendRadioMessage(sectorSet, "luam-planet-radio-test-3", "Common", sectorSet);
                Assert.That(listener.Heard, Does.Contain(groundSet).And.Contain(airSet), "Radios on the planet should still hear the sector.");

                // Ближний канал сектора до планеты не доходит
                listener.Heard.Clear();
                radio.SendRadioMessage(sectorSet, "luam-planet-radio-test-4", "Traffic", sectorSet);
                Assert.That(listener.Heard, Does.Not.Contain(groundSet).And.Not.Contain(airSet), "The sector's short band should not reach the planet.");
            });
        }
        finally
        {
            listener.Heard.Clear();
            await PlanetFixture.Teardown(pair, layers);
        }

        await pair.CleanReturnAsync();
    }
}

/// <summary>Записывает рации, до которых дошло сообщение (прошли дальность и проверку сервера).</summary>
[Reflect(false)]
public sealed class PlanetRadioTestSystem : EntitySystem
{
    public readonly HashSet<EntityUid> Heard = new();

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<RadioReceiveAttemptEvent>(OnReceiveAttempt);
    }

    private void OnReceiveAttempt(ref RadioReceiveAttemptEvent args)
    {
        Heard.Add(args.RadioReceiver);
    }
}
