using System.Collections.ObjectModel;
using System.Windows;
using NMSL.Server.Core;
using NMSL.Shared.Dto;

namespace NMSL.Server;

/// <summary>One row of the Settings rooms grid (immutable snapshot).</summary>
public sealed class RoomItem
{
    public required int Id { get; init; }
    public required string Name { get; init; }
    public required string Occupancy { get; init; }
    public required int MaxPlayers { get; init; }
    public required string Rate { get; init; }
    public required bool Collision { get; init; }
}

/// <summary>
/// Settings tab: live-safe ServerConfig editing. Defaults (time limit, countdown, pos rate,
/// anticheat strict, reconnect grace) apply to future sessions only — in-flight matches keep
/// the rules object they started with. Room add/edit/remove applies to the RoomManager live
/// (removed/edited rooms kick their members with a ServerNotice). Everything persists to the
/// existing key=value server.ini.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private static readonly byte[] Rates = { 20, 60, 120 };

    private readonly NmslServer _server;
    private readonly Action<string> _log;

    public SettingsViewModel(NmslServer server, Action<string> log)
    {
        _server = server;
        _log = log;
        ApplyDefaultsCommand = new RelayCommand(_ => ApplyDefaults());
        AddRoomCommand = new RelayCommand(_ => AddRoom());
        EditRoomCommand = new RelayCommand(_ => EditRoom(), _ => SelectedRoom != null);
        RemoveRoomCommand = new RelayCommand(_ => RemoveRoom(), _ => SelectedRoom != null);
        LoadFromConfig();
    }

    public ObservableCollection<RoomItem> Rooms { get; } = new();

    private RoomItem? _selectedRoom;
    public RoomItem? SelectedRoom
    {
        get => _selectedRoom;
        set => Set(ref _selectedRoom, value);
    }

    private string _timeLimitText = "";
    public string TimeLimitText
    {
        get => _timeLimitText;
        set => Set(ref _timeLimitText, value);
    }

    private string _countdownText = "";
    public string CountdownText
    {
        get => _countdownText;
        set => Set(ref _countdownText, value);
    }

    /// <summary>Index into Rates: 0 = 20 Hz, 1 = 60 Hz, 2 = 120 Hz.</summary>
    private int _posRateIndex;
    public int PosRateIndex
    {
        get => _posRateIndex;
        set => Set(ref _posRateIndex, value);
    }

    private bool _anticheatStrict;
    public bool AnticheatStrict
    {
        get => _anticheatStrict;
        set => Set(ref _anticheatStrict, value);
    }

    private string _reconnectGraceText = "";
    public string ReconnectGraceText
    {
        get => _reconnectGraceText;
        set => Set(ref _reconnectGraceText, value);
    }

    public RelayCommand ApplyDefaultsCommand { get; }
    public RelayCommand AddRoomCommand { get; }
    public RelayCommand EditRoomCommand { get; }
    public RelayCommand RemoveRoomCommand { get; }

    private void LoadFromConfig()
    {
        var config = _server.Config;
        TimeLimitText = config.DefaultRules.TimeLimitSec.ToString();
        CountdownText = config.DefaultRules.CountdownSec.ToString();
        int rateIndex = Array.IndexOf(Rates, config.DefaultRules.PosRateHz);
        PosRateIndex = rateIndex >= 0 ? rateIndex : 0;
        AnticheatStrict = config.AnticheatStrict;
        ReconnectGraceText = config.ReconnectGraceSec.ToString();
        RefreshRooms();
    }

    /// <summary>Rebuilds the rooms grid from the hub's live room list.</summary>
    public void RefreshRooms()
    {
        try
        {
            int selectedId = SelectedRoom?.Id ?? -1;
            Rooms.Clear();
            foreach (var room in _server.Hub.RoomStatuses)
            {
                Rooms.Add(new RoomItem
                {
                    Id = room.Id,
                    Name = room.Name,
                    Occupancy = $"{room.PlayerCount}/{room.MaxPlayers}",
                    MaxPlayers = room.MaxPlayers,
                    Rate = room.PosRateHz + " Hz",
                    Collision = room.CollisionEnabled,
                });
            }
            if (selectedId >= 0)
                SelectedRoom = Rooms.FirstOrDefault(r => r.Id == selectedId);
        }
        catch (Exception ex)
        {
            _log("[ui] rooms refresh failed: " + ex.Message);
        }
    }

    private void ApplyDefaults()
    {
        if (!int.TryParse(TimeLimitText.Trim(), out int timeLimit) || timeLimit < 0)
        {
            _log("[settings] invalid time limit — enter seconds (0 = unlimited)");
            return;
        }
        if (!int.TryParse(CountdownText.Trim(), out int countdown) || countdown is < 0 or > 60)
        {
            _log("[settings] invalid countdown — enter 0-60 seconds");
            return;
        }
        if (!int.TryParse(ReconnectGraceText.Trim(), out int grace) || grace < 0)
        {
            _log("[settings] invalid reconnect grace — enter seconds (0 = instant forfeit)");
            return;
        }
        // A fresh rules object: matches already in flight keep the instance they hold.
        var rules = new MatchRules
        {
            TimeLimitSec = timeLimit,
            CountdownSec = countdown,
            PosRateHz = Rates[Math.Clamp(PosRateIndex, 0, Rates.Length - 1)],
        };
        _server.Hub.ApplyDefaults(rules, AnticheatStrict, grace);
        Persist();
    }

    private void AddRoom()
    {
        var dialog = new RoomDialog { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        _server.Hub.AddRoom(dialog.Result);
        Persist();
        RefreshRooms();
    }

    private void EditRoom()
    {
        if (SelectedRoom is not { } room)
            return;
        var existing = _server.Hub.GetRoomConfig(room.Id);
        if (existing == null)
        {
            _log($"[settings] edit failed: room {room.Id} no longer exists");
            RefreshRooms();
            return;
        }
        var dialog = new RoomDialog(existing) { Owner = Application.Current?.MainWindow };
        if (dialog.ShowDialog() != true)
            return;
        if (!_server.Hub.EditRoom(room.Id, dialog.Result))
        {
            _log($"[settings] edit failed: room {room.Id} no longer exists");
            RefreshRooms();
            return;
        }
        Persist();
        RefreshRooms();
    }

    private void RemoveRoom()
    {
        if (SelectedRoom is not { } room)
            return;
        var confirm = MessageBox.Show(
            $"Remove room \"{room.Name}\"?\nCurrent members ({room.Occupancy}) are kicked out with a notice.",
            "Remove room",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes)
            return;
        if (!_server.Hub.RemoveRoom(room.Id))
            _log($"[settings] remove failed: room {room.Id} no longer exists");
        Persist();
        RefreshRooms();
    }

    private void Persist()
    {
        try
        {
            ServerIni.Save(_server.Config);
            _log("[settings] saved to " + ServerIni.DefaultPath);
        }
        catch (Exception ex)
        {
            _log("[settings] save failed: " + ex.Message);
        }
    }
}
