using System.Collections.ObjectModel;
using System.Windows;
using NMSL.Server.Core;
using NMSL.Server.Core.Rating;

namespace NMSL.Server;

/// <summary>One row of the Players grid (immutable snapshot; the grid is rebuilt on refresh).</summary>
public sealed class PlayerItem
{
    public required string Username { get; init; }
    public required string DisplayName { get; init; }
    public required int Elo { get; init; }
    public required string Division { get; init; }
    public required int Wins { get; init; }
    public required int Losses { get; init; }
    public required int DuelsPlayed { get; init; }
    public required string BestSpeedrun { get; init; }
    /// <summary>Raw PB ms for edit dialog; -1 = none.</summary>
    public required long BestSpeedrunMs { get; init; }
    public required bool Banned { get; init; }
    public required string BanInfo { get; init; }
    public required bool Online { get; init; }
    public required bool Deleted { get; init; }
}

/// <summary>
/// Players tab: all players from the db plus the admin actions (set elo, rename, password
/// reset, ban/unban, kick, delete). All mutations go through AdminService/Hub — no UI SQL.
/// </summary>
public sealed class PlayersViewModel : ObservableObject
{
    private readonly NmslServer _server;
    private readonly UiDb _db;
    private readonly Action<string> _log;

    public PlayersViewModel(NmslServer server, UiDb db, Action<string> log)
    {
        _server = server;
        _db = db;
        _log = log;
        RefreshCommand = new RelayCommand(_ => Refresh());
        SetEloCommand = new RelayCommand(_ => SetElo(), _ => SelectedPlayer is { Deleted: false });
        SetBestSpeedrunCommand = new RelayCommand(_ => SetBestSpeedrun(), _ => SelectedPlayer is { Deleted: false });
        RenameCommand = new RelayCommand(_ => Rename(), _ => SelectedPlayer is { Deleted: false });
        ResetPasswordCommand = new RelayCommand(_ => ResetPassword(), _ => SelectedPlayer is { Deleted: false });
        BanCommand = new RelayCommand(_ => Ban(), _ => SelectedPlayer is { Banned: false, Deleted: false });
        UnbanCommand = new RelayCommand(_ => Unban(), _ => SelectedPlayer is { Banned: true, Deleted: false });
        KickCommand = new RelayCommand(_ => Kick(), _ => SelectedPlayer is { Online: true });
        DeleteCommand = new RelayCommand(_ => Delete(), _ => SelectedPlayer is { Deleted: false });
    }

    public ObservableCollection<PlayerItem> Items { get; } = new();

    private PlayerItem? _selectedPlayer;
    public PlayerItem? SelectedPlayer
    {
        get => _selectedPlayer;
        set => Set(ref _selectedPlayer, value);
    }

    public string CountText => Items.Count == 1 ? "1 player" : $"{Items.Count} players";

    public RelayCommand RefreshCommand { get; }
    public RelayCommand SetEloCommand { get; }
    public RelayCommand SetBestSpeedrunCommand { get; }
    public RelayCommand RenameCommand { get; }
    public RelayCommand ResetPasswordCommand { get; }
    public RelayCommand BanCommand { get; }
    public RelayCommand UnbanCommand { get; }
    public RelayCommand KickCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public void Refresh()
    {
        try
        {
            var online = new HashSet<string>(
                _server.Hub.OnlinePlayers.Select(p => p.Username),
                StringComparer.OrdinalIgnoreCase);
            var rows = _db.AllPlayers();

            string? selectedName = SelectedPlayer?.Username;
            Items.Clear();
            foreach (var row in rows)
            {
                Items.Add(new PlayerItem
                {
                    Username = row.Username,
                    DisplayName = row.DisplayName,
                    Elo = row.Elo,
                    Division = Divisions.DisplayFor(row.Elo, row.Banned),
                    Wins = row.Wins,
                    Losses = row.Losses,
                    DuelsPlayed = row.DuelsPlayed,
                    BestSpeedrun = Fmt.RunTime(row.BestSpeedrunMs),
                    BestSpeedrunMs = row.BestSpeedrunMs,
                    Banned = row.Banned,
                    BanInfo = BanInfoText(row),
                    Online = online.Contains(row.Username),
                    Deleted = row.Username.StartsWith("deleted:", StringComparison.Ordinal),
                });
            }
            if (selectedName != null)
                SelectedPlayer = Items.FirstOrDefault(
                    p => string.Equals(p.Username, selectedName, StringComparison.OrdinalIgnoreCase));
            OnPropertyChanged(nameof(CountText));
        }
        catch (Exception ex)
        {
            _log("[ui] player list refresh failed: " + ex.Message);
        }
    }

    private static string BanInfoText(UiPlayerRow row)
    {
        if (!row.Banned)
            return "";
        string when = row.BanUntilUnixMs > 0 ? "until " + Fmt.LocalTime(row.BanUntilUnixMs) : "permanent";
        return row.BanReason.Length > 0 ? $"{when} — {row.BanReason}" : when;
    }

    private void SetElo()
    {
        if (SelectedPlayer is not { } player)
            return;
        var dialog = new SetEloDialog(player.Username, player.Elo) { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        if (!_server.SetElo(player.Username, dialog.EloValue))
            _log($"[admin] set elo failed: {player.Username} not found");
        Refresh();
    }

    private void SetBestSpeedrun()
    {
        if (SelectedPlayer is not { } player)
            return;
        var dialog = new SetBestSpeedrunDialog(player.Username, player.BestSpeedrunMs)
        {
            Owner = Application.Current?.MainWindow,
        };
        if (dialog.ShowDialog() != true)
            return;
        var (ok, error) = _server.Admin.SetBestSpeedrun(player.Username, dialog.BestMs);
        _log(ok
            ? $"[admin] set best speedrun of {player.Username} to {(dialog.BestMs < 0 ? "cleared" : Fmt.RunTime(dialog.BestMs))}"
            : $"[admin] set best speedrun failed: {error}");
        Refresh();
    }

    private void Rename()
    {
        if (SelectedPlayer is not { } player)
            return;
        var dialog = new TextPromptDialog(
            "Rename Player",
            $"New display name for {player.Username}:",
            player.DisplayName,
            v => v.Length is 0 or > 40 ? "Enter 1–40 characters." : null)
        { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        var (ok, error) = _server.Admin.Rename(player.Username, dialog.Value);
        _log(ok
            ? $"[admin] renamed {player.Username} to \"{dialog.Value}\""
            : $"[admin] rename failed: {error}");
        Refresh();
    }

    private void ResetPassword()
    {
        if (SelectedPlayer is not { } player)
            return;
        var dialog = new TextPromptDialog(
            "Reset Password",
            $"New password for {player.Username} (their live sessions are kicked):",
            "",
            v => v.Length < 4 ? "Enter at least 4 characters." : null)
        { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        var (ok, error) = _server.Admin.ResetPassword(player.Username, dialog.Value);
        _log(ok
            ? $"[admin] password reset for {player.Username}"
            : $"[admin] password reset failed: {error}");
        Refresh();
    }

    private void Ban()
    {
        if (SelectedPlayer is not { } player)
            return;
        var dialog = new BanDialog(player.Username) { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        var (ok, error) = _server.Admin.Ban(player.Username, dialog.ReasonValue, dialog.DurationMsValue);
        if (!ok)
            _log($"[admin] ban failed: {error}");
        Refresh();
    }

    private void Unban()
    {
        if (SelectedPlayer is not { } player)
            return;
        if (!_server.Unban(player.Username))
            _log($"[admin] unban failed: {player.Username} not found");
        Refresh();
    }

    private void Kick()
    {
        if (SelectedPlayer is not { } player)
            return;
        if (!_server.Kick(player.Username))
            _log($"[admin] kick failed: {player.Username} has no platform session");
        Refresh();
    }

    private void Delete()
    {
        if (SelectedPlayer is not { } player)
            return;
        var confirm = MessageBox.Show(
            $"Delete the account \"{player.Username}\"?\n\n"
            + "This kicks their sessions, removes them from the queue/room, cancels any active "
            + "match as aborted and tombstones the account. Match and replay history rows are "
            + $"kept under the name \"deleted:<id>\". This cannot be undone.",
            "Delete account",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;
        var (ok, error) = _server.Admin.DeleteAccount(player.Username);
        _log(ok
            ? $"[admin] deleted account {player.Username}"
            : $"[admin] delete failed: {error}");
        Refresh();
    }
}
