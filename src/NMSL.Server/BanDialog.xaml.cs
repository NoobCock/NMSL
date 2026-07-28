using System.Windows;

namespace NMSL.Server;

/// <summary>Admin ban dialog: optional reason plus a duration preset (default permanent).</summary>
public partial class BanDialog : Window
{
    private static readonly (string Label, long Ms)[] Durations =
    {
        ("Permanent", 0),
        ("1 hour", 3_600_000L),
        ("1 day", 24 * 3_600_000L),
        ("7 days", 7 * 24 * 3_600_000L),
        ("30 days", 30L * 24 * 3_600_000L),
    };

    public string ReasonValue { get; private set; } = "";

    /// <summary>0 = permanent.</summary>
    public long DurationMsValue { get; private set; }

    public BanDialog(string username)
    {
        InitializeComponent();
        PromptText.Text = $"Ban {username}? Live sessions are kicked immediately. "
            + "Timed bans lift automatically at the first login after expiry.";
        foreach (var (label, _) in Durations)
            DurationCombo.Items.Add(label);
        DurationCombo.SelectedIndex = 0;
        Loaded += (_, _) => ReasonBox.Focus();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        ReasonValue = ReasonBox.Text.Trim();
        DurationMsValue = Durations[Math.Max(0, DurationCombo.SelectedIndex)].Ms;
        DialogResult = true;
    }
}
