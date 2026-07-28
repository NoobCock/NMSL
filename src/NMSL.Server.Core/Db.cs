using Microsoft.Data.Sqlite;

namespace NMSL.Server.Core;

/// <summary>
/// Plain-SQL SQLite persistence. One shared connection guarded by a lock —
/// fine at hobby-platform scale, no ORM.
/// </summary>
public sealed class Db : IDisposable
{
    private readonly SqliteConnection _conn;
    private readonly object _lock = new();

    private const string Schema = """
        CREATE TABLE IF NOT EXISTS players(
          id INTEGER PRIMARY KEY,
          username TEXT NOT NULL UNIQUE COLLATE NOCASE,
          display_name TEXT NOT NULL,
          pass_hash TEXT NOT NULL,
          pass_salt TEXT NOT NULL,
          elo INTEGER NOT NULL,
          wins INTEGER NOT NULL DEFAULT 0,
          losses INTEGER NOT NULL DEFAULT 0,
          duels_played INTEGER NOT NULL DEFAULT 0,
          best_speedrun_ms INTEGER NOT NULL DEFAULT -1,
          created_unix_ms INTEGER NOT NULL,
          banned INTEGER NOT NULL DEFAULT 0,
          ban_reason TEXT NOT NULL DEFAULT '',
          ban_until_unix_ms INTEGER NOT NULL DEFAULT 0,
          avatar_seed INTEGER NOT NULL DEFAULT 0,
          avatar_style INTEGER NOT NULL DEFAULT 0,
          has_custom_avatar INTEGER NOT NULL DEFAULT 0,
          avatar_image_revision INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS matches(
          id TEXT PRIMARY KEY,
          mode INTEGER NOT NULL,
          p1_id INTEGER NOT NULL,
          p2_id INTEGER NOT NULL,
          winner_id INTEGER,
          outcome TEXT NOT NULL,
          started_unix_ms INTEGER NOT NULL,
          ended_unix_ms INTEGER NOT NULL,
          p1_time_ms INTEGER NOT NULL DEFAULT -1,
          p2_time_ms INTEGER NOT NULL DEFAULT -1,
          p1_elo_delta INTEGER NOT NULL DEFAULT 0,
          p2_elo_delta INTEGER NOT NULL DEFAULT 0,
          p1_max_alt REAL NOT NULL DEFAULT 0,
          p2_max_alt REAL NOT NULL DEFAULT 0,
          is_bot INTEGER NOT NULL DEFAULT 0);
        CREATE TABLE IF NOT EXISTS speedruns(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          player_id INTEGER NOT NULL,
          time_ms INTEGER NOT NULL,
          replay_id INTEGER NOT NULL,
          created_unix_ms INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS replays(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          player_id INTEGER NOT NULL,
          mode INTEGER NOT NULL,
          context_id TEXT NOT NULL,
          time_ms INTEGER NOT NULL DEFAULT -1,
          duration_ms INTEGER NOT NULL DEFAULT 0,
          file_path TEXT NOT NULL DEFAULT '',
          created_unix_ms INTEGER NOT NULL,
          flagged INTEGER NOT NULL DEFAULT 0,
          flag_reason TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS challenges(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          from_id INTEGER NOT NULL,
          to_id INTEGER NOT NULL,
          replay_id INTEGER NOT NULL,
          target_time_ms INTEGER NOT NULL,
          state INTEGER NOT NULL DEFAULT 0,
          created_unix_ms INTEGER NOT NULL,
          result_time_ms INTEGER NOT NULL DEFAULT -1);
        CREATE TABLE IF NOT EXISTS bot_replays(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          replay_id INTEGER NOT NULL,
          label TEXT NOT NULL DEFAULT '',
          difficulty INTEGER NOT NULL DEFAULT 0,
          donor TEXT NOT NULL DEFAULT '',
          enabled INTEGER NOT NULL DEFAULT 1,
          created_unix_ms INTEGER NOT NULL);
        CREATE TABLE IF NOT EXISTS audit(
          id INTEGER PRIMARY KEY AUTOINCREMENT,
          unix_ms INTEGER NOT NULL,
          action TEXT NOT NULL,
          target TEXT NOT NULL,
          detail TEXT NOT NULL DEFAULT '');
        CREATE INDEX IF NOT EXISTS idx_audit_unix ON audit(unix_ms);
        CREATE INDEX IF NOT EXISTS idx_matches_p1 ON matches(p1_id);
        CREATE INDEX IF NOT EXISTS idx_matches_p2 ON matches(p2_id);
        CREATE INDEX IF NOT EXISTS idx_speedruns_player ON speedruns(player_id);
        CREATE INDEX IF NOT EXISTS idx_replays_player ON replays(player_id);
        CREATE INDEX IF NOT EXISTS idx_challenges_from ON challenges(from_id);
        CREATE INDEX IF NOT EXISTS idx_challenges_to ON challenges(to_id);
        CREATE INDEX IF NOT EXISTS idx_bot_replays_difficulty ON bot_replays(difficulty);
        """;

    private const string PlayerCols =
        "id, username, display_name, pass_hash, pass_salt, elo, wins, losses, duels_played, best_speedrun_ms, created_unix_ms, banned, ban_reason, ban_until_unix_ms, avatar_seed, avatar_style, has_custom_avatar, avatar_image_revision";

    private const string ReplayCols =
        "r.id, r.player_id, r.mode, r.context_id, r.time_ms, r.duration_ms, r.file_path, r.created_unix_ms, r.flagged, r.flag_reason, p.username";

    public Db(string dbPath)
    {
        string full = Path.GetFullPath(dbPath);
        string? dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = full }.ToString());
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL;");
        Exec(Schema);
        MigrateAdditive();
    }

    /// <summary>Additive migrations for databases created by older schema versions.</summary>
    private void MigrateAdditive()
    {
        var replayCols = ColumnsOf("replays");
        if (!replayCols.Contains("flagged"))
            Exec("ALTER TABLE replays ADD COLUMN flagged INTEGER NOT NULL DEFAULT 0;");
        if (!replayCols.Contains("flag_reason"))
            Exec("ALTER TABLE replays ADD COLUMN flag_reason TEXT NOT NULL DEFAULT '';");

        if (!ColumnsOf("matches").Contains("is_bot"))
            Exec("ALTER TABLE matches ADD COLUMN is_bot INTEGER NOT NULL DEFAULT 0;");

        var playerCols = ColumnsOf("players");
        if (!playerCols.Contains("ban_reason"))
            Exec("ALTER TABLE players ADD COLUMN ban_reason TEXT NOT NULL DEFAULT '';");
        if (!playerCols.Contains("ban_until_unix_ms"))
            Exec("ALTER TABLE players ADD COLUMN ban_until_unix_ms INTEGER NOT NULL DEFAULT 0;");
        if (!playerCols.Contains("avatar_seed"))
            Exec("ALTER TABLE players ADD COLUMN avatar_seed INTEGER NOT NULL DEFAULT 0;");
        if (!playerCols.Contains("avatar_style"))
            Exec("ALTER TABLE players ADD COLUMN avatar_style INTEGER NOT NULL DEFAULT 0;");
        if (!playerCols.Contains("has_custom_avatar"))
            Exec("ALTER TABLE players ADD COLUMN has_custom_avatar INTEGER NOT NULL DEFAULT 0;");
        if (!playerCols.Contains("avatar_image_revision"))
            Exec("ALTER TABLE players ADD COLUMN avatar_image_revision INTEGER NOT NULL DEFAULT 0;");
    }

    private HashSet<string> ColumnsOf(string table)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "PRAGMA table_info(" + table + ")";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                cols.Add(r.GetString(1));
        }
        return cols;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _conn.Dispose();
        }
        // Release pooled handles so the db file is unlockable (tests delete temp dirs).
        SqliteConnection.ClearAllPools();
    }

    private void Exec(string sql)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    private static void P(SqliteCommand cmd, string name, object? value)
        => cmd.Parameters.AddWithValue(name, value ?? DBNull.Value);

    // ---------- players ----------

    /// <summary>Inserts and returns the new row id. Throws SqliteException on duplicate username.</summary>
    public long InsertPlayer(PlayerRow p)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO players(username, display_name, pass_hash, pass_salt, elo, wins, losses, duels_played, best_speedrun_ms, created_unix_ms, banned, ban_reason, ban_until_unix_ms, avatar_seed, avatar_style)
                VALUES($u, $d, $h, $s, $e, $w, $l, $dp, $b, $c, $ban, $br, $bu, $as, $av);
                SELECT last_insert_rowid();
                """;
            P(cmd, "$u", p.Username); P(cmd, "$d", p.DisplayName);
            P(cmd, "$h", p.PassHash); P(cmd, "$s", p.PassSalt);
            P(cmd, "$e", p.Elo); P(cmd, "$w", p.Wins); P(cmd, "$l", p.Losses); P(cmd, "$dp", p.DuelsPlayed);
            P(cmd, "$b", p.BestSpeedrunMs); P(cmd, "$c", p.CreatedUnixMs); P(cmd, "$ban", p.Banned ? 1 : 0);
            P(cmd, "$br", p.BanReason); P(cmd, "$bu", p.BanUntilUnixMs);
            P(cmd, "$as", p.AvatarSeed); P(cmd, "$av", (int)p.AvatarStyle);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void UpdatePlayerAvatar(long id, int seed, byte style)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET avatar_seed = $s, avatar_style = $v WHERE id = $id";
            P(cmd, "$s", seed);
            P(cmd, "$v", (int)style);
            P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdatePlayerCustomAvatar(long id, bool hasCustom, int revision)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET has_custom_avatar = $h, avatar_image_revision = $r WHERE id = $id";
            P(cmd, "$h", hasCustom ? 1 : 0);
            P(cmd, "$r", revision);
            P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public PlayerRow? GetPlayerByUsername(string username)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {PlayerCols} FROM players WHERE username = $u COLLATE NOCASE";
            P(cmd, "$u", username);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadPlayer(r) : null;
        }
    }

    public PlayerRow? GetPlayerById(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"SELECT {PlayerCols} FROM players WHERE id = $id";
            P(cmd, "$id", id);
            using var r = cmd.ExecuteReader();
            return r.Read() ? ReadPlayer(r) : null;
        }
    }

    public void UpdatePlayerAfterDuel(long id, int elo, int wins, int losses, int duelsPlayed)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET elo = $e, wins = $w, losses = $l, duels_played = $d WHERE id = $id";
            P(cmd, "$e", elo); P(cmd, "$w", wins); P(cmd, "$l", losses); P(cmd, "$d", duelsPlayed); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetElo(long id, int elo)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET elo = $e WHERE id = $id";
            P(cmd, "$e", elo); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetBanned(long id, bool banned, string reason = "", long untilUnixMs = 0)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET banned = $b, ban_reason = $r, ban_until_unix_ms = $u WHERE id = $id";
            P(cmd, "$b", banned ? 1 : 0);
            P(cmd, "$r", banned ? reason : "");
            P(cmd, "$u", banned ? untilUnixMs : 0);
            P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetDisplayName(long id, string displayName)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET display_name = $d WHERE id = $id";
            P(cmd, "$d", displayName); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void SetPassword(long id, string passHash, string passSalt)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET pass_hash = $h, pass_salt = $s WHERE id = $id";
            P(cmd, "$h", passHash); P(cmd, "$s", passSalt); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Account deletion keeps the row (matches/replays/speedruns join it for names) but
    /// anonymizes it: username/display become "deleted:&lt;id&gt;" (unregisterable — ':' fails
    /// the username regex) and the non-hex salt makes login permanently impossible.
    /// </summary>
    public void TombstonePlayer(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                UPDATE players
                SET username = 'deleted:' || id, display_name = 'deleted:' || id,
                    pass_hash = '!', pass_salt = '!',
                    banned = 1, ban_reason = 'account deleted', ban_until_unix_ms = 0
                WHERE id = $id
                """;
            P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public void UpdateBestSpeedrun(long id, long bestMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE players SET best_speedrun_ms = $b WHERE id = $id";
            P(cmd, "$b", bestMs); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Lowest finished climb time among unflagged speedrun replays.
    /// Uses <c>time_ms</c> (finish), not <c>duration_ms</c> (recording length).
    /// Returns -1 when the player has no qualifying replay.
    /// </summary>
    public long RecomputeBestSpeedrunMs(long playerId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT MIN(time_ms) FROM replays
                WHERE player_id = $p AND mode = $m AND time_ms >= 0 AND flagged = 0
                """;
            P(cmd, "$p", playerId);
            P(cmd, "$m", (byte)NMSL.Shared.GameMode.Speedrun);
            object? o = cmd.ExecuteScalar();
            if (o == null || o is DBNull)
                return -1;
            return Convert.ToInt64(o);
        }
    }

    // ---------- matches ----------

    public void InsertMatch(MatchRow m)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO matches(id, mode, p1_id, p2_id, winner_id, outcome, started_unix_ms, ended_unix_ms,
                                    p1_time_ms, p2_time_ms, p1_elo_delta, p2_elo_delta, p1_max_alt, p2_max_alt, is_bot)
                VALUES($id, $mode, $p1, $p2, $win, $out, $st, $en, $t1, $t2, $d1, $d2, $a1, $a2, $ib)
                """;
            P(cmd, "$id", m.Id); P(cmd, "$mode", m.Mode); P(cmd, "$p1", m.P1Id); P(cmd, "$p2", m.P2Id);
            P(cmd, "$win", m.WinnerId); P(cmd, "$out", m.Outcome);
            P(cmd, "$st", m.StartedUnixMs); P(cmd, "$en", m.EndedUnixMs);
            P(cmd, "$t1", m.P1TimeMs); P(cmd, "$t2", m.P2TimeMs);
            P(cmd, "$d1", m.P1EloDelta); P(cmd, "$d2", m.P2EloDelta);
            P(cmd, "$a1", m.P1MaxAlt); P(cmd, "$a2", m.P2MaxAlt);
            P(cmd, "$ib", m.IsBot ? 1 : 0);
            cmd.ExecuteNonQuery();
        }
    }

    public (List<MatchRow> Rows, int Total) GetMatchesFor(long playerId, int offset, int count)
    {
        lock (_lock)
        {
            int total;
            using (var countCmd = _conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM matches WHERE p1_id = $p OR p2_id = $p";
                P(countCmd, "$p", playerId);
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT m.id, m.mode, m.p1_id, m.p2_id, m.winner_id, m.outcome, m.started_unix_ms, m.ended_unix_ms,
                       m.p1_time_ms, m.p2_time_ms, m.p1_elo_delta, m.p2_elo_delta, m.p1_max_alt, m.p2_max_alt,
                       m.is_bot, pa.username, pb.username
                FROM matches m
                JOIN players pa ON pa.id = m.p1_id
                JOIN players pb ON pb.id = m.p2_id
                WHERE m.p1_id = $p OR m.p2_id = $p
                ORDER BY m.started_unix_ms DESC
                LIMIT $c OFFSET $o
                """;
            P(cmd, "$p", playerId); P(cmd, "$c", count); P(cmd, "$o", offset);
            var rows = new List<MatchRow>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                rows.Add(new MatchRow
                {
                    Id = r.GetString(0),
                    Mode = (byte)r.GetInt64(1),
                    P1Id = r.GetInt64(2),
                    P2Id = r.GetInt64(3),
                    WinnerId = r.IsDBNull(4) ? null : r.GetInt64(4),
                    Outcome = r.GetString(5),
                    StartedUnixMs = r.GetInt64(6),
                    EndedUnixMs = r.GetInt64(7),
                    P1TimeMs = r.GetInt64(8),
                    P2TimeMs = r.GetInt64(9),
                    P1EloDelta = r.GetInt32(10),
                    P2EloDelta = r.GetInt32(11),
                    P1MaxAlt = r.GetFloat(12),
                    P2MaxAlt = r.GetFloat(13),
                    IsBot = r.GetInt64(14) != 0,
                    P1Name = r.GetString(15),
                    P2Name = r.GetString(16),
                });
            }
            return (rows, total);
        }
    }

    // ---------- speedruns ----------

    public long InsertSpeedrun(long playerId, long timeMs, long replayId, long createdUnixMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO speedruns(player_id, time_ms, replay_id, created_unix_ms)
                VALUES($p, $t, $r, $c);
                SELECT last_insert_rowid();
                """;
            P(cmd, "$p", playerId); P(cmd, "$t", timeMs); P(cmd, "$r", replayId); P(cmd, "$c", createdUnixMs);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>1-based rank of a personal-best time among all players' bests.</summary>
    public int SpeedrunRankFor(long bestMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM players WHERE best_speedrun_ms >= 0 AND best_speedrun_ms < $b";
            P(cmd, "$b", bestMs);
            return Convert.ToInt32(cmd.ExecuteScalar()) + 1;
        }
    }

    // ---------- replays ----------

    public long InsertReplay(long playerId, byte mode, string contextId, long timeMs, long durationMs, string filePath, long createdUnixMs,
        bool flagged = false, string flagReason = "")
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO replays(player_id, mode, context_id, time_ms, duration_ms, file_path, created_unix_ms, flagged, flag_reason)
                VALUES($p, $m, $ctx, $t, $d, $f, $c, $fl, $fr);
                SELECT last_insert_rowid();
                """;
            P(cmd, "$p", playerId); P(cmd, "$m", mode); P(cmd, "$ctx", contextId);
            P(cmd, "$t", timeMs); P(cmd, "$d", durationMs); P(cmd, "$f", filePath); P(cmd, "$c", createdUnixMs);
            P(cmd, "$fl", flagged ? 1 : 0); P(cmd, "$fr", flagReason);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public void UpdateReplayPath(long id, string filePath)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE replays SET file_path = $f WHERE id = $id";
            P(cmd, "$f", filePath); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public ReplayRow? GetReplay(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {ReplayCols}
                FROM replays r JOIN players p ON p.id = r.player_id
                WHERE r.id = $id
                """;
            P(cmd, "$id", id);
            using var rd = cmd.ExecuteReader();
            return rd.Read() ? ReadReplay(rd) : null;
        }
    }

    /// <summary>modeFilter 255 = all modes.</summary>
    public (List<ReplayRow> Rows, int Total) ListReplays(long playerId, byte modeFilter, int offset, int count)
    {
        lock (_lock)
        {
            string where = "r.player_id = $p" + (modeFilter == 255 ? "" : " AND r.mode = $m");
            int total;
            using (var countCmd = _conn.CreateCommand())
            {
                countCmd.CommandText = $"SELECT COUNT(*) FROM replays r WHERE {where}";
                P(countCmd, "$p", playerId);
                if (modeFilter != 255) P(countCmd, "$m", modeFilter);
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {ReplayCols}
                FROM replays r JOIN players p ON p.id = r.player_id
                WHERE {where}
                ORDER BY r.created_unix_ms DESC
                LIMIT $c OFFSET $o
                """;
            P(cmd, "$p", playerId);
            if (modeFilter != 255) P(cmd, "$m", modeFilter);
            P(cmd, "$c", count); P(cmd, "$o", offset);
            var rows = new List<ReplayRow>();
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                rows.Add(ReadReplay(rd));
            return (rows, total);
        }
    }

    /// <summary>
    /// Admin replay library: every stored replay, newest first, with optional filters.
    /// usernameFilter is a case-insensitive substring ("" = all); modeFilter 255 = all modes.
    /// </summary>
    public (List<ReplayRow> Rows, int Total) ListAllReplays(
        string usernameFilter, byte modeFilter, bool flaggedOnly, int offset, int count)
    {
        lock (_lock)
        {
            var where = new List<string>();
            if (!string.IsNullOrEmpty(usernameFilter))
                where.Add("p.username LIKE $uf");
            if (modeFilter != 255)
                where.Add("r.mode = $m");
            if (flaggedOnly)
                where.Add("r.flagged = 1");
            string whereSql = where.Count == 0 ? "1=1" : string.Join(" AND ", where);

            void Bind(SqliteCommand c)
            {
                if (!string.IsNullOrEmpty(usernameFilter))
                    P(c, "$uf", "%" + usernameFilter.Replace("%", "").Replace("_", "") + "%");
                if (modeFilter != 255)
                    P(c, "$m", modeFilter);
            }

            int total;
            using (var countCmd = _conn.CreateCommand())
            {
                countCmd.CommandText = $"SELECT COUNT(*) FROM replays r JOIN players p ON p.id = r.player_id WHERE {whereSql}";
                Bind(countCmd);
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {ReplayCols}
                FROM replays r JOIN players p ON p.id = r.player_id
                WHERE {whereSql}
                ORDER BY r.created_unix_ms DESC, r.id DESC
                LIMIT $c OFFSET $o
                """;
            Bind(cmd);
            P(cmd, "$c", count); P(cmd, "$o", offset);
            var rows = new List<ReplayRow>();
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                rows.Add(ReadReplay(rd));
            return (rows, total);
        }
    }

    public bool DeleteReplayRow(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM replays WHERE id = $id";
            P(cmd, "$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Clears an anticheat flag (admin override for false positives).</summary>
    public bool ClearReplayFlag(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE replays SET flagged = 0, flag_reason = '' WHERE id = $id";
            P(cmd, "$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>Bot-library entries backed by this replay (deletion guard).</summary>
    public int CountBotReplaysReferencing(long replayId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM bot_replays WHERE replay_id = $r";
            P(cmd, "$r", replayId);
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>The player's fastest finished, unflagged speedrun replay, or null if they have none.</summary>
    public ReplayRow? GetBestSpeedrunReplay(long playerId)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {ReplayCols}
                FROM replays r JOIN players p ON p.id = r.player_id
                WHERE r.player_id = $p AND r.mode = $m AND r.time_ms >= 0 AND r.flagged = 0
                ORDER BY r.time_ms ASC, r.id ASC
                LIMIT 1
                """;
            P(cmd, "$p", playerId); P(cmd, "$m", (byte)NMSL.Shared.GameMode.Speedrun);
            using var rd = cmd.ExecuteReader();
            return rd.Read() ? ReadReplay(rd) : null;
        }
    }

    // ---------- bot library ----------

    private const string BotReplayCols =
        "b.id, b.replay_id, b.label, b.difficulty, b.donor, b.enabled, b.created_unix_ms, r.time_ms, r.file_path";

    private const string BotReplaySelect = $"""
        SELECT {BotReplayCols}
        FROM bot_replays b JOIN replays r ON r.id = b.replay_id
        """;

    public long InsertBotReplay(long replayId, string label, byte difficulty, string donor, long createdUnixMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO bot_replays(replay_id, label, difficulty, donor, enabled, created_unix_ms)
                VALUES($r, $l, $d, $don, 1, $c);
                SELECT last_insert_rowid();
                """;
            P(cmd, "$r", replayId); P(cmd, "$l", label); P(cmd, "$d", difficulty);
            P(cmd, "$don", donor); P(cmd, "$c", createdUnixMs);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public BotReplayRow? GetBotReplay(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = BotReplaySelect + " WHERE b.id = $id";
            P(cmd, "$id", id);
            using var rd = cmd.ExecuteReader();
            return rd.Read() ? ReadBotReplay(rd) : null;
        }
    }

    /// <summary>The whole bot library, newest first.</summary>
    public List<BotReplayRow> ListBotReplays()
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = BotReplaySelect + " ORDER BY b.created_unix_ms DESC, b.id DESC";
            var rows = new List<BotReplayRow>();
            using var rd = cmd.ExecuteReader();
            while (rd.Read())
                rows.Add(ReadBotReplay(rd));
            return rows;
        }
    }

    public bool UpdateBotReplay(long id, string label, byte difficulty)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE bot_replays SET label = $l, difficulty = $d WHERE id = $id";
            P(cmd, "$l", label); P(cmd, "$d", difficulty); P(cmd, "$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool SetBotReplayEnabled(long id, bool enabled)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE bot_replays SET enabled = $e WHERE id = $id";
            P(cmd, "$e", enabled ? 1 : 0); P(cmd, "$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    public bool DeleteBotReplay(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "DELETE FROM bot_replays WHERE id = $id";
            P(cmd, "$id", id);
            return cmd.ExecuteNonQuery() > 0;
        }
    }

    /// <summary>A uniformly random enabled library entry of the given tier, or null when the tier is empty.</summary>
    public BotReplayRow? PickRandomEnabledBotReplay(byte difficulty)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = BotReplaySelect + " WHERE b.enabled = 1 AND b.difficulty = $d ORDER BY RANDOM() LIMIT 1";
            P(cmd, "$d", difficulty);
            using var rd = cmd.ExecuteReader();
            return rd.Read() ? ReadBotReplay(rd) : null;
        }
    }

    private static BotReplayRow ReadBotReplay(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        ReplayId = r.GetInt64(1),
        Label = r.GetString(2),
        Difficulty = (byte)r.GetInt64(3),
        Donor = r.GetString(4),
        Enabled = r.GetInt64(5) != 0,
        CreatedUnixMs = r.GetInt64(6),
        TimeMs = r.GetInt64(7),
        FilePath = r.GetString(8),
    };

    // ---------- challenges ----------

    private const string ChallengeSelect = """
        SELECT c.id, c.from_id, c.to_id, c.replay_id, c.target_time_ms, c.state, c.created_unix_ms, c.result_time_ms,
               pf.username, pt.username
        FROM challenges c
        JOIN players pf ON pf.id = c.from_id
        JOIN players pt ON pt.id = c.to_id
        """;

    public long InsertChallenge(long fromId, long toId, long replayId, long targetTimeMs, byte state, long createdUnixMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO challenges(from_id, to_id, replay_id, target_time_ms, state, created_unix_ms, result_time_ms)
                VALUES($f, $t, $r, $tt, $s, $c, -1);
                SELECT last_insert_rowid();
                """;
            P(cmd, "$f", fromId); P(cmd, "$t", toId); P(cmd, "$r", replayId);
            P(cmd, "$tt", targetTimeMs); P(cmd, "$s", state); P(cmd, "$c", createdUnixMs);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    public ChallengeRow? GetChallenge(long id)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = ChallengeSelect + " WHERE c.id = $id";
            P(cmd, "$id", id);
            using var rd = cmd.ExecuteReader();
            return rd.Read() ? ReadChallenge(rd) : null;
        }
    }

    /// <summary>Challenges the player sent or received, newest first.</summary>
    public List<ChallengeRow> ListChallengesFor(long playerId, int limit = 200)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = ChallengeSelect + """
                 WHERE c.from_id = $p OR c.to_id = $p
                ORDER BY c.created_unix_ms DESC, c.id DESC
                LIMIT $n
                """;
            P(cmd, "$p", playerId); P(cmd, "$n", limit);
            return ReadChallenges(cmd);
        }
    }

    public List<ChallengeRow> ListPendingChallengesOlderThan(long cutoffUnixMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = ChallengeSelect + " WHERE c.state = 0 AND c.created_unix_ms < $cut";
            P(cmd, "$cut", cutoffUnixMs);
            return ReadChallenges(cmd);
        }
    }

    public void UpdateChallengeState(long id, byte state, long resultTimeMs)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = "UPDATE challenges SET state = $s, result_time_ms = $r WHERE id = $id";
            P(cmd, "$s", state); P(cmd, "$r", resultTimeMs); P(cmd, "$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    // ---------- audit ----------

    public long InsertAudit(long unixMs, string action, string target, string detail)
    {
        lock (_lock)
        {
            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO audit(unix_ms, action, target, detail)
                VALUES($t, $a, $tg, $d);
                SELECT last_insert_rowid();
                """;
            P(cmd, "$t", unixMs); P(cmd, "$a", action); P(cmd, "$tg", target); P(cmd, "$d", detail);
            return (long)cmd.ExecuteScalar()!;
        }
    }

    /// <summary>Audit trail, newest first.</summary>
    public (List<AuditRow> Rows, int Total) ListAudit(int offset, int count)
    {
        lock (_lock)
        {
            int total;
            using (var countCmd = _conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM audit";
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = """
                SELECT id, unix_ms, action, target, detail
                FROM audit
                ORDER BY unix_ms DESC, id DESC
                LIMIT $c OFFSET $o
                """;
            P(cmd, "$c", count); P(cmd, "$o", offset);
            var rows = new List<AuditRow>();
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                rows.Add(new AuditRow
                {
                    Id = r.GetInt64(0),
                    UnixMs = r.GetInt64(1),
                    Action = r.GetString(2),
                    Target = r.GetString(3),
                    Detail = r.GetString(4),
                });
            }
            return (rows, total);
        }
    }

    // ---------- leaderboards ----------

    public (List<PlayerRow> Rows, int Total) DuelLeaderboard(int offset, int count)
    {
        lock (_lock)
        {
            int total;
            using (var countCmd = _conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM players WHERE duels_played > 0";
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {PlayerCols} FROM players
                WHERE duels_played > 0
                ORDER BY elo DESC, wins DESC, username ASC
                LIMIT $c OFFSET $o
                """;
            P(cmd, "$c", count); P(cmd, "$o", offset);
            return (ReadPlayers(cmd), total);
        }
    }

    public (List<PlayerRow> Rows, int Total) SpeedrunLeaderboard(int offset, int count)
    {
        lock (_lock)
        {
            int total;
            using (var countCmd = _conn.CreateCommand())
            {
                countCmd.CommandText = "SELECT COUNT(*) FROM players WHERE best_speedrun_ms >= 0";
                total = Convert.ToInt32(countCmd.ExecuteScalar());
            }

            using var cmd = _conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT {PlayerCols} FROM players
                WHERE best_speedrun_ms >= 0
                ORDER BY best_speedrun_ms ASC, username ASC
                LIMIT $c OFFSET $o
                """;
            P(cmd, "$c", count); P(cmd, "$o", offset);
            return (ReadPlayers(cmd), total);
        }
    }

    // ---------- readers ----------

    private static List<PlayerRow> ReadPlayers(SqliteCommand cmd)
    {
        var rows = new List<PlayerRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            rows.Add(ReadPlayer(r));
        return rows;
    }

    private static PlayerRow ReadPlayer(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Username = r.GetString(1),
        DisplayName = r.GetString(2),
        PassHash = r.GetString(3),
        PassSalt = r.GetString(4),
        Elo = r.GetInt32(5),
        Wins = r.GetInt32(6),
        Losses = r.GetInt32(7),
        DuelsPlayed = r.GetInt32(8),
        BestSpeedrunMs = r.GetInt64(9),
        CreatedUnixMs = r.GetInt64(10),
        Banned = r.GetInt64(11) != 0,
        BanReason = r.GetString(12),
        BanUntilUnixMs = r.GetInt64(13),
        AvatarSeed = r.FieldCount > 14 && !r.IsDBNull(14) ? r.GetInt32(14) : 0,
        AvatarStyle = r.FieldCount > 15 && !r.IsDBNull(15) ? (byte)r.GetInt32(15) : (byte)0,
        HasCustomAvatar = r.FieldCount > 16 && !r.IsDBNull(16) && r.GetInt64(16) != 0,
        AvatarImageRevision = r.FieldCount > 17 && !r.IsDBNull(17) ? r.GetInt32(17) : 0,
    };

    private static List<ChallengeRow> ReadChallenges(SqliteCommand cmd)
    {
        var rows = new List<ChallengeRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
            rows.Add(ReadChallenge(r));
        return rows;
    }

    private static ChallengeRow ReadChallenge(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        FromId = r.GetInt64(1),
        ToId = r.GetInt64(2),
        ReplayId = r.GetInt64(3),
        TargetTimeMs = r.GetInt64(4),
        State = (byte)r.GetInt64(5),
        CreatedUnixMs = r.GetInt64(6),
        ResultTimeMs = r.GetInt64(7),
        FromName = r.GetString(8),
        ToName = r.GetString(9),
    };

    private static ReplayRow ReadReplay(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        PlayerId = r.GetInt64(1),
        Mode = (byte)r.GetInt64(2),
        ContextId = r.GetString(3),
        TimeMs = r.GetInt64(4),
        DurationMs = r.GetInt64(5),
        FilePath = r.GetString(6),
        CreatedUnixMs = r.GetInt64(7),
        Flagged = r.GetInt64(8) != 0,
        FlagReason = r.GetString(9),
        Username = r.GetString(10),
    };
}
