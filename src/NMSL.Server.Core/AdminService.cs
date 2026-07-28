using System.Security.Cryptography;
using System.Text;
using NMSL.Server.Core.Rating;
using NMSL.Shared;

namespace NMSL.Server.Core;

/// <summary>
/// The management UI's account/replay admin surface. Every mutation goes through the db +
/// hub (never raw UI SQL), writes an audit entry and pushes the side effects to live
/// sessions. Errors are short codes in the AccountService style.
/// </summary>
public sealed class AdminService
{
    private readonly Db _db;
    private readonly AccountService _accounts;
    private readonly ReplayStore _replays;
    private readonly ServerHub _hub;
    private readonly IClock _clock;

    public AdminService(Db db, AccountService accounts, ReplayStore replays, ServerHub hub, IClock clock)
    {
        _db = db;
        _accounts = accounts;
        _replays = replays;
        _hub = hub;
        _clock = clock;
    }

    private void Audit(string action, string target, string detail = "")
        => _db.InsertAudit(_clock.UnixMs, action, target, detail);

    // ---------- accounts ----------

    /// <summary>Changes the display name (1..40 chars after trimming) and pushes the fresh profile.</summary>
    public (bool Ok, string? Error) Rename(string username, string newDisplayName)
    {
        var row = _db.GetPlayerByUsername(username);
        if (row == null)
            return (false, "not_found");
        newDisplayName = (newDisplayName ?? "").Trim();
        if (newDisplayName.Length is 0 or > 40)
            return (false, "invalid_name");
        if (newDisplayName == row.DisplayName)
            return (true, null);
        _db.SetDisplayName(row.Id, newDisplayName);
        Audit("rename", row.Username, $"\"{row.DisplayName}\" -> \"{newDisplayName}\"");
        _hub.PushProfile(row.Id);
        return (true, null);
    }

    /// <summary>
    /// Force-sets a new password (PBKDF2 via AccountService, same pipeline as registration)
    /// and kicks every live session so the account must log in again with it.
    /// </summary>
    public (bool Ok, string? Error) ResetPassword(string username, string newPassword)
    {
        var row = _db.GetPlayerByUsername(username);
        if (row == null)
            return (false, "not_found");
        if (string.IsNullOrWhiteSpace(newPassword))
            return (false, "invalid_password");
        // Clients hash the plaintext to lowercase-hex SHA-256 before LoginRequest; the
        // admin-entered plaintext takes the same first step so future logins match.
        string sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(newPassword))).ToLowerInvariant();
        if (!_accounts.SetPassword(row.Id, sha))
            return (false, "not_found");
        int kicked = _hub.KickAllSessions(row.Id, "password_reset",
            "Your password was reset by an admin. Log in with the new password.");
        Audit("password_reset", row.Username, kicked > 0 ? $"kicked {kicked} live session(s)" : "");
        return (true, null);
    }

    /// <summary>
    /// Deletes an account: cascades through the hub (queue/room removal, active matches
    /// cancelled as aborted, sessions closed), then tombstones the player row so match and
    /// replay history keeps resolving to "deleted:&lt;id&gt;".
    /// </summary>
    public (bool Ok, string? Error) DeleteAccount(string username)
    {
        var row = _db.GetPlayerByUsername(username);
        if (row == null)
            return (false, "not_found");
        _hub.PurgePlayer(row.Id, "account deleted");
        _db.TombstonePlayer(row.Id);
        Audit("delete_account", row.Username, $"id={row.Id}, tombstoned as deleted:{row.Id}");
        return (true, null);
    }

    /// <summary>
    /// Sets personal-best climb time in milliseconds (&lt; 0 clears). Pushes profile to live sessions.
    /// </summary>
    public (bool Ok, string? Error) SetBestSpeedrun(string username, long bestMs)
        => _hub.SetBestSpeedrun(username, bestMs) ? (true, null) : (false, "not_found");

    /// <summary>Bans with an optional reason and duration (null/zero = permanent); kicks live sessions.</summary>
    public (bool Ok, string? Error) Ban(string username, string reason = "", long durationMs = 0)
    {
        long until = durationMs > 0 ? _clock.UnixMs + durationMs : 0;
        return _hub.Ban(username, (reason ?? "").Trim(), until) ? (true, null) : (false, "not_found");
    }

    public (bool Ok, string? Error) Unban(string username)
        => _hub.Unban(username) ? (true, null) : (false, "not_found");

    // ---------- replay library ----------

    /// <inheritdoc cref="Db.ListAllReplays"/>
    public (List<ReplayRow> Rows, int Total) ListReplays(
        string usernameFilter, byte modeFilter, bool flaggedOnly, int offset, int count)
        => _db.ListAllReplays(usernameFilter, modeFilter, flaggedOnly, offset, count);

    public ReplayRow? GetReplay(long id) => _db.GetReplay(id);

    /// <summary>The raw gzip bytes of a stored replay, or null when the file is missing.</summary>
    public byte[]? ReadReplayBytes(ReplayRow row) => _replays.TryRead(row.FilePath);

    /// <summary>
    /// Deletes a replay (db row and file). Refused while a bot-library entry still streams
    /// from it — delete the library entry first.
    /// </summary>
    public (bool Ok, string? Error) DeleteReplay(long id)
    {
        var row = _db.GetReplay(id);
        if (row == null)
            return (false, "not_found");
        if (_db.CountBotReplaysReferencing(id) > 0)
            return (false, "bot_library_entry");
        _db.DeleteReplayRow(id);
        try
        {
            if (row.FilePath.Length > 0 && File.Exists(row.FilePath))
                File.Delete(row.FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Row is gone either way; the orphan file is harmless.
        }
        Audit("replay_delete", $"replay {id}", $"player={row.Username} mode={(GameMode)row.Mode} time={row.TimeMs}ms");
        return (true, null);
    }

    /// <summary>Clears a false-positive anticheat flag (with the old reason kept in the audit trail).</summary>
    public (bool Ok, string? Error) UnflagReplay(long id)
    {
        var row = _db.GetReplay(id);
        if (row == null)
            return (false, "not_found");
        if (!row.Flagged)
            return (false, "not_flagged");
        _db.ClearReplayFlag(id);
        Audit("replay_unflag", $"replay {id}", $"player={row.Username}, was: {row.FlagReason}");
        return (true, null);
    }

    /// <summary>Promotes a stored replay into the bot library (BotLibrary rules apply) with an audit entry.</summary>
    public (BotReplayRow? Row, string? Error) PromoteReplay(long replayId, string label, BotDifficulty? difficulty = null)
    {
        var (row, error) = _hub.Bots.PromoteReplay(replayId, label, difficulty);
        if (row != null)
            Audit("replay_promote", $"replay {replayId}", $"bot \"{row.Label}\" ({(BotDifficulty)row.Difficulty})");
        return (row, error);
    }

    // ---------- replay lab (admin testing) ----------

    /// <summary>Directory for loose lab copies: <c>{DataDir}/replay-lab/</c>.</summary>
    public string ReplayLabDir
    {
        get
        {
            // ReplaysDir is {DataDir}/replays — lab sits beside it.
            string dataDir = Path.GetDirectoryName(_replays.ReplaysDir.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                ?? _replays.ReplaysDir;
            string dir = Path.Combine(dataDir, "replay-lab");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    /// <summary>
    /// Import raw gzip bytes as a temp test replay (NMSLRPL2 only). Stored under the
    /// reserved "TEST LAB" player with context <c>test-lab:…</c>. Unfinished tapes are
    /// allowed (unlike bot import) so free-roam local dumps work.
    /// </summary>
    public (long? ReplayId, string? Error, string Report) ImportTestReplay(byte[] gzData, string note = "")
    {
        string? invalid = ReplayStore.Validate(gzData, out var parsed);
        if (invalid != null)
            return (null, invalid, "Import rejected: " + invalid);
        if (parsed == null)
            return (null, "unparseable", "Import rejected: unparseable");

        var owner = EnsureLabOwner();
        long now = _clock.UnixMs;
        string ctx = ReplayLab.ContextPrefix + (string.IsNullOrWhiteSpace(note)
            ? now.ToString()
            : note.Trim().Replace(' ', '_'));
        if (ctx.Length > 120)
            ctx = ctx.Substring(0, 120);

        long timeMs = parsed.Header.TimeMs;
        long durationMs = parsed.Header.DurationMs;
        long replayId = _db.InsertReplay(owner.Id, (byte)parsed.Header.Mode, ctx,
            timeMs, durationMs, "", now);
        string path = _replays.Save(replayId, gzData);
        _db.UpdateReplayPath(replayId, path);

        // Loose copy with a friendly name for manual View staging.
        string labName = $"test-{replayId}-{SanitizeFile(parsed.Header.Player)}.nmslrpl";
        try
        {
            File.WriteAllBytes(Path.Combine(ReplayLabDir, labName), gzData);
        }
        catch
        {
            // primary store already succeeded
        }

        Audit("replay_lab_import", $"replay {replayId}", ctx);
        string report = ReplayLab.Analyze(parsed, path) + "\nStored as replay id " + replayId
            + "\nLab copy: " + Path.Combine(ReplayLabDir, labName);
        return (replayId, null, report);
    }

    /// <summary>Generate a synthetic NMSLRPL2 tape, store it, return id + analysis.</summary>
    public (long? ReplayId, string? Error, string Report) CreateSyntheticTestReplay(int inputFrames = 240)
    {
        try
        {
            var data = ReplayLab.BuildSynthetic(inputFrames);
            byte[] gz = data.ToGzipBytes();
            return ImportTestReplay(gz, "synthetic-" + inputFrames + "f");
        }
        catch (Exception ex)
        {
            return (null, ex.Message, "Synthetic generate failed: " + ex.Message);
        }
    }

    /// <summary>Parse + anticheat report for a stored replay id.</summary>
    public (bool Ok, string Report) AnalyzeStoredReplay(long replayId)
    {
        var row = _db.GetReplay(replayId);
        if (row == null)
            return (false, "not_found");
        byte[]? gz = _replays.TryRead(row.FilePath);
        if (gz == null)
            return (false, "file missing: " + row.FilePath);
        string? err = ReplayStore.Validate(gz, out var parsed);
        if (err != null || parsed == null)
            return (false, "Validate failed: " + err);
        return (true, ReplayLab.Analyze(parsed, row.FilePath + " (id " + replayId + ")"));
    }

    /// <summary>
    /// Copy a stored replay into the game's <c>NMSLBattlefield/replays</c> folder so the
    /// client View session can load it by filename. Returns the staged filename or error.
    /// </summary>
    public (bool Ok, string Message) StageReplayForView(long replayId, string gameReplaysDir)
    {
        if (string.IsNullOrWhiteSpace(gameReplaysDir))
            return (false, "game replays folder is empty");
        try
        {
            Directory.CreateDirectory(gameReplaysDir);
        }
        catch (Exception ex)
        {
            return (false, "cannot create folder: " + ex.Message);
        }

        var row = _db.GetReplay(replayId);
        if (row == null)
            return (false, "not_found");
        byte[]? gz = _replays.TryRead(row.FilePath);
        if (gz == null)
            return (false, "file missing");

        string fileName = $"view-test-{replayId}.nmslrpl";
        string dest = Path.Combine(gameReplaysDir, fileName);
        try
        {
            File.WriteAllBytes(dest, gz);
        }
        catch (Exception ex)
        {
            return (false, "write failed: " + ex.Message);
        }

        // Also drop a one-line hint for session context.
        try
        {
            File.WriteAllText(Path.Combine(gameReplaysDir, "view-test-last.txt"),
                "view:" + fileName + Environment.NewLine
                + "Copy into client View or launch with context view:" + fileName);
        }
        catch
        {
            // optional
        }

        return (true, "Staged " + dest + "\nClient View context: view:" + fileName);
    }

    private PlayerRow EnsureLabOwner()
    {
        var row = _db.GetPlayerByUsername(ReplayLab.OwnerUsername);
        if (row != null)
            return row;
        row = new PlayerRow
        {
            Username = ReplayLab.OwnerUsername,
            DisplayName = ReplayLab.OwnerUsername,
            PassHash = "!",
            PassSalt = "!",
            Elo = Elo.StartRating,
            BestSpeedrunMs = -1,
            CreatedUnixMs = _clock.UnixMs,
        };
        row.Id = _db.InsertPlayer(row);
        return row;
    }

    private static string SanitizeFile(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return "anon";
        var chars = name.Trim().ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
                continue;
            chars[i] = '_';
        }
        string s = new string(chars);
        return s.Length > 32 ? s.Substring(0, 32) : s;
    }

    // ---------- audit ----------

    /// <inheritdoc cref="Db.ListAudit"/>
    public (List<AuditRow> Rows, int Total) ListAudit(int offset, int count)
        => _db.ListAudit(offset, count);
}
