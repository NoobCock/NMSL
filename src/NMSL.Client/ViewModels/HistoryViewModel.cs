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

public sealed class HistoryRow
{
    public string MatchId { get; set; } = "";
    public string WhenText { get; set; } = "";
    public string OpponentName { get; set; } = "";
    public string OutcomeText { get; set; } = "";
    public Brush OutcomeBrush { get; set; } = Theme.Muted;
    public string EloDeltaText { get; set; } = "";
    public Brush EloDeltaBrush { get; set; } = Theme.Muted;
    public string YourTimeText { get; set; } = "—";
    public string OppTimeText { get; set; } = "—";
}

/// <summary>
/// History tab: the player's finished duels, newest first (server order).
/// Each row can be spectated: both players' replays for that match are looked
/// up (your own list filtered by ContextId, the opponent's by username),
/// downloaded into the game folder as spectate-&lt;matchId&gt;-a/-b.nmslrpl and
/// launched in the full spectator viewer. If only one side is stored the
/// viewer opens with that side alone; duel replays only exist for matches
/// played after replay upload went live, so old rows may have none.
/// </summary>
public sealed class HistoryViewModel : ObservableObject, IDisposable
{
    private enum SpectateStage : byte { Idle, ListingOwn, ListingOpponent, Downloading }

    /// <summary>State of the in-flight spectate lookup/download pipeline.</summary>
    private sealed class SpectateFlow
    {
        public string MatchId = "";
        public string Opponent = "";
        public long OwnReplayId = -1;
        public long OppReplayId = -1;
        public List<long> DownloadIds = new();   // parallel to FileNames
        public List<string> FileNames = new();
        public int NextDownload;                 // index of the download in flight
        public List<string> WrittenFiles = new();
        public List<string> Notes = new();       // degradations to surface at launch
    }

    private readonly ServerConnection _conn;
    private readonly GameLauncher _launcher;
    private SpectateStage _stage = SpectateStage.Idle;
    private SpectateFlow? _flow;
    private string _status = "";

    public HistoryViewModel(ServerConnection conn, GameLauncher launcher)
    {
        _conn = conn;
        _launcher = launcher;
        RefreshCommand = new RelayCommand(_ => Refresh());
        SpectateDuelCommand = new RelayCommand(p => SpectateDuel(p as HistoryRow));
        conn.MatchHistoryReceived += OnHistory;
        conn.MatchResultReceived += OnMatchResult;
        conn.ReplayListReceived += OnReplayList;
        conn.ReplayDownloadReceived += OnReplayDownload;
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand SpectateDuelCommand { get; }
    public ObservableCollection<HistoryRow> Rows { get; } = new();
    public string Status { get => _status; private set => Set(ref _status, value); }

    public void Refresh()
    {
        Status = "Loading…";
        _conn.Send(new MatchHistoryRequest { Offset = 0, Count = 100 });
    }

    private void OnHistory(MatchHistoryResponse m) => Ui(() =>
    {
        Rows.Clear();
        foreach (var record in m.Records)
            Rows.Add(Map(record));
        if (_stage == SpectateStage.Idle) // don't stomp spectate progress text
            Status = Rows.Count + " of " + m.Total + " matches";
    });

    private void OnMatchResult(MatchResultMsg _) => Ui(Refresh); // keep the tab fresh after each duel

    // ---- spectate pipeline ----
    // Steps: list own replays -> list opponent's -> download each hit ->
    // write spectate files -> launch. List responses echo the request username
    // (empty = own list) so empty opponent lists are not confused with a
    // delayed empty own/Replays-tab response; downloads correlate by replay id.

    private void SpectateDuel(HistoryRow? row)
    {
        if (row == null || string.IsNullOrEmpty(row.MatchId))
            return;
        if (!_launcher.GamePathLooksValid)
        {
            Status = "Game folder is not set (not a Getting Over It install) — fix it in the Settings tab first.";
            return;
        }
        // Clicking again (same or another row) abandons any stuck flow.
        _flow = new SpectateFlow { MatchId = row.MatchId, Opponent = row.OpponentName };
        _stage = SpectateStage.ListingOwn;
        Status = "View duel vs " + _flow.Opponent + ": listing your replays…";
        if (!_conn.Send(new ReplayListRequest { Username = "", ModeFilter = (byte)GameMode.Duel, Offset = 0, Count = 200 }))
            AbortFlow("connection lost");
    }

    private void OnReplayList(ReplayListResponse m) => Ui(() =>
    {
        var flow = _flow;
        if (flow == null)
            return;

        if (_stage == SpectateStage.ListingOwn)
        {
            // A stale Replays-tab refresh would also be an own-replays list, so
            // consuming a mismatched response here is harmless.
            flow.OwnReplayId = FindReplayForMatch(m.Replays, flow.MatchId);
            _stage = SpectateStage.ListingOpponent;
            Status = "View duel vs " + flow.Opponent + ": listing " + flow.Opponent + "'s replays…";
            if (!_conn.Send(new ReplayListRequest { Username = flow.Opponent, ModeFilter = (byte)GameMode.Duel, Offset = 0, Count = 200 }))
                AbortFlow("connection lost");
            return;
        }

        if (_stage != SpectateStage.ListingOpponent)
            return;
        // Correlate with the opponent request. Prefer the request-username echo
        // so an empty opponent list is accepted while a delayed empty own/
        // Replays-tab list is not. Fall back to scanning entry usernames when
        // the echo is absent (legacy servers); unattributable empty lists are
        // ignored so they cannot steal the real opponent response mid-flow.
        if (!string.IsNullOrEmpty(m.Username))
        {
            if (!string.Equals(m.Username, flow.Opponent, StringComparison.OrdinalIgnoreCase))
                return;
        }
        else
        {
            if (m.Replays.Count == 0)
                return;
            foreach (var meta in m.Replays)
            {
                if (!string.Equals(meta.Username, flow.Opponent, StringComparison.OrdinalIgnoreCase))
                    return;
            }
        }
        flow.OppReplayId = FindReplayForMatch(m.Replays, flow.MatchId);
        BeginDownloads(flow);
    });

    private static long FindReplayForMatch(List<ReplayMeta> replays, string matchId)
    {
        foreach (var meta in replays)
        {
            if (string.Equals(meta.ContextId, matchId, StringComparison.Ordinal))
                return meta.Id;
        }
        return -1;
    }

    private void BeginDownloads(SpectateFlow flow)
    {
        string baseName = "spectate-" + SafeFileName(flow.MatchId);
        if (flow.OwnReplayId >= 0)
        {
            flow.DownloadIds.Add(flow.OwnReplayId);
            flow.FileNames.Add(baseName + "-a.nmslrpl");
        }
        if (flow.OppReplayId >= 0)
        {
            flow.DownloadIds.Add(flow.OppReplayId);
            flow.FileNames.Add(baseName + "-b.nmslrpl");
        }

        if (flow.DownloadIds.Count == 0)
        {
            AbortFlow("no replays stored for this match (duels before the replay-upload fix have none)");
            return;
        }
        if (flow.OwnReplayId < 0)
            flow.Notes.Add("your replay is missing — showing " + flow.Opponent + "'s side only");
        if (flow.OppReplayId < 0)
            flow.Notes.Add(flow.Opponent + "'s replay is missing — showing your side only");

        _stage = SpectateStage.Downloading;
        RequestNextDownload(flow);
    }

    private void RequestNextDownload(SpectateFlow flow)
    {
        Status = "View duel vs " + flow.Opponent + ": downloading replay "
            + (flow.NextDownload + 1) + " of " + flow.DownloadIds.Count + "…";
        if (!_conn.Send(new ReplayDownloadRequest { ReplayId = flow.DownloadIds[flow.NextDownload] }))
            AbortFlow("connection lost");
    }

    private void OnReplayDownload(ReplayDownloadResponse m) => Ui(() =>
    {
        var flow = _flow;
        if (flow == null || _stage != SpectateStage.Downloading)
            return;
        if (flow.NextDownload >= flow.DownloadIds.Count || m.ReplayId != flow.DownloadIds[flow.NextDownload])
            return; // another tab's download, not ours

        int index = flow.NextDownload;
        flow.NextDownload++;

        if (!m.Ok)
        {
            flow.Notes.Add("replay #" + m.ReplayId + " failed to download ("
                + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error) + ")");
        }
        else
        {
            try
            {
                Status = "View duel vs " + flow.Opponent + ": writing " + flow.FileNames[index] + "…";
                Directory.CreateDirectory(_launcher.ReplaysDir);
                File.WriteAllBytes(Path.Combine(_launcher.ReplaysDir, flow.FileNames[index]), m.Data);
                flow.WrittenFiles.Add(flow.FileNames[index]);
            }
            catch (Exception ex)
            {
                flow.Notes.Add(flow.FileNames[index] + " could not be written (" + ex.Message + ")");
            }
        }

        if (flow.NextDownload < flow.DownloadIds.Count)
            RequestNextDownload(flow);
        else
            Launch(flow);
    });

    private void Launch(SpectateFlow flow)
    {
        _flow = null;
        _stage = SpectateStage.Idle;
        if (flow.WrittenFiles.Count == 0)
        {
            Status = "View duel vs " + flow.Opponent + " failed: " + string.Join("; ", flow.Notes) + ".";
            return;
        }
        _ = LaunchViewDuelAsync(flow);
    }

    private async Task LaunchViewDuelAsync(SpectateFlow flow)
    {
        try
        {
            Status = "View duel vs " + flow.Opponent + ": verifying mod (SHA-256)…";
            await _launcher.LaunchViewAsync(flow.WrittenFiles.ToArray()).ConfigureAwait(true);
            Status = "View duel vs " + flow.Opponent + ": launching Getting Over It via Steam… switch to the game."
                + (flow.Notes.Count > 0 ? " Note: " + string.Join("; ", flow.Notes) + "." : "");
        }
        catch (Exception ex)
        {
            Status = "View launch failed: " + ex.Message;
        }
    }

    private void AbortFlow(string reason)
    {
        var flow = _flow;
        _flow = null;
        _stage = SpectateStage.Idle;
        Status = flow == null ? reason : "View duel vs " + flow.Opponent + ": " + reason + ".";
    }

    /// <summary>Match ids are GUID hex, but never trust a server string in a path.</summary>
    private static string SafeFileName(string s)
    {
        char[] chars = s.ToCharArray();
        foreach (char bad in Path.GetInvalidFileNameChars())
        {
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] == bad)
                    chars[i] = '-';
            }
        }
        return new string(chars);
    }

    private static HistoryRow Map(MatchRecord r)
    {
        string outcomeText;
        Brush outcomeBrush;
        switch (r.Outcome)
        {
            case MatchOutcome.YouWin: outcomeText = "WIN"; outcomeBrush = Theme.Good; break;
            case MatchOutcome.YouLose: outcomeText = "LOSS"; outcomeBrush = Theme.Bad; break;
            case MatchOutcome.Draw: outcomeText = "DRAW"; outcomeBrush = Theme.Warn; break;
            case MatchOutcome.Aborted: outcomeText = "ABORTED"; outcomeBrush = Theme.Muted; break;
            default: outcomeText = "—"; outcomeBrush = Theme.Muted; break;
        }

        return new HistoryRow
        {
            MatchId = r.MatchId,
            WhenText = Fmt.When(r.StartedUnixMs),
            OpponentName = r.OpponentName,
            OutcomeText = outcomeText,
            OutcomeBrush = outcomeBrush,
            EloDeltaText = Fmt.Signed(r.EloDelta),
            EloDeltaBrush = r.EloDelta > 0 ? Theme.Good : r.EloDelta < 0 ? Theme.Bad : Theme.Muted,
            YourTimeText = Fmt.Time(r.YourTimeMs),
            OppTimeText = Fmt.Time(r.OppTimeMs),
        };
    }

    public void Dispose()
    {
        _conn.MatchHistoryReceived -= OnHistory;
        _conn.MatchResultReceived -= OnMatchResult;
        _conn.ReplayListReceived -= OnReplayList;
        _conn.ReplayDownloadReceived -= OnReplayDownload;
    }
}
