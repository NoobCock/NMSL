using System;
using System.Collections.ObjectModel;
using System.Globalization;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

/// <summary>One row of the Rooms tab grid (immutable snapshot; rows are replaced on refresh).</summary>
public sealed class RoomRow
{
    public int Id { get; init; }
    public string Name { get; init; } = "";
    public string PlayersText { get; init; } = "";
    public string RateText { get; init; } = "";
    public string ShoveText { get; init; } = "";
}

/// <summary>
/// The Rooms tab (v5 free roam): room list with per-row JOIN, an "IN ROOM" banner
/// with LEAVE while joined, and the FreeRoam session-file + Steam launch flow.
/// </summary>
public sealed class RoomsViewModel : ObservableObject, IDisposable
{
    private readonly ServerConnection _conn;
    private readonly GameLauncher _launcher;

    private bool _awaitingRefresh;
    private string _pendingJoinName = "";
    private int _pendingJoinId = -1;
    private string _status = "Pick a room and JOIN to climb with other players.";
    private string _roomCountText = "";
    private bool _isInRoom;
    private string _inRoomText = "";

    public RoomsViewModel(ServerConnection conn, GameLauncher launcher)
    {
        _conn = conn;
        _launcher = launcher;

        RefreshCommand = new RelayCommand(_ => Refresh());
        JoinCommand = new RelayCommand(p => Join(p as RoomRow), _ => !IsInRoom);
        LeaveCommand = new RelayCommand(_ => Leave(), _ => IsInRoom);

        conn.RoomListReceived += OnRoomList;
        conn.RoomJoinResponseReceived += OnRoomJoin;
        conn.ErrorReceived += OnServerError;
        conn.ServerNoticeReceived += OnServerNotice;
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand JoinCommand { get; }
    public RelayCommand LeaveCommand { get; }

    public ObservableCollection<RoomRow> Rooms { get; } = new();

    public string Status { get => _status; private set => Set(ref _status, value); }
    public string RoomCountText { get => _roomCountText; private set => Set(ref _roomCountText, value); }
    public string InRoomText { get => _inRoomText; private set => Set(ref _inRoomText, value); }

    public bool IsInRoom
    {
        get => _isInRoom;
        private set
        {
            if (!Set(ref _isInRoom, value))
                return;
            JoinCommand.RaiseCanExecuteChanged();
            LeaveCommand.RaiseCanExecuteChanged();
        }
    }

    // ---- commands ----

    /// <summary>Explicit refresh (REFRESH button + the initial pull on login).</summary>
    public void Refresh()
    {
        if (_conn.Send(new RoomListRequest()))
        {
            _awaitingRefresh = true;
            Status = "Loading room list…";
        }
    }

    /// <summary>Background re-pull after join/leave — keeps player counts honest without touching the status strip.</summary>
    private void RefreshSilent() => _conn.Send(new RoomListRequest());

    private void Join(RoomRow? row)
    {
        if (row == null || IsInRoom)
            return;
        if (_conn.Send(new RoomJoinRequest { RoomId = row.Id }))
        {
            _pendingJoinName = row.Name;
            _pendingJoinId = row.Id;
            Status = "Joining " + row.Name + "…";
        }
    }

    private void Leave()
    {
        // Clear local state even if the send fails (a dead connection drops the
        // membership server-side anyway) and delete both session.ini copies so a
        // later game start can't consume the stale FreeRoam session.
        _conn.Send(new RoomLeaveRequest());
        _launcher.DeleteSessionFiles();
        IsInRoom = false;
        InRoomText = "";
        Status = "Left the room. Pick another and JOIN to climb again.";
        RefreshSilent();
    }

    // ---- server events (marshaled to the UI thread) ----

    private void OnRoomList(RoomListResponse m) => Ui(() =>
    {
        Rooms.Clear();
        foreach (var room in m.Rooms)
        {
            // 0 from an old peer means the legacy 20 Hz (MatchRules.PosRateHz semantics).
            int rate = room.PosRateHz == 0 ? 20 : room.PosRateHz;
            Rooms.Add(new RoomRow
            {
                Id = room.Id,
                Name = room.Name,
                PlayersText = room.PlayerCount + " / " + room.MaxPlayers,
                RateText = rate.ToString(CultureInfo.InvariantCulture) + " Hz",
                ShoveText = room.CollisionEnabled ? "shove: on" : "shove: off",
            });
        }
        RoomCountText = Rooms.Count == 1 ? "1 room" : Rooms.Count + " rooms";
        if (_awaitingRefresh)
        {
            _awaitingRefresh = false;
            Status = Rooms.Count == 0
                ? "No rooms are open right now — refresh again later."
                : "Room list updated.";
        }
    });

    private void OnRoomJoin(RoomJoinResponse m) => Ui(() =>
    {
        if (!m.Ok)
        {
            Status = JoinErrorText(m.Error);
            return;
        }
        string name = m.Room != null ? m.Room.Name : _pendingJoinName;
        int roomId = m.Room != null ? m.Room.Id : _pendingJoinId;
        IsInRoom = true;
        InRoomText = "IN ROOM: " + name;
        Status = "Joined " + name + " — verifying mod (SHA-256)…";
        _ = LaunchRoomAsync(name, m.ServerHost, m.ServerPort, m.GameToken, roomId);
        RefreshSilent();
    });

    private async Task LaunchRoomAsync(string name, string host, int port, string token, int roomId)
    {
        try
        {
            await _launcher.WriteSessionAndLaunchAsync(host, port, token,
                GameMode.FreeRoam, roomId.ToString(CultureInfo.InvariantCulture)).ConfigureAwait(true);
            Status = "Joined " + name + " — session written, launching Getting Over It via Steam… switch to the game.";
        }
        catch (Exception ex)
        {
            Status = "Joined " + name + ", but the launch failed: " + ex.Message;
        }
    }

    private static string JoinErrorText(string code) => code switch
    {
        "no_such_room" => "Join failed: that room no longer exists — refresh the list.",
        "room_full" => "Join failed: that room is full.",
        "already_in_room" => "Join failed: you're already in a room — leave it first.",
        _ => "Join failed: " + (string.IsNullOrEmpty(code) ? "unknown error" : code),
    };

    private void OnServerError(ErrorMsg m) => Ui(() =>
    {
        Status = m.Code switch
        {
            "in_room" => "Server: you're in a room — leave it before doing that.",
            "room_full" => "Server: that room is full.",
            "no_such_room" => "Server: that room no longer exists.",
            "already_in_room" => "Server: you're already in a room.",
            _ => "Server: " + (string.IsNullOrEmpty(m.Code) ? m.Message : m.Code + " — " + m.Message),
        };
    });

    /// <summary>
    /// Game disconnect / force leave: server sends "room_left:Name|reason" so the
    /// platform UI drops "IN ROOM" when the in-game session dies.
    /// </summary>
    private void OnServerNotice(ServerNotice m) => Ui(() =>
    {
        string text = m.Text ?? "";
        if (!text.StartsWith("room_left:", StringComparison.Ordinal))
            return;
        string payload = text.Substring("room_left:".Length);
        int sep = payload.IndexOf('|');
        string roomName = sep >= 0 ? payload.Substring(0, sep) : payload;
        string reason = sep >= 0 ? payload.Substring(sep + 1) : "disconnected";
        if (!IsInRoom)
            return;
        _launcher.DeleteSessionFiles();
        IsInRoom = false;
        InRoomText = "";
        Status = "Left " + roomName + " (" + reason + "). Pick a room and JOIN to climb again.";
        RefreshSilent();
    });

    public void Dispose()
    {
        _conn.RoomListReceived -= OnRoomList;
        _conn.RoomJoinResponseReceived -= OnRoomJoin;
        _conn.ErrorReceived -= OnServerError;
        _conn.ServerNoticeReceived -= OnServerNotice;
    }
}
