using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

public sealed class ChallengeRow
{
    public long Id { get; set; }
    public string DirectionText { get; set; } = "";
    public string Opponent { get; set; } = "";
    public string TargetTimeText { get; set; } = "—";
    public string StateText { get; set; } = "";
    public Brush StateBrush { get; set; } = Theme.Muted;
    public string WhenText { get; set; } = "";
    public string ResultTimeText { get; set; } = "—";
    public bool IsPendingIncoming { get; set; }
}

/// <summary>
/// Challenges tab: "beat my time" challenges in both directions, newest first.
/// Accepting one downloads the challenger's replay into the game folder as
/// <c>challenge-&lt;id&gt;.nmslrpl</c>, writes a Speedrun session bound to the
/// challenge (ContextId <c>challenge:&lt;id&gt;|challenge-&lt;id&gt;.nmslrpl</c>)
/// and launches the game — the mod races the ghost against the live run.
/// </summary>
public sealed class ChallengesViewModel : ObservableObject, IDisposable
{
    /// <summary>Launch context for an accepted challenge, waiting on its replay download.</summary>
    private sealed class PendingLaunch
    {
        public long ChallengeId;
        public string GameToken = "";
        public string ServerHost = "";
        public int ServerPort;
        public long TargetTimeMs = -1;
    }

    private readonly ServerConnection _conn;
    private readonly GameLauncher _launcher;
    private readonly string _username;
    private readonly Dictionary<long, ChallengeInfo> _known = new();           // challenge id -> latest info
    private readonly Dictionary<long, bool> _awaitingRespond = new();          // challenge id -> accept?
    private readonly Dictionary<long, PendingLaunch> _pendingDownloads = new(); // replay id -> launch context
    private string _status = "";

    public ChallengesViewModel(ServerConnection conn, GameLauncher launcher, string username)
    {
        _conn = conn;
        _launcher = launcher;
        _username = username;
        RefreshCommand = new RelayCommand(_ => Refresh());
        AcceptCommand = new RelayCommand(p => Respond(p as ChallengeRow, accept: true));
        DeclineCommand = new RelayCommand(p => Respond(p as ChallengeRow, accept: false));
        conn.ChallengeListReceived += OnChallengeList;
        conn.ChallengeRespondReceived += OnChallengeRespond;
        conn.ChallengeCreateResponseReceived += OnChallengeCreate;
        conn.ChallengeNotifyReceived += OnChallengeNotify;
        conn.ChallengeResultReceived += OnChallengeResult;
        conn.ReplayDownloadReceived += OnReplayDownload;
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand AcceptCommand { get; }
    public RelayCommand DeclineCommand { get; }

    public ObservableCollection<ChallengeRow> Rows { get; } = new();

    public string Status { get => _status; private set => Set(ref _status, value); }

    public void Refresh()
    {
        Status = "Loading…";
        _conn.Send(new ChallengeListRequest());
    }

    /// <summary>Re-pull the list without clobbering an in-flight status line.</summary>
    private void RefreshQuiet() => _conn.Send(new ChallengeListRequest());

    /// <summary>The other player's username for a known challenge (banners); falls back to the id.</summary>
    public string OpponentNameFor(long challengeId)
        => _known.TryGetValue(challengeId, out var c) ? OpponentOf(c) : "challenge #" + challengeId;

    public static string StateLabel(ChallengeState state) => state switch
    {
        ChallengeState.Pending => "PENDING",
        ChallengeState.Accepted => "ACCEPTED",
        ChallengeState.CompletedBeaten => "BEATEN",
        ChallengeState.CompletedFailed => "FAILED",
        ChallengeState.Declined => "DECLINED",
        ChallengeState.Expired => "EXPIRED",
        _ => state.ToString().ToUpperInvariant(),
    };

    public static Brush StateBrushFor(ChallengeState state) => state switch
    {
        ChallengeState.Pending => Theme.Warn,
        ChallengeState.Accepted => Theme.Accent,
        ChallengeState.CompletedBeaten => Theme.Good,
        ChallengeState.CompletedFailed => Theme.Bad,
        _ => Theme.Muted,
    };

    private bool IsIncoming(ChallengeInfo c)
        => string.Equals(c.ToUsername, _username, StringComparison.OrdinalIgnoreCase);

    private string OpponentOf(ChallengeInfo c) => IsIncoming(c) ? c.FromUsername : c.ToUsername;

    // ---- commands ----

    private void Respond(ChallengeRow? row, bool accept)
    {
        if (row == null)
            return;
        if (accept && !_launcher.GamePathLooksValid)
        {
            Status = "Game folder is not set (not a Getting Over It install) — fix it in the Settings tab first.";
            return;
        }
        if (_conn.Send(new ChallengeRespondRequest { ChallengeId = row.Id, Accept = accept }))
        {
            _awaitingRespond[row.Id] = accept;
            Status = (accept ? "Accepting" : "Declining") + " challenge from " + row.Opponent + "…";
        }
    }

    // ---- server events (marshaled to the UI thread) ----

    private void OnChallengeList(ChallengeListResponse m) => Ui(() =>
    {
        Rows.Clear();
        foreach (var c in m.Challenges)
        {
            _known[c.Id] = c;
            bool incoming = IsIncoming(c);
            Rows.Add(new ChallengeRow
            {
                Id = c.Id,
                DirectionText = incoming ? "◀ IN" : "OUT ▶",
                Opponent = OpponentOf(c),
                TargetTimeText = Fmt.Time(c.TargetTimeMs),
                StateText = StateLabel(c.State),
                StateBrush = StateBrushFor(c.State),
                WhenText = Fmt.When(c.CreatedUnixMs),
                ResultTimeText = Fmt.Time(c.ResultTimeMs),
                IsPendingIncoming = incoming && c.State == ChallengeState.Pending,
            });
        }
        if (_awaitingRespond.Count == 0 && _pendingDownloads.Count == 0)
            Status = Rows.Count == 0
                ? "No challenges yet — send one from the Leaderboards or Replays tab."
                : Rows.Count + " challenges";
    });

    private void OnChallengeRespond(ChallengeRespondResponse m) => Ui(() =>
    {
        if (!_awaitingRespond.TryGetValue(m.ChallengeId, out bool accepted))
            return; // not ours (or a duplicate)
        _awaitingRespond.Remove(m.ChallengeId);

        if (!m.Ok)
        {
            Status = "Challenge response failed: " + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error);
            RefreshQuiet();
            return;
        }

        if (!accepted)
        {
            Status = "Challenge declined.";
            RefreshQuiet();
            return;
        }

        // Accepted: fetch the challenger's replay, then launch the ghost race.
        _pendingDownloads[m.ReplayId] = new PendingLaunch
        {
            ChallengeId = m.ChallengeId,
            GameToken = m.GameToken,
            ServerHost = m.ServerHost,
            ServerPort = m.ServerPort,
            TargetTimeMs = m.TargetTimeMs,
        };
        Status = "Challenge accepted — downloading the challenger's replay…";
        _conn.Send(new ReplayDownloadRequest { ReplayId = m.ReplayId });
        RefreshQuiet();
    });

    private void OnReplayDownload(ReplayDownloadResponse m) => Ui(() =>
    {
        if (!_pendingDownloads.TryGetValue(m.ReplayId, out var launch))
            return; // the Replays tab's download, not ours
        _pendingDownloads.Remove(m.ReplayId);

        if (!m.Ok)
        {
            Status = "Challenge replay download failed: " + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error);
            return;
        }

        _ = LaunchChallengeAsync(launch, m.Data);
    });

    private async Task LaunchChallengeAsync(PendingLaunch launch, byte[] replayData)
    {
        try
        {
            string fileName = "challenge-" + launch.ChallengeId + ".nmslrpl";
            Directory.CreateDirectory(_launcher.ReplaysDir);
            await File.WriteAllBytesAsync(Path.Combine(_launcher.ReplaysDir, fileName), replayData).ConfigureAwait(true);
            Status = "Ghost race — verifying mod (SHA-256)…";
            await _launcher.WriteSessionAndLaunchAsync(launch.ServerHost, launch.ServerPort, launch.GameToken,
                GameMode.Speedrun, "challenge:" + launch.ChallengeId + "|" + fileName).ConfigureAwait(true);
            Status = "Ghost race ready — launching Getting Over It via Steam… beat "
                + Fmt.Time(launch.TargetTimeMs) + "!";
        }
        catch (Exception ex)
        {
            Status = "Challenge launch failed: " + ex.Message;
        }
    }

    private void OnChallengeCreate(ChallengeCreateResponse m) => Ui(() =>
    {
        // Sent from the Leaderboards/Replays tab — keep this list fresh.
        if (!m.Ok)
            return;
        if (m.Challenge != null)
            _known[m.Challenge.Id] = m.Challenge;
        RefreshQuiet();
    });

    private void OnChallengeNotify(ChallengeNotify m) => Ui(() =>
    {
        _known[m.Challenge.Id] = m.Challenge;
        RefreshQuiet();
    });

    private void OnChallengeResult(ChallengeResultMsg m) => Ui(() =>
    {
        // Challenge runs are non-room sessions; clean both session.ini copies so
        // the mod is not left holding a finished speedrun/view handshake.
        _launcher.DeleteSessionFiles();
        RefreshQuiet();
    });

    public void Dispose()
    {
        _conn.ChallengeListReceived -= OnChallengeList;
        _conn.ChallengeRespondReceived -= OnChallengeRespond;
        _conn.ChallengeCreateResponseReceived -= OnChallengeCreate;
        _conn.ChallengeNotifyReceived -= OnChallengeNotify;
        _conn.ChallengeResultReceived -= OnChallengeResult;
        _conn.ReplayDownloadReceived -= OnReplayDownload;
    }
}
