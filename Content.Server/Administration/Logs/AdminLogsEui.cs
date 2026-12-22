using System.Threading;
using System.Threading.Tasks;
using Content.Server.Administration.Managers;
using Content.Server.EUI;
using Content.Server.GameTicking;
using Content.Shared.Administration;
using Content.Shared.Administration.Logs;
using Content.Shared.CCVar;
using Content.Shared.Database;
using Content.Shared.Eui;
using Microsoft.Extensions.ObjectPool;
using Robust.Shared.Configuration;
using Robust.Shared.Timing;
using Robust.Shared.Utility;
using static Content.Shared.Administration.Logs.AdminLogsEuiMsg;

namespace Content.Server.Administration.Logs;

public sealed partial class AdminLogsEui : BaseEui
{
    [Dependency] private IAdminLogManager _adminLogs = default!;
    [Dependency] private IAdminManager _adminManager = default!;
    [Dependency] private ILogManager _logManager = default!;
    [Dependency] private IConfigurationManager _configuration = default!;
    [Dependency] private IEntityManager _e = default!;

    private readonly ISawmill _sawmill;

    private int _clientBatchSize;
    private bool _isLoading = true;
    // LuaM-start
    private Dictionary<Guid, string> _players = new();
    private bool _canLoadMore;
    // LuaM-end
    private int _roundLogs;
    private CancellationTokenSource _logSendCancellation = new();
    private LogFilter _filter;

    private readonly DefaultObjectPool<List<SharedAdminLog>> _adminLogListPool =
        new(new ListPolicy<SharedAdminLog>());

    public AdminLogsEui()
    {
        IoCManager.InjectDependencies(this);

        _sawmill = _logManager.GetSawmill(AdminLogManager.SawmillId);

        _configuration.OnValueChanged(CCVars.AdminLogsClientBatchSize, ClientBatchSizeChanged, true);

        _filter = new LogFilter
        {
            CancellationToken = _logSendCancellation.Token,
            Limit = _clientBatchSize
        };
    }

    private int CurrentRoundId => _e.System<GameTicker>().RoundId;

    public override async void Opened()
    {
        base.Opened();

        _adminManager.OnPermsChanged += OnPermsChanged;

        var roundId = _filter.Round ?? CurrentRoundId;
        await LoadFromDb(roundId);
    }

    private void ClientBatchSizeChanged(int value)
    {
        _clientBatchSize = value;
    }

    private void OnPermsChanged(AdminPermsChangedEventArgs args)
    {
        if (args.Player == Player && !_adminManager.HasAdminFlag(Player, AdminFlags.Logs))
        {
            Close();
        }
    }

    public override EuiStateBase GetNewState()
    {
        if (_isLoading)
        {
            return new AdminLogsEuiState(CurrentRoundId, new Dictionary<Guid, string>(), 0)
            {
                IsLoading = true
            };
        }

        var state = new AdminLogsEuiState(CurrentRoundId, _players, _roundLogs);

        return state;
    }

    public override async void HandleMessage(EuiMessageBase msg)
    {
        base.HandleMessage(msg);

        if (!_adminManager.HasAdminFlag(Player, AdminFlags.Logs))
        {
            return;
        }

        switch (msg)
        {
            case LogsRequest request:
            {
                _sawmill.Info($"Admin log request from admin with id {Player.UserId.UserId} and name {Player.Name}");

                _logSendCancellation.Cancel();
                _logSendCancellation.Dispose(); // LuaM
                _logSendCancellation = new CancellationTokenSource();
                _filter = new LogFilter
                {
                    CancellationToken = _logSendCancellation.Token,
                    Round = request.RoundId,
                    Search = request.Search,
                    Types = request.Types,
                    Impacts = request.Impacts,
                    Before = request.Before,
                    After = request.After,
                    IncludePlayers = request.IncludePlayers,
                    AnyPlayers = request.AnyPlayers,
                    AllPlayers = request.AllPlayers,
                    IncludeNonPlayers = request.IncludeNonPlayers,
                    LastLogId = null,
                    Limit = _clientBatchSize
                };

                var roundId = _filter.Round ??= CurrentRoundId;
                await LoadFromDb(roundId, requestLogs: true); // LuaM
                break;
            }
            case NextLogsRequest:
            {
                _sawmill.Info($"Admin log next batch request from admin with id {Player.UserId.UserId} and name {Player.Name}");

                if (_canLoadMore) // LuaM
                    await SendLogs(false); // LuaM
                break;
            }
        }
    }

    public void SetLogFilter(string? search = null, bool invertTypes = false, HashSet<LogType>? types = null)
    {
        var message = new SetLogFilter(
            search,
            invertTypes,
            types);

        SendMessage(message);
    }

    // LuaM-start
    private async Task SendLogs(bool replace)
    {
        _canLoadMore = false;
        var stopwatch = new Stopwatch();
        stopwatch.Start();

        var filter = _filter;
        var cancel = filter.CancellationToken;
        List<SharedAdminLog>? logs = null;
        try
        {
            logs = await Task.Run(() => _adminLogs.All(filter, _adminLogListPool.Get), cancel);
            if (cancel.IsCancellationRequested)
                return;

            if (logs.Count > 0)
            {
                filter.LogsSent += logs.Count;
                filter.LastLogId = filter.DateOrder == DateOrder.Ascending ? logs[0].Id : logs[^1].Id;
            }

            _canLoadMore = logs.Count >= filter.Limit;
            SendMessage(new NewLogs(logs, replace, _canLoadMore));
            _sawmill.Info($"Sent {logs.Count} logs to {Player.Name} in {stopwatch.Elapsed.TotalMilliseconds} ms");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Closed or superseded by a new filter.
        }
        catch (Exception e)
        {
            _sawmill.Error($"Could not load admin logs for round {filter.Round}: {e}");
            if (!cancel.IsCancellationRequested)
                SendMessage(new NewLogs(new(), replace, false));
        }
        finally
        {
            if (logs != null)
                _adminLogListPool.Return(logs);
        }
    }
    // LuaM-end

    public override void Closed()
    {
        base.Closed();

        _configuration.UnsubValueChanged(CCVars.AdminLogsClientBatchSize, ClientBatchSizeChanged);
        _adminManager.OnPermsChanged -= OnPermsChanged;

        _logSendCancellation.Cancel();
        _logSendCancellation.Dispose();
    }

    // LuaM-start
    private async Task LoadFromDb(int roundId, bool requestLogs = false)
    {
        var cancel = _filter.CancellationToken;
        _canLoadMore = false;
        _isLoading = true;
        StateDirty();

        var found = false;
        try
        {
            if (await _adminLogs.GetAdminLogRound(roundId, cancel) is { } round && !cancel.IsCancellationRequested)
            {
                (_players, _roundLogs) = round;
                found = true;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            return;
        }
        catch (Exception e)
        {
            _sawmill.Error($"Could not load admin log metadata for round {roundId}: {e}");
        }
        finally
        {
            if (!cancel.IsCancellationRequested)
            {
                if (!found)
                {
                    _players.Clear();
                    _roundLogs = 0;
                }

                _isLoading = false;
                StateDirty();
            }
        }

        if (!requestLogs || cancel.IsCancellationRequested)
            return;

        if (found)
            await SendLogs(true);
        else
            SendMessage(new NewLogs(new(), true, false));
    }
    // LuaM-end
}
