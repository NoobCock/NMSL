using System.Globalization;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared;
using NMSL.Shared.Session;

namespace NMSL.Client.ViewModels;

/// <summary>Settings tab: server endpoint, connectivity test, game folder, and auto mod deploy.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly ClientSettings _settings;
    private string _host;
    private string _portText;
    private string _gamePath;
    private string _status = "";
    private bool _testing;
    private bool _deploying;

    public SettingsViewModel(ClientSettings settings)
    {
        _settings = settings;
        _host = settings.Host;
        _portText = settings.Port.ToString(CultureInfo.InvariantCulture);
        _gamePath = settings.GamePath;
        SaveCommand = new RelayCommand(_ => SaveSettings());
        TestCommand = new RelayCommand(_ => _ = TestAsync(), _ => !_testing);
        DeployModCommand = new RelayCommand(_ => _ = DeployModAsync(), _ => !_deploying);
        CheckUpdatesCommand = new RelayCommand(_ => _ = CheckUpdatesAsync(), _ => _conn != null && !_checkingUpdates);
    }

    /// <summary>Optional live connection (set after login) for in-band updates.</summary>
    private ServerConnection? _conn;
    private UpdateClient? _updater;
    private bool _checkingUpdates;

    public void AttachConnection(ServerConnection conn)
    {
        _conn = conn;
        _updater = new UpdateClient(conn);
        _updater.StatusChanged += s => Status = s;
        CheckUpdatesCommand.RaiseCanExecuteChanged();
    }

    public RelayCommand SaveCommand { get; }
    public RelayCommand TestCommand { get; }
    public RelayCommand DeployModCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }

    public string Host { get => _host; set => Set(ref _host, value); }
    public string PortText { get => _portText; set => Set(ref _portText, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    public string GamePath
    {
        get => _gamePath;
        set
        {
            if (!Set(ref _gamePath, value))
                return;
            ModDeployer.InvalidateReadyCache();
            OnPropertyChanged(nameof(GamePathHint));
            OnPropertyChanged(nameof(GamePathHintBrush));
            OnPropertyChanged(nameof(GameInfo));
        }
    }

    private string GamePathTrimmed => GamePath.Trim();

    private bool GameFolderOk => ModDeployer.LooksLikeGameFolder(GamePathTrimmed);
    private bool ModReady => ModDeployer.IsFullyInstalled(GamePathTrimmed);

    public string GamePathHint
    {
        get
        {
            if (!GameFolderOk)
                return "Not a Getting Over It install (need GettingOverIt.exe).";
            if (ModReady)
                return "Ready — mod v" + InjectPayload.LocalVersion() + ".";
            return "Log in to download the mod from the server.";
        }
    }

    public Brush GamePathHintBrush => ModReady ? Theme.Good : (GameFolderOk ? Theme.Warn : Theme.Bad);

    public string GameInfo => "";

    private bool TryParseEndpoint(out string host, out int port)
    {
        host = Host.Trim();
        port = 0;
        if (host.Length == 0)
        {
            Status = "Host is required.";
            return false;
        }
        if (!int.TryParse(PortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out port)
            || port <= 0 || port > 65535)
        {
            Status = "Port must be 1–65535.";
            return false;
        }
        return true;
    }

    private void SaveSettings()
    {
        if (!TryParseEndpoint(out var host, out var port))
            return;
        _settings.Host = host;
        _settings.Port = port;
        _settings.GamePath = GamePathTrimmed;
        _settings.Save();
        ModDeployer.InvalidateReadyCache();

        if (GameFolderOk)
        {
            Status = "Saved. Preparing inject payload…";
            _ = DeployModAsync(fromSave: true);
        }
        else
        {
            Status = "Saved. Host/port apply at the next login; fix the game folder path to enable inject.";
            RefreshPathHints();
        }
    }

    private async Task DeployModAsync(bool fromSave = false)
    {
        if (_deploying)
            return;
        _deploying = true;
        DeployModCommand.RaiseCanExecuteChanged();

        // Never leave a wait cursor stuck: always clear in finally on the UI thread.
        var dispatcher = Application.Current?.Dispatcher;
        try
        {
            if (dispatcher != null)
                Mouse.OverrideCursor = Cursors.AppStarting;

            _settings.GamePath = GamePathTrimmed;
            _settings.Save();
            ModDeployer.InvalidateReadyCache();

            // Prefer server-delivered package (force re-fetch when user clicks the button).
            if (_updater != null)
            {
                if (!fromSave)
                    Status = "Fetching mod package from server…";
                var sync = await _updater.CheckAndApplyAsync(forceMod: !fromSave || !InjectPayload.IsReady())
                    .ConfigureAwait(true);
                if (sync == UpdateSyncResult.ClientUpdating)
                    return; // process exiting for self-update
                if (sync == UpdateSyncResult.Failed && !InjectPayload.IsReady())
                {
                    Status = fromSave
                        ? "Saved. Mod not ready — log in / check updates so the server can send the package."
                        : Status;
                    RefreshPathHints();
                    return;
                }
            }
            else if (!InjectPayload.IsReady())
            {
                Status = fromSave
                    ? "Saved. Log in to download the mod from the server before launching."
                    : "Not logged in — log in first so the server can send the mod package.";
                RefreshPathHints();
                return;
            }

            string path = _settings.GamePath;
            var result = await ModDeployer.EnsureInstalledAsync(path).ConfigureAwait(true);

            Status = fromSave
                ? (result.Ok ? "Saved. " + result.Message : "Saved host/path, but prepare failed: " + result.Message)
                : result.Message;
            RefreshPathHints();
        }
        catch (Exception ex)
        {
            Status = "Deploy failed: " + ex.Message;
            RefreshPathHints();
        }
        finally
        {
            // Clear any override — this was the main "cursor appearance hangs" bug
            // when deploy completed under a busy cursor or a blocked UI thread.
            if (dispatcher != null)
            {
                if (dispatcher.CheckAccess())
                    Mouse.OverrideCursor = null;
                else
                    dispatcher.Invoke(() => Mouse.OverrideCursor = null);
            }
            _deploying = false;
            DeployModCommand.RaiseCanExecuteChanged();
        }
    }

    private void RefreshPathHints()
    {
        OnPropertyChanged(nameof(GamePathHint));
        OnPropertyChanged(nameof(GamePathHintBrush));
        OnPropertyChanged(nameof(GameInfo));
    }

    private async Task CheckUpdatesAsync()
    {
        if (_updater == null || _checkingUpdates)
            return;
        _checkingUpdates = true;
        CheckUpdatesCommand.RaiseCanExecuteChanged();
        try
        {
            // Client mismatch → external updater; mod → inject folder.
            var result = await _updater.CheckAndApplyAsync(forceMod: !InjectPayload.IsReady())
                .ConfigureAwait(true);
            if (result == UpdateSyncResult.ClientUpdating)
                return; // process exiting
            RefreshPathHints();
            if (result == UpdateSyncResult.Failed && string.IsNullOrEmpty(Status))
                Status = "Update check failed.";
        }
        catch (Exception ex)
        {
            Status = "Update check failed: " + ex.Message;
        }
        finally
        {
            _checkingUpdates = false;
            CheckUpdatesCommand.RaiseCanExecuteChanged();
        }
    }

    private async Task TestAsync()
    {
        if (_testing || !TryParseEndpoint(out var host, out var port))
            return;

        _testing = true;
        TestCommand.RaiseCanExecuteChanged();
        Status = "Testing " + host + ":" + port + "…";
        try
        {
            using var tcp = new TcpClient();
            Task connect = tcp.ConnectAsync(host, port);
            Task finished = await Task.WhenAny(connect, Task.Delay(4000)).ConfigureAwait(true);
            if (finished != connect)
            {
                _ = connect.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                Status = "Timed out — no server answered at " + host + ":" + port + ".";
            }
            else
            {
                await connect.ConfigureAwait(true);
                Status = "Server reachable at " + host + ":" + port + ".";
            }
        }
        catch (Exception ex)
        {
            Status = "Unreachable: " + ex.Message;
        }
        finally
        {
            _testing = false;
            TestCommand.RaiseCanExecuteChanged();
        }
    }
}
