using NMSL.Shared;
using NMSL.Shared.Dto;

namespace NMSL.Server.Core;

public sealed class ServerConfig
{
    /// <summary>TCP port to listen on. 0 = ephemeral (useful in tests); the bound port is reported by NetServer.Port.</summary>
    public int Port { get; set; } = ProtocolInfo.DefaultServerPort;

    /// <summary>
    /// SQLite db, replays, avatars, update packages, logs — always under the
    /// server install folder (<c>{exeDir}/data</c>), never AppData.
    /// </summary>
    public string DataDir { get; set; } = Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>Host name/IP handed to clients in MatchLaunch / SpeedrunStartResponse.</summary>
    public string AdvertisedHost { get; set; } = "127.0.0.1";

    /// <summary>Default rules for new duels.</summary>
    public MatchRules DefaultRules { get; set; } = new();

    /// <summary>Seconds both players have to accept a found match.</summary>
    public int AcceptTimeoutSec { get; set; } = 30;

    /// <summary>Seconds from MatchLaunch until both game mods must have sent GameHello.</summary>
    public int LaunchTimeoutSec { get; set; } = 180;

    /// <summary>Seconds from both-hello until both game mods must have sent GameReady.</summary>
    public int ReadyTimeoutSec { get; set; } = 120;

    /// <summary>Seconds to wait for the replay upload after a speedrun RunFinished; without it the run is rejected.</summary>
    public int ReplayWaitSec { get; set; } = 30;

    /// <summary>Connections silent longer than this are dropped.</summary>
    public int IdleTimeoutSec { get; set; } = 60;

    /// <summary>Fixed countdown for speedrun sessions.</summary>
    public int SpeedrunCountdownSec { get; set; } = 3;

    /// <summary>
    /// Seconds a game connection that drops mid-session (duel Running, or an active
    /// speedrun/challenge run) may reconnect with its original token before the drop
    /// becomes a forfeit/abort. 0 disables the grace (instant forfeit, pre-phase-10 behavior).
    /// </summary>
    public int ReconnectGraceSec { get; set; } = 30;

    /// <summary>
    /// When true (default), speedrun/challenge results whose replay is flagged by the
    /// anticheat validator are rejected (SpeedrunResultAck Error="replay_flagged";
    /// challenges revert to Pending). Duel outcomes always stand; the flag is only recorded.
    /// </summary>
    public bool AnticheatStrict { get; set; } = true;

    /// <summary>How often NetServer drives ServerHub.Tick().</summary>
    public int TickIntervalMs { get; set; } = 1000;

    /// <summary>
    /// v5: the free-roam rooms this server offers. Default is a single casual
    /// "Free Roam" room — 8 players, 20 Hz peer positions, collision off.
    /// </summary>
    public List<RoomConfig> Rooms { get; set; } = new() { new RoomConfig() };
}

/// <summary>One configured free-roam room (v5 live multiplayer).</summary>
public sealed class RoomConfig
{
    public string Name { get; set; } = "Free Roam";

    /// <summary>Member cap; also the peer-id slot count, so at most 255.</summary>
    public int MaxPlayers { get; set; } = 8;

    /// <summary>Peer position fan-out rate for everyone in the room (see MatchRules.PosRateHz).</summary>
    public byte PosRateHz { get; set; } = 20;

    /// <summary>When true, clients keep physical colliders on peer ghosts (players can shove each other).</summary>
    public bool CollisionEnabled { get; set; }
}
