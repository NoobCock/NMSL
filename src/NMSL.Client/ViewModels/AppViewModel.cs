using System;
using System.Threading.Tasks;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

/// <summary>
/// Root view-model: owns the settings, the live connection, and which screen
/// (login / version-sync / main) fills the window. Disconnects drop the user
/// back to login. On successful login, runs version sync (client self-update +
/// mod inject) before entering the main shell.
/// </summary>
public sealed class AppViewModel : ObservableObject
{
    /// <summary>Safety net so post-login sync cannot hang forever on a stalled socket.</summary>
    private static readonly TimeSpan SyncTimeout = TimeSpan.FromMinutes(5);

    private readonly ClientSettings _settings;
    private readonly bool _autoLoginAfterUpdate;
    private ServerConnection? _conn;
    private MainViewModel? _main;
    private UpdateClient? _syncUpdater;
    private bool _selfUpdateRestarting;
    private object _current;

    public AppViewModel()
    {
        _settings = ClientSettings.Load();
        string[] args = Environment.GetCommandLineArgs() ?? Array.Empty<string>();
        _autoLoginAfterUpdate = ClientSelfUpdate.HasAfterUpdateFlag(args);
        _current = CreateLogin(_autoLoginAfterUpdate
            ? "Updated to v" + ClientSelfUpdate.LocalVersion() + ". Signing in…"
            : null);

        if (_autoLoginAfterUpdate)
            _ = TryAutoLoginAfterUpdateAsync();
    }

    public object Current
    {
        get => _current;
        private set => Set(ref _current, value);
    }

    private LoginViewModel CreateLogin(string? message)
    {
        var login = new LoginViewModel(_settings, message);
        login.LoggedIn += OnLoggedIn;
        return login;
    }

    private async Task TryAutoLoginAfterUpdateAsync()
    {
        // Give the login view a tick to bind PasswordBox / prefill.
        await Task.Delay(250).ConfigureAwait(true);
        if (Current is not LoginViewModel login)
            return;
        if (!_settings.RememberPassword
            || string.IsNullOrEmpty(_settings.Username)
            || string.IsNullOrEmpty(_settings.RememberedPassword))
        {
            login.SetStatus("Update applied (v" + ClientSelfUpdate.LocalVersion()
                + "). Please sign in.");
            return;
        }
        login.Host = _settings.Host;
        login.PortText = _settings.Port.ToString();
        login.Username = _settings.Username;
        login.Password = _settings.RememberedPassword;
        login.RememberPassword = true;
        login.RememberUsername = true;
        login.NotifyViewReady();
        login.LoginCommand.Execute(null);
    }

    private void OnLoggedIn(ServerConnection conn, PlayerProfile profile)
    {
        _ = CompleteLoginAsync(conn, profile);
    }

    private async Task CompleteLoginAsync(ServerConnection conn, PlayerProfile profile)
    {
        _conn = conn;
        _selfUpdateRestarting = false;
        conn.Disconnected += OnDisconnected;

        var syncVm = new SyncPlaceholderViewModel(
            "Checking client version (v" + ClientSelfUpdate.LocalVersion() + ")…");
        Current = syncVm;

        // One-shot post-login sync only: dispose so handlers unsubscribe before Main/Settings
        // attach their long-lived UpdateClient on the same connection.
        // Overall timeout is a last-resort hang safety net; UpdateClient also idles out per-message.
        using var timeoutCts = new CancellationTokenSource(SyncTimeout);
        using var updater = new UpdateClient(conn);
        _syncUpdater = updater;
        updater.StatusChanged += s => Ui(() =>
        {
            if (Current is SyncPlaceholderViewModel vm)
                vm.Status = s;
        });

        UpdateSyncResult result = UpdateSyncResult.Failed;
        bool clientUpdateLaunched = false;
        try
        {
            result = await updater.CheckAndApplyAsync(
                    forceMod: !InjectPayload.IsReady(),
                    ct: timeoutCts.Token)
                .ConfigureAwait(true);
            clientUpdateLaunched = updater.ClientUpdateLaunched;
        }
        catch (Exception ex)
        {
            result = UpdateSyncResult.Failed;
            clientUpdateLaunched = false;
            if (Current is SyncPlaceholderViewModel)
                syncVm.Status = "Update check failed: " + ex.Message;
        }
        finally
        {
            if (clientUpdateLaunched || result == UpdateSyncResult.ClientUpdating)
                _selfUpdateRestarting = true;
            _syncUpdater = null;
        }

        // Disconnect during sync already disposed the updater, TearDown'd, and returned to login.
        if (_conn != conn || Current is not SyncPlaceholderViewModel)
            return;

        if (result == UpdateSyncResult.ClientUpdating || clientUpdateLaunched)
        {
            // Process is shutting down for external updater + relaunch.
            _selfUpdateRestarting = true;
            syncVm.Status = "Restarting with the new client…";
            return;
        }

        if (result == UpdateSyncResult.Failed)
        {
            // Soft-fail: allow entry if inject is already ready; otherwise bounce to login.
            if (!InjectPayload.IsReady())
            {
                TearDown();
                Current = CreateLogin(syncVm.Status);
                return;
            }
        }

        _main = new MainViewModel(conn, _settings, profile, Logout, skipInitialUpdateCheck: true);
        Current = _main;
    }

    private void OnDisconnected(string reason) => Ui(() =>
    {
        // External updater relaunch drops the socket; do not bounce to login mid-restart.
        if (_selfUpdateRestarting || _syncUpdater?.ClientUpdateLaunched == true)
            return;

        // Unstick post-login CheckAndApplyAsync (Dispose completes the TCS as Failed).
        var updater = _syncUpdater;
        _syncUpdater = null;
        try { updater?.Dispose(); } catch { /* ignore */ }

        TearDown();
        Current = CreateLogin("Disconnected: " + reason);
    });

    private void Logout()
    {
        _conn?.Send(new LogoutRequest());
        TearDown();
        Current = CreateLogin("Logged out.");
    }

    private void TearDown()
    {
        var conn = _conn;
        _conn = null;
        if (conn != null)
        {
            conn.Disconnected -= OnDisconnected;
            conn.Dispose();
        }
        _main?.Dispose();
        _main = null;
    }
}

/// <summary>Minimal stand-in while post-login version sync runs.</summary>
public sealed class SyncPlaceholderViewModel : ObservableObject
{
    private string _status;

    public SyncPlaceholderViewModel(string status) => _status = status ?? "";

    public string Title => "NMSL Battlefield";
    public string VersionLine => "Client v" + ClientSelfUpdate.LocalVersion();

    public string Status
    {
        get => _status;
        set => Set(ref _status, value);
    }
}
