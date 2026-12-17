/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using Content.Server._WG.Dormancy;
using Robust.Shared.Audio;
using Robust.Shared.Audio.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Spawners;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class StashedAudioTest
{
    [Test]
    public async Task OneShotExpiresWhileItsSourceIsStashed()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
        var server = pair.Server;
        var entities = server.EntMan;
        var map = await pair.CreateTestMap();
        EntityUid sound = default;
        EntityUid source = default;
        await server.WaitAssertion(() =>
        {
            source = entities.SpawnAtPosition(null, map.GridCoords);
            var audio = server.System<SharedAudioSystem>();
            var played = audio.PlayPvs(new SoundPathSpecifier("/Audio/_NF/Effects/bonk.ogg"), source);
            Assert.That(played, Is.Not.Null);
            sound = played!.Value.Entity;
            entities.GetComponent<TimedDespawnComponent>(sound).Lifetime = 0.01f;
            var region = new WGStashRegion();
            var stash = server.System<WGSiteStashSystem>();
            stash.Pause(region, source);
            stash.Pause(region, sound);
            Assert.That(region.Paused, Is.EqualTo(new[] { source }));
        });
        await pair.RunTicksSync(3);
        await server.WaitAssertion(() =>
        {
            Assert.That(entities.EntityExists(sound), Is.False);
            Assert.That(entities.GetComponent<MetaDataComponent>(source).EntityPaused, Is.True);
        });
        await pair.CleanReturnAsync();
    }
}
