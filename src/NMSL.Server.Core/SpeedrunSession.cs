namespace NMSL.Server.Core;

internal enum SpeedrunState
{
    WaitingHello,
    WaitingReady,
    Countdown,
    Running,
    AwaitingReplay,
}

internal sealed class SpeedrunSession
{
    public SpeedrunSession(string id, long playerId, string username, long createdMs)
    {
        Id = id;
        PlayerId = playerId;
        Username = username;
        CreatedMs = createdMs;
    }

    public string Id { get; }
    public long PlayerId { get; }
    public string Username { get; }
    public long CreatedMs { get; }

    public ClientSession? GameConn;
    public SpeedrunState State = SpeedrunState.WaitingHello;

    /// <summary>The session's game token, kept so a mid-run disconnect can re-validate it for re-hello.</summary>
    public string GameToken = "";

    /// <summary>0 = connected (or never connected); otherwise the unix-ms deadline to reconnect before aborting.</summary>
    public long DisconnectDeadlineMs;

    public long DeadlineMs;
    public long GoAtMs;
    public long StartedMs;
    public long FinishTimeMs = -1;
    public float FinalAltitude;

    /// <summary>Set when this run is a challenge ghost-race; adjudicated on completion.</summary>
    public long? ChallengeId;
}
