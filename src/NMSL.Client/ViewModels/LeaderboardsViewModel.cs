using System;
using System.Collections.ObjectModel;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Shared;
using NMSL.Shared.Protocol;


namespace NMSL.Client.ViewModels;

public sealed class LeaderboardRow
{
    public int Rank { get; set; }
    public string Username { get; set; } = "";
    public string Player { get; set; } = "";
    public string Division { get; set; } = "";
    public int Elo { get; set; }
    public int Wins { get; set; }
    public int Losses { get; set; }
    public string BestTime { get; set; } = "—";
    /// <summary>False for the player's own row (you cannot challenge yourself).</summary>
    public bool CanChallenge { get; set; }
}

/// <summary>Leaderboards tab: duel elo standings and speedrun best times.</summary>
public sealed class LeaderboardsViewModel : ObservableObject, IDisposable
{
    private readonly ServerConnection _conn;
    private readonly string _username;
    private bool _duelMode = true;
    private bool _awaitingCreate;
    private string _status = "";

    public LeaderboardsViewModel(ServerConnection conn, string username)
    {
        _conn = conn;
        _username = username;
        ShowDuelCommand = new RelayCommand(_ => SetMode(duel: true));
        ShowSpeedrunCommand = new RelayCommand(_ => SetMode(duel: false));
        RefreshCommand = new RelayCommand(_ => Refresh());
        ChallengeCommand = new RelayCommand(p => Challenge(p as LeaderboardRow));
        conn.LeaderboardReceived += OnLeaderboard;
        conn.ChallengeCreateResponseReceived += OnChallengeCreate;
    }

    public RelayCommand ShowDuelCommand { get; }
    public RelayCommand ShowSpeedrunCommand { get; }
    public RelayCommand RefreshCommand { get; }
    public RelayCommand ChallengeCommand { get; }

    public ObservableCollection<LeaderboardRow> DuelRows { get; } = new();
    public ObservableCollection<LeaderboardRow> SpeedrunRows { get; } = new();

    public bool IsDuelMode => _duelMode;
    public bool IsSpeedrunMode => !_duelMode;

    public string Status { get => _status; private set => Set(ref _status, value); }

    private void SetMode(bool duel)
    {
        if (_duelMode != duel)
        {
            _duelMode = duel;
            OnPropertyChanged(nameof(IsDuelMode));
            OnPropertyChanged(nameof(IsSpeedrunMode));
        }
        Refresh();
    }

    public void Refresh()
    {
        Status = "Loading…";
        _conn.Send(new LeaderboardRequest
        {
            Mode = _duelMode ? GameMode.Duel : GameMode.Speedrun,
            Offset = 0,
            Count = 100,
        });
    }

    /// <summary>Challenge a speedrun-board rival with my best speedrun replay (ReplayId -1).</summary>
    private void Challenge(LeaderboardRow? row)
    {
        if (row == null || !row.CanChallenge)
            return;
        if (_conn.Send(new ChallengeCreateRequest { TargetUsername = row.Username, ReplayId = -1 }))
        {
            _awaitingCreate = true;
            Status = "Challenging " + row.Player + "…";
        }
    }

    private void OnLeaderboard(LeaderboardResponse m) => Ui(() =>
    {
        var target = m.Mode == GameMode.Speedrun ? SpeedrunRows : DuelRows;
        target.Clear();
        foreach (var e in m.Entries)
        {
            target.Add(new LeaderboardRow
            {
                Rank = e.Rank,
                Username = e.Username,
                Player = string.IsNullOrWhiteSpace(e.DisplayName) ? e.Username : e.DisplayName,
                Division = string.IsNullOrEmpty(e.Division) ? "—" : e.Division,
                Elo = e.Elo,
                Wins = e.Wins,
                Losses = e.Losses,
                BestTime = Fmt.Time(e.BestTimeMs),
                CanChallenge = !string.Equals(e.Username, _username, StringComparison.OrdinalIgnoreCase),
            });
        }
        Status = target.Count + " of " + m.Total + " players ("
            + (m.Mode == GameMode.Speedrun ? "speedrun times" : "duel elo") + ")";
    });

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
        _conn.LeaderboardReceived -= OnLeaderboard;
        _conn.ChallengeCreateResponseReceived -= OnChallengeCreate;
    }
}
