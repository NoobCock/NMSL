using System.Windows;

namespace NMSL.Server;

/// <summary>Small modal dialog for the admin "set elo" action.</summary>
public partial class SetEloDialog : Window
{
    public int EloValue { get; private set; }

    public SetEloDialog(string username, int currentElo)
    {
        InitializeComponent();
        PromptText.Text = $"New elo for {username}:";
        EloBox.Text = currentElo.ToString();
        EloValue = currentElo;
        Loaded += (_, _) =>
        {
            EloBox.SelectAll();
            EloBox.Focus();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // The hub clamps to the elo floor (100); this only keeps input sane.
        if (int.TryParse(EloBox.Text.Trim(), out int value) && value is >= 0 and <= 10000)
        {
            EloValue = value;
            DialogResult = true;
        }
        else
        {
            ErrorText.Text = "Enter an integer between 0 and 10000.";
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
