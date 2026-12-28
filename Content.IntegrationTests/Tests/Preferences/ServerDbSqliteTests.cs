using System.Collections.Generic;
using System.Linq;
using Content.Server.Database;
using Content.Server._Mono.MonoCoins; // SCM
using Content.Server._NF.Bank; // SCM
using Content.Server.Preferences.Managers; // SCM
using Content.Shared.GameTicking;
using Content.Shared.Humanoid;
using Content.Shared.Preferences;
using Content.Shared.Preferences.Loadouts;
using Content.Shared.Preferences.Loadouts.Effects;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.Log;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.UnitTesting;

namespace Content.IntegrationTests.Tests.Preferences
{
    [TestFixture]
    public sealed class ServerDbSqliteTests
    {
        [TestPrototypes]
        private const string Prototypes = @"
- type: dataset
  id: sqlite_test_names_first_male
  values:
  - Aaden

- type: dataset
  id: sqlite_test_names_first_female
  values:
  - Aaliyah

- type: dataset
  id: sqlite_test_names_last
  values:
  - Ackerley";

        private static HumanoidCharacterProfile CharlieCharlieson()
        {
            return new HumanoidCharacterProfile() // Frontier - added HumanoidCharacterProfile
            {
                Name = "Charlie Charlieson",
                FlavorText = "The biggest boy around.",
                Species = "Human",
                Age = 21,
                Appearance = new(
                    "Afro",
                    Color.Aqua,
                    "Shaved",
                    Color.Aquamarine,
                    Color.Azure,
                    Color.Beige,
                    new ())
            }.WithBankBalance(27000); // Frontier - accessor issue
        }

        private static ServerDbSqlite GetDb(RobustIntegrationTest.ServerIntegrationInstance server)
        {
            var cfg = server.ResolveDependency<IConfigurationManager>();
            var opsLog = server.ResolveDependency<ILogManager>().GetSawmill("db.ops");
            var builder = new DbContextOptionsBuilder<SqliteServerDbContext>();
            var conn = new SqliteConnection("Data Source=:memory:");
            conn.Open();
            builder.UseSqlite(conn);
            return new ServerDbSqlite(() => builder.Options, true, cfg, true, opsLog);
        }

        [Test]
        public async Task TestUserDoesNotExist()
        {
            var pair = await PoolManager.GetServerClient();
            var db = GetDb(pair.Server);
            // Database should be empty so a new GUID should do it.
            Assert.That(await db.GetPlayerPreferencesAsync(NewUserId()), Is.Null);

            await pair.CleanReturnAsync();
        }

        [Test]
        public async Task TestInitPrefs()
        {
            var pair = await PoolManager.GetServerClient();
            var db = GetDb(pair.Server);
            var username = new NetUserId(new Guid("640bd619-fc8d-4fe2-bf3c-4a5fb17d6ddd"));
            const int slot = 0;
            var originalProfile = CharlieCharlieson();
            await db.InitPrefsAsync(username, originalProfile);
            var prefs = await db.GetPlayerPreferencesAsync(username);
            Assert.That(prefs.Characters.Single(p => p.Key == slot).Value.MemberwiseEquals(originalProfile));
            await pair.CleanReturnAsync();
        }

        // SCM-start
        [Test]
        public async Task ProfileBalanceKeepsSelectedSlotAndDescription()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { InLobby = true, Dirty = true });
            var server = pair.Server;
            var manager = server.ResolveDependency<IServerPreferencesManager>();
            var bank = server.System<BankSystem>();
            var player = pair.Player!;
            var user = player.UserId;
            var description = @"\\\[1 [bold]text[/bold] \" + new string('a', HumanoidCharacterProfile.MaxDescLength);
            var expected = description[..HumanoidCharacterProfile.MaxDescLength];

            await server.WaitAssertion(() =>
            {
                var profile = CharlieCharlieson().WithName("Иван Иванов").WithFlavorText(description);
                Assert.That(manager.TrySetProfile(user, 0, profile, out _));
                var other = profile.WithName("Дмитрий Смирнов").WithBankBalance(100);
                Assert.That(manager.TrySetProfile(user, 1, other, out _));
                var before = manager.GetPreferences(user);
                Assert.That(before.SelectedCharacterIndex, Is.Zero);

                Assert.That(bank.TryBankDeposit(player, before, other, 50, out _));
                Assert.That(bank.TryBankDeposit(player, before, other, 20, out _));
                var current = manager.GetPreferences(user);
                Assert.That(current.SelectedCharacterIndex, Is.Zero);
                Assert.That(((HumanoidCharacterProfile)current.GetProfile(1)).BankBalance, Is.EqualTo(170));

                var selected = (HumanoidCharacterProfile)current.SelectedCharacter;
                Assert.That(bank.TryBankWithdraw(player, current, selected, 10, out _));
                var saved = (HumanoidCharacterProfile)manager.GetPreferences(user).SelectedCharacter;
                Assert.That(saved.FlavorText, Is.EqualTo(expected));
                Assert.That(saved.BankBalance, Is.EqualTo(26990));
            });

            await pair.CleanReturnAsync();
        }

        [Test]
        public async Task OfflineRefundsFromSameSnapshotPreserveSlotAndEdits()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
            var server = pair.Server;
            var db = server.ResolveDependency<IServerDbManager>();
            var bank = server.System<BankSystem>();
            var user = NewUserId();
            await db.InitPrefsAsync(user, CharlieCharlieson(), default);
            var profile = CharlieCharlieson().WithName("Иван Иванов").WithBankBalance(100);
            await db.SaveCharacterSlotAsync(user, profile, 1);
            var prefs = await db.GetPlayerPreferencesAsync(user, default);
            var original = (HumanoidCharacterProfile)prefs.GetProfile(1);
            await db.SaveCharacterSlotAsync(user, original.WithFlavorText("Edited"), 1);

            var refunds = Task.FromResult(Array.Empty<bool>());
            await server.WaitPost(() => refunds = Task.WhenAll(
                bank.TryBankDepositOffline(user, prefs, original, 20),
                bank.TryBankDepositOffline(user, prefs, original, 50)));
            Assert.That(await refunds, Is.EqualTo(new[] { true, true }));
            Assert.That(await db.TryChangeBankBalanceAsync(user, 1, original.Name, -171), Is.False);
            Assert.That(await db.TryChangeBankBalanceAsync(user, 1, original.Name, int.MaxValue), Is.False);
            Assert.That(await db.TryChangeBankBalanceAsync(user, 1, "Other", 10), Is.False);
            var saved = await db.GetPlayerPreferencesAsync(user, default);
            var updated = (HumanoidCharacterProfile)saved.GetProfile(1);
            Assert.That(updated.BankBalance, Is.EqualTo(170));
            Assert.That(updated.FlavorText, Is.EqualTo("Edited"));
            Assert.That(((HumanoidCharacterProfile)saved.SelectedCharacter).BankBalance, Is.EqualTo(27000));
            await pair.CleanReturnAsync();
        }

        [Test]
        public async Task ConcurrentMonoCoinsTransfersPreserveTotalAndRollback()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
            var server = pair.Server;
            var cfg = server.ResolveDependency<IConfigurationManager>();
            var log = server.ResolveDependency<ILogManager>().GetSawmill("db.ops");
            // A single SQLite connection would serialize the operations under test.
            var connectionString = $"Data Source={Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False";
            await using var keepAlive = new SqliteConnection(connectionString);
            await keepAlive.OpenAsync();
            var options = new DbContextOptionsBuilder<SqliteServerDbContext>().UseSqlite(connectionString).Options;
            var db = new ServerDbSqlite(() => options, false, cfg, false, log);
            var sender = new NetUserId(new Guid("00000000-0000-0000-0000-000000000001"));
            var first = NewUserId();
            var second = NewUserId();
            foreach (var user in new[] { sender, first, second })
                await db.InitPrefsAsync(user, CharlieCharlieson());

            await Task.WhenAll(
                Task.Run(() => db.AddMonoCoinsAsync(sender, 40)),
                Task.Run(() => db.AddMonoCoinsAsync(sender, 60)));
            Assert.That(await db.GetMonoCoinsAsync(sender), Is.EqualTo(100));
            var transfers = await Task.WhenAll(
                Task.Run(() => db.TryTransferMonoCoinsAsync(sender, first, 75)),
                Task.Run(() => db.TryTransferMonoCoinsAsync(sender, second, 75)));
            Assert.That(transfers.Count(result => result.HasValue), Is.EqualTo(1));
            Assert.That(await db.GetMonoCoinsAsync(first) + await db.GetMonoCoinsAsync(second), Is.EqualTo(75));

            await db.SetMonoCoinsAsync(first, long.MaxValue);
            Assert.That(await db.TryTransferMonoCoinsAsync(sender, first, 1), Is.Null);
            Assert.That(await db.TryTransferMonoCoinsAsync(sender, NewUserId(), 1), Is.Null);
            Assert.That(await db.TryTransferMonoCoinsAsync(sender, sender, 1), Is.Null);
            Assert.That(await db.TryTransferMonoCoinsAsync(sender, second, -1), Is.Null);
            Assert.That(await db.GetMonoCoinsAsync(sender), Is.EqualTo(25));
            Assert.That(await db.GetMonoCoinsAsync(first), Is.EqualTo(long.MaxValue));
            await pair.CleanReturnAsync();
        }

        [Test]
        public async Task MonoCoinsCacheOnlyCreditsCommittedTransfers()
        {
            await using var pair = await PoolManager.GetServerClient(new PoolSettings { Dirty = true });
            var server = pair.Server;
            var db = server.ResolveDependency<IServerDbManager>();
            var coins = server.ResolveDependency<MonoCoinsManager>();
            var sender = NewUserId();
            var target = NewUserId();
            await db.InitPrefsAsync(sender, CharlieCharlieson(), default);
            await db.InitPrefsAsync(target, CharlieCharlieson(), default);
            await db.SetMonoCoinsAsync(sender, 100);
            Task<(long Sender, long Target)?> transfer = null;
            await server.WaitPost(() => transfer = coins.TryTransferMonoCoinsAsync(sender, NewUserId(), 40));
            Assert.That(await transfer, Is.Null);
            Assert.That(coins.GetMonoCoinsBalance(sender), Is.EqualTo(100));
            await server.WaitPost(() => transfer = coins.TryTransferMonoCoinsAsync(sender, target, 65));
            Assert.That(await transfer, Is.EqualTo((35L, 65L)));
            Assert.That(coins.GetMonoCoinsBalance(sender), Is.EqualTo(await db.GetMonoCoinsAsync(sender)));
            Assert.That(coins.GetMonoCoinsBalance(target), Is.EqualTo(await db.GetMonoCoinsAsync(target)));
            await pair.CleanReturnAsync();
        }
        // SCM-end

        [Test]
        public async Task TestDeleteCharacter()
        {
            var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            var db = GetDb(server);
            var username = new NetUserId(new Guid("640bd619-fc8d-4fe2-bf3c-4a5fb17d6ddd"));
            await db.InitPrefsAsync(username, new HumanoidCharacterProfile());
            await db.SaveCharacterSlotAsync(username, CharlieCharlieson(), 1);
            await db.SaveSelectedCharacterIndexAsync(username, 1);
            await db.SaveCharacterSlotAsync(username, null, 1);
            var prefs = await db.GetPlayerPreferencesAsync(username);
            Assert.That(!prefs.Characters.Any(p => p.Key != 0));
            await pair.CleanReturnAsync();
        }

        [Test]
        public async Task TestNoPendingDatabaseChanges()
        {
            var pair = await PoolManager.GetServerClient();
            var server = pair.Server;
            var db = GetDb(server);
            Assert.That(async () => await db.HasPendingModelChanges(), Is.False,
                "The database has pending model changes. Add a new migration to apply them. See https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations");
            await pair.CleanReturnAsync();
        }

        private static NetUserId NewUserId()
        {
            return new(Guid.NewGuid());
        }
    }
}
