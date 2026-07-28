using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;

namespace NMSL.Server;

/// <summary>Admin dialog to set or clear a player's personal-best climb time.</summary>
public partial class SetBestSpeedrunDialog : Window
{
    /// <summary>Milliseconds; negative means clear PB.</summary>
    public long BestMs { get; private set; }

    public SetBestSpeedrunDialog(string username, long currentBestMs)
    {
        InitializeComponent();
        BestMs = currentBestMs;
        PromptText.Text = $"Personal best for {username}:";
        TimeBox.Text = currentBestMs < 0 ? "" : Fmt.RunTime(currentBestMs);
        Loaded += (_, _) =>
        {
            TimeBox.SelectAll();
            TimeBox.Focus();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string raw = (TimeBox.Text ?? "").Trim();
        if (raw.Length == 0
            || raw.Equals("clear", StringComparison.OrdinalIgnoreCase)
            || raw.Equals("none", StringComparison.OrdinalIgnoreCase)
            || raw == "-" || raw == "—")
        {
            BestMs = -1;
            DialogResult = true;
            return;
        }

        if (TryParse(raw, out long ms) && ms >= 0 && ms <= 24L * 60 * 60 * 1000)
        {
            BestMs = ms;
            DialogResult = true;
            return;
        }

        ErrorText.Text = "Enter m:ss.fff, h:mm:ss.fff, raw ms, or leave empty to clear.";
        ErrorText.Visibility = Visibility.Visible;
    }

    private static bool TryParse(string raw, out long ms)
    {
        ms = 0;
        // Raw integer milliseconds
        if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long rawMs))
        {
            ms = rawMs;
            return true;
        }

        // h:mm:ss.fff or m:ss.fff or m:ss
        var m = Regex.Match(raw,
            @"^(?:(\d+):)?(\d{1,2}):(\d{2})(?:[.,](\d{1,3}))?$",
            RegexOptions.CultureInvariant);
        if (!m.Success)
            return false;

        int hours = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        int minutes = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
        int seconds = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
        int millis = 0;
        if (m.Groups[4].Success)
        {
            string frac = m.Groups[4].Value.PadRight(3, '0');
            millis = int.Parse(frac.Substring(0, 3), CultureInfo.InvariantCulture);
        }
        if (minutes is < 0 or > 59 || seconds is < 0 or > 59 || millis is < 0 or > 999)
            return false;
        // When only two parts, first is minutes (hours group empty).
        if (!m.Groups[1].Success)
        {
            // Pattern with optional hours: (?:(\d+):)?(\d{1,2}):(\d{2})
            // For "4:32.100" groups are hours empty, minutes=4, seconds=32
            hours = 0;
        }
        ms = ((hours * 60L + minutes) * 60L + seconds) * 1000L + millis;
        return true;
    }
}
