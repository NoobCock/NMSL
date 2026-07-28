using System.Windows;

namespace NMSL.Server;

/// <summary>
/// Generic one-line text prompt used by the admin actions (rename, password reset).
/// The validator returns an error message to display, or null to accept.
/// </summary>
public partial class TextPromptDialog : Window
{
    private readonly Func<string, string?> _validate;

    /// <summary>The accepted (trimmed) input, valid after ShowDialog() == true.</summary>
    public string Value { get; private set; } = "";

    public TextPromptDialog(string title, string prompt, string initial, Func<string, string?> validate)
    {
        InitializeComponent();
        Title = title;
        PromptText.Text = prompt;
        ValueBox.Text = initial;
        _validate = validate;
        Loaded += (_, _) =>
        {
            ValueBox.SelectAll();
            ValueBox.Focus();
        };
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        string value = ValueBox.Text.Trim();
        string? error = _validate(value);
        if (error != null)
        {
            ErrorText.Text = error;
            ErrorText.Visibility = Visibility.Visible;
            return;
        }
        Value = value;
        DialogResult = true;
    }
}
