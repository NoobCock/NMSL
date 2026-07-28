using NMSL.Shared;
using NMSL.Server.Core.Rating;
using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

/// <summary>
/// The server-side bot replay library: donated finished runs, admin-tagged by
/// difficulty, playable as live bot opponents. Replay bytes are stored through the
/// normal ReplayStore under reserved BOT accounts (unregisterable: the usernames
/// contain spaces or carry non-hex password salts, so AccountService can never
/// authenticate them; with no runs or duels recorded they never reach a leaderboard).
/// </summary>
public sealed class BotLibrary
{
    /// <summary>Owner account of imported library replays.</summary>
    public const string LibraryUsername = "BOT";

    private readonly object _lock = new();
    private readonly Db _db;
    private readonly ReplayStore _replays;
    private readonly IClock _clock;

    public BotLibrary(Db db, ReplayStore replays, IClock clock)
    {
        _db = db;
        _replays = replays;
        _clock = clock;
    }

    // ---------- tier facts ----------

    /// <summary>Difficulty band of a finish time: Elite &lt; 2 min &lt;= Expert &lt; 5 min &lt;= Skilled &lt; 12 min &lt;= Casual.</summary>
    public static BotDifficulty DeriveDifficulty(long timeMs) => timeMs switch
    {
        < 2 * 60_000 => BotDifficulty.Elite,
        < 5 * 60_000 => BotDifficulty.Expert,
        < 12 * 60_000 => BotDifficulty.Skilled,
        _ => BotDifficulty.Casual,
    };

    /// <summary>Tier-representative elo shown on the bot's profile (bot duels never move ratings).</summary>
    public static int EloFor(BotDifficulty difficulty) => difficulty switch
    {
        BotDifficulty.Casual => 800,
        BotDifficulty.Skilled => 1200,
        BotDifficulty.Expert => 1600,
        _ => 2000,
    };

    /// <summary>Reserved per-tier opponent account name, e.g. "BOT Casual" (space = unregisterable).</summary>
    public static string UsernameFor(BotDifficulty difficulty) => "BOT " + difficulty;

    // ---------- library management ----------

    /// <summary>
    /// Imports a donated replay file into the library. The replay must parse, must be a
    /// finished run (TimeMs &gt;= 0) and must pass the anticheat validator — flagged
    /// donations are refused with the anomaly text. When no difficulty is given it is
    /// derived from the finish time. Returns (row, null) or (null, error).
    /// </summary>
    public (BotReplayRow? Row, string? Error) ImportFile(string path, string label, string donor, BotDifficulty? difficulty = null)
    {
        byte[] gz;
        try
        {
            gz = File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            return (null, "read_failed: " + ex.Message);
        }

        string? invalid = ReplayStore.Validate(gz, out var parsed);
        if (invalid != null)
            return (null, invalid);
        if (parsed!.Header.TimeMs < 0)
            return (null, "unfinished");

        var anomalies = ReplayValidator.Analyze(parsed);
        if (anomalies.Count > 0)
            return (null, "flagged: " + ReplayValidator.Describe(anomalies));

        long now = _clock.UnixMs;
        var owner = EnsureAccount(LibraryUsername, Elo.StartRating);
        long replayId = _db.InsertReplay(owner.Id, (byte)parsed.Header.Mode, "bot-import",
            parsed.Header.TimeMs, parsed.Header.DurationMs, "", now);
        _db.UpdateReplayPath(replayId, _replays.Save(replayId, gz));

        if (string.IsNullOrWhiteSpace(label))
            label = Path.GetFileNameWithoutExtension(path);
        var tier = difficulty ?? DeriveDifficulty(parsed.Header.TimeMs);
        long id = _db.InsertBotReplay(replayId, label.Trim(), (byte)tier, (donor ?? "").Trim(), now);
        return (_db.GetBotReplay(id), null);
    }

    /// <summary>
    /// Promotes an already-uploaded replay (speedrun/duel evidence) into the bot library.
    /// The replay must exist on disk, be a finished run and be unflagged.
    /// </summary>
    public (BotReplayRow? Row, string? Error) PromoteReplay(long replayId, string label, BotDifficulty? difficulty = null)
    {
        var replay = _db.GetReplay(replayId);
        if (replay == null)
            return (null, "not_found");
        if (replay.Flagged)
            return (null, "flagged: " + replay.FlagReason);
        if (replay.TimeMs < 0)
            return (null, "unfinished");
        if (_replays.TryRead(replay.FilePath) == null)
            return (null, "file_missing");

        if (string.IsNullOrWhiteSpace(label))
            label = $"{replay.Username} #{replay.Id}";
        var tier = difficulty ?? DeriveDifficulty(replay.TimeMs);
        long id = _db.InsertBotReplay(replayId, label.Trim(), (byte)tier, replay.Username, _clock.UnixMs);
        return (_db.GetBotReplay(id), null);
    }

    /// <summary>The whole library, newest first (finish times joined in).</summary>
    public List<BotReplayRow> List() => _db.ListBotReplays();

    public bool SetEnabled(long id, bool enabled) => _db.SetBotReplayEnabled(id, enabled);

    public bool Edit(long id, string label, BotDifficulty difficulty)
        => _db.UpdateBotReplay(id, (label ?? "").Trim(), (byte)difficulty);

    /// <summary>Removes the library entry; the underlying replay row/file stays as archive.</summary>
    public bool Delete(long id) => _db.DeleteBotReplay(id);

    /// <summary>A random enabled replay of the tier, or null ("no_bots").</summary>
    public BotReplayRow? PickRandom(BotDifficulty difficulty)
        => _db.PickRandomEnabledBotReplay((byte)difficulty);

    // ---------- reserved accounts ----------

    /// <summary>The reserved opponent account for a tier, created on demand; its elo is pinned to the tier constant.</summary>
    public PlayerRow EnsureTierAccount(BotDifficulty difficulty)
        => EnsureAccount(UsernameFor(difficulty), EloFor(difficulty));

    private PlayerRow EnsureAccount(string username, int elo)
    {
        lock (_lock)
        {
            var row = _db.GetPlayerByUsername(username);
            if (row == null)
            {
                row = new PlayerRow
                {
                    Username = username,
                    DisplayName = username,
                    // Non-hex salt: AccountService.Login hits a FormatException and
                    // reports bad_credentials, so the account can never be logged into.
                    PassHash = "!",
                    PassSalt = "!",
                    Elo = elo,
                    BestSpeedrunMs = -1,
                    CreatedUnixMs = _clock.UnixMs,
                };
                row.Id = _db.InsertPlayer(row);
            }
            else if (row.Elo != elo)
            {
                _db.SetElo(row.Id, elo);
                row.Elo = elo;
            }
            return row;
        }
    }
}
