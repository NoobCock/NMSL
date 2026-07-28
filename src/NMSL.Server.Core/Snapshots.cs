namespace NMSL.Server.Core;

// Small immutable DTOs for the WPF management UI to bind to.

public sealed record OnlinePlayerInfo(string Username, string DisplayName, int Elo, string Kind);

public sealed record QueueEntryInfo(string Username, int Elo, long QueuedAtUnixMs);

public sealed record ActiveMatchInfo(string MatchId, string Player1, string Player2, string State, long CreatedUnixMs);

public sealed record RoomStatusInfo(
    int Id, string Name, int PlayerCount, int MaxPlayers, byte PosRateHz, bool CollisionEnabled);
