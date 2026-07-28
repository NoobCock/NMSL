using System.Collections.ObjectModel;
using System.Text;
using System.Windows;
using Microsoft.Win32;
using NMSL.Server.Core;
using NMSL.Shared;

namespace NMSL.Server;

/// <summary>One row of the Bot Library grid (immutable snapshot; the grid is rebuilt on refresh).</summary>
public sealed class BotReplayItem
{
    public required long Id { get; init; }
    public required long ReplayId { get; init; }
    public required string Label { get; init; }
    public required BotDifficulty DifficultyValue { get; init; }
    public required string Difficulty { get; init; }
    public required string Donor { get; init; }
    public required string Time { get; init; }
    public required bool Enabled { get; init; }
    public required string Created { get; init; }
}

/// <summary>
/// Bot Library tab: donated replays playable as bot opponents. Import runs the same
/// validation pipeline as live uploads (parse, finished-run check, anticheat) and
/// reports per-file accept/reject results.
/// </summary>
public sealed class BotsViewModel : ObservableObject
{
    private readonly NmslServer _server;
    private readonly Action<string> _log;

    public BotsViewModel(NmslServer server, Action<string> log)
    {
        _server = server;
        _log = log;
        RefreshCommand = new RelayCommand(_ => Refresh());
        ImportCommand = new RelayCommand(_ => Import());
        EnableCommand = new RelayCommand(_ => SetEnabled(true), _ => SelectedItem is { Enabled: false });
        DisableCommand = new RelayCommand(_ => SetEnabled(false), _ => SelectedItem is { Enabled: true });
        EditCommand = new RelayCommand(_ => Edit(), _ => SelectedItem != null);
        DeleteCommand = new RelayCommand(_ => Delete(), _ => SelectedItem != null);
    }

    public ObservableCollection<BotReplayItem> Items { get; } = new();

    private BotReplayItem? _selectedItem;
    public BotReplayItem? SelectedItem
    {
        get => _selectedItem;
        set => Set(ref _selectedItem, value);
    }

    public string CountText => Items.Count == 1 ? "1 bot replay" : $"{Items.Count} bot replays";

    public RelayCommand RefreshCommand { get; }
    public RelayCommand ImportCommand { get; }
    public RelayCommand EnableCommand { get; }
    public RelayCommand DisableCommand { get; }
    public RelayCommand EditCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public void Refresh()
    {
        try
        {
            long selectedId = SelectedItem?.Id ?? -1;
            Items.Clear();
            foreach (var row in _server.Bots.List())
            {
                var tier = (BotDifficulty)row.Difficulty;
                Items.Add(new BotReplayItem
                {
                    Id = row.Id,
                    ReplayId = row.ReplayId,
                    Label = row.Label,
                    DifficultyValue = tier,
                    Difficulty = tier.ToString(),
                    Donor = row.Donor,
                    Time = Fmt.RunTime(row.TimeMs),
                    Enabled = row.Enabled,
                    Created = Fmt.LocalTime(row.CreatedUnixMs),
                });
            }
            if (selectedId >= 0)
                SelectedItem = Items.FirstOrDefault(i => i.Id == selectedId);
            OnPropertyChanged(nameof(CountText));
        }
        catch (Exception ex)
        {
            _log("[ui] bot library refresh failed: " + ex.Message);
        }
    }

    private void Import()
    {
        var open = new OpenFileDialog
        {
            Title = "Import bot replay files",
            Filter = "NMSL replays (*.nmslrpl)|*.nmslrpl|All files (*.*)|*.*",
            Multiselect = true,
        };
        if (open.ShowDialog() != true || open.FileNames.Length == 0)
            return;

        var dialog = new BotDetailsDialog(open.FileNames.Length) { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;

        int accepted = 0;
        var results = new StringBuilder();
        foreach (string file in open.FileNames)
        {
            string name = System.IO.Path.GetFileName(file);
            // A per-file custom label only makes sense for a single file; multi-select
            // imports fall back to each file's name.
            string label = open.FileNames.Length == 1 ? dialog.LabelValue : "";
            var (row, error) = _server.Bots.ImportFile(file, label, dialog.DonorValue, dialog.DifficultyValue);
            if (row != null)
            {
                accepted++;
                results.AppendLine($"ACCEPTED  {name} — \"{row.Label}\", {(BotDifficulty)row.Difficulty}, {Fmt.RunTime(row.TimeMs)}");
                _log($"[bots] imported \"{row.Label}\" ({(BotDifficulty)row.Difficulty}, {Fmt.RunTime(row.TimeMs)}) from {name}");
            }
            else
            {
                results.AppendLine($"REJECTED  {name} — {error}");
                _log($"[bots] import rejected {name}: {error}");
            }
        }
        Refresh();
        MessageBox.Show(
            $"{accepted} of {open.FileNames.Length} file(s) imported.\n\n{results}",
            "Bot replay import",
            MessageBoxButton.OK,
            accepted == open.FileNames.Length ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void SetEnabled(bool enabled)
    {
        if (SelectedItem is not { } item)
            return;
        if (!_server.Bots.SetEnabled(item.Id, enabled))
            _log($"[bots] {(enabled ? "enable" : "disable")} failed: entry {item.Id} not found");
        else
            _log($"[bots] {(enabled ? "enabled" : "disabled")} \"{item.Label}\"");
        Refresh();
    }

    private void Edit()
    {
        if (SelectedItem is not { } item)
            return;
        var dialog = new BotDetailsDialog(item.Label, item.DifficultyValue) { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        string label = dialog.LabelValue.Length == 0 ? item.Label : dialog.LabelValue;
        var tier = dialog.DifficultyValue ?? item.DifficultyValue;
        if (!_server.Bots.Edit(item.Id, label, tier))
            _log($"[bots] edit failed: entry {item.Id} not found");
        else
            _log($"[bots] edited entry {item.Id}: \"{label}\", {tier}");
        Refresh();
    }

    private void Delete()
    {
        if (SelectedItem is not { } item)
            return;
        var confirm = MessageBox.Show(
            $"Delete bot replay \"{item.Label}\" from the library?\n(The underlying replay file is kept as archive.)",
            "Delete bot replay",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;
        if (!_server.Bots.Delete(item.Id))
            _log($"[bots] delete failed: entry {item.Id} not found");
        else
            _log($"[bots] deleted \"{item.Label}\"");
        Refresh();
    }
}
