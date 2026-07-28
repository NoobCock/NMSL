using System.Windows;
using NMSL.Server.Core;

namespace NMSL.Server;

/// <summary>Add/edit dialog for one free-roam room (Settings tab).</summary>
public partial class RoomDialog : Window
{
    private static readonly byte[] Rates = { 20, 60, 120 };

    /// <summary>The confirmed room config, valid after ShowDialog() == true.</summary>
    public RoomConfig Result { get; private set; } = new();

    /// <summary>Add mode (defaults) or edit mode (existing room's values pre-filled).</summary>
    public RoomDialog(RoomConfig? existing = null)
    {
        InitializeComponent();
        var cfg = existing ?? new RoomConfig();
        Title = existing == null ? "Add Room" : "Edit Room";
        PromptText.Text = existing == null
            ? "New free-roam room — joinable as soon as it is applied."
            : "Editing this room kicks its current members (they get a notice and can rejoin).";
        NameBox.Text = cfg.Name;
        MaxPlayersBox.Text = cfg.MaxPlayers.ToString();
        int rateIndex = Array.IndexOf(Rates, cfg.PosRateHz);
        RateCombo.SelectedIndex = rateIndex >= 0 ? rateIndex : 0;
        CollisionCheck.IsChecked = cfg.CollisionEnabled;
        Loaded += (_, _) =>
        {
            NameBox.SelectAll();
            NameBox.Focus();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string name = NameBox.Text.Trim();
        if (name.Length is 0 or > 40)
        {
            ShowError("Enter a room name (1–40 characters).");
            return;
        }
        if (!int.TryParse(MaxPlayersBox.Text.Trim(), out int max) || max is < 1 or > 255)
        {
            ShowError("Max players must be an integer between 1 and 255.");
            return;
        }
        Result = new RoomConfig
        {
            Name = name,
            MaxPlayers = max,
            PosRateHz = Rates[Math.Max(0, RateCombo.SelectedIndex)],
            CollisionEnabled = CollisionCheck.IsChecked == true,
        };
        DialogResult = true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }
}
