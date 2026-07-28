using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Media;
using System.Windows.Threading;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

/// <summary>
/// The Play tab: duel queue, speedrun start, match-found overlay,
/// session-file + Steam launch, and the match result banner.
/// </summary>
public sealed class PlayViewModel : ObservableObject, IDisposable
{
    private readonly ServerConnection _conn;
    private readonly GameLauncher _launcher;
    private readonly DispatcherTimer _timer;

    private bool _isQueued;
    private long _queuedAtUnixMs;
    private long _localQueueStartMs;
    private string _queueTimeText = "";
    private string _queueInfoText = "";
    private string _status = "Ready. Queue up or start a speedrun.";

    private string _matchId = "";
    private bool _matchFoundVisible;
    private string _opponentName = "";
    private string _opponentMeta = "";
    private bool _hasResponded;
    private double _acceptProgress = 100;
    private string _acceptSecondsText = "";
    private DateTime _acceptDeadlineUtc;
    private int _acceptTimeoutSec = 30;

    private bool _resultVisible;
    private string _resultTitle = "";
    private Brush _resultBrush = Theme.Muted;
    private string _resultDetail = "";

    private BotTierOption _selectedBotTier;
    private bool _restricted;

    public PlayViewModel(ServerConnection conn, GameLauncher launcher, bool restricted = false)
    {
        _conn = conn;
        _launcher = launcher;
        _restricted = restricted;

        _selectedBotTier = BotTiers[0];

        ToggleQueueCommand = new RelayCommand(_ => ToggleQueue(), _ => !Restricted);
        SpeedrunCommand = new RelayCommand(_ => StartSpeedrun(), _ => !Restricted);
        PlayVsBotCommand = new RelayCommand(_ => PlayVsBot());
        AcceptCommand = new RelayCommand(_ => AcceptMatch(), _ => !HasResponded);
        DeclineCommand = new RelayCommand(_ => DeclineMatch(), _ => !HasResponded);
        DismissResultCommand = new RelayCommand(_ => ResultVisible = false);

        if (restricted)
            _status = "Account restricted (ccfst). Only bot duels are available.";

        conn.QueueStatusReceived += OnQueueStatus;
        conn.MatchFoundReceived += OnMatchFound;
        conn.MatchLaunchReceived += OnMatchLaunch;
        conn.MatchCancelledReceived += OnMatchCancelled;
        conn.MatchResultReceived += OnMatchResult;
        conn.SpeedrunStartReceived += OnSpeedrunStart;
        conn.BotDuelResponseReceived += OnBotDuelResponse;
        conn.ErrorReceived += OnServerError;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _timer.Tick += OnTick;
        _timer.Start();
    }

    public RelayCommand ToggleQueueCommand { get; }
    public RelayCommand SpeedrunCommand { get; }
    public RelayCommand PlayVsBotCommand { get; }
    public RelayCommand AcceptCommand { get; }
    public RelayCommand DeclineCommand { get; }
    public RelayCommand DismissResultCommand { get; }

    /// <summary>Banned/ccfst: queue and speedrun disabled; bot duels still work.</summary>
    public bool Restricted
    {
        get => _restricted;
        set
        {
            if (!Set(ref _restricted, value))
                return;
            ToggleQueueCommand.RaiseCanExecuteChanged();
            SpeedrunCommand.RaiseCanExecuteChanged();
            if (value)
                Status = "Account restricted (ccfst). Only bot duels are available.";
        }
    }

    // ---- queue ----

    public bool IsQueued
    {
        get => _isQueued;
        private set
        {
            if (!Set(ref _isQueued, value))
                return;
            OnPropertyChanged(nameof(QueueButtonText));
            if (value)
            {
                _localQueueStartMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            }
            else
            {
                QueueTimeText = "";
                QueueInfoText = "";
            }
        }
    }

    public string QueueButtonText => _isQueued ? "CANCEL QUEUE" : "QUEUE FOR DUEL";

    public string QueueTimeText { get => _queueTimeText; private set => Set(ref _queueTimeText, value); }
    public string QueueInfoText { get => _queueInfoText; private set => Set(ref _queueInfoText, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    // ---- vs bot ----

    /// <summary>The four v3 bot tiers with their nominal elo, in wire-enum order.</summary>
    public IReadOnlyList<BotTierOption> BotTiers { get; } = new[]
    {
        new BotTierOption(BotDifficulty.Casual, 800),
        new BotTierOption(BotDifficulty.Skilled, 1200),
        new BotTierOption(BotDifficulty.Expert, 1600),
        new BotTierOption(BotDifficulty.Elite, 2000),
    };

    public BotTierOption SelectedBotTier
    {
        get => _selectedBotTier;
        set
        {
            // A ListBox can push null through the TwoWay binding on deselect;
            // a tier is always selected, so ignore it.
            if (value != null)
                Set(ref _selectedBotTier, value);
        }
    }

    // ---- match-found overlay ----

    public bool MatchFoundVisible { get => _matchFoundVisible; private set => Set(ref _matchFoundVisible, value); }
    public string OpponentName { get => _opponentName; private set => Set(ref _opponentName, value); }
    public string OpponentMeta { get => _opponentMeta; private set => Set(ref _opponentMeta, value); }
    public double AcceptProgress { get => _acceptProgress; private set => Set(ref _acceptProgress, value); }
    public string AcceptSecondsText { get => _acceptSecondsText; private set => Set(ref _acceptSecondsText, value); }

    public bool HasResponded
    {
        get => _hasResponded;
        private set
        {
            if (!Set(ref _hasResponded, value))
                return;
            AcceptCommand.RaiseCanExecuteChanged();
            DeclineCommand.RaiseCanExecuteChanged();
        }
    }

    // ---- result banner ----

    public bool ResultVisible { get => _resultVisible; private set => Set(ref _resultVisible, value); }
    public string ResultTitle { get => _resultTitle; private set => Set(ref _resultTitle, value); }
    public Brush ResultBrush { get => _resultBrush; private set => Set(ref _resultBrush, value); }
    public string ResultDetail { get => _resultDetail; private set => Set(ref _resultDetail, value); }

    // ---- commands ----

    private void ToggleQueue()
    {
        if (Restricted && !IsQueued)
        {
            Status = "Restricted (ccfst): only bot duels are available.";
            return;
        }
        if (IsQueued)
        {
            if (_conn.Send(new QueueLeaveRequest()))
                Status = "Leaving queue…";
        }
        else
        {
            if (_conn.Send(new QueueJoinRequest { Mode = GameMode.Duel }))
                Status = "Joining duel queue…";
        }
    }

    private void StartSpeedrun()
    {
        if (Restricted)
        {
            Status = "Restricted (ccfst): only bot duels are available.";
            return;
        }
        if (_conn.Send(new SpeedrunStartRequest()))
            Status = "Requesting speedrun session…";
    }

    private void PlayVsBot()
    {
        if (_conn.Send(new BotDuelRequest { Difficulty = SelectedBotTier.Difficulty }))
            Status = "Requesting a " + SelectedBotTier.Name + " bot duel…";
    }

    private void AcceptMatch()
    {
        if (_conn.Send(new MatchAccept { MatchId = _matchId }))
        {
            HasResponded = true;
            Status = "Match accepted — waiting for opponent…";
        }
    }

    private void DeclineMatch()
    {
        _conn.Send(new MatchDecline { MatchId = _matchId });
        MatchFoundVisible = false;
        Status = "Match declined.";
    }

    // ---- server events (marshaled to the UI thread) ----

    private void OnQueueStatus(QueueStatus m) => Ui(() =>
    {
        IsQueued = m.InQueue;
        _queuedAtUnixMs = m.QueuedAtUnixMs;
        if (m.InQueue)
        {
            QueueInfoText = m.QueueSize > 1
                ? "In queue — position " + m.Position + " of " + m.QueueSize
                : "Searching for an opponent…";
            Status = "Queued for a ranked duel.";
        }
        else if (!MatchFoundVisible)
        {
            Status = "Not in queue.";
        }
    });

    private void OnMatchFound(MatchFound m) => Ui(() =>
    {
        _matchId = m.MatchId;
        OpponentName = string.IsNullOrWhiteSpace(m.Opponent.DisplayName) ? m.Opponent.Username : m.Opponent.DisplayName;
        OpponentMeta = m.Opponent.Elo + " elo · " + m.Opponent.Division;
        _acceptTimeoutSec = Math.Max(1, m.AcceptTimeoutSec);
        // v2: the server sends an absolute accept deadline so the countdown ignores
        // network latency; fall back to receive-time + timeout when it is absent (0)
        // or wildly off the local clock (skew would break the countdown either way).
        _acceptDeadlineUtc = DateTime.UtcNow.AddSeconds(_acceptTimeoutSec);
        if (m.AcceptDeadlineUnixMs > 0)
        {
            DateTime deadline = DateTimeOffset.FromUnixTimeMilliseconds(m.AcceptDeadlineUnixMs).UtcDateTime;
            double remaining = (deadline - DateTime.UtcNow).TotalSeconds;
            if (remaining > 0 && remaining <= _acceptTimeoutSec + 60)
                _acceptDeadlineUtc = deadline;
        }
        HasResponded = false;
        double leftSec = (_acceptDeadlineUtc - DateTime.UtcNow).TotalSeconds;
        AcceptProgress = Math.Clamp(leftSec / _acceptTimeoutSec * 100.0, 0.0, 100.0);
        AcceptSecondsText = ((int)Math.Ceiling(leftSec)).ToString(CultureInfo.InvariantCulture) + " s";
        MatchFoundVisible = true;
        Status = "Match found!";
    });

    private void OnMatchLaunch(MatchLaunch m) => Ui(() =>
    {
        MatchFoundVisible = false;
        IsQueued = false;
        _ = WriteSessionAndLaunchAsync(m.ServerHost, m.ServerPort, m.GameToken, m.Mode, m.MatchId,
            "Duel vs " + m.OpponentName + " (" + m.OpponentElo + " elo)");
    });

    private void OnMatchCancelled(MatchCancelled m) => Ui(() =>
    {
        MatchFoundVisible = false;
        Status = string.IsNullOrEmpty(m.Reason) ? "Match cancelled." : "Match cancelled: " + m.Reason;
        // If a session.ini was already written for a launch that never ran (or the
        // game is still holding a cancelled duel handshake), clear both copies.
        _launcher.DeleteSessionFiles();
    });

    private void OnMatchResult(MatchResultMsg m) => Ui(() =>
    {
        switch (m.Outcome)
        {
            case MatchOutcome.YouWin:
                ResultTitle = "VICTORY";
                ResultBrush = Theme.Good;
                break;
            case MatchOutcome.YouLose:
                ResultTitle = "DEFEAT";
                ResultBrush = Theme.Bad;
                break;
            case MatchOutcome.Draw:
                ResultTitle = "DRAW";
                ResultBrush = Theme.Warn;
                break;
            default:
                ResultTitle = "MATCH ABORTED";
                ResultBrush = Theme.Muted;
                break;
        }
        // Forfeit / game-disconnect often leaves one or both times at -1.
        bool disconnectLike = m.YourTimeMs < 0 || m.OppTimeMs < 0;
        string forfeitNote = disconnectLike ? "\n(Opponent or game disconnected.)" : "";
        ResultDetail =
            "Winner: " + (string.IsNullOrEmpty(m.WinnerName) ? "—" : m.WinnerName) + "\n" +
            "Elo " + Fmt.Signed(m.EloDelta) + " → " + m.NewElo + "\n" +
            "Your time " + Fmt.Time(m.YourTimeMs) + "  ·  Opponent " + Fmt.Time(m.OppTimeMs)
            + forfeitNote;
        ResultVisible = true;
        Status = disconnectLike ? "Match finished (disconnect / forfeit)." : "Match finished.";
        // Non-room sessions never hit Rooms Leave — drop both session.ini copies so
        // the in-game View/roam exit path (AnySessionFilePresent) can fire and a
        // stale handshake cannot be re-consumed after the match ends.
        _launcher.DeleteSessionFiles();
    });

    private void OnSpeedrunStart(SpeedrunStartResponse m) => Ui(() =>
    {
        if (!m.Ok)
        {
            Status = "Speedrun start failed: " + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error);
            return;
        }
        _ = WriteSessionAndLaunchAsync(m.ServerHost, m.ServerPort, m.GameToken, GameMode.Speedrun, m.SessionId, "Speedrun session");
    });

    private void OnBotDuelResponse(BotDuelResponse m) => Ui(() =>
    {
        if (m.Ok)
        {
            // The normal MatchFound → accept → MatchLaunch flow takes over from here.
            Status = "Bot duel starting…";
            return;
        }
        Status = m.Error == "no_bots"
            ? "No bot replays available in that tier yet — ask an admin to import some."
            : "Bot duel failed: " + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error);
    });

    private void OnServerError(ErrorMsg m) => Ui(() =>
    {
        if (m.Code == "banned_bots_only")
        {
            Restricted = true;
            Status = "Restricted (ccfst): only bot duels are available.";
            return;
        }
        Status = "Server: " + (string.IsNullOrEmpty(m.Code) ? m.Message : m.Code + " — " + m.Message);
    });

    // ---- launch ----

    private async Task WriteSessionAndLaunchAsync(string host, int port, string token, GameMode mode, string contextId, string label)
    {
        try
        {
            Status = label + " — verifying mod (SHA-256)…";
            await _launcher.WriteSessionAndLaunchAsync(host, port, token, mode, contextId).ConfigureAwait(true);
            Status = label + " — session written, launching Getting Over It via Steam… switch to the game.";
        }
        catch (Exception ex)
        {
            Status = "Launch failed: " + ex.Message;
        }
    }

    // ---- timer ----

    private void OnTick(object? sender, EventArgs e)
    {
        if (IsQueued)
        {
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long start = _queuedAtUnixMs > 0 ? _queuedAtUnixMs : _localQueueStartMs;
            long elapsed = now - start;
            if (elapsed < 0 || elapsed > 24L * 3600 * 1000)
                elapsed = now - _localQueueStartMs; // server clock skew — trust the local clock
            QueueTimeText = Fmt.Clock(elapsed);
        }

        if (MatchFoundVisible)
        {
            double leftSec = (_acceptDeadlineUtc - DateTime.UtcNow).TotalSeconds;
            if (leftSec <= 0)
            {
                MatchFoundVisible = false;
                Status = HasResponded
                    ? "Opponent did not respond — waiting for the server…"
                    : "Match accept window expired.";
            }
            else
            {
                AcceptProgress = Math.Clamp(leftSec / _acceptTimeoutSec * 100.0, 0.0, 100.0);
                AcceptSecondsText = ((int)Math.Ceiling(leftSec)).ToString(CultureInfo.InvariantCulture) + " s";
            }
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        _timer.Tick -= OnTick;
        _conn.QueueStatusReceived -= OnQueueStatus;
        _conn.MatchFoundReceived -= OnMatchFound;
        _conn.MatchLaunchReceived -= OnMatchLaunch;
        _conn.MatchCancelledReceived -= OnMatchCancelled;
        _conn.MatchResultReceived -= OnMatchResult;
        _conn.SpeedrunStartReceived -= OnSpeedrunStart;
        _conn.BotDuelResponseReceived -= OnBotDuelResponse;
        _conn.ErrorReceived -= OnServerError;
    }
}

/// <summary>One entry of the Play tab's VS BOT difficulty selector.</summary>
public sealed class BotTierOption
{
    public BotTierOption(BotDifficulty difficulty, int elo)
    {
        Difficulty = difficulty;
        Elo = elo;
    }

    public BotDifficulty Difficulty { get; }
    public int Elo { get; }
    public string Name => Difficulty.ToString();
    public string EloText => Elo.ToString(CultureInfo.InvariantCulture) + " elo";
}
