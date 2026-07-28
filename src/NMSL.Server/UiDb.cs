using Microsoft.Data.Sqlite;

namespace NMSL.Server;

public sealed record UiPlayerRow(
    long Id, string Username, string DisplayName, int Elo,
    int Wins, int Losses, int DuelsPlayed, long BestSpeedrunMs, bool Banned,
    string BanReason, long BanUntilUnixMs);

public sealed record UiMatchRow(
    string Id, string Player1, string Player2, string? WinnerName, string Outcome,
    long StartedUnixMs, long EndedUnixMs, long P1TimeMs, long P2TimeMs,
    int P1EloDelta, int P2EloDelta);

/// <summary>
/// Read-only queries the management UI needs that NMSL.Server.Core.Db does not expose
/// (full player list, global recent-match history). Opens short-lived connections against
/// the same SQLite file the server core owns; safe alongside its writer thanks to WAL.
/// </summary>
public sealed class UiDb
{
    private readonly string _connectionString;

    public UiDb(string dbPath)
        => _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite, // must already exist; created by the server core
        }.ToString();

    public List<UiPlayerRow> AllPlayers()
    {
        var rows = new List<UiPlayerRow>();
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, username, display_name, elo, wins, losses, duels_played, best_speedrun_ms, banned,
                   ban_reason, ban_until_unix_ms
            FROM players
            ORDER BY elo DESC, username ASC
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new UiPlayerRow(
                r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt32(3),
                r.GetInt32(4), r.GetInt32(5), r.GetInt32(6), r.GetInt64(7),
                r.GetInt64(8) != 0, r.GetString(9), r.GetInt64(10)));
        }
        return rows;
    }

    public (List<UiMatchRow> Rows, int Total) RecentMatches(int offset, int count)
    {
        using var conn = new SqliteConnection(_connectionString);
        conn.Open();

        int total;
        using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = "SELECT COUNT(*) FROM matches";
            total = Convert.ToInt32(countCmd.ExecuteScalar());
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.id, pa.username, pb.username,
                   CASE WHEN m.winner_id = m.p1_id THEN pa.username
                        WHEN m.winner_id = m.p2_id THEN pb.username
                        ELSE NULL END,
                   m.outcome, m.started_unix_ms, m.ended_unix_ms,
                   m.p1_time_ms, m.p2_time_ms, m.p1_elo_delta, m.p2_elo_delta
            FROM matches m
            JOIN players pa ON pa.id = m.p1_id
            JOIN players pb ON pb.id = m.p2_id
            ORDER BY m.ended_unix_ms DESC
            LIMIT $c OFFSET $o
            """;
        cmd.Parameters.AddWithValue("$c", count);
        cmd.Parameters.AddWithValue("$o", offset);
        var rows = new List<UiMatchRow>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            rows.Add(new UiMatchRow(
                r.GetString(0), r.GetString(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetInt64(5), r.GetInt64(6),
                r.GetInt64(7), r.GetInt64(8), r.GetInt32(9), r.GetInt32(10)));
        }
        return (rows, total);
    }
}
