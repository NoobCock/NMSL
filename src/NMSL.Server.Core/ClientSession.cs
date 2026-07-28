namespace NMSL.Server.Core;

public enum ConnKind
{
    Unauthenticated,
    Platform,
    Game,
}

/// <summary>Server-side state for one connection.</summary>
public sealed class ClientSession
{
    internal ClientSession(IClientChannel channel, long nowMs)
    {
        Channel = channel;
        LastActivityMs = nowMs;
    }

    public IClientChannel Channel { get; }
    public ConnKind Kind { get; internal set; } = ConnKind.Unauthenticated;
    public long PlayerId { get; internal set; } = -1;
    public string Username { get; internal set; } = "";
    /// <summary>True when the account is banned/restricted (bot duels only).</summary>
    public bool Restricted { get; internal set; }

    internal long LastActivityMs;
    /// <summary>Unix ms of the last accepted chat line (rate limiting).</summary>
    internal long LastChatMs;

    // Game-connection bindings.
    internal MatchSession? Match;
    internal int Side;
    internal SpeedrunSession? Run;
    /// <summary>Opposing game connection for the lock-free pos relay.</summary>
    internal ClientSession? Peer;

    // Free-roam bindings (v5): set when a room token's GameHello binds this game
    // connection; read lock-free by the room pos fan-out.
    internal Room? Room;
    internal RoomMember? RoomMember;
}
