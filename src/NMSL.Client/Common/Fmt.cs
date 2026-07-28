using System;
using System.Globalization;

namespace NMSL.Client.Common;

/// <summary>Display formatting helpers shared by the view-models.</summary>
public static class Fmt
{
    /// <summary>
    /// Climb finish clock: mm:ss.fff (h:mm:ss.fff past an hour).
    /// Em dash for absent (&lt; 0) times. Uses total minutes under one hour so a
    /// 65‑minute value never displays as 05:00 via <see cref="TimeSpan.Minutes"/>.
    /// </summary>
    public static string Time(long ms)
    {
        if (ms < 0)
            return "—";
        var t = TimeSpan.FromMilliseconds(ms);
        if (t.TotalHours >= 1.0)
            return string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}.{3:000}",
                (int)t.TotalHours, t.Minutes, t.Seconds, t.Milliseconds);
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}.{2:000}",
            (int)t.TotalMinutes, t.Seconds, t.Milliseconds);
    }

    /// <summary>mm:ss coarse clock for the live queue timer.</summary>
    public static string Clock(long ms)
    {
        if (ms < 0) ms = 0;
        var t = TimeSpan.FromMilliseconds(ms);
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}", (int)t.TotalMinutes, t.Seconds);
    }

    public static string When(long unixMs)
    {
        if (unixMs <= 0)
            return "—";
        return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime()
            .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    public static string Signed(int value)
        => value > 0 ? "+" + value.ToString(CultureInfo.InvariantCulture) : value.ToString(CultureInfo.InvariantCulture);
}
