using System;
using System.Globalization;
using System.Threading.Tasks;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

/// <summary>Login / register screen. On success hands the live connection to the app shell.</summary>
public sealed class LoginViewModel : ObservableObject
{
    private readonly ClientSettings _settings;
    private ServerConnection? _conn;
    private int _parsedPort;

    private string _host;
    private string _portText;
    private string _username;
    private string _displayName = "";
    private bool _rememberUsername;
    private bool _rememberPassword;
    private bool _isRegisterMode;
    private string _status;
    private bool _busy;

    public event Action<ServerConnection, PlayerProfile>? LoggedIn;
    /// <summary>Raised when the VM wants the PasswordBox prefilled (PasswordBox is not bindable).</summary>
    public event Action<string>? PrefillPassword;

    public LoginViewModel(ClientSettings settings, string? statusMessage = null)
    {
        _settings = settings;
        _host = settings.Host;
        _portText = settings.Port.ToString(CultureInfo.InvariantCulture);
        _rememberPassword = settings.RememberPassword;
        _rememberUsername = settings.RememberUsername || settings.RememberPassword;
        _username = _rememberUsername ? settings.Username : "";
        _status = statusMessage ?? "";
        LoginCommand = new RelayCommand(_ => _ = AttemptAsync(register: false), _ => !Busy);
        RegisterCommand = new RelayCommand(_ => OnRegisterClick(), _ => !Busy);

        if (_rememberPassword && !string.IsNullOrEmpty(settings.RememberedPassword))
            Password = settings.RememberedPassword;
    }

    /// <summary>Call after the view is loaded so the PasswordBox can be filled.</summary>
    public void NotifyViewReady()
    {
        if (_rememberPassword && !string.IsNullOrEmpty(Password))
            PrefillPassword?.Invoke(Password);
    }

    public RelayCommand LoginCommand { get; }
    public RelayCommand RegisterCommand { get; }

    public string Host { get => _host; set => Set(ref _host, value); }
    public string PortText { get => _portText; set => Set(ref _portText, value); }
    public string Username { get => _username; set => Set(ref _username, value); }
    public string DisplayName { get => _displayName; set => Set(ref _displayName, value); }

    public bool RememberUsername
    {
        get => _rememberUsername;
        set
        {
            if (!Set(ref _rememberUsername, value))
                return;
            if (!value && RememberPassword)
                RememberPassword = false;
        }
    }

    public bool RememberPassword
    {
        get => _rememberPassword;
        set
        {
            if (!Set(ref _rememberPassword, value))
                return;
            if (value)
                RememberUsername = true;
        }
    }

    public bool IsRegisterMode { get => _isRegisterMode; private set => Set(ref _isRegisterMode, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }

    /// <summary>Allow the shell to push status (e.g. after a self-update relaunch).</summary>
    public void SetStatus(string message) => Status = message ?? "";

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!Set(ref _busy, value))
                return;
            OnPropertyChanged(nameof(NotBusy));
            LoginCommand.RaiseCanExecuteChanged();
            RegisterCommand.RaiseCanExecuteChanged();
        }
    }

    public bool NotBusy => !_busy;

    /// <summary>Pushed from the view's PasswordBox (PasswordBox does not support binding).</summary>
    public string Password { get; set; } = "";

    private void OnRegisterClick()
    {
        if (!IsRegisterMode)
        {
            IsRegisterMode = true;
            Status = "Pick a display name, then hit REGISTER again.";
            return;
        }
        _ = AttemptAsync(register: true);
    }

    private async Task AttemptAsync(bool register)
    {
        if (Busy)
            return;

        string host = Host.Trim();
        if (host.Length == 0) { Status = "Server host is required."; return; }
        if (!int.TryParse(PortText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _parsedPort)
            || _parsedPort <= 0 || _parsedPort > 65535)
        {
            Status = "Port must be 1–65535.";
            return;
        }
        string username = Username.Trim();
        if (username.Length == 0) { Status = "Username is required."; return; }
        if (Password.Length == 0) { Status = "Password is required."; return; }

        Busy = true;
        try
        {
            if (_conn == null || !_conn.IsConnected)
            {
                DropConnection();
                Status = "Connecting to " + host + ":" + _parsedPort + "…";
                var conn = new ServerConnection();
                conn.LoginResultReceived += OnLoginResult;
                conn.ErrorReceived += OnServerError;
                conn.Disconnected += OnDisconnected;
                try
                {
                    await conn.ConnectAsync(host, _parsedPort);
                }
                catch (Exception ex)
                {
                    conn.LoginResultReceived -= OnLoginResult;
                    conn.ErrorReceived -= OnServerError;
                    conn.Disconnected -= OnDisconnected;
                    conn.Dispose();
                    Status = "Could not connect: " + ex.Message;
                    Busy = false;
                    return;
                }
                _conn = conn;
            }

            Status = register ? "Registering…" : "Logging in…";
            string hash = PasswordHash.Sha256Hex(Password);
            IMessage request = register
                ? new RegisterRequest
                {
                    Username = username,
                    DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? username : DisplayName.Trim(),
                    PasswordHash = hash,
                }
                : new LoginRequest { Username = username, PasswordHash = hash };

            if (!_conn.Send(request))
            {
                Busy = false;
            }
        }
        catch (Exception ex)
        {
            Status = "Error: " + ex.Message;
            Busy = false;
        }
    }

    private void OnLoginResult(LoginResult m) => Ui(() =>
    {
        Busy = false;
        if (!m.Ok || m.Profile == null)
        {
            Status = string.IsNullOrEmpty(m.Error) ? "Login failed." : m.Error;
            return;
        }

        var conn = _conn;
        if (conn == null)
            return;

        _settings.Host = Host.Trim();
        _settings.Port = _parsedPort;
        _settings.RememberUsername = RememberUsername || RememberPassword;
        _settings.RememberPassword = RememberPassword;
        _settings.Username = _settings.RememberUsername ? m.Profile.Username : "";
        _settings.RememberedPassword = RememberPassword ? Password : "";
        _settings.Save();

        conn.LoginResultReceived -= OnLoginResult;
        conn.ErrorReceived -= OnServerError;
        conn.Disconnected -= OnDisconnected;
        _conn = null;
        Status = "";
        LoggedIn?.Invoke(conn, m.Profile);
    });

    private void OnServerError(ErrorMsg m) => Ui(() =>
    {
        Busy = false;
        Status = string.IsNullOrEmpty(m.Code) ? m.Message : m.Code + ": " + m.Message;
    });

    private void OnDisconnected(string reason) => Ui(() =>
    {
        Busy = false;
        Status = reason;
        DropConnection();
    });

    private void DropConnection()
    {
        var conn = _conn;
        _conn = null;
        if (conn == null)
            return;
        conn.LoginResultReceived -= OnLoginResult;
        conn.ErrorReceived -= OnServerError;
        conn.Disconnected -= OnDisconnected;
        conn.Dispose();
    }
}
