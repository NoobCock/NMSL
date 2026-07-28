using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using Microsoft.Win32;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Client.Views;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

public sealed class ReplayRow
{
    public long Id { get; set; }
    public string ModeText { get; set; } = "";
    public string TimeText { get; set; } = "—";
    public string DurationText { get; set; } = "—";
    public string WhenText { get; set; } = "";
    public string ContextId { get; set; } = "";
    /// <summary>Only finished runs (TimeMs &gt;= 0) can back a challenge.</summary>
    public bool CanChallenge { get; set; }
}

/// <summary>
/// Replays tab: list/download .nmslrpl files, or open unified in-game View.
/// </summary>
public sealed class ReplaysViewModel : ObservableObject, IDisposable
{
    private enum IntentKind : byte { SaveToDisk, ViewInGame }

    /// <summary>What to do with a ReplayDownloadResponse once it arrives.</summary>
    private sealed class PendingIntent
    {
        public IntentKind Kind;
        public string SavePath = ""; // SaveToDisk only
    }

    private readonly ServerConnection _conn;
    private readonly GameLauncher _launcher;
    private readonly Dictionary<long, PendingIntent> _pending = new();
    private ReplayRow? _selectedRow;
    private bool _awaitingCreate;
    /// <summary>True only while a list request from this tab is in flight; other tabs also use ReplayList.</summary>
    private bool _awaitingList;
    private string _status = "";

    public ReplaysViewModel(ServerConnection conn, GameLauncher launcher)
    {
        _conn = conn;
        _launcher = launcher;
        RefreshCommand = new RelayCommand(_ => Refresh());
        DownloadCommand = new RelayCommand(_ => Download(), _ => SelectedRow != null);
        ViewCommand = new RelayCommand(p => Fetch(p as ReplayRow ?? SelectedRow, IntentKind.ViewInGame));
        SendChallengeCommand = new RelayCommand(p => SendChallenge(p as ReplayRow ?? SelectedRow));
        conn.ReplayListReceived += OnReplayList;
        conn.ReplayDownloadReceived += OnReplayDownload;
        conn.ChallengeCreateResponseReceived += OnChallengeCreate;
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand DownloadCommand { get; }
    public RelayCommand ViewCommand { get; }
    public RelayCommand SendChallengeCommand { get; }

    public ObservableCollection<ReplayRow> Rows { get; } = new();

    public ReplayRow? SelectedRow
    {
        get => _selectedRow;
        set
        {
            if (Set(ref _selectedRow, value))
                DownloadCommand.RaiseCanExecuteChanged();
        }
    }

    public string Status { get => _status; private set => Set(ref _status, value); }

    public void Refresh()
    {
        if (_conn.Send(new ReplayListRequest { Username = "", ModeFilter = 255, Offset = 0, Count = 100 }))
        {
            _awaitingList = true;
            Status = "Loading…";
        }
    }

    private void Download()
    {
        var row = SelectedRow;
        if (row == null)
            return;

        var dialog = new SaveFileDialog
        {
            Title = "Save replay",
            Filter = "NMSL replay (*.nmslrpl)|*.nmslrpl|All files (*.*)|*.*",
            DefaultExt = ".nmslrpl",
            FileName = row.ModeText.ToLowerInvariant() + "-" + row.Id + ".nmslrpl",
        };
        if (dialog.ShowDialog() != true)
            return;

        _pending[row.Id] = new PendingIntent { Kind = IntentKind.SaveToDisk, SavePath = dialog.FileName };
        Status = "Downloading replay #" + row.Id + "…";
        _conn.Send(new ReplayDownloadRequest { ReplayId = row.Id });
    }

    /// <summary>Download the replay, then launch unified View in-game.</summary>
    private void Fetch(ReplayRow? row, IntentKind kind)
    {
        if (row == null)
            return;
        if (!_launcher.GamePathLooksValid)
        {
            Status = "Game folder is not set (not a Getting Over It install) — fix it in the Settings tab first.";
            return;
        }
        _pending[row.Id] = new PendingIntent { Kind = kind };
        Status = "Replay #" + row.Id + ": downloading…";
        _conn.Send(new ReplayDownloadRequest { ReplayId = row.Id });
    }

    /// <summary>Prompt for a rival's username and send this replay as a "beat my time" challenge.</summary>
    private void SendChallenge(ReplayRow? row)
    {
        if (row == null)
            return;
        if (!row.CanChallenge)
        {
            Status = "Replay #" + row.Id + " has no finish time — only finished runs can back a challenge.";
            return;
        }
        string? target = PromptDialog.Show("Send as challenge", "Challenge which player? (username)");
        if (target == null)
            return;
        if (_conn.Send(new ChallengeCreateRequest { TargetUsername = target, ReplayId = row.Id }))
        {
            _awaitingCreate = true;
            Status = "Challenging " + target + " with replay #" + row.Id + "…";
        }
    }

    private void OnReplayList(ReplayListResponse m) => Ui(() =>
    {
        if (!_awaitingList)
            return; // History (and any other) ReplayList traffic must not stomp this tab
        _awaitingList = false;

        Rows.Clear();
        foreach (var meta in m.Replays)
        {
            Rows.Add(new ReplayRow
            {
                Id = meta.Id,
                ModeText = meta.Mode.ToString(),
                TimeText = Fmt.Time(meta.TimeMs),
                DurationText = Fmt.Time(meta.DurationMs),
                WhenText = Fmt.When(meta.CreatedUnixMs),
                ContextId = meta.ContextId,
                CanChallenge = meta.TimeMs >= 0,
            });
        }
        Status = Rows.Count + " of " + m.Total + " replays";
    });

    private void OnReplayDownload(ReplayDownloadResponse m) => Ui(() =>
    {
        if (!_pending.TryGetValue(m.ReplayId, out var intent))
            return;
        _pending.Remove(m.ReplayId);

        if (!m.Ok)
        {
            Status = "Download failed: " + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error);
            return;
        }

        if (intent.Kind == IntentKind.SaveToDisk)
        {
            try
            {
                File.WriteAllBytes(intent.SavePath, m.Data);
                Status = "Saved " + intent.SavePath;
            }
            catch (Exception ex)
            {
                Status = "Save failed: " + ex.Message;
            }
            return;
        }

        // ViewInGame: stage the file for the mod, write view: session, launch Steam.
        _ = LaunchViewAsync(m.ReplayId, m.Data);
    });

    private async Task LaunchViewAsync(long replayId, byte[] data)
    {
        try
        {
            string fileName = "view-" + replayId + ".nmslrpl";
            Directory.CreateDirectory(_launcher.ReplaysDir);
            await File.WriteAllBytesAsync(Path.Combine(_launcher.ReplaysDir, fileName), data).ConfigureAwait(true);
            Status = "Replay #" + replayId + ": verifying mod (SHA-256)…";
            await _launcher.LaunchViewAsync(new[] { fileName }).ConfigureAwait(true);
            Status = "Replay #" + replayId + ": launching Getting Over It via Steam… switch to the game.";
        }
        catch (Exception ex)
        {
            Status = "View failed: " + ex.Message;
        }
    }

    private void OnChallengeCreate(ChallengeCreateResponse m) => Ui(() =>
    {
        if (!_awaitingCreate)
            return; // sent from another tab
        _awaitingCreate = false;
        Status = m.Ok && m.Challenge != null
            ? "Challenge sent to " + m.Challenge.ToUsername + " — they must beat " + Fmt.Time(m.Challenge.TargetTimeMs) + "."
            : "Challenge failed: " + (string.IsNullOrEmpty(m.Error) ? "unknown error" : m.Error);
    });

    public void Dispose()
    {
        _conn.ReplayListReceived -= OnReplayList;
        _conn.ReplayDownloadReceived -= OnReplayDownload;
        _conn.ChallengeCreateResponseReceived -= OnChallengeCreate;
    }
}
