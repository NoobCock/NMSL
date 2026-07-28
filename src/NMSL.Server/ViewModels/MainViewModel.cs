using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Threading;
using NMSL.Server.Core;
using NMSL.Shared;

namespace NMSL.Server;

/// <summary>Dashboard row for one queued player; Waiting ticks in place.</summary>
public sealed class QueueItem : ObservableObject
{
    public QueueItem(QueueEntryInfo info, long nowMs)
    {
        Username = info.Username;
        Elo = info.Elo;
        QueuedAtUnixMs = info.QueuedAtUnixMs;
        _waiting = Fmt.Span(nowMs - info.QueuedAtUnixMs);
    }

    public string Username { get; }
    public int Elo { get; }
    public long QueuedAtUnixMs { get; }

    private string _waiting;
    public string Waiting
    {
        get => _waiting;
        private set => Set(ref _waiting, value);
    }

    public void Tick(long nowMs) => Waiting = Fmt.Span(nowMs - QueuedAtUnixMs);
}

/// <summary>Dashboard row for one active match; State/Elapsed update in place.</summary>
public sealed class ActiveMatchItem : ObservableObject
{
    public ActiveMatchItem(ActiveMatchInfo info, long nowMs)
    {
        MatchId = info.MatchId;
        Players = $"{info.Player1} vs {info.Player2}";
        CreatedUnixMs = info.CreatedUnixMs;
        _state = info.State;
        _elapsed = Fmt.Span(nowMs - info.CreatedUnixMs);
    }

    public string MatchId { get; }
    public string Players { get; }
    public long CreatedUnixMs { get; }

    private string _state;
    public string State
    {
        get => _state;
        set => Set(ref _state, value);
    }

    private string _elapsed;
    public string Elapsed
    {
        get => _elapsed;
        private set => Set(ref _elapsed, value);
    }

    public void Tick(long nowMs) => Elapsed = Fmt.Span(nowMs - CreatedUnixMs);
}

/// <summary>
/// Root view model: hosts the server core in-process, marshals hub events onto the
/// dispatcher, and feeds the top bar plus the Dashboard/Players/Matches tabs.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private const int MaxLogLines = 2000;

    private readonly Dispatcher _dispatcher;
    private readonly NmslServer _server;
    private readonly DispatcherTimer _timer;
    private bool _busy;
    private bool _shutdown;

    public MainViewModel(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
        var config = ServerIni.Load();
        _server = new NmslServer(config);
        App.AttachServerLog(_server.FileLog);
        var uiDb = new UiDb(Path.Combine(config.DataDir, "nmsl.db"));
        _portText = config.Port.ToString();

        Players = new PlayersViewModel(_server, uiDb, AppendLog);
        Matches = new MatchesViewModel(uiDb, AppendLog);
        Bots = new BotsViewModel(_server, AppendLog);
        Replays = new ReplaysViewModel(_server, AppendLog);
        Settings = new SettingsViewModel(_server, AppendLog);
        Audit = new AuditViewModel(_server, AppendLog);
        Updates = new UpdatesViewModel(_server, AppendLog);
        StartStopCommand = new RelayCommand(p => _ = StartStopAsync(), p => !_busy && !_shutdown);
        BroadcastCommand = new RelayCommand(
            p => SendBroadcast(),
            p => _server.IsRunning && !string.IsNullOrWhiteSpace(BroadcastText));

        // Hub events arrive on network/timer threads; always marshal to the dispatcher.
        _server.Hub.LogEvent += line => Post(() => AppendLog(line));
        _server.Hub.PlayersChanged += () => Post(() =>
        {
            RefreshCounters();
            Players.Refresh();
        });
        _server.Hub.QueueChanged += () => Post(() =>
        {
            UpdateQueue();
            RefreshCounters();
        });
        _server.Hub.MatchesChanged += () => Post(() =>
        {
            UpdateActiveMatches();
            RefreshCounters();
            Matches.Refresh();
        });
        _server.Hub.RoomsChanged += () => Post(() =>
        {
            RefreshCounters();
            Settings.RefreshRooms();
        });

        _timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1),
        };
        _timer.Tick += (_, _) =>
        {
            if (_shutdown)
                return;
            UpdateQueue();
            UpdateActiveMatches();
            RefreshCounters();
        };
        _timer.Start();

        AppendLog("[ui] data dir: " + config.DataDir);
        AppendLog("[ui] settings file: " + ServerIni.DefaultPath);
        AppendLog("[ui] log file: " + _server.FileLog.TodayPath);
        Players.Refresh();
        Matches.Refresh();
        Bots.Refresh();
        Replays.Refresh();
        Audit.Refresh();
        RefreshCounters();
    }

    // ---------- bindable surface ----------

    public ObservableCollection<string> LogLines { get; } = new();
    public ObservableCollection<QueueItem> QueueItems { get; } = new();
    public ObservableCollection<ActiveMatchItem> ActiveMatchItems { get; } = new();
    public PlayersViewModel Players { get; }
    public MatchesViewModel Matches { get; }
    public BotsViewModel Bots { get; }
    public ReplaysViewModel Replays { get; }
    public SettingsViewModel Settings { get; }
    public AuditViewModel Audit { get; }
    public UpdatesViewModel Updates { get; }
    public RelayCommand StartStopCommand { get; }
    public RelayCommand BroadcastCommand { get; }

    public bool IsRunning => _server.IsRunning;
    public bool IsStopped => !_server.IsRunning;
    public string StatusText => _server.IsRunning ? $"Listening on port {_server.Port}" : "Stopped";
    public string StartStopLabel => _server.IsRunning ? "Stop" : "Start";

    private string _portText;
    public string PortText
    {
        get => _portText;
        set => Set(ref _portText, value);
    }

    private int _onlineCount;
    public int OnlineCount
    {
        get => _onlineCount;
        private set => Set(ref _onlineCount, value);
    }

    private int _queueCount;
    public int QueueCount
    {
        get => _queueCount;
        private set => Set(ref _queueCount, value);
    }

    private int _matchCount;
    public int MatchCount
    {
        get => _matchCount;
        private set => Set(ref _matchCount, value);
    }

    /// <summary>Compact per-room occupancy line for the dashboard ("Free Roam 3/8 · ...").</summary>
    private string _roomsLine = "";
    public string RoomsLine
    {
        get => _roomsLine;
        private set => Set(ref _roomsLine, value);
    }

    private string _broadcastText = "";
    public string BroadcastText
    {
        get => _broadcastText;
        set => Set(ref _broadcastText, value);
    }

    /// <summary>0 = Info, 1 = Warning, 2 = Alert (combo box index).</summary>
    private int _broadcastLevelIndex;
    public int BroadcastLevelIndex
    {
        get => _broadcastLevelIndex;
        set => Set(ref _broadcastLevelIndex, value);
    }

    private void SendBroadcast()
    {
        string text = BroadcastText.Trim();
        if (text.Length == 0 || !_server.IsRunning)
            return;
        var level = (NoticeLevel)Math.Clamp(BroadcastLevelIndex, 0, 2);
        _server.Broadcast(text, level); // the hub logs the send + receiver count
        BroadcastText = "";
    }

    // ---------- server lifecycle ----------

    private async Task StartStopAsync()
    {
        if (_busy || _shutdown)
            return;
        _busy = true;
        StartStopCommand.RaiseCanExecuteChanged();
        try
        {
            if (_server.IsRunning)
            {
                await _server.StopAsync();
                PortText = _server.Config.Port.ToString();
                AppendLog("[server] stopped");
            }
            else
            {
                if (!int.TryParse(PortText.Trim(), out int port) || port is < 0 or > 65535)
                {
                    AppendLog($"[ui] invalid port \"{PortText}\" — enter 0-65535 (0 = ephemeral)");
                    return;
                }
                _server.Config.Port = port;
                try
                {
                    await _server.StartAsync();
                }
                catch (Exception ex)
                {
                    AppendLog("[server] start failed: " + ex.Message);
                    try
                    {
                        await _server.StopAsync(); // reset any half-started listener state
                    }
                    catch
                    {
                        // best effort
                    }
                    return;
                }
                PortText = _server.Port.ToString();
                try
                {
                    ServerIni.Save(_server.Config);
                }
                catch (Exception ex)
                {
                    AppendLog("[ui] failed to save settings: " + ex.Message);
                }
                AppendLog($"[server] listening on port {_server.Port}");
            }
        }
        finally
        {
            _busy = false;
            StartStopCommand.RaiseCanExecuteChanged();
            RaiseServerState();
            RefreshCounters();
        }
    }

    /// <summary>Stops the listener and disposes the db. Idempotent; called on window close.</summary>
    public async Task ShutdownAsync()
    {
        if (_shutdown)
            return;
        _shutdown = true;
        _timer.Stop();
        try
        {
            await _server.DisposeAsync();
        }
        catch
        {
            // best-effort shutdown
        }
    }

    // ---------- internals ----------

    private static long NowMs() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private void Post(Action action)
    {
        if (_shutdown)
            return;
        _dispatcher.InvokeAsync(() =>
        {
            if (_shutdown)
                return;
            try
            {
                action();
            }
            catch (Exception ex)
            {
                // Never let a UI refresh fault become an unhandled dispatcher exception.
                try { _server.FileLog.Write("[ui] posted action failed: " + ex.GetType().Name + ": " + ex.Message); }
                catch { /* ignore */ }
            }
        });
    }

    private void AppendLog(string line)
    {
        try
        {
            // Hub lines are already mirrored to the file by NmslServer. Only persist
            // UI-originated lines here ([ui]/[settings]/[server] lifecycle).
            if (line.StartsWith("[ui]", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("[settings]", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("[server]", StringComparison.OrdinalIgnoreCase))
            {
                try { _server.FileLog.Write(line); }
                catch { /* never break the UI for logging */ }
            }

            string stamped = $"[{DateTime.Now:HH:mm:ss}] {line}";

            // Trimming one RemoveAt(0) at a time floods CollectionChanged and
            // re-enters the ListBox ItemContainerGenerator (crash when a game
            // disconnect dumps many log lines). Rebuild in one Reset instead.
            if (LogLines.Count >= MaxLogLines)
            {
                int keep = MaxLogLines / 2;
                var retained = new List<string>(keep + 1);
                int start = LogLines.Count - keep;
                for (int i = start; i < LogLines.Count; i++)
                    retained.Add(LogLines[i]);
                retained.Add(stamped);
                LogLines.Clear();
                foreach (var row in retained)
                    LogLines.Add(row);
            }
            else
            {
                LogLines.Add(stamped);
            }
        }
        catch
        {
            // Logging must never take down the server UI.
        }
    }

    private void RaiseServerState()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsStopped));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StartStopLabel));
    }

    private void RefreshCounters()
    {
        OnlineCount = _server.Hub.OnlinePlayers
            .Select(p => p.Username)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        QueueCount = _server.Hub.QueueEntries.Count;
        MatchCount = _server.Hub.ActiveMatches.Count;
        RoomsLine = string.Join("   ·   ",
            _server.Hub.RoomStatuses.Select(r => $"{r.Name} {r.PlayerCount}/{r.MaxPlayers}"));
    }

    private void UpdateQueue()
    {
        var snapshot = _server.Hub.QueueEntries;
        long now = NowMs();
        bool sameOrder = snapshot.Count == QueueItems.Count;
        if (sameOrder)
        {
            for (int i = 0; i < snapshot.Count; i++)
            {
                if (!string.Equals(snapshot[i].Username, QueueItems[i].Username, StringComparison.Ordinal))
                {
                    sameOrder = false;
                    break;
                }
            }
        }
        if (sameOrder)
        {
            foreach (var item in QueueItems)
                item.Tick(now);
        }
        else
        {
            QueueItems.Clear();
            foreach (var entry in snapshot)
                QueueItems.Add(new QueueItem(entry, now));
        }
    }

    private void UpdateActiveMatches()
    {
        var snapshot = _server.Hub.ActiveMatches;
        long now = NowMs();
        bool sameOrder = snapshot.Count == ActiveMatchItems.Count;
        if (sameOrder)
        {
            for (int i = 0; i < snapshot.Count; i++)
            {
                if (!string.Equals(snapshot[i].MatchId, ActiveMatchItems[i].MatchId, StringComparison.Ordinal))
                {
                    sameOrder = false;
                    break;
                }
            }
        }
        if (sameOrder)
        {
            for (int i = 0; i < snapshot.Count; i++)
            {
                ActiveMatchItems[i].State = snapshot[i].State;
                ActiveMatchItems[i].Tick(now);
            }
        }
        else
        {
            ActiveMatchItems.Clear();
            foreach (var match in snapshot)
                ActiveMatchItems.Add(new ActiveMatchItem(match, now));
        }
    }
}
