#nullable enable
using System.Collections.Generic;
using System.Linq;
using Content.IntegrationTests.Tests.Interaction;
using Content.Server.NodeContainer.Nodes;
using Content.Server.Rotatable;
using Content.Shared.Atmos;
using Content.Shared.Atmos.Components;
using Content.Shared.Construction.Prototypes;
using Content.Shared.NodeContainer;
using Content.Shared.RCD;
using Content.Shared.RCD.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Prototypes;

namespace Content.IntegrationTests.Tests._LuaM;

public sealed class AtmosDevicePipeLayerTest : InteractionTest
{
    private static readonly string[] Devices =
    [
        "GasPort",
        "GasDualPortVentPump",
        "GasVentPump",
        "GasPassiveVent",
        "GasVentScrubber",
        "GasOutletInjector",
        "GasFilter",
        "GasFilterFlipped",
        "GasFilterInline",
        "GasMixer",
        "GasMixerFlipped",
        "PressureControlledValve",
        "GasPressurePump",
    ];

    private void AssertLayer(EntityUid uid, AtmosPipeLayer layer)
    {
        Assert.That(SEntMan.GetComponent<AtmosPipeLayersComponent>(uid).CurrentPipeLayer, Is.EqualTo(layer), SEntMan.ToPrettyString(uid).ToString());
        var pipes = SEntMan.GetComponent<NodeContainerComponent>(uid).Nodes.Values.OfType<PipeNode>().ToList();
        Assert.That(pipes, Is.Not.Empty);
        Assert.That(pipes.Select(p => p.CurrentPipeLayer), Is.All.EqualTo(layer), SEntMan.ToPrettyString(uid).ToString());
    }

    [Test]
    [TestCaseSource(nameof(Devices))]
    public async Task ScrewdriverCyclesLayers(string device)
    {
        await SpawnTarget(device);
        AssertAnchored();

        foreach (var layer in new[] { AtmosPipeLayer.Secondary, AtmosPipeLayer.Tertiary, AtmosPipeLayer.Primary })
        {
            await InteractUsing(Screw);
            AssertPrototype(device);
            AssertLayer(STarget!.Value, layer);
        }
    }

    [Test]
    [TestCaseSource(nameof(Devices))]
    [TestCase("GasThermoMachineFreezer")]
    [TestCase("GasThermoMachineHeater")]
    [TestCase("BaseGasCondenser")]
    [TestCase("GasRecycler")]
    public async Task ScrewdriverReconnectsToPipeOnSameLayer(string device)
    {
        var target = Transform.WithEntityId(SEntMan.GetCoordinates(TargetCoords), MapData.Grid.Owner);
        var south = new EntityCoordinates(target.EntityId, target.Position - new System.Numerics.Vector2(0, 1));
        await SetTile(Plating, SEntMan.GetNetCoordinates(south), MapData.Grid);

        var pipes = new[]
        {
            await SpawnEntity("GasPipeStraight", south),
            await SpawnEntity("GasPipeStraightAlt1", south),
            await SpawnEntity("GasPipeStraightAlt2", south),
        };

        await SpawnTarget(device);
        await RunTicks(5);

        for (var layer = 0; layer < 3; layer++)
        {
            if (layer > 0)
            {
                // machines also toggle their maintenance panel with the same click
                await InteractUsing(Screw, awaitDoAfters: false);
                await AwaitDoAfters(2);
            }
            await RunTicks(5);

            AssertLayer(STarget!.Value, (AtmosPipeLayer) layer);
            AssertAnchored();
            var node = SEntMan.GetComponent<NodeContainerComponent>(STarget.Value).Nodes.Values.OfType<PipeNode>()
                .Single(n => n.CurrentPipeDirection.HasDirection(PipeDirection.South));
            Assert.That(node.NodeGroup, Is.Not.Null);

            for (var i = 0; i < 3; i++)
            {
                var pipe = SEntMan.GetComponent<NodeContainerComponent>(pipes[i]).Nodes.Values.OfType<PipeNode>().Single();
                Assert.That(pipe.NodeGroup == node.NodeGroup, Is.EqualTo(i == layer), $"{device}: device layer {layer}, pipe layer {i}");
            }
        }
    }

    [Test]
    [TestCaseSource(nameof(Devices))]
    public async Task ConstructionMenuOffersLayers(string device)
    {
        var recipe = ProtoMan.Index<ConstructionPrototype>(device);
        Assert.That(recipe.PlacementMode, Is.EqualTo("AlignAtmosPipeLayers"));
        Assert.That(recipe.AlternativePrototypes, Has.Length.EqualTo(3));

        for (var i = 0; i < 3; i++)
        {
            var alternative = recipe.AlternativePrototypes[i];
            Assert.That(ProtoMan.Index(alternative).AlternativePrototypes, Is.EqualTo(recipe.AlternativePrototypes));

            await StartConstruction(alternative);
            await InteractUsing(Steel, 5);
            AssertPrototype(alternative);
            AssertLayer(STarget!.Value, (AtmosPipeLayer) i);
            await Delete(STarget!.Value);
            await DeleteHeldEntity();
        }
    }

    [Test]
    public async Task RpdOffersLayersForEveryDevice()
    {
        await Server.WaitAssertion(() =>
        {
            var rcd = SEntMan.System<RCDSystem>();
            var found = new List<string>();

            foreach (var recipe in ProtoMan.EnumeratePrototypes<RCDPrototype>())
            {
                if (recipe.Mode != RcdMode.ConstructObject
                    || recipe.Prototype is not { } id
                    || !ProtoMan.TryIndex<EntityPrototype>(id, out var proto)
                    || !proto.TryGetComponent<AtmosPipeLayersComponent>(out var layers, Factory)
                    || layers.PipeLayersLocked
                    || layers.NumberOfPipeLayers <= 1)
                    continue;

                found.Add(id);
                for (var i = 0; i < layers.NumberOfPipeLayers; i++)
                {
                    var layered = rcd.GetLayeredPrototype(id, (AtmosPipeLayer) i);
                    var uid = SEntMan.SpawnAtPosition(layered, SEntMan.GetCoordinates(TargetCoords));
                    AssertLayer(uid, (AtmosPipeLayer) i);
                    SEntMan.DeleteEntity(uid);
                }
            }

            Assert.That(found, Is.SupersetOf(new[] { "GasPort", "GasMixer", "GasFilter", "GasVentPump", "GasVentScrubber" }));
        });
    }

    [Test]
    [TestCase("GasMixer", "GasMixerFlipped")]
    [TestCase("GasFilterAlt2", "GasFilterFlippedAlt2")]
    public async Task FlippingKeepsLayer(string device, string flipped)
    {
        await SpawnTarget(device);
        await Server.WaitAssertion(() =>
        {
            var old = STarget!.Value;
            var xform = SEntMan.GetComponent<TransformComponent>(old);
            SEntMan.System<Content.Server.Atmos.EntitySystems.AtmosPipeLayersSystem>()
                .SetPipeLayer((old, SEntMan.GetComponent<AtmosPipeLayersComponent>(old)), AtmosPipeLayer.Tertiary);
            var grid = xform.GridUid;

            SEntMan.System<RotatableSystem>().Flip(old, SEntMan.GetComponent<FlippableComponent>(old));

            var query = SEntMan.EntityQueryEnumerator<FlippableComponent, TransformComponent>();
            var count = 0;
            while (query.MoveNext(out var uid, out _, out var other))
            {
                if (uid == old || other.GridUid != grid)
                    continue;
                count++;
                Assert.That(SEntMan.GetComponent<MetaDataComponent>(uid).EntityPrototype?.ID, Is.EqualTo(flipped));
                AssertLayer(uid, AtmosPipeLayer.Tertiary);
            }
            Assert.That(count, Is.EqualTo(1));
        });
    }
}
