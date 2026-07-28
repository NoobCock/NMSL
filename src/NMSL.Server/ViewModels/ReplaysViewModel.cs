using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Replay;

namespace NMSL.Server;

/// <summary>One row of the Replays grid (immutable snapshot; the grid is rebuilt on refresh).</summary>
public sealed class ReplayItem
{
    public required long Id { get; init; }
    public required string Player { get; init; }
    public required string Mode { get; init; }
    public required string Time { get; init; }
    public required string Duration { get; init; }
    public required bool Flagged { get; init; }
    public required string FlagReason { get; init; }
    public required string Created { get; init; }
    public required string Context { get; init; }
    public required long TimeMs { get; init; }
}

/// <summary>
/// Replays tab: every stored replay, paged with player/mode/flagged filters, admin actions,
/// plus Replay Lab tools for importing/generating temp NMSLRPL2 tapes and staging them for
/// in-game View playback tests.
/// </summary>
public sealed class ReplaysViewModel : ObservableObject
{
    public const int PageSize = 100;

    /// <summary>Combo order: All, Duel, Speedrun, Practice, FreeRoam. 255 = all modes.</summary>
    private static readonly byte[] ModeFilters = { 255, 0, 1, 2, 3 };

    private readonly NmslServer _server;
    private readonly Action<string> _log;
    private int _offset;
    private int _total;

    public ReplaysViewModel(NmslServer server, Action<string> log)
    {
        _server = server;
        _log = log;
        RefreshCommand = new RelayCommand(_ => { _offset = 0; Refresh(); });
        PrevPageCommand = new RelayCommand(
            _ => { _offset = Math.Max(0, _offset - PageSize); Refresh(); },
            _ => _offset > 0);
        NextPageCommand = new RelayCommand(
            _ => { _offset += PageSize; Refresh(); },
            _ => _offset + PageSize < _total);
        DownloadCommand = new RelayCommand(_ => Download(), _ => SelectedItem != null);
        DeleteCommand = new RelayCommand(_ => Delete(), _ => SelectedItem != null);
        PromoteCommand = new RelayCommand(_ => Promote(), _ => SelectedItem is { Flagged: false, TimeMs: >= 0 });
        UnflagCommand = new RelayCommand(_ => Unflag(), _ => SelectedItem is { Flagged: true });

        LabImportCommand = new RelayCommand(_ => LabImport());
        LabGenerateCommand = new RelayCommand(_ => LabGenerate());
        LabAnalyzeSelectedCommand = new RelayCommand(_ => LabAnalyzeSelected(), _ => SelectedItem != null);
        LabAnalyzeFileCommand = new RelayCommand(_ => LabAnalyzeFile());
        LabSelfTestCommand = new RelayCommand(_ => LabSelfTest());
        LabOpenFolderCommand = new RelayCommand(_ => LabOpenFolder());
        LabBrowseGameDirCommand = new RelayCommand(_ => LabBrowseGameDir());
        LabStageForViewCommand = new RelayCommand(_ => LabStageForView(),
            _ => SelectedItem != null && !string.IsNullOrWhiteSpace(GameReplaysDir));
        LabCopyViewContextCommand = new RelayCommand(_ => LabCopyViewContext(), _ => SelectedItem != null);
    }

    public ObservableCollection<ReplayItem> Items { get; } = new();

    private ReplayItem? _selectedItem;
    public ReplayItem? SelectedItem
    {
        get => _selectedItem;
        set => Set(ref _selectedItem, value);
    }

    private string _playerFilter = "";
    public string PlayerFilter
    {
        get => _playerFilter;
        set => Set(ref _playerFilter, value);
    }

    /// <summary>Index into ModeFilters (0 = all).</summary>
    private int _modeFilterIndex;
    public int ModeFilterIndex
    {
        get => _modeFilterIndex;
        set
        {
            if (Set(ref _modeFilterIndex, value))
            {
                _offset = 0;
                Refresh();
            }
        }
    }

    private bool _flaggedOnly;
    public bool FlaggedOnly
    {
        get => _flaggedOnly;
        set
        {
            if (Set(ref _flaggedOnly, value))
            {
                _offset = 0;
                Refresh();
            }
        }
    }

    public string PageText => _total == 0
        ? "No replays"
        : $"{_offset + 1}–{Math.Min(_offset + PageSize, _total)} of {_total}";

    public RelayCommand RefreshCommand { get; }
    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }
    public RelayCommand DownloadCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand PromoteCommand { get; }
    public RelayCommand UnflagCommand { get; }

    // ----- Replay Lab -----
    public RelayCommand LabImportCommand { get; }
    public RelayCommand LabGenerateCommand { get; }
    public RelayCommand LabAnalyzeSelectedCommand { get; }
    public RelayCommand LabAnalyzeFileCommand { get; }
    public RelayCommand LabSelfTestCommand { get; }
    public RelayCommand LabOpenFolderCommand { get; }
    public RelayCommand LabBrowseGameDirCommand { get; }
    public RelayCommand LabStageForViewCommand { get; }
    public RelayCommand LabCopyViewContextCommand { get; }

    private string _labReport = "Replay Lab: import a local-*.nmslrpl from the game, generate a synthetic RPL2 tape, analyze motors/teleports, then stage into the game replays folder and open View.";
    public string LabReport
    {
        get => _labReport;
        set => Set(ref _labReport, value);
    }

    /// <summary>
    /// Game-side folder: <c>{GOI}/NMSLBattlefield/replays</c>. Stage copies land here for View.
    /// </summary>
    private string _gameReplaysDir = "";
    public string GameReplaysDir
    {
        get => _gameReplaysDir;
        set => Set(ref _gameReplaysDir, value);
    }

    public void Refresh()
    {
        try
        {
            byte mode = ModeFilters[Math.Clamp(ModeFilterIndex, 0, ModeFilters.Length - 1)];
            var (rows, total) = _server.Admin.ListReplays(PlayerFilter.Trim(), mode, FlaggedOnly, _offset, PageSize);
            _total = total;
            if (rows.Count == 0 && _offset > 0)
            {
                _offset = Math.Max(0, (Math.Max(1, total) - 1) / PageSize * PageSize);
                (rows, _total) = _server.Admin.ListReplays(PlayerFilter.Trim(), mode, FlaggedOnly, _offset, PageSize);
            }

            long selectedId = SelectedItem?.Id ?? -1;
            Items.Clear();
            foreach (var row in rows)
            {
                Items.Add(new ReplayItem
                {
                    Id = row.Id,
                    Player = row.Username,
                    Mode = ((GameMode)row.Mode).ToString(),
                    Time = Fmt.RunTime(row.TimeMs),
                    Duration = Fmt.Span(row.DurationMs),
                    Flagged = row.Flagged,
                    FlagReason = row.FlagReason,
                    Created = Fmt.LocalTime(row.CreatedUnixMs),
                    Context = row.ContextId,
                    TimeMs = row.TimeMs,
                });
            }
            if (selectedId >= 0)
                SelectedItem = Items.FirstOrDefault(i => i.Id == selectedId);
            OnPropertyChanged(nameof(PageText));
        }
        catch (Exception ex)
        {
            _log("[ui] replay list refresh failed: " + ex.Message);
        }
    }

    private void Download()
    {
        if (SelectedItem is not { } item)
            return;
        var row = _server.Admin.GetReplay(item.Id);
        byte[]? data = row == null ? null : _server.Admin.ReadReplayBytes(row);
        if (data == null)
        {
            _log($"[replays] download failed: replay {item.Id} file missing");
            return;
        }
        var save = new SaveFileDialog
        {
            Title = "Save replay",
            FileName = $"replay-{item.Id}-{item.Player}.nmslrpl",
            Filter = "NMSL replays (*.nmslrpl)|*.nmslrpl|All files (*.*)|*.*",
        };
        if (save.ShowDialog() != true)
            return;
        try
        {
            File.WriteAllBytes(save.FileName, data);
            _log($"[replays] saved replay {item.Id} to {save.FileName}");
        }
        catch (Exception ex)
        {
            _log("[replays] save failed: " + ex.Message);
        }
    }

    private void Delete()
    {
        if (SelectedItem is not { } item)
            return;
        var confirm = MessageBox.Show(
            $"Delete replay {item.Id} ({item.Player}, {item.Mode}, {item.Created})?\n"
            + "The database row and the file on disk are both removed. This cannot be undone.",
            "Delete replay",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;
        var (ok, error) = _server.Admin.DeleteReplay(item.Id);
        _log(ok
            ? $"[replays] deleted replay {item.Id}"
            : $"[replays] delete failed: {(error == "bot_library_entry" ? "a bot library entry still uses this replay — delete it there first" : error)}");
        Refresh();
    }

    private void Promote()
    {
        if (SelectedItem is not { } item)
            return;
        var suggested = item.TimeMs >= 0 ? BotLibrary.DeriveDifficulty(item.TimeMs) : BotDifficulty.Casual;
        var dialog = new BotDetailsDialog($"{item.Player} #{item.Id}", suggested) { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        var (row, error) = _server.Admin.PromoteReplay(item.Id, dialog.LabelValue, dialog.DifficultyValue);
        _log(row != null
            ? $"[replays] promoted replay {item.Id} to bot \"{row.Label}\" ({(BotDifficulty)row.Difficulty})"
            : $"[replays] promote failed: {error}");
    }

    private void Unflag()
    {
        if (SelectedItem is not { } item)
            return;
        var confirm = MessageBox.Show(
            $"Clear the anticheat flag on replay {item.Id}?\n\nReason recorded by the validator:\n{item.FlagReason}\n\n"
            + "Use this for confirmed false positives; the override is written to the audit log.",
            "Unflag replay",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;
        var (ok, error) = _server.Admin.UnflagReplay(item.Id);
        _log(ok
            ? $"[replays] unflagged replay {item.Id} (was: {item.FlagReason})"
            : $"[replays] unflag failed: {error}");
        Refresh();
    }

    // ---------- Replay Lab ----------

    private void LabImport()
    {
        var open = new OpenFileDialog
        {
            Title = "Import test replay (NMSLRPL2)",
            Filter = "NMSL replays (*.nmslrpl)|*.nmslrpl|All files (*.*)|*.*",
            Multiselect = false,
        };
        if (open.ShowDialog() != true)
            return;
        try
        {
            byte[] gz = File.ReadAllBytes(open.FileName);
            string note = Path.GetFileNameWithoutExtension(open.FileName);
            var (id, error, report) = _server.Admin.ImportTestReplay(gz, note);
            LabReport = report;
            if (id != null)
            {
                _log($"[lab] imported test replay id={id} from {open.FileName}");
                PlayerFilter = ReplayLab.OwnerUsername;
                ModeFilterIndex = 0;
                FlaggedOnly = false;
                _offset = 0;
                Refresh();
                SelectedItem = Items.FirstOrDefault(i => i.Id == id);
            }
            else
            {
                _log($"[lab] import failed: {error}");
            }
        }
        catch (Exception ex)
        {
            LabReport = "Import failed: " + ex.Message;
            _log("[lab] import exception: " + ex.Message);
        }
    }

    private void LabGenerate()
    {
        var (id, error, report) = _server.Admin.CreateSyntheticTestReplay(240);
        LabReport = report;
        if (id != null)
        {
            _log($"[lab] generated synthetic test replay id={id}");
            PlayerFilter = ReplayLab.OwnerUsername;
            ModeFilterIndex = 0;
            FlaggedOnly = false;
            _offset = 0;
            Refresh();
            SelectedItem = Items.FirstOrDefault(i => i.Id == id);
        }
        else
        {
            _log($"[lab] generate failed: {error}");
        }
    }

    private void LabAnalyzeSelected()
    {
        if (SelectedItem is not { } item)
            return;
        var (ok, report) = _server.Admin.AnalyzeStoredReplay(item.Id);
        LabReport = report;
        _log(ok
            ? $"[lab] analyzed replay {item.Id}"
            : $"[lab] analyze failed for {item.Id}");
    }

    private void LabAnalyzeFile()
    {
        var open = new OpenFileDialog
        {
            Title = "Analyze replay file (not stored)",
            Filter = "NMSL replays (*.nmslrpl)|*.nmslrpl|All files (*.*)|*.*",
        };
        if (open.ShowDialog() != true)
            return;
        try
        {
            byte[] gz = File.ReadAllBytes(open.FileName);
            string? err = ReplayStore.Validate(gz, out var parsed);
            if (err != null || parsed == null)
            {
                LabReport = "Validate failed: " + err + "\nFile: " + open.FileName;
                return;
            }
            LabReport = ReplayLab.Analyze(parsed, open.FileName);
            _log("[lab] analyzed file " + open.FileName);
        }
        catch (Exception ex)
        {
            LabReport = "Analyze failed: " + ex.Message;
        }
    }

    private void LabSelfTest()
    {
        var (ok, report) = ReplayLab.SelfTest();
        LabReport = report;
        _log(ok ? "[lab] self-test PASS" : "[lab] self-test FAIL");
    }

    private void LabOpenFolder()
    {
        try
        {
            string dir = _server.Admin.ReplayLabDir;
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            _log("[lab] open folder failed: " + ex.Message);
        }
    }

    private void LabBrowseGameDir()
    {
        // WPF has no folder picker in base; reuse OpenFileDialog on a marker file
        // or let the user paste. Prefer a simple folder via OpenFileDialog trick.
        var open = new OpenFileDialog
        {
            Title = "Pick any file inside the game's NMSLBattlefield\\replays folder",
            Filter = "Any file (*.*)|*.*|Replay (*.nmslrpl)|*.nmslrpl",
            CheckFileExists = false,
            CheckPathExists = true,
            FileName = "SelectFolder",
            ValidateNames = false,
        };
        if (!string.IsNullOrWhiteSpace(GameReplaysDir) && Directory.Exists(GameReplaysDir))
            open.InitialDirectory = GameReplaysDir;
        if (open.ShowDialog() != true)
            return;
        string? dir = Path.GetDirectoryName(open.FileName);
        if (!string.IsNullOrEmpty(dir))
            GameReplaysDir = dir;
    }

    private void LabStageForView()
    {
        if (SelectedItem is not { } item)
            return;
        var (ok, message) = _server.Admin.StageReplayForView(item.Id, GameReplaysDir.Trim());
        LabReport = message;
        _log(ok
            ? $"[lab] staged replay {item.Id} for View"
            : $"[lab] stage failed: {message}");
        if (ok)
        {
            try
            {
                Clipboard.SetText("view:view-test-" + item.Id + ".nmslrpl");
            }
            catch
            {
                // ignore clipboard failures
            }
        }
    }

    private void LabCopyViewContext()
    {
        if (SelectedItem is not { } item)
            return;
        // Prefer the staged name if present; else raw id file name for lab copies.
        string ctx = "view:view-test-" + item.Id + ".nmslrpl";
        try
        {
            Clipboard.SetText(ctx);
            LabReport = "Copied to clipboard: " + ctx
                + "\nStage the file into the game replays folder first (Stage for View), "
                + "then launch the client View session with that context (or use client Replays → View if listed).";
            _log("[lab] copied " + ctx);
        }
        catch (Exception ex)
        {
            LabReport = "Clipboard failed: " + ex.Message;
        }
    }
}
