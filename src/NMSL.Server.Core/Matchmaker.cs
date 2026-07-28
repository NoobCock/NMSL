namespace NMSL.Server.Core;

public sealed record QueueEntry(long PlayerId, string Username, int Elo, long QueuedAtUnixMs);

/// <summary>
/// Duel queue. Pairing runs on the hub tick: two players may be paired once their
/// elo difference fits inside a window that widens with wait time
/// (100 + 50 per full 10 seconds of the longer wait); the closest-elo compatible
/// partner is preferred, oldest entries served first.
/// </summary>
public sealed class Matchmaker
{
    private readonly List<QueueEntry> _entries = new();

    public int Count => _entries.Count;

    public IReadOnlyList<QueueEntry> Entries => _entries;

    public static int WindowFor(int waitSec) => 100 + 50 * (Math.Max(0, waitSec) / 10);

    public bool Contains(long playerId) => _entries.Any(e => e.PlayerId == playerId);

    public QueueEntry? Get(long playerId) => _entries.FirstOrDefault(e => e.PlayerId == playerId);

    /// <summary>1-based position by queue age, or 0 when not queued.</summary>
    public int PositionOf(long playerId)
    {
        var ordered = _entries.OrderBy(e => e.QueuedAtUnixMs).ToList();
        int idx = ordered.FindIndex(e => e.PlayerId == playerId);
        return idx < 0 ? 0 : idx + 1;
    }

    public bool Add(QueueEntry entry)
    {
        if (Contains(entry.PlayerId))
            return false;
        _entries.Add(entry);
        return true;
    }

    public bool Remove(long playerId) => _entries.RemoveAll(e => e.PlayerId == playerId) > 0;

    /// <summary>Finds all pairs matchable right now and removes them from the queue.</summary>
    public List<(QueueEntry A, QueueEntry B)> FindPairs(long nowMs)
    {
        var pairs = new List<(QueueEntry, QueueEntry)>();
        var pool = _entries.OrderBy(e => e.QueuedAtUnixMs).ToList();
        while (pool.Count >= 2)
        {
            var a = pool[0];
            pool.RemoveAt(0);
            QueueEntry? best = null;
            int bestDiff = int.MaxValue;
            foreach (var b in pool)
            {
                int diff = Math.Abs(a.Elo - b.Elo);
                // The longer of the two waits drives the window.
                long oldestQueuedAt = Math.Min(a.QueuedAtUnixMs, b.QueuedAtUnixMs);
                int waitSec = (int)Math.Max(0, (nowMs - oldestQueuedAt) / 1000);
                if (diff <= WindowFor(waitSec) && diff < bestDiff)
                {
                    best = b;
                    bestDiff = diff;
                }
            }
            if (best != null)
            {
                pool.Remove(best);
                pairs.Add((a, best));
            }
        }
        foreach (var (a, b) in pairs)
        {
            Remove(a.PlayerId);
            Remove(b.PlayerId);
        }
        return pairs;
    }
}
