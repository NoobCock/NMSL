using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using Microsoft.Win32;
using NMSL.Client.Common;
using NMSL.Client.Net;
using NMSL.Client.Services;
using NMSL.Shared;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;

namespace NMSL.Client.ViewModels;

/// <summary>A dismissable banner at the top of the main view (server notices, challenge toasts).</summary>
public sealed class NoticeBanner
{
    public string Text { get; set; } = "";
    public Brush Brush { get; set; } = Theme.Accent;
}

/// <summary>Logged-in shell: notice banners, profile header + the seven tabs.</summary>
public sealed class MainViewModel : ObservableObject, IDisposable
{
    private const int MaxBanners = 4;

    private readonly ServerConnection _conn;
    private readonly GameLauncher _launcher;
    private PlayerProfile _profile;
    private int _selectedTabIndex;
    private ImageSource? _avatarImage;
    private int _loadedAvatarRevision = -1;

    public MainViewModel(
        ServerConnection conn,
        ClientSettings settings,
        PlayerProfile profile,
        Action logout,
        bool skipInitialUpdateCheck = false)
    {
        _conn = conn;
        _profile = profile;

        _launcher = new GameLauncher(settings, profile.Username);
        Play = new PlayViewModel(conn, _launcher, profile.Banned);
        Rooms = new RoomsViewModel(conn, _launcher);
        Leaderboards = new LeaderboardsViewModel(conn, profile.Username);
        Challenges = new ChallengesViewModel(conn, _launcher, profile.Username);
        History = new HistoryViewModel(conn, _launcher);
        Replays = new ReplaysViewModel(conn, _launcher);
        Divisions = new DivisionsViewModel();
        Divisions.SetPlayerContext(profile.Elo, profile.Division, profile.Banned);
        Settings = new SettingsViewModel(settings);
        Settings.AttachConnection(conn);
        LogoutCommand = new RelayCommand(_ => logout());
        // Version sync normally runs in AppViewModel right after login. Settings can
        // still re-check manually; skip the automatic double-fetch when already synced.
        if (!skipInitialUpdateCheck && Settings.CheckUpdatesCommand.CanExecute(null))
            Settings.CheckUpdatesCommand.Execute(null);
        DismissBannerCommand = new RelayCommand(p =>
        {
            if (p is NoticeBanner banner)
                Banners.Remove(banner);
        });

        conn.ProfileUpdateReceived += OnProfileUpdate;
        conn.SetAvatarResponseReceived += OnSetAvatarResponse;
        conn.UploadAvatarResponseReceived += OnUploadAvatarResponse;
        conn.GetAvatarResponseReceived += OnGetAvatarResponse;
        conn.MatchFoundReceived += OnMatchFound;
        conn.ServerNoticeReceived += OnServerNotice;
        conn.ChallengeNotifyReceived += OnChallengeNotify;
        conn.ChallengeResultReceived += OnChallengeResult;

        RandomizeAvatarCommand = new RelayCommand(_ =>
        {
            int seed = Environment.TickCount ^ (_profile.Username?.GetHashCode() ?? 0);
            if (seed == 0) seed = 1;
            byte style = (byte)(((_profile.Avatar.Style + 1) % (AvatarSpec.MaxStyle + 1)));
            _conn.Send(new SetAvatarRequest { Seed = seed, Style = style });
        });
        CycleAvatarStyleCommand = new RelayCommand(_ =>
        {
            int seed = _profile.Avatar.Seed;
            if (seed == 0)
                seed = AvatarSpec.HashName(_profile.Username);
            byte style = (byte)((_profile.Avatar.Style + 1) % (AvatarSpec.MaxStyle + 1));
            _conn.Send(new SetAvatarRequest { Seed = seed, Style = style });
        });
        UploadAvatarCommand = new RelayCommand(_ => UploadAvatarFromFile());

        // initial data pulls
        Rooms.Refresh();
        Leaderboards.Refresh();
        Challenges.Refresh();
        History.Refresh();
        Replays.Refresh();
        RequestCustomAvatarIfNeeded();
    }

    public PlayViewModel Play { get; }
    public RoomsViewModel Rooms { get; }
    public LeaderboardsViewModel Leaderboards { get; }
    public ChallengesViewModel Challenges { get; }
    public HistoryViewModel History { get; }
    public ReplaysViewModel Replays { get; }
    public DivisionsViewModel Divisions { get; }
    public SettingsViewModel Settings { get; }
    public RelayCommand LogoutCommand { get; }
    public RelayCommand DismissBannerCommand { get; }
    public RelayCommand RandomizeAvatarCommand { get; }
    public RelayCommand CycleAvatarStyleCommand { get; }
    public RelayCommand UploadAvatarCommand { get; }

    public ObservableCollection<NoticeBanner> Banners { get; } = new();

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set => Set(ref _selectedTabIndex, value);
    }

    // ---- profile header ----

    public string HeaderDisplayName =>
        string.IsNullOrWhiteSpace(_profile.DisplayName) ? _profile.Username : _profile.DisplayName;

    public string HeaderUsername => "@" + _profile.Username;

    public string EloText => _profile.Elo.ToString();

    public string DivisionText => _profile.Division;

    public string RecordText => _profile.Wins + "W / " + _profile.Losses + "L";

    public string BestSpeedrunText => _profile.BestSpeedrunMs < 0 ? "no PB yet" : Fmt.Time(_profile.BestSpeedrunMs);

    public string AvatarLabel
    {
        get
        {
            var a = _profile.Avatar;
            if (a.HasCustomImage)
                return "Custom avatar · rev " + a.ImageRevision;
            int seed = a.EffectiveSeed(_profile.Username);
            return "AV #" + (seed & 0xFFFF).ToString("X4") + " · style " + a.Style;
        }
    }

    public Brush AvatarBrush
    {
        get
        {
            int h = _profile.Avatar.EffectiveSeed(_profile.Username);
            float hue = ((h >> 8) & 0xFF) / 255f;
            float sat = 0.55f;
            float val = 0.75f;
            Color c = Hsv(hue, sat, val);
            return new SolidColorBrush(c);
        }
    }

    /// <summary>Custom uploaded image when present; otherwise null (UI shows monogram brush).</summary>
    public ImageSource? AvatarImage
    {
        get => _avatarImage;
        private set => Set(ref _avatarImage, value);
    }

    public bool HasCustomAvatarImage => AvatarImage != null;

    private static Color Hsv(float h, float s, float v)
    {
        h = h - (float)Math.Floor(h);
        float i = (float)Math.Floor(h * 6f);
        float f = h * 6f - i;
        float p = v * (1f - s);
        float q = v * (1f - f * s);
        float t = v * (1f - (1f - f) * s);
        float r, g, b;
        switch ((int)i % 6)
        {
            case 0: r = v; g = t; b = p; break;
            case 1: r = q; g = v; b = p; break;
            case 2: r = p; g = v; b = t; break;
            case 3: r = p; g = q; b = v; break;
            case 4: r = t; g = p; b = v; break;
            default: r = v; g = p; b = q; break;
        }
        return Color.FromRgb((byte)(r * 255), (byte)(g * 255), (byte)(b * 255));
    }

    private void UploadAvatarFromFile()
    {
        var dlg = new OpenFileDialog
        {
            Title = "Choose avatar image",
            Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.bmp;*.gif|All files|*.*",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog() != true)
            return;
        byte[]? png = AvatarImageCodec.LoadAndEncode(dlg.FileName, out string err);
        if (png == null)
        {
            PushBanner("Avatar upload failed: " + err, Theme.Bad);
            return;
        }
        // Stage immediately so a launch before GetAvatar returns still has a PNG.
        AvatarDiskCache.SaveLocal(png);
        if (!_conn.Send(new UploadAvatarRequest { PngData = png }))
            PushBanner("Avatar upload failed: not connected.", Theme.Bad);
        else
            PushBanner("Uploading avatar…", Theme.Accent);
    }

    private void RequestCustomAvatarIfNeeded()
    {
        if (!_profile.Avatar.HasCustomImage)
            return;
        if (_loadedAvatarRevision == _profile.Avatar.ImageRevision && AvatarImage != null)
            return;
        _conn.Send(new GetAvatarRequest { PlayerId = _profile.Id });
    }

    private void OnProfileUpdate(ProfileUpdate m) => Ui(() => ApplyProfile(m.Profile));

    private void OnSetAvatarResponse(SetAvatarResponse m) => Ui(() =>
    {
        if (m.Ok && m.Profile != null)
            ApplyProfile(m.Profile);
        else if (!m.Ok)
            PushBanner("Avatar update failed: " + (m.Error ?? "error"), Theme.Bad);
    });

    private void OnUploadAvatarResponse(UploadAvatarResponse m) => Ui(() =>
    {
        if (m.Ok && m.Profile != null)
        {
            ApplyProfile(m.Profile);
            PushBanner("Avatar uploaded.", Theme.Good);
            // Profile has HasCustomImage but PNG arrives via GetAvatar below.
            RequestCustomAvatarIfNeeded();
        }
        else
            PushBanner("Avatar upload failed: " + (m.Error ?? "error"), Theme.Bad);
    });

    private void OnGetAvatarResponse(GetAvatarResponse m) => Ui(() =>
    {
        if (!m.Ok || m.PlayerId != _profile.Id)
            return;
        var img = AvatarImageCodec.ToImageSource(m.PngData);
        if (img == null)
            return;
        AvatarImage = img;
        _loadedAvatarRevision = m.ImageRevision;
        // Persist for in-game tablist (mod cannot call platform GetAvatar).
        AvatarDiskCache.SaveLocal(m.PngData);
        OnPropertyChanged(nameof(HasCustomAvatarImage));
        OnPropertyChanged(nameof(AvatarLabel));
    });

    private void ApplyProfile(PlayerProfile profile)
    {
        _profile = profile;
        Play.Restricted = profile.Banned;
        Divisions.SetPlayerContext(profile.Elo, profile.Division, profile.Banned);
        OnPropertyChanged(nameof(HeaderDisplayName));
        OnPropertyChanged(nameof(HeaderUsername));
        OnPropertyChanged(nameof(EloText));
        OnPropertyChanged(nameof(DivisionText));
        OnPropertyChanged(nameof(RecordText));
        OnPropertyChanged(nameof(BestSpeedrunText));
        OnPropertyChanged(nameof(AvatarLabel));
        OnPropertyChanged(nameof(AvatarBrush));
        if (!profile.Avatar.HasCustomImage)
        {
            AvatarImage = null;
            _loadedAvatarRevision = -1;
            AvatarDiskCache.SaveLocal(null);
            OnPropertyChanged(nameof(HasCustomAvatarImage));
        }
        else
            RequestCustomAvatarIfNeeded();
    }

    private void OnMatchFound(MatchFound _) => Ui(() => SelectedTabIndex = 0); // jump to the Play tab

    // ---- banners ----

    /// <summary>UI thread only. Newest at the bottom; oldest drops past <see cref="MaxBanners"/>.</summary>
    private void PushBanner(string text, Brush brush)
    {
        Banners.Add(new NoticeBanner { Text = text, Brush = brush });
        while (Banners.Count > MaxBanners)
            Banners.RemoveAt(0);
    }

    private void OnServerNotice(ServerNotice m) => Ui(() =>
    {
        Brush brush = m.Level switch
        {
            NoticeLevel.Alert => Theme.Bad,
            NoticeLevel.Warning => Theme.Warn,
            _ => Theme.Accent,
        };
        PushBanner("Server: " + m.Text, brush);
    });

    private void OnChallengeNotify(ChallengeNotify m) => Ui(() =>
    {
        var c = m.Challenge;
        bool incoming = string.Equals(c.ToUsername, _profile.Username, StringComparison.OrdinalIgnoreCase);
        string other = incoming ? c.FromUsername : c.ToUsername;
        string text;
        Brush brush;
        if (incoming)
        {
            text = c.State == ChallengeState.Pending
                ? "New challenge from " + other + " — beat " + Fmt.Time(c.TargetTimeMs) + "!"
                : "Challenge from " + other + ": " + ChallengesViewModel.StateLabel(c.State);
            brush = c.State == ChallengeState.Pending ? Theme.Accent : Theme.Muted;
        }
        else
        {
            switch (c.State)
            {
                case ChallengeState.Accepted:
                    text = other + " accepted your challenge — the race is on.";
                    brush = Theme.Accent;
                    break;
                case ChallengeState.Declined:
                    text = other + " declined your challenge.";
                    brush = Theme.Muted;
                    break;
                case ChallengeState.CompletedBeaten:
                    text = other + " BEAT your challenge time: " + Fmt.Time(c.ResultTimeMs)
                        + " vs your " + Fmt.Time(c.TargetTimeMs) + ".";
                    brush = Theme.Bad;
                    break;
                case ChallengeState.CompletedFailed:
                    text = other + " failed your challenge: " + Fmt.Time(c.ResultTimeMs)
                        + " vs your " + Fmt.Time(c.TargetTimeMs) + ".";
                    brush = Theme.Good;
                    break;
                case ChallengeState.Expired:
                    text = "Your challenge to " + other + " expired.";
                    brush = Theme.Muted;
                    break;
                default: // Pending again — an aborted run reverted it
                    text = "Challenge to " + other + " is pending again.";
                    brush = Theme.Warn;
                    break;
            }
        }
        PushBanner(text, brush);
    });

    private void OnChallengeResult(ChallengeResultMsg m) => Ui(() =>
    {
        PushBanner(
            "Challenge " + (m.Beaten ? "BEATEN" : "FAILED") + " vs " + Challenges.OpponentNameFor(m.ChallengeId)
            + ": you " + Fmt.Time(m.YourTimeMs) + " vs target " + Fmt.Time(m.TargetTimeMs),
            m.Beaten ? Theme.Good : Theme.Bad);
    });

    public void Dispose()
    {
        _conn.ProfileUpdateReceived -= OnProfileUpdate;
        _conn.SetAvatarResponseReceived -= OnSetAvatarResponse;
        _conn.UploadAvatarResponseReceived -= OnUploadAvatarResponse;
        _conn.GetAvatarResponseReceived -= OnGetAvatarResponse;
        _conn.MatchFoundReceived -= OnMatchFound;
        _conn.ServerNoticeReceived -= OnServerNotice;
        _conn.ChallengeNotifyReceived -= OnChallengeNotify;
        _conn.ChallengeResultReceived -= OnChallengeResult;
        // Logout / disconnect: drop leftover View/speedrun/duel session.ini so the
        // game is not stuck waiting for AnySessionFilePresent() to go false.
        _launcher.DeleteSessionFiles();
        Play.Dispose();
        Rooms.Dispose();
        Leaderboards.Dispose();
        Challenges.Dispose();
        History.Dispose();
        Replays.Dispose();
    }
}
