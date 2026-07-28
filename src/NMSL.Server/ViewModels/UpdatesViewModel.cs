using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;

namespace NMSL.Server;

public sealed class PackageCardViewModel : ObservableObject
{
    private string _title = "";
    private string _statusLabel = "Missing";
    private Brush _statusBrush = Brushes.Gray;
    private string _version = "—";
    private string _fullVersion = "—";
    private string _sizeText = "—";
    private string _shaText = "—";
    private string _releasedText = "—";
    private string _sourcePath = "—";
    private string _packagePath = "—";
    private bool _isReady;
    private bool _hasNearby;

    public string Title { get => _title; set => Set(ref _title, value); }
    public string StatusLabel { get => _statusLabel; set => Set(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; set => Set(ref _statusBrush, value); }
    public string Version { get => _version; set => Set(ref _version, value); }
    public string FullVersion { get => _fullVersion; set => Set(ref _fullVersion, value); }
    public string SizeText { get => _sizeText; set => Set(ref _sizeText, value); }
    public string ShaText { get => _shaText; set => Set(ref _shaText, value); }
    public string ReleasedText { get => _releasedText; set => Set(ref _releasedText, value); }
    public string SourcePath { get => _sourcePath; set => Set(ref _sourcePath, value); }
    public string PackagePath { get => _packagePath; set => Set(ref _packagePath, value); }
    public bool IsReady { get => _isReady; set => Set(ref _isReady, value); }
    public bool HasNearby { get => _hasNearby; set => Set(ref _hasNearby, value); }

    public UpdateComponent Component { get; init; }
}

/// <summary>Version packages: client self-update + mod inject.</summary>
public sealed class UpdatesViewModel : ObservableObject
{
    private static readonly Brush OkBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x4C, 0xAF, 0x50)));
    private static readonly Brush WarnBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xB3, 0x39)));
    private static readonly Brush DangerBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xD9, 0x53, 0x4F)));

    private static Brush Freeze(SolidColorBrush b)
    {
        if (b.CanFreeze) b.Freeze();
        return b;
    }

    private readonly NmslServer _server;
    private readonly Action<string> _log;
    private string _versionText = AppVersions.Client;
    private string _status = "";
    private string _dataDirLine = "";
    private bool _busy;

    public UpdatesViewModel(NmslServer server, Action<string> log)
    {
        _server = server;
        _log = log;

        ClientCard = new PackageCardViewModel { Component = UpdateComponent.Client, Title = "Client" };
        ModCard = new PackageCardViewModel { Component = UpdateComponent.Mod, Title = "Mod" };

        RefreshCommand = new RelayCommand(_ => Refresh(), _ => !Busy);
        BootstrapAllCommand = new RelayCommand(_ => BootstrapAll(), _ => !Busy);
        BootstrapClientCommand = new RelayCommand(_ => Bootstrap(UpdateComponent.Client), _ => !Busy);
        BootstrapModCommand = new RelayCommand(_ => Bootstrap(UpdateComponent.Mod), _ => !Busy);
        PublishClientCommand = new RelayCommand(_ => Publish(UpdateComponent.Client), _ => !Busy);
        PublishModCommand = new RelayCommand(_ => Publish(UpdateComponent.Mod), _ => !Busy);
        OpenDataFolderCommand = new RelayCommand(_ => OpenFolder(_server.Updates.Root));
        OpenClientSourceCommand = new RelayCommand(
            _ => OpenFolder(ClientCard.HasNearby ? ClientCard.SourcePath : null),
            _ => ClientCard.HasNearby);
        OpenModSourceCommand = new RelayCommand(
            _ => OpenFolder(ModCard.HasNearby ? ModCard.SourcePath : null),
            _ => ModCard.HasNearby);
        CopyClientVersionCommand = new RelayCommand(_ => CopyText(ClientCard.FullVersion));
        CopyModVersionCommand = new RelayCommand(_ => CopyText(ModCard.FullVersion));

        Refresh();
    }

    public PackageCardViewModel ClientCard { get; }
    public PackageCardViewModel ModCard { get; }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand BootstrapAllCommand { get; }
    public RelayCommand BootstrapClientCommand { get; }
    public RelayCommand BootstrapModCommand { get; }
    public RelayCommand PublishClientCommand { get; }
    public RelayCommand PublishModCommand { get; }
    public RelayCommand OpenDataFolderCommand { get; }
    public RelayCommand OpenClientSourceCommand { get; }
    public RelayCommand OpenModSourceCommand { get; }
    public RelayCommand CopyClientVersionCommand { get; }
    public RelayCommand CopyModVersionCommand { get; }

    public string VersionText
    {
        get => _versionText;
        set => Set(ref _versionText, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    public string DataDirLine
    {
        get => _dataDirLine;
        private set => Set(ref _dataDirLine, value);
    }

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!Set(ref _busy, value))
                return;
            RefreshCommand.RaiseCanExecuteChanged();
            BootstrapAllCommand.RaiseCanExecuteChanged();
            BootstrapClientCommand.RaiseCanExecuteChanged();
            BootstrapModCommand.RaiseCanExecuteChanged();
            PublishClientCommand.RaiseCanExecuteChanged();
            PublishModCommand.RaiseCanExecuteChanged();
        }
    }

    public void Refresh()
    {
        ApplySnapshot(ClientCard, _server.Updates.Snapshot(UpdateComponent.Client));
        ApplySnapshot(ModCard, _server.Updates.Snapshot(UpdateComponent.Mod));
        DataDirLine = _server.Config.DataDir;

        int ready = (ClientCard.IsReady ? 1 : 0) + (ModCard.IsReady ? 1 : 0);
        Status = ready == 2 ? "Ready." : (2 - ready) + " package(s) missing.";

        OpenClientSourceCommand.RaiseCanExecuteChanged();
        OpenModSourceCommand.RaiseCanExecuteChanged();
    }

    private void ApplySnapshot(PackageCardViewModel card, UpdateStore.PackageStatus snap)
    {
        card.IsReady = snap.IsReady;
        card.HasNearby = !string.IsNullOrEmpty(snap.NearbySourceDir);

        if (snap.IsReady && snap.Entry != null)
        {
            card.StatusLabel = "OK";
            card.StatusBrush = OkBrush;
            card.Version = string.IsNullOrEmpty(snap.DisplayVersion) ? snap.Entry.Version : snap.DisplayVersion;
            card.FullVersion = snap.Entry.Version;
            card.SizeText = FormatSize(snap.Entry.Size);
            card.ShaText = FormatSha(snap.Entry.Sha256);
            card.ReleasedText = FormatReleased(snap.Entry.ReleasedUnixMs);
            card.PackagePath = snap.PackagePath ?? "—";
        }
        else if (snap.Entry != null && !snap.PackageOnDisk)
        {
            card.StatusLabel = "Broken";
            card.StatusBrush = DangerBrush;
            card.Version = snap.DisplayVersion.Length > 0 ? snap.DisplayVersion : "—";
            card.FullVersion = snap.Entry.Version;
            card.SizeText = FormatSize(snap.Entry.Size);
            card.ShaText = FormatSha(snap.Entry.Sha256);
            card.ReleasedText = FormatReleased(snap.Entry.ReleasedUnixMs);
            card.PackagePath = (snap.PackagePath ?? "—") + " (missing)";
        }
        else
        {
            card.StatusLabel = "Missing";
            card.StatusBrush = DangerBrush;
            card.Version = "—";
            card.FullVersion = "—";
            card.SizeText = "—";
            card.ShaText = "—";
            card.ReleasedText = "—";
            card.PackagePath = "—";
            if (!snap.IsReady)
                card.StatusBrush = WarnBrush;
        }

        card.SourcePath = card.HasNearby
            ? snap.NearbySourceDir!
            : "—";
    }

    private void BootstrapAll()
    {
        Busy = true;
        try
        {
            var c = _server.Updates.Bootstrap(UpdateComponent.Client);
            var m = _server.Updates.Bootstrap(UpdateComponent.Mod);
            Status = "Client: " + c.Message + " | Mod: " + m.Message;
            _log("[updates] " + Status);
            if (!c.Ok || !m.Ok)
                MessageBox.Show(Status, "Versions", MessageBoxButton.OK, MessageBoxImage.Warning);
            Refresh();
        }
        finally { Busy = false; }
    }

    private void Bootstrap(UpdateComponent component)
    {
        Busy = true;
        try
        {
            var (ok, message) = _server.Updates.Bootstrap(component);
            Status = message;
            _log("[updates] bootstrap " + component + ": " + message);
            if (!ok)
                MessageBox.Show(message, "Versions", MessageBoxButton.OK, MessageBoxImage.Warning);
            Refresh();
        }
        finally { Busy = false; }
    }

    private void Publish(UpdateComponent component)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "Zip packages (*.zip)|*.zip|All files (*.*)|*.*",
            Title = "Publish " + component + " zip",
        };
        if (dlg.ShowDialog() != true)
            return;

        string version = VersionText.Trim();
        if (version.Length == 0)
        {
            Status = "Enter a version first.";
            return;
        }

        Busy = true;
        try
        {
            var (ok, error, entry) = _server.Updates.Publish(component, version, dlg.FileName);
            if (!ok || entry == null)
            {
                Status = "Publish failed: " + error;
                _log("[updates] " + Status);
                MessageBox.Show(Status, "Versions", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            Status = $"Published {component} v{entry.Version} ({FormatSize(entry.Size)}).";
            _log("[updates] " + Status);
            Refresh();
        }
        finally { Busy = false; }
    }

    private static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path == "—")
            return;
        try
        {
            string full = Path.GetFullPath(path);
            if (File.Exists(full))
                full = Path.GetDirectoryName(full) ?? full;
            if (!Directory.Exists(full))
            {
                MessageBox.Show("Not found:\n" + full, "Versions", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = "\"" + full + "\"",
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show(ex.Message, "Versions", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static void CopyText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text == "—")
            return;
        try { Clipboard.SetText(text); }
        catch { /* ignore */ }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1_000_000) return (bytes / 1_000_000.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        if (bytes >= 1000) return (bytes / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
        return bytes + " B";
    }

    private static string FormatSha(string sha)
        => string.IsNullOrEmpty(sha) ? "—" : (sha.Length > 16 ? sha[..16] + "…" : sha);

    private static string FormatReleased(long unixMs)
    {
        if (unixMs <= 0) return "—";
        try
        {
            return DateTimeOffset.FromUnixTimeMilliseconds(unixMs).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        catch { return "—"; }
    }
}
