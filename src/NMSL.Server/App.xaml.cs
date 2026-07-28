using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using NMSL.Server.Core;

namespace NMSL.Server;

public partial class App : Application
{
    private static ServerFileLog? _bootstrapLog;
    private static DateTime _lastUiErrorDialogUtc = DateTime.MinValue;
    private static int _suppressedUiErrors;

    /// <summary>Minimum gap between error MessageBoxes so a disconnect flood cannot brick the UI.</summary>
    private static readonly TimeSpan UiErrorDialogCooldown = TimeSpan.FromSeconds(30);

    protected override void OnStartup(StartupEventArgs e)
    {
        // Capture fatal crashes before MainWindow exists, into {exeDir}/data/logs.
        string logDir = Path.Combine(AppContext.BaseDirectory, "data", "logs");
        try
        {
            _bootstrapLog = new ServerFileLog(logDir);
            _bootstrapLog.Write("[app] process starting");
        }
        catch
        {
            _bootstrapLog = null;
        }

        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_suppressedUiErrors > 0)
                _bootstrapLog?.Write($"[app] suppressed {_suppressedUiErrors} UI error dialog(s) this run");
            _bootstrapLog?.Write("[app] process exiting code=" + e.ApplicationExitCode);
            // Only dispose if we still own the bootstrap log (not the live server's).
            // MainViewModel.AttachServerLog transfers ownership to NmslServer.Dispose.
        }
        catch
        {
            // ignore
        }
        base.OnExit(e);
    }

    /// <summary>
    /// Host attaches the live server log. Does NOT dispose the previous instance
    /// when it is the same object the server still owns (avoids use-after-dispose
    /// during shutdown flurries of hub log events).
    /// </summary>
    internal static void AttachServerLog(ServerFileLog fileLog)
    {
        _bootstrapLog = fileLog;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Always mark handled first so WPF does not tear down the process.
        e.Handled = true;

        WriteCrash("DispatcherUnhandledException", e.Exception);

        // Expected noise after a game crash/disconnect (log ListBox re-entrancy,
        // disposed objects, etc.): log only — never spam MessageBox.
        if (IsBenignUiException(e.Exception))
        {
            _suppressedUiErrors++;
            return;
        }

        // Rate-limit any remaining dialogs so a storm of UI faults cannot hang the server.
        var now = DateTime.UtcNow;
        if (now - _lastUiErrorDialogUtc < UiErrorDialogCooldown)
        {
            _suppressedUiErrors++;
            return;
        }
        _lastUiErrorDialogUtc = now;

        try
        {
            string extra = _suppressedUiErrors > 0
                ? $"\n\n({_suppressedUiErrors} similar error(s) were logged without a dialog.)"
                : "";
            _suppressedUiErrors = 0;
            MessageBox.Show(
                "The server hit an unexpected UI error and will continue running.\n\n"
                + e.Exception.GetType().Name + ": " + e.Exception.Message
                + "\n\nDetails were written to:\n"
                + (_bootstrapLog?.TodayPath ?? "(log unavailable)")
                + extra,
                "NMSL Battlefield Server",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch
        {
            // ignore UI failures during crash handling
        }
    }

    /// <summary>
    /// Faults that commonly fire when clients disconnect mid-match or the log
    /// pane is flooded — keep the server up, no modal dialog.
    /// </summary>
    private static bool IsBenignUiException(Exception ex)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException)
        {
            string msg = cur.Message ?? "";
            string type = cur.GetType().FullName ?? cur.GetType().Name;
            if (type.Contains("InvalidOperationException", StringComparison.Ordinal)
                && (msg.Contains("CollectionChanged", StringComparison.OrdinalIgnoreCase)
                    || msg.Contains("Items collection", StringComparison.OrdinalIgnoreCase)
                    || msg.Contains("generator", StringComparison.OrdinalIgnoreCase)
                    || msg.Contains("Collection was modified", StringComparison.OrdinalIgnoreCase)
                    || msg.Contains("different threads", StringComparison.OrdinalIgnoreCase)))
                return true;
            if (cur is ObjectDisposedException or IOException or SocketException)
                return true;
            if (msg.Contains("LogList", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            WriteCrash("AppDomain.UnhandledException (IsTerminating=" + e.IsTerminating + ")", ex);
        else
            _bootstrapLog?.Write("[crash] AppDomain.UnhandledException: " + e.ExceptionObject);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        WriteCrash("TaskScheduler.UnobservedTaskException", e.Exception);
        e.SetObserved();
    }

    private static void WriteCrash(string source, Exception ex)
    {
        try
        {
            if (_bootstrapLog != null)
            {
                _bootstrapLog.WriteException("[crash] " + source, ex);
                return;
            }
            string fallback = Path.Combine(AppContext.BaseDirectory, "crash-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log");
            File.WriteAllText(fallback, source + "\n" + ex, Encoding.UTF8);
        }
        catch
        {
            // nowhere left to write
        }
    }
}
