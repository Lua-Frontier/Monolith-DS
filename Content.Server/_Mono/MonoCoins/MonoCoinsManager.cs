using System.Threading.Tasks;
using System.Threading; // SCM
using Content.Server.Database;
using Content.Shared._Mono.MonoCoins;
using Robust.Server.Player;
using Robust.Shared.Network;
using Robust.Shared.Player;
using System.Collections.Concurrent;

namespace Content.Server._Mono.MonoCoins;

/// <summary>
/// System that handles MonoCoins balance for players.
/// </summary>
public sealed partial class MonoCoinsManager
{
    [Dependency] private IPlayerManager _player = default!;
    [Dependency] private IServerDbManager _db = default!;
    [Dependency] private INetManager _net = default!;

    // SCM-start
    // The game thread must reserve outgoing funds before a synchronous bank purchase returns.
    private sealed class Account
    {
        public readonly SemaphoreSlim Writes = new(1, 1);
        public long? Balance;
        public long Reserved;
        public long Available => Math.Max(0L, (Balance ?? 0L) - Reserved);
    }

    private readonly ConcurrentDictionary<NetUserId, Account> _accounts = new();

    private Account GetAccount(NetUserId userId) => _accounts.GetOrAdd(userId, static _ => new Account());

    private void NotifyBalance(NetUserId userId)
    {
        if (_player.TryGetSessionById(userId, out var session) && session.Channel.IsConnected)
            SendBalance(session.Channel);
    }
    // SCM-end

    public void Initialize()
    {
        _net.RegisterNetMessage<MsgMonoCoins>();
        _net.RegisterNetMessage<MsgMonoCoinsRequest>(OnRequestBalance);
        _net.Connected += OnConnected;
    }

    /// <summary>
    /// Handles requests for MonoCoins balance from clients.
    /// </summary>
    private async void OnRequestBalance(MsgMonoCoinsRequest msg)
    {
        SendBalance(msg.MsgChannel);
    }

    private async void OnConnected(object? sender, NetChannelArgs e)
    {
        SendBalance(e.Channel);
    }

    private async void SendBalance(INetChannel player)
    {
        var balance = await GetMonoCoinsBalanceAsync(player.UserId);
        var msg = new MsgMonoCoins { Coins = balance };
        _net.ServerSendMessage(msg, player);
    }

    /// <summary>
    /// Gets the MonoCoins balance for a player from the cache or the database.
    /// </summary>
    /// <param name="userId">The player's UserId</param>
    /// <returns>The player's MonoCoins balance, or 0 if not found</returns>
    public async Task<long> GetMonoCoinsBalanceAsync(NetUserId userId)
    {
        // SCM-start
        var account = GetAccount(userId);
        if (account.Balance == null)
        {
            var balance = await _db.GetMonoCoinsAsync(userId);
            account.Balance ??= balance;
        }
        return account.Available;
        // SCM-end
    }

    public long? GetMonoCoinsBalance(NetUserId userId)
    {
        return _accounts.TryGetValue(userId, out var account) ? account.Available : 0L; // SCM
    }

    /// <summary>
    /// Sets the MonoCoins balance for a player in the database.
    /// </summary>
    /// <param name="userId">The player's UserId</param>
    /// <param name="balance">The new balance</param>
    public async Task SetMonoCoinsBalanceAsync(NetUserId userId, long balance)
    {
        // SCM-start
        var account = GetAccount(userId);
        await account.Writes.WaitAsync();
        try
        {
            await _db.SetMonoCoinsAsync(userId, balance);
            account.Balance = Math.Max(0L, balance);
        }
        finally
        {
            account.Writes.Release();
        }
        NotifyBalance(userId);
        // SCM-end
    }

    /// <summary>
    /// Adds MonoCoins to a player's balance in the database.
    /// </summary>
    /// <param name="userId">The player's UserId</param>
    /// <param name="amount">The amount to add</param>
    /// <returns>The new balance</returns>
    public async Task<long> AddMonoCoinsAsync(NetUserId userId, long amount)
    {
        // SCM-start
        var account = GetAccount(userId);
        await GetMonoCoinsBalanceAsync(userId);
        amount = Math.Max(amount, -account.Available);
        var debit = amount < 0 ? -amount : 0L;
        account.Reserved += debit;
        await account.Writes.WaitAsync();
        try
        {
            account.Balance = await _db.AddMonoCoinsAsync(userId, amount);
        }
        finally
        {
            account.Reserved -= debit;
            account.Writes.Release();
            NotifyBalance(userId);
        }

        return account.Available;
        // SCM-end
    }

    // SCM-start
    public async Task<(long Sender, long Target)?> TryTransferMonoCoinsAsync(NetUserId sender, NetUserId target,
        long amount)
    {
        if (amount <= 0 || sender == target)
            return null;

        var from = GetAccount(sender);
        var to = GetAccount(target);
        await GetMonoCoinsBalanceAsync(sender);
        if (from.Available < amount)
            return null;

        from.Reserved += amount;
        var (first, second) = sender.UserId.CompareTo(target.UserId) < 0 ? (from, to) : (to, from);
        await first.Writes.WaitAsync();
        await second.Writes.WaitAsync();
        try
        {
            if (await _db.TryTransferMonoCoinsAsync(sender, target, amount) is not { } balances)
                return null;

            from.Balance = balances.Sender;
            to.Balance = balances.Target;
        }
        finally
        {
            from.Reserved -= amount;
            second.Writes.Release();
            first.Writes.Release();
            NotifyBalance(sender);
        }

        NotifyBalance(target);
        return (from.Available, to.Available);
    }
    // SCM-end
}
