/*
 * LuaCorp - This file is licensed under AGPLv3
 * Copyright (c) 2026 LuaCorp Contributors
 * See AGPLv3.txt for details.
 */

#nullable enable

using System.Linq;
using Content.Client._Crescent.SpaceBiomes;
using Content.Client.Audio;
using Content.Client.Gameplay;
using Content.Shared.CCVar;
using Robust.Client.ResourceManagement;
using Robust.Client.State;
using Robust.Shared.Audio.Components;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;

namespace Content.IntegrationTests.Tests._LuaM;

[TestFixture]
public sealed class AmbientMusicTest
{
    [Test]
    public async Task MutedTransitionsStayColdAndResumeOnlyTheCurrentBiome()
    {
        await using var pair = await PoolManager.GetServerClient(new PoolSettings { Connected = true, Dirty = true });
        var client = pair.Client;
        await client.WaitAssertion(() =>
        {
            var cfg = client.ResolveDependency<IConfigurationManager>();
            var cache = client.ResolveDependency<IResourceCache>();
            var entities = client.ResolveDependency<IEntityManager>();
            var music = client.System<ContentAudioSystem>();
            cfg.SetCVar(CCVars.AmbientMusicVolume, 0f);
            client.ResolveDependency<IStateManager>().RequestStateChange<GameplayState>();

            const string ftl = "/Audio/_Crescent/Ambient/FTL/ftl_1.ogg";
            const string fallback = "/Audio/_Crescent/Ambient/InnerRing/inner_ring_1.ogg";
            bool Cached(string path) => cache.GetAllResources<AudioResource>().Any(x => x.Key.ToString() == path);

            int TrackCount(string path)
            {
                var count = 0;
                var query = entities.EntityQueryEnumerator<AudioComponent>();
                while (query.MoveNext(out _, out var audio))
                {
                    if (audio.FileName == path)
                        count++;
                }
                return count;
            }

            void ChangeBiome(string id)
            {
                var ev = new SpaceBiomeSwapMessage(id);
                entities.EventBus.RaiseEvent(EventSource.Local, ref ev);
            }

            ChangeBiome("BiomeDefault");
            music.UpdateAmbientMusic(6f);
            Assert.That(Cached(fallback), Is.False);
            ChangeBiome("BiomeFTL");
            music.UpdateAmbientMusic(1f);
            Assert.That(Cached(ftl), Is.False);
            Assert.That(TrackCount(ftl), Is.Zero);

            cfg.SetCVar(CCVars.AmbientMusicVolume, 0.5f);
            music.UpdateAmbientMusic(0.1f);
            Assert.That(Cached(ftl), Is.True);
            Assert.That(TrackCount(ftl), Is.EqualTo(1));
            Assert.That(Cached(fallback), Is.False);

            // A transient selection must not decode another track or restart the current one.
            ChangeBiome("BiomeDefault");
            ChangeBiome("BiomeFTL");
            music.UpdateAmbientMusic(0.1f);
            Assert.That(Cached(fallback), Is.False);
            Assert.That(TrackCount(ftl), Is.EqualTo(1));

            cfg.SetCVar(CCVars.AmbientMusicVolume, 0f);
            ChangeBiome("BiomeDefault");
            music.SetMusicSuppressed(nameof(AmbientMusicTest), true);
            cfg.SetCVar(CCVars.AmbientMusicVolume, 0.5f);
            music.UpdateAmbientMusic(1f);
            Assert.That(Cached(fallback), Is.False);
            music.SetMusicSuppressed(nameof(AmbientMusicTest), false);
            music.UpdateAmbientMusic(0.1f);
            Assert.That(TrackCount(fallback), Is.EqualTo(1));
        });

        await pair.CleanReturnAsync();
    }
}
