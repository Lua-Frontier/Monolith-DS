#nullable enable
using System.Collections.Generic;
using System.Numerics;
using Content.IntegrationTests.Tests._WG.Planets;
using Content.Server.Radio;
// SCM-start
using Content.Server.Construction;
using Content.Server.Power.Components;
using Content.Server.Radio.Components;
using Content.Shared._SCM.Radio;
using Content.Shared.Chat;
using Content.Shared.Radio.Components;
using Robust.Shared.EntitySerialization.Systems;
using Robust.Shared.Utility;
// SCM-end
using Content.Server.Radio.EntitySystems;
using Content.Shared._WG.Planets;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Reflection;

namespace Content.IntegrationTests.Tests._SCM;

/// <summary>
/// Связь между слоями планеты и сектором до и после ремонта мачты.
/// </summary>
[TestFixture]
public sealed class PlanetRadioTest
{
    [TestPrototypes]
    private const string Prototypes = @"
- type: entity
  id: SCMPlanetRadioTestSet
  components:
  - type: ActiveRadio
    channels:
    - Traffic
    - Common
    - Handheld

- type: entity
  parent: SCMPlanetRadioTestSet
  id: SCMPlanetRadioTestExempt
  components:
  - type: TelecomExempt
";

    // SCM-start
    [Test]
    public async Task RepairedOutpostConnectsOnlyItsOwnPlanetWhilePowered()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var construction = server.System<ConstructionSystem>();
        var radio = server.System<RadioSystem>();
        var listener = server.System<PlanetRadioTestSystem>();
        var ground = EntityUid.Invalid;
        var outpost = EntityUid.Invalid;

        EntityUid FindMast(string id)
        {
            var query = entities.AllEntityQueryEnumerator<MetaDataComponent, TransformComponent>();
            while (query.MoveNext(out var uid, out var meta, out var transform))
            {
                if (transform.GridUid == outpost && meta.EntityPrototype?.ID == id)
                    return uid;
            }

            throw new AssertionException($"Missing {id} on comms outpost.");
        }

        await server.WaitAssertion(() =>
        {
            ground = maps.CreateMap(out var id);
            Assert.That(server.System<MapLoaderSystem>().TryLoadGrid(id,
                new ResPath("/Maps/_WG/PlanetComms/comms_outpost.yml"), out var grid), Is.True);
            outpost = grid!.Value.Owner;
            Assert.That(construction.ChangeNode(FindMast("WGMassTransceiverBroken"), null, "working"), Is.True);
        });

        // Let the outpost's own generators, substation and APC power the repaired mast.
        await server.WaitRunTicks(pair.SecondsToTicks(5));
        await server.WaitAssertion(() =>
        {
            var mast = FindMast("WGMassTransceiver");
            var power = entities.GetComponent<ApcPowerReceiverComponent>(mast);
            Assert.That(power.Powered, Is.True, "The outpost should power the mast after repair.");

            var air = maps.CreateMap(out _);
            var other = maps.CreateMap(out _);
            var sector = maps.CreateMap(out _);
            entities.EnsureComponent<WGPlanetLayerComponent>(ground).Network = entities.GetNetEntity(ground);
            entities.EnsureComponent<WGPlanetLayerComponent>(air).Network = entities.GetNetEntity(ground);
            entities.EnsureComponent<WGPlanetLayerComponent>(other).Network = entities.GetNetEntity(other);
            EntityUid Set(EntityUid map) => entities.SpawnEntity("SCMPlanetRadioTestSet", new EntityCoordinates(map, Vector2.Zero));
            var surfaceSet = Set(ground);
            var airSet = Set(air);
            var otherSet = Set(other);
            var sectorSet = Set(sector);

            bool ReachesSector(EntityUid source, string channel)
            {
                listener.Heard.Clear();
                radio.SendRadioMessage(source, "outpost test", channel, source);
                return listener.Heard.Contains(sectorSet);
            }

            Assert.That(ReachesSector(surfaceSet, "Common"), Is.True);
            Assert.That(ReachesSector(airSet, "Handheld"), Is.True);
            Assert.That(ReachesSector(otherSet, "Common"), Is.False);
            Assert.That(ReachesSector(surfaceSet, "Traffic"), Is.False);
            Assert.That(listener.Heard, Does.Contain(airSet).And.Not.Contain(otherSet));
            power.Powered = false;
            Assert.That(ReachesSector(airSet, "Common"), Is.False);
            power.Powered = true;
            Assert.That(ReachesSector(airSet, "Common"), Is.True);
            Assert.That(construction.ChangeNode(mast, null, "broken"), Is.True);
            Assert.That(ReachesSector(surfaceSet, "Common"), Is.False);
            listener.Heard.Clear();
        });
        await pair.CleanReturnAsync();
    }

    [Test]
    public async Task IpcCanToggleBuiltInRadioWithoutAHeadset()
    {
        await using var pair = await PoolManager.GetServerClient();
        var map = await pair.CreateTestMap();
        var entities = pair.Server.EntMan;
        await pair.Server.WaitAssertion(() =>
        {
            var ipc = entities.SpawnEntity("MobIPC", map.GridCoords);
            Assert.That(entities.HasComponent<HeadsetComponent>(ipc), Is.False);
            entities.GetComponent<EncryptionKeyHolderComponent>(ipc).Channels.Add("Common");
            var transmitter = entities.GetComponent<IntrinsicRadioTransmitterComponent>(ipc);
            var receiver = entities.GetComponent<ActiveRadioComponent>(ipc);

            foreach (var enabled in new[] { false, true })
            {
                var message = new HeadsetChannelToggleMessage("Common", enabled)
                    { Actor = ipc, UiKey = HeadsetChannelsUiKey.Key };
                entities.EventBus.RaiseLocalEvent(ipc, (object) message);
                Assert.That(transmitter.Channels.Contains(SharedChatSystem.CommonChannel), Is.EqualTo(enabled));
                Assert.That(receiver.Channels.Contains(SharedChatSystem.CommonChannel), Is.EqualTo(enabled));
            }
        });
        await pair.CleanReturnAsync();
    }
    // SCM-end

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

                var groundSet = entMan.SpawnEntity("SCMPlanetRadioTestSet", new MapCoordinates(Vector2.Zero, groundId));
                var groundExempt = entMan.SpawnEntity("SCMPlanetRadioTestExempt", new MapCoordinates(new Vector2(1f, 0f), groundId));
                var airSet = entMan.SpawnEntity("SCMPlanetRadioTestSet", new MapCoordinates(new Vector2(3f, 0f), airId));
                var sectorSet = entMan.SpawnEntity("SCMPlanetRadioTestExempt", new MapCoordinates(Vector2.Zero, sectorId));

                // Ближний канал с земли: без телеком-сервера, слышит и воздушный слой, сектор — нет
                listener.Heard.Clear();
                radio.SendRadioMessage(groundSet, "scm-planet-radio-test-1", "Traffic", groundSet);
                Assert.That(listener.Heard, Does.Contain(airSet), "The air layer of the same planet should hear the short band.");
                Assert.That(listener.Heard, Does.Not.Contain(sectorSet), "The sector should not hear the planet's short band.");

                // Общий канал с планеты не уходит даже с рации, которой не нужен сервер
                listener.Heard.Clear();
                radio.SendRadioMessage(groundExempt, "scm-planet-radio-test-2", "Common", groundExempt);
                Assert.That(listener.Heard, Is.Empty, "Only the short band should transmit under the planet sky.");

                // Общий канал из сектора на планете слышен
                listener.Heard.Clear();
                radio.SendRadioMessage(sectorSet, "scm-planet-radio-test-3", "Common", sectorSet);
                Assert.That(listener.Heard, Does.Contain(groundSet).And.Contain(airSet), "Radios on the planet should still hear the sector.");

                // Ближний канал сектора до планеты не доходит
                listener.Heard.Clear();
                radio.SendRadioMessage(sectorSet, "scm-planet-radio-test-4", "Traffic", sectorSet);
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
        SubscribeLocalEvent<ActiveRadioComponent, RadioReceiveEvent>(OnReceive); // SCM
    }

    private void OnReceive(Entity<ActiveRadioComponent> receiver, ref RadioReceiveEvent args) // SCM
    {
        Heard.Add(receiver.Owner); // SCM
    }
}
