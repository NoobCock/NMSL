namespace NMSL.Server;

/// <summary>Display formatting helpers for the management UI.</summary>
public static class Fmt
{
    /// <summary>Local wall-clock time of a unix-ms timestamp; em dash when unset.</summary>
    public static string LocalTime(long unixMs)
        => unixMs <= 0
            ? "—"
            : DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    /// <summary>Climb finish time (m:ss.fff, h:mm:ss.fff over an hour); em dash for -1 "none".</summary>
    public static string RunTime(long ms)
    {
        if (ms < 0)
            return "—";
        var ts = TimeSpan.FromMilliseconds(ms);
        // Use total minutes under 1h so values ≥ 60m never display as "m:ss" with TimeSpan.Minutes (0–59).
        if (ts.TotalHours >= 1)
            return ts.ToString(@"h\:mm\:ss\.fff");
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "{0}:{1:00}.{2:000}", (int)ts.TotalMinutes, ts.Seconds, ts.Milliseconds);
    }

    /// <summary>Coarse elapsed span: "37s", "5m 12s", "1h 03m".</summary>
    public static string Span(long ms)
    {
        if (ms < 0)
            ms = 0;
        var ts = TimeSpan.FromMilliseconds(ms);
        if (ts.TotalMinutes < 1)
            return $"{ts.Seconds}s";
        if (ts.TotalHours < 1)
            return $"{ts.Minutes}m {ts.Seconds:00}s";
        return $"{(int)ts.TotalHours}h {ts.Minutes:00}m";
    }

    /// <summary>Signed elo delta: "+12", "-8", "+0".</summary>
    public static string Delta(int d) => d > 0 ? "+" + d : d.ToString();
}
