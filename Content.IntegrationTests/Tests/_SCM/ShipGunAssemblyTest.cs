#nullable enable
using Content.IntegrationTests.Tests.Interaction;
using Content.Server._SCM.ShipGunAssembly;

namespace Content.IntegrationTests.Tests._SCM;

/// <summary>
/// Builds ship weapons from their frames: the frame turns into the weapon body on the first barrel,
/// and into the weapon itself after the last step, which has to stay in the world.
/// </summary>
public sealed class ShipGunAssemblyTest : InteractionTest
{
    private const string Plasteel = "Plasteel";
    private const string CableMv = "CableMV";
    private const string CableHv = "CableHV";
    private const string Module = "SCMShipGunFireControlModule";

    [Test]
    public async Task AssembleL85()
    {
        await SpawnTarget("SCMShipGunFrameLightBallistic");
        await Interact(Wrench);
        AssertAnchored();

        await InteractUsing("SCMShipGunBarrelL85");
        AssertPrototype("SCMShipGunUnfinishedL85");

        await Interact("SCMShipGunBarrelL85", "SCMShipGunChargerMk1", Module);
        await InteractUsing(Steel, 5);
        await InteractUsing(Cable, 5);
        await Interact(Screw, Weld);

        await AssertWeaponStays("WeaponTurretL85Autocannon");
    }

    [Test]
    public async Task AssembleHydra()
    {
        await SpawnTarget("SCMShipGunFrameHeavyArtillery");
        await Interact(Wrench);
        AssertAnchored();

        await InteractUsing("SCMShipGunBarrelHydra");
        AssertPrototype("SCMShipGunUnfinishedHydra");

        await Interact("SCMShipGunBarrelHydra", "SCMShipGunBarrelHydra", "SCMShipGunChargerMk4", Module, Module);
        await InteractUsing(Plasteel, 20);
        await InteractUsing(CableHv, 20);
        await Interact(Screw, Weld);

        await AssertWeaponStays("WeaponTurretHydra");
    }

    [Test]
    public async Task AssembleEchidna()
    {
        await SpawnTarget("SCMShipGunFrameHeavyArtillery");
        await Interact(Wrench);
        AssertAnchored();

        await InteractUsing("SCMShipGunBarrelEchidna");
        AssertPrototype("SCMShipGunUnfinishedEchidna");

        await Interact("SCMShipGunChargerMk4", Module);
        await InteractUsing(Plasteel, 10);
        await InteractUsing(CableHv, 10);
        await Interact(Screw, Weld);

        await AssertWeaponStays("WeaponTurretEchidna");
    }

    [Test]
    public async Task AssembleMovableTarnyx()
    {
        await SpawnTarget("SCMShipGunFrameArtillery");
        await Interact(Wrench);
        AssertAnchored();

        await InteractUsing("SCMShipGunBarrelTarnyx");
        AssertPrototype("SCMShipGunUnfinishedTarnyx");

        await Interact("SCMShipGunChargerMk3", Module);
        await InteractUsing(Plasteel, 10);
        await InteractUsing(CableHv, 10);
        await Interact(Screw, Weld);

        await AssertWeaponStays("WeaponTurretTarnyxMovable");
    }

    private async Task AssertWeaponStays(string weapon)
    {
        AssertPrototype(weapon);

        // the weapon used to vanish right after the last step, give it time to do so
        await RunSeconds(3);
        await CheckTargetChange();

        var uid = SEntMan.GetEntity(Target!.Value);
        Assert.That(SEntMan.EntityExists(uid), Is.True, $"{weapon} disappeared after assembly");
        AssertPrototype(weapon);
        AssertAnchored();
        Assert.That(SEntMan.HasComponent<AssembledShipGunComponent>(uid), Is.True, $"{weapon} lost its assembled price");
    }
}
