using NMSL.Shared.Dto;
using NMSL.Server.Core.Rating;
// AvatarSpec lives in NMSL.Shared.Dto

namespace NMSL.Server.Core;

public sealed class PlayerRow
{
    public long Id;
    public string Username = "";
    public string DisplayName = "";
    public string PassHash = "";
    public string PassSalt = "";
    public int Elo;
    public int Wins;
    public int Losses;
    public int DuelsPlayed;
    public long BestSpeedrunMs = -1;
    public long CreatedUnixMs;
    public bool Banned;
    /// <summary>Admin-entered ban reason (empty when not banned or none given).</summary>
    public string BanReason = "";
    /// <summary>0 = permanent; otherwise the unix-ms instant the ban auto-lifts at login.</summary>
    public long BanUntilUnixMs;
    /// <summary>v12 procedural avatar seed (0 = hash username on client).</summary>
    public int AvatarSeed;
    /// <summary>v12 avatar style 0–7.</summary>
    public byte AvatarStyle;
    /// <summary>v13: custom uploaded PNG exists.</summary>
    public bool HasCustomAvatar;
    /// <summary>v13: bumps on each custom image upload.</summary>
    public int AvatarImageRevision;

    public PlayerProfile ToProfile() => new()
    {
        Id = Id,
        Username = Username,
        DisplayName = DisplayName,
        Elo = Elo,
        Wins = Wins,
        Losses = Losses,
        DuelsPlayed = DuelsPlayed,
        BestSpeedrunMs = BestSpeedrunMs,
        Division = Divisions.DisplayFor(Elo, Banned),
        Banned = Banned,
        Avatar = new AvatarSpec
        {
            Seed = AvatarSeed,
            Style = AvatarStyle,
            HasCustomImage = HasCustomAvatar,
            ImageRevision = AvatarImageRevision,
        }.Clamped(),
    };
}

public sealed class MatchRow
{
    public string Id = "";
    public byte Mode;
    public long P1Id;
    public long P2Id;
    public long? WinnerId;
    public string Outcome = "";
    public long StartedUnixMs;
    public long EndedUnixMs;
    public long P1TimeMs = -1;
    public long P2TimeMs = -1;
    public int P1EloDelta;
    public int P2EloDelta;
    public float P1MaxAlt;
    public float P2MaxAlt;
    /// <summary>True for unrated duels against a library bot (side 2 is a reserved BOT account).</summary>
    public bool IsBot;
    /// <summary>Joined from players; only populated by queries.</summary>
    public string P1Name = "";
    public string P2Name = "";
}

/// <summary>One entry of the bot replay library (a donated run playable as a bot opponent).</summary>
public sealed class BotReplayRow
{
    public long Id;
    /// <summary>The replays-table row holding the actual file.</summary>
    public long ReplayId;
    public string Label = "";
    /// <summary>Cast of NMSL.Shared.BotDifficulty.</summary>
    public byte Difficulty;
    public string Donor = "";
    public bool Enabled = true;
    public long CreatedUnixMs;
    /// <summary>Joined from replays; only populated by queries.</summary>
    public long TimeMs = -1;
    /// <summary>Joined from replays; only populated by queries.</summary>
    public string FilePath = "";
}

public sealed class ChallengeRow
{
    public long Id;
    public long FromId;
    public long ToId;
    /// <summary>The challenger's replay the target races against.</summary>
    public long ReplayId;
    public long TargetTimeMs;
    /// <summary>Cast of NMSL.Shared.ChallengeState.</summary>
    public byte State;
    public long CreatedUnixMs;
    public long ResultTimeMs = -1;
    /// <summary>Joined from players; only populated by queries.</summary>
    public string FromName = "";
    public string ToName = "";
}

/// <summary>One audit-trail entry: an admin/system mutation with its target and detail.</summary>
public sealed class AuditRow
{
    public long Id;
    public long UnixMs;
    public string Action = "";
    public string Target = "";
    public string Detail = "";
}

public sealed class ReplayRow
{
    public long Id;
    public long PlayerId;
    public byte Mode;
    public string ContextId = "";
    public long TimeMs = -1;
    public long DurationMs;
    public string FilePath = "";
    public long CreatedUnixMs;
    /// <summary>Set when the anticheat validator found anomalies; flagged replays are excluded from leaderboards.</summary>
    public bool Flagged;
    /// <summary>Compact anomaly summary (empty when not flagged).</summary>
    public string FlagReason = "";
    /// <summary>Joined from players; only populated by queries.</summary>
    public string Username = "";
}
