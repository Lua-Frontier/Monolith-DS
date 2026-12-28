// SCM-start
using System.IO;
using System.Text;
using Content.Client.Guidebook;
using Content.IntegrationTests.Pair;
using Content.Server.Administration.Managers;
using Robust.Server.Console;
using Robust.Shared.Log;
using Robust.Shared.Network;
// SCM-end
using Content.Shared.Tag;
using Robust.Client.Upload.Commands;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using Robust.Shared.Upload;

namespace Content.IntegrationTests.Tests.PrototypeTests;

public sealed class PrototypeUploadTest
{
    public const string IdA = "UploadTestPrototype";
    public const string IdB = $"{IdA}NoParent";
    public const string IdC = $"{IdA}Abstract";
    public const string IdD = $"{IdA}UploadedParent";

    // SCM-start
    private const string LocalizedId = "HardpointUniversalSuperheavy";
    private const string Child = $"{IdB}Child";

    private const string File = $@"
- type: entity
  parent: BaseStructure # BaseItem can cause AllItemsHaveSpritesTest to fail
  id: {IdA}

- type: entity
  id: {IdB}
  name: original
  description: original description
  components:
  - type: Firelock
    pressureThreshold: 42
  - type: OnUseTimerTrigger
    delayOptions: []

- type: entity
  id: {Child}
  parent: {IdB}

- type: entity
  id: {IdC}
  abstract: true
  components:
  - type: Tag

- type: entity
  id: {IdD}
  parent: {IdC}
";

    private const string Edit = $"""
        - type: entity
          id: {IdB}
          localizationId: ent-{LocalizedId}
        """;
    // SCM-end

    [Test]
    [TestOf(typeof(LoadPrototypeCommand))]
    public async Task TestFileUpload()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings {Connected = true});
        var sCompFact = pair.Server.ResolveDependency<IComponentFactory>();
        var cCompFact = pair.Client.ResolveDependency<IComponentFactory>();

        Assert.That(!pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdA, out _));
        Assert.That(!pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdB, out _));
        Assert.That(!pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdC, out _));
        Assert.That(!pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdD, out _));

        Assert.That(!pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdA, out _));
        Assert.That(!pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdB, out _));
        Assert.That(!pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdC, out _));
        Assert.That(!pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdD, out _));

        // SCM-start
        var audit = await Upload(pair, File, "accepted");
        Assert.That(audit, Does.Contain($"entity:{IdA}"));
        Assert.That(audit, Does.Contain($"entity:{IdD}"));
        // SCM-end

        Assert.That(pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdA, out var sProtoA));
        Assert.That(pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdB, out var sProtoB));
        Assert.That(!pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdC, out _));
        Assert.That(pair.Server.ProtoMan.TryIndex<EntityPrototype>(IdD, out var sProtoD));

        Assert.That(pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdA, out var cProtoA));
        Assert.That(pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdB, out var cProtoB));
        Assert.That(!pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdC, out _));
        Assert.That(pair.Client.ProtoMan.TryIndex<EntityPrototype>(IdD, out var cProtoD));

        // Arbitrarily choosing TagComponent to check that inheritance works for uploaded prototypes.

        await pair.Server.WaitPost(() =>
        {
            Assert.That(sProtoA!.TryComp<TagComponent>(out _, sCompFact), Is.True);
            Assert.That(sProtoB!.TryComp<TagComponent>(out _, sCompFact), Is.False);
            Assert.That(sProtoD!.TryComp<TagComponent>(out _, sCompFact), Is.True);
        });

        await pair.Client.WaitPost(() =>
        {
            Assert.That(cProtoA!.TryComp<TagComponent>(out _, cCompFact), Is.True);
            Assert.That(cProtoB!.TryComp<TagComponent>(out _, cCompFact), Is.False);
            Assert.That(cProtoD!.TryComp<TagComponent>(out _, cCompFact), Is.True);
        });

        // SCM-start
        // Warm both caches before changing only the parent to use an existing Fluent message.
        await pair.Server.WaitAssertion(() => CheckNames(pair.Server.ProtoMan, false));
        await pair.Client.WaitAssertion(() =>
        {
            CheckNames(pair.Client.ProtoMan, false);
            var guide = pair.Client.System<GuidebookDataSystem>();
            Assert.That(guide.TryGetValue(Child, "Firelock", "PressureThreshold", out var pressure), Is.True);
            Assert.That(pressure, Is.EqualTo(42f));
            Assert.That(guide.TryGetValue(Child, "OnUseTimerTrigger", "ShortestDelayOption", out var delay), Is.True);
            Assert.That(delay, Is.Null);
        });
        var failureLevel = pair.ServerLogHandler.FailureLevel;
        try
        {
            pair.ServerLogHandler.FailureLevel = LogLevel.Fatal;
            var rejected = await Upload(pair, $"- type: entity\n  id: {IdB}\n  save: invalid", "rejected");
            Assert.That(rejected, Does.Contain($"entity:{IdB}").And.Contain("rollback=scoped").And.Contain("reason="));
        }
        finally
        {
            pair.ServerLogHandler.FailureLevel = failureLevel;
        }

        Assert.That(pair.Server.ProtoMan.Index<EntityPrototype>(IdB), Is.SameAs(sProtoB));
        Assert.That(pair.Client.ProtoMan.Index<EntityPrototype>(IdB), Is.SameAs(cProtoB));
        await Upload(pair, Edit, "accepted");
        await pair.Server.WaitAssertion(() => CheckNames(pair.Server.ProtoMan, true));
        await pair.Client.WaitAssertion(() =>
        {
            CheckNames(pair.Client.ProtoMan, true);
            var guide = pair.Client.System<GuidebookDataSystem>();
            Assert.That(guide.TryGetValue(Child, "Firelock", "PressureThreshold", out _), Is.False);
        });
        // SCM-end

        await pair.CleanReturnAsync();
    }

    // SCM-start
    private static void CheckNames(IPrototypeManager prototypes, bool edited)
    {
        var localized = prototypes.Index<EntityPrototype>(LocalizedId);
        var name = edited ? localized.Name : "original";
        var description = edited ? localized.Description : "original description";
        Assert.That(name, Is.Not.Empty);
        Assert.That(description, Is.Not.Empty);
        foreach (var id in new[] { IdB, Child })
        {
            var proto = prototypes.Index<EntityPrototype>(id);
            Assert.That(proto.Name, Is.EqualTo(name), id);
            Assert.That(proto.Description, Is.EqualTo(description), id);
        }
    }

    [Test]
    public async Task DeniedUploadIsLoggedAndDisconnected()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var server = pair.Server;
        var sender = pair.Player!;
        await server.WaitAssertion(() =>
        {
            server.ResolveDependency<IAdminManager>().DeAdmin(sender);
            Assert.That(server.ResolveDependency<IConGroupController>().CanCommand(sender, "loadprototype"), Is.False);
        });

        const string id = "UploadDenied";
        var audit = await Upload(pair, $"- type: entity\n  id: {id}\n  name: тест", "denied");
        Assert.That(audit, Does.Not.Contain(id));
        Assert.That(pair.Client.ResolveDependency<IClientNetManager>().IsConnected, Is.False);
        Assert.That(server.ProtoMan.HasMapping<EntityPrototype>(id), Is.False);
        Assert.That(pair.Client.ProtoMan.HasMapping<EntityPrototype>(id), Is.False);
        await pair.CleanReturnAsync();
    }

    private static async Task<string> Upload(TestPair pair, string yaml, string result)
    {
        var sender = pair.Player!;
        var uploads = pair.Client.ResolveDependency<IGamePrototypeLoadManager>();
        var log = pair.Server.ResolveDependency<ILogManager>().GetSawmill("adminbus");
        var level = log.Level;
        using var output = new StringWriter();
        var handler = new PoolTestLogHandler(null);
        handler.ActivateContext(output);
        log.AddHandler(handler);
        try
        {
            log.Level = LogLevel.Info;
            await pair.Client.WaitPost(() => uploads.SendGamePrototype(yaml));
            await pair.RunTicksSync(10);
            var audit = output.ToString();
            Assert.That(audit, Does.Contain($"result={result}"));
            Assert.That(audit, Does.Contain(sender.Name));
            Assert.That(audit, Does.Contain(sender.UserId.ToString()));
            Assert.That(audit, Does.Contain($"bytes={Encoding.UTF8.GetByteCount(yaml)}"));
            return audit;
        }
        finally
        {
            log.RemoveHandler(handler);
            log.Level = level;
        }
    }
    // SCM-end
}
