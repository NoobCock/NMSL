using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace NMSL.Server;

public partial class MainWindow : Window
{
    private readonly MainViewModel? _vm;
    private bool _closeConfirmed;
    private bool _shuttingDown;
    private bool _scrollQueued;

    public MainWindow()
    {
        InitializeComponent();
        try
        {
            _vm = new MainViewModel(Dispatcher);
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Failed to initialize the server:\n\n" + ex,
                "NMSL Battlefield Server",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _closeConfirmed = true;
            Loaded += (_, _) => Close();
            return;
        }
        DataContext = _vm;
        _vm.LogLines.CollectionChanged += LogLines_CollectionChanged;
    }

    private void LogLines_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Coalesce auto-scroll: a disconnect can enqueue hundreds of log lines in
        // one burst. Scrolling on every Add re-enters layout during CollectionChanged
        // and desyncs the ListBox generator (server crash + error dialogs).
        if (e.Action != NotifyCollectionChangedAction.Add && e.Action != NotifyCollectionChangedAction.Reset)
            return;
        if (_scrollQueued)
            return;
        _scrollQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            _scrollQueued = false;
            try
            {
                if (LogList.Items.Count > 0)
                    LogList.ScrollIntoView(LogList.Items[LogList.Items.Count - 1]);
            }
            catch
            {
                // ignore layout races
            }
        });
    }

    private void PlayersRow_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Right-click selects the row so context-menu actions target it.
        if (sender is DataGridRow row)
            row.IsSelected = true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || _vm == null)
            return;
        // Graceful shutdown: stop the listener and dispose the db before really closing.
        e.Cancel = true;
        if (_shuttingDown)
            return;
        _shuttingDown = true;
        _ = ShutdownThenCloseAsync();
    }

    private async Task ShutdownThenCloseAsync()
    {
        await _vm!.ShutdownAsync();
        _closeConfirmed = true;
        Close();
    }
}
