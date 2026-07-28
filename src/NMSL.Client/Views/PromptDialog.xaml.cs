using System.Windows;

namespace NMSL.Client.Views;

/// <summary>Minimal single-line text prompt (used for "send as challenge" usernames).</summary>
public partial class PromptDialog : Window
{
    public PromptDialog()
    {
        InitializeComponent();
        Loaded += (_, _) => InputBox.Focus();
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;

    /// <summary>Shows the prompt modally; returns the trimmed input, or null when cancelled or empty.</summary>
    public static string? Show(string title, string prompt)
    {
        var dialog = new PromptDialog
        {
            Title = title,
            Owner = Application.Current?.MainWindow,
        };
        dialog.PromptLabel.Text = prompt;
        if (dialog.ShowDialog() != true)
            return null;
        string text = dialog.InputBox.Text.Trim();
        return text.Length == 0 ? null : text;
    }
}
