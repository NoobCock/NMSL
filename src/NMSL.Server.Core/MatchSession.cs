using NMSL.Shared.Dto;

namespace NMSL.Server.Core;

internal enum MatchState
{
    WaitingAccept,
    Launching,
    WaitingReady,
    Countdown,
    Running,
    Done,
}

internal sealed class MatchPlayer
{
    public long Id;
    public string Username = "";
    public string DisplayName = "";
    public int Elo;
    /// <summary>Original queue timestamp, preserved for fair requeueing.</summary>
    public long QueuedAtMs;
}

internal sealed class MatchSession
{
    public MatchSession(string id, MatchRules rules, MatchPlayer p1, MatchPlayer p2, long createdMs)
    {
        Id = id;
        Rules = rules;
        Players = new[] { p1, p2 };
        CreatedMs = createdMs;
    }

    public string Id { get; }
    public MatchRules Rules { get; }
    public MatchPlayer[] Players { get; }
    public long CreatedMs { get; }

    public MatchState State = MatchState.WaitingAccept;

    /// <summary>Non-null for bot duels: the virtual side-B participant. Bot duels are unrated.</summary>
    public BotPlayer? Bot;

    public readonly bool[] Accepted = new bool[2];
    public readonly bool[] Hello = new bool[2];
    public readonly bool[] Ready = new bool[2];
    public readonly ClientSession?[] GameConns = new ClientSession?[2];

    /// <summary>Each side's game token, kept so a mid-run disconnect can re-validate it for re-hello.</summary>
    public readonly string?[] GameTokens = new string?[2];

    /// <summary>Per side: 0 = connected; otherwise the unix-ms deadline to reconnect before forfeiting.</summary>
    public readonly long[] DisconnectDeadlineMs = new long[2];

    /// <summary>Deadline for the current state (accept / launch / ready / time limit).</summary>
    public long DeadlineMs;
    public long GoAtMs;
    public long StartedMs;

    /// <summary>
    /// Per-side attempt start (unix ms). Set to <see cref="StartedMs"/> at GO;
    /// Ctrl+R soft-reset advances only that side so finish times measure the attempt.
    /// </summary>
    public readonly long[] AttemptStartedMs = { 0, 0 };

    public readonly float[] MaxAlt = new float[2];
    public readonly long[] FinishMs = { -1, -1 };

    public int SideOf(long playerId)
        => Players[0].Id == playerId ? 0 : Players[1].Id == playerId ? 1 : -1;
}
