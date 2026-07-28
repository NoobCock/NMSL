using System.Windows;
using NMSL.Shared;

namespace NMSL.Server;

/// <summary>
/// Small modal dialog for the bot library: label/donor/difficulty when importing
/// donated replay files, label/difficulty when editing an existing entry.
/// </summary>
public partial class BotDetailsDialog : Window
{
    /// <summary>Trimmed label; empty means "default per file".</summary>
    public string LabelValue { get; private set; } = "";

    /// <summary>Trimmed donor name (import mode only).</summary>
    public string DonorValue { get; private set; } = "";

    /// <summary>Null = auto-derive from the replay's finish time (import mode only).</summary>
    public BotDifficulty? DifficultyValue { get; private set; }

    private readonly bool _importMode;

    /// <summary>Import mode: label + donor + difficulty (with "Auto" default).</summary>
    public BotDetailsDialog(int fileCount)
    {
        InitializeComponent();
        _importMode = true;
        Title = "Import Bot Replays";
        PromptText.Text = fileCount == 1
            ? "Importing 1 replay file into the bot library. Leave the label blank to use the file name."
            : $"Importing {fileCount} replay files into the bot library. Leave the label blank to use each file name.";
        DifficultyCombo.Items.Add("Auto (from finish time)");
        AddTierItems();
        DifficultyCombo.SelectedIndex = 0;
        Loaded += (_, _) => LabelBox.Focus();
    }

    /// <summary>Edit mode: label + difficulty of an existing entry.</summary>
    public BotDetailsDialog(string label, BotDifficulty difficulty)
    {
        InitializeComponent();
        _importMode = false;
        Title = "Edit Bot Replay";
        PromptText.Text = "Edit the library entry's label and difficulty tier.";
        DonorHeader.Visibility = Visibility.Collapsed;
        DonorBox.Visibility = Visibility.Collapsed;
        LabelBox.Text = label;
        AddTierItems();
        DifficultyCombo.SelectedIndex = (int)difficulty;
        Loaded += (_, _) =>
        {
            LabelBox.SelectAll();
            LabelBox.Focus();
        };
    }

    private void AddTierItems()
    {
        foreach (BotDifficulty tier in Enum.GetValues<BotDifficulty>())
            DifficultyCombo.Items.Add(tier.ToString());
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        LabelValue = LabelBox.Text.Trim();
        DonorValue = DonorBox.Text.Trim();
        int index = DifficultyCombo.SelectedIndex;
        if (_importMode)
            DifficultyValue = index <= 0 ? null : (BotDifficulty)(index - 1);
        else
            DifficultyValue = (BotDifficulty)Math.Max(0, index);
        DialogResult = true;
    }
}
