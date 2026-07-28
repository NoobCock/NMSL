using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NMSL.Shared;
using NMSL.Shared.Protocol;

namespace NMSL.Server.Core;

/// <summary>
/// On-disk update packages under DataDir/updates/. The server hosts:
/// <list type="bullet">
/// <item>Mod zip — auto-bootstrapped from Server\Mod\ (inject payload).</item>
/// <item>Client zip — auto-bootstrapped from Server\Client\ or Binaries\Client
/// (full desktop app + updater); clients self-replace on version mismatch.</item>
/// </list>
/// </summary>
public sealed class UpdateStore
{
    public const int DefaultChunkSize = 256 * 1024;
    public const long MaxPackageBytes = 256L * 1024 * 1024;
    public const string ModDllName = "NMSL.Mod.dll";
    public const string SharedDllName = "NMSL.Shared.Game.dll";
    public const string ClientExeName = "NMSL.Client.exe";

    private readonly string _root;
    private readonly object _gate = new();
    private Manifest _manifest = new();

    public UpdateStore(string dataDir)
    {
        _root = Path.Combine(dataDir, "updates");
        Directory.CreateDirectory(_root);
        Load();
    }

    public string Root => _root;

    public UpdateOffer OfferFor(UpdateComponent component, string clientVersion)
    {
        lock (_gate)
        {
            var entry = component == UpdateComponent.Client ? _manifest.Client : _manifest.Mod;
            if (entry == null || string.IsNullOrEmpty(entry.Version) || !entry.Active)
            {
                return new UpdateOffer { Component = component, Available = false };
            }
            // Server is source of truth: offer whenever the local version string
            // does not match the published package (mod inject missing reports 0.0.0;
            // client mismatch triggers the external self-updater).
            bool available = !string.Equals(
                entry.Version, clientVersion ?? "", StringComparison.OrdinalIgnoreCase);
            return new UpdateOffer
            {
                Component = component,
                Available = available,
                Version = entry.Version,
                Size = entry.Size,
                Sha256 = entry.Sha256,
            };
        }
    }

    /// <summary>True when an active client package zip is published on disk.</summary>
    public bool HasActiveClient
    {
        get
        {
            lock (_gate)
            {
                var e = _manifest.Client;
                if (e == null || !e.Active || string.IsNullOrEmpty(e.Version))
                    return false;
                return File.Exists(PackagePath(UpdateComponent.Client, e.Version));
            }
        }
    }

    /// <summary>
    /// True when an active mod package is published and the zip is on disk.
    /// </summary>
    public bool HasActiveMod
    {
        get
        {
            lock (_gate)
            {
                var e = _manifest.Mod;
                if (e == null || !e.Active || string.IsNullOrEmpty(e.Version))
                    return false;
                return File.Exists(PackagePath(UpdateComponent.Mod, e.Version));
            }
        }
    }

    /// <summary>
    /// Auto-publish a mod package from a nearby <c>Mod\</c> folder (NMSL.Mod.dll +
    /// NMSL.Shared.Game.dll). Called at server start so operators only drop DLLs
    /// next to the server (or under Binaries\Mod) — no client-side mod copy.
    /// </summary>
    public (bool Ok, string Message) BootstrapModFromNearby(string? searchRoot = null)
    {
        try
        {
            string? modDir = FindNearbyModDir(searchRoot ?? AppContext.BaseDirectory);
            if (modDir == null)
            {
                if (HasActiveMod)
                    return (true, "No nearby Mod folder; using already-published package.");
                return (false, "No Mod folder found next to the server and no published mod package. "
                    + "Place NMSL.Mod.dll + NMSL.Shared.Game.dll under Server\\Mod\\ (or Binaries\\Mod), "
                    + "or publish a mod zip from the Updates tab.");
            }

            string modDll = Path.Combine(modDir, ModDllName);
            string sharedDll = Path.Combine(modDir, SharedDllName);
            string version = ReadModVersion(modDir);
            // Content-addressed version suffix so a rebuild with the same PluginVersion
            // still forces clients to re-download.
            string contentKey = ShortShaOfFiles(modDll, sharedDll);
            string publishVersion = version + "+" + contentKey;

            string tempZip = Path.Combine(Path.GetTempPath(), "nmsl-mod-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                if (File.Exists(tempZip))
                    File.Delete(tempZip);
                using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
                {
                    zip.CreateEntryFromFile(modDll, ModDllName, CompressionLevel.Optimal);
                    zip.CreateEntryFromFile(sharedDll, SharedDllName, CompressionLevel.Optimal);
                    string verPath = Path.Combine(modDir, "version.txt");
                    if (File.Exists(verPath))
                        zip.CreateEntryFromFile(verPath, "version.txt", CompressionLevel.Optimal);
                    else
                    {
                        var zipEntry = zip.CreateEntry("version.txt");
                        using var w = new StreamWriter(zipEntry.Open(), Encoding.UTF8);
                        w.Write(version);
                    }
                }

                // Skip re-publish if active package already matches this content.
                lock (_gate)
                {
                    if (_manifest.Mod != null
                        && string.Equals(_manifest.Mod.Version, publishVersion, StringComparison.OrdinalIgnoreCase)
                        && File.Exists(PackagePath(UpdateComponent.Mod, publishVersion)))
                    {
                        return (true, "Mod package already current: v" + publishVersion + " from " + modDir);
                    }
                }

                var (ok, error, published) = Publish(UpdateComponent.Mod, publishVersion, tempZip);
                if (!ok || published == null)
                    return (false, "Bootstrap publish failed: " + error);
                return (true, "Bootstrapped mod package v" + published.Version
                    + " (" + published.Size + " bytes) from " + modDir);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            return (false, "Bootstrap mod failed: " + ex.Message);
        }
    }

    /// <summary>
    /// Auto-publish a client package from a nearby <c>Client\</c> folder
    /// (NMSL.Client.exe + deps + NMSL.Updater). Operators drop the published
    /// client next to the server (Server\Client or Binaries\Client).
    /// </summary>
    public (bool Ok, string Message) BootstrapClientFromNearby(string? searchRoot = null)
    {
        try
        {
            string? clientDir = FindNearbyClientDir(searchRoot ?? AppContext.BaseDirectory);
            if (clientDir == null)
            {
                if (HasActiveClient)
                    return (true, "No nearby Client folder; using already-published package.");
                return (false, "No Client folder found next to the server and no published client package. "
                    + "Place a published NMSL.Client build under Server\\Client\\ (or Binaries\\Client), "
                    + "or publish a client zip from the Updates tab.");
            }

            string version = ReadVersionFile(clientDir, fallback: AppVersions.DefaultPackage);
            string contentKey = ShortShaOfDirectory(clientDir);
            string publishVersion = version + "+" + contentKey;

            lock (_gate)
            {
                if (_manifest.Client != null
                    && string.Equals(_manifest.Client.Version, publishVersion, StringComparison.OrdinalIgnoreCase)
                    && File.Exists(PackagePath(UpdateComponent.Client, publishVersion)))
                {
                    return (true, "Client package already current: v" + publishVersion + " from " + clientDir);
                }
            }

            string tempZip = Path.Combine(Path.GetTempPath(), "nmsl-client-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                if (File.Exists(tempZip))
                    File.Delete(tempZip);
                // Embed the full publish version (base+content) so after self-update
                // the client reports the same string OfferFor expects.
                ZipClientFolder(clientDir, tempZip, publishVersion);

                var (ok, error, published) = Publish(UpdateComponent.Client, publishVersion, tempZip);
                if (!ok || published == null)
                    return (false, "Bootstrap client publish failed: " + error);
                return (true, "Bootstrapped client package v" + published.Version
                    + " (" + published.Size + " bytes) from " + clientDir);
            }
            finally
            {
                try { if (File.Exists(tempZip)) File.Delete(tempZip); } catch { /* ignore */ }
            }
        }
        catch (Exception ex)
        {
            return (false, "Bootstrap client failed: " + ex.Message);
        }
    }

    private static void ZipClientFolder(string clientDir, string zipPath, string version)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (string file in Directory.EnumerateFiles(clientDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(clientDir, file);
            // Skip bulky/local junk if someone dropped it in the staging folder.
            // Skip version.txt: Create mode cannot Delete/replace entries, so we
            // stamp a single root version.txt with the publish version below.
            if (rel.Contains("pending-client-update", StringComparison.OrdinalIgnoreCase)
                || rel.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("pending-update.txt", StringComparison.OrdinalIgnoreCase)
                || rel.Equals("version.txt", StringComparison.OrdinalIgnoreCase))
                continue;
            // Normalize zip entry paths to forward slashes.
            string entryName = rel.Replace('\\', '/');
            zip.CreateEntryFromFile(file, entryName, CompressionLevel.Optimal);
        }

        // Always stamp version.txt with the publish version (content-stamped).
        var zipEntry = zip.CreateEntry("version.txt");
        using (var w = new StreamWriter(zipEntry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            w.Write(version);
    }

    private static string? FindNearbyModDir(string searchRoot)
        => FindNearbyFolder(searchRoot, "Mod", dir =>
            File.Exists(Path.Combine(dir, ModDllName))
            && File.Exists(Path.Combine(dir, SharedDllName)));

    private static string? FindNearbyClientDir(string searchRoot)
        => FindNearbyFolder(searchRoot, "Client", dir =>
            File.Exists(Path.Combine(dir, ClientExeName)));

    private static string? FindNearbyFolder(string searchRoot, string folderName, Func<string, bool> isValid)
    {
        var roots = new List<string>();
        try
        {
            roots.Add(Path.GetFullPath(searchRoot));
            var di = new DirectoryInfo(searchRoot);
            for (int i = 0; i < 6 && di != null; i++, di = di.Parent)
                roots.Add(di.FullName);
        }
        catch { /* ignore */ }

        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            foreach (string rel in new[]
                     {
                         Path.Combine(root, folderName),
                         Path.Combine(root, "Binaries", folderName),
                     })
            {
                try
                {
                    if (Directory.Exists(rel) && isValid(rel))
                        return Path.GetFullPath(rel);
                }
                catch { /* try next */ }
            }
        }
        return null;
    }

    private static string ReadModVersion(string modDir)
        => ReadVersionFile(modDir, fallback: "0.9.1");

    private static string ReadVersionFile(string dir, string fallback)
    {
        try
        {
            string p = Path.Combine(dir, "version.txt");
            if (File.Exists(p))
            {
                string v = File.ReadAllText(p).Trim();
                if (v.Length > 0)
                    return SanitizeVersion(v);
            }
        }
        catch { /* fall through */ }
        return SanitizeVersion(fallback);
    }

    private static string ShortShaOfDirectory(string dir)
    {
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(f =>
            {
                string name = Path.GetFileName(f);
                return !name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)
                       && !name.Equals("pending-update.txt", StringComparison.OrdinalIgnoreCase)
                       && f.IndexOf("pending-client-update", StringComparison.OrdinalIgnoreCase) < 0;
            })
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return ShortShaOfFiles(files);
    }

    private static string SanitizeVersion(string v)
    {
        // Strip content-hash suffix if already present; strip path-illegal chars.
        int plus = v.IndexOf('+');
        if (plus > 0)
            v = v.Substring(0, plus);
        v = v.Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            v = v.Substring(1);
        foreach (char c in Path.GetInvalidFileNameChars())
            v = v.Replace(c, '_');
        return string.IsNullOrEmpty(v) ? "0.0.0" : v;
    }

    private static string ShortShaOfFiles(params string[] paths)
    {
        using var sha = SHA256.Create();
        foreach (string path in paths)
        {
            using var fs = File.OpenRead(path);
            byte[] buf = new byte[81920];
            int n;
            while ((n = fs.Read(buf, 0, buf.Length)) > 0)
                sha.TransformBlock(buf, 0, n, null, 0);
        }
        sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
        return Convert.ToHexString(sha.Hash!).ToLowerInvariant().Substring(0, 8);
    }

    public (bool Ok, string Error, ManifestEntry? Entry, string? Path) ResolvePackage(UpdateComponent component, string version)
    {
        lock (_gate)
        {
            var entry = component == UpdateComponent.Client ? _manifest.Client : _manifest.Mod;
            if (entry == null || !string.Equals(entry.Version, version, StringComparison.OrdinalIgnoreCase))
                return (false, "no_such_version", null, null);
            string path = PackagePath(component, entry.Version);
            if (!File.Exists(path))
                return (false, "file_missing", null, null);
            return (true, "", entry, path);
        }
    }

    /// <summary>Publish a zip as the active package for a component.</summary>
    public (bool Ok, string Error, ManifestEntry? Entry) Publish(UpdateComponent component, string version, string sourceZipPath)
    {
        version = (version ?? "").Trim();
        if (version.Length == 0 || version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return (false, "invalid_version", null);
        if (!File.Exists(sourceZipPath))
            return (false, "source_missing", null);

        var info = new FileInfo(sourceZipPath);
        if (info.Length <= 0 || info.Length > MaxPackageBytes)
            return (false, "bad_size", null);

        string dir = Path.Combine(_root, component.ToString().ToLowerInvariant(), version);
        Directory.CreateDirectory(dir);
        string dest = Path.Combine(dir, "package.zip");
        File.Copy(sourceZipPath, dest, overwrite: true);
        string sha = Sha256File(dest);
        var entry = new ManifestEntry
        {
            Version = version,
            Size = info.Length,
            Sha256 = sha,
            Active = true,
            ReleasedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

        lock (_gate)
        {
            if (component == UpdateComponent.Client)
                _manifest.Client = entry;
            else
                _manifest.Mod = entry;
            Save_NoLock();
        }
        return (true, "", entry);
    }

    public IReadOnlyList<ManifestEntryView> ListActive()
    {
        lock (_gate)
        {
            var list = new List<ManifestEntryView>();
            if (_manifest.Client != null)
                list.Add(new ManifestEntryView(UpdateComponent.Client, _manifest.Client));
            if (_manifest.Mod != null)
                list.Add(new ManifestEntryView(UpdateComponent.Mod, _manifest.Mod));
            return list;
        }
    }

    /// <summary>
    /// Rich status for the server Version Management UI: published package + nearby
    /// bootstrap folder + on-disk zip path.
    /// </summary>
    public PackageStatus Snapshot(UpdateComponent component, string? searchRoot = null)
    {
        string root = searchRoot ?? AppContext.BaseDirectory;
        string? nearby = component == UpdateComponent.Client
            ? FindNearbyClientDir(root)
            : FindNearbyModDir(root);

        string nearbyVersion = "";
        if (nearby != null)
        {
            nearbyVersion = component == UpdateComponent.Client
                ? ReadVersionFile(nearby, fallback: AppVersions.DefaultPackage)
                : ReadModVersion(nearby);
        }

        ManifestEntry? entry;
        lock (_gate)
        {
            entry = component == UpdateComponent.Client ? _manifest.Client : _manifest.Mod;
            if (entry != null)
            {
                // Clone so callers can use outside the lock.
                entry = new ManifestEntry
                {
                    Version = entry.Version,
                    Size = entry.Size,
                    Sha256 = entry.Sha256,
                    Active = entry.Active,
                    ReleasedUnixMs = entry.ReleasedUnixMs,
                };
            }
        }

        string? zipPath = null;
        bool zipExists = false;
        if (entry != null && !string.IsNullOrEmpty(entry.Version))
        {
            zipPath = PackagePath(component, entry.Version);
            zipExists = File.Exists(zipPath);
        }

        return new PackageStatus
        {
            Component = component,
            Entry = entry,
            PackagePath = zipPath,
            PackageOnDisk = zipExists,
            NearbySourceDir = nearby,
            NearbyVersion = nearbyVersion,
        };
    }

    /// <summary>Force re-bootstrap from nearby folders (ignores "already current" early-out only when content changed).</summary>
    public (bool Ok, string Message) Bootstrap(UpdateComponent component, string? searchRoot = null)
    {
        return component == UpdateComponent.Client
            ? BootstrapClientFromNearby(searchRoot)
            : BootstrapModFromNearby(searchRoot);
    }

    public sealed class PackageStatus
    {
        public UpdateComponent Component { get; init; }
        public ManifestEntry? Entry { get; init; }
        public string? PackagePath { get; init; }
        public bool PackageOnDisk { get; init; }
        public string? NearbySourceDir { get; init; }
        public string NearbyVersion { get; init; } = "";

        public bool IsReady => Entry != null && Entry.Active && PackageOnDisk
            && !string.IsNullOrEmpty(Entry.Version);

        public string DisplayVersion
        {
            get
            {
                string v = Entry?.Version ?? "";
                int plus = v.IndexOf('+');
                return plus > 0 ? v.Substring(0, plus) : v;
            }
        }
    }

    public byte[] ReadChunk(string packagePath, long offset, int chunkSize)
    {
        using var fs = new FileStream(packagePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (offset < 0 || offset > fs.Length)
            return Array.Empty<byte>();
        fs.Seek(offset, SeekOrigin.Begin);
        int toRead = (int)Math.Min(chunkSize, fs.Length - offset);
        if (toRead <= 0)
            return Array.Empty<byte>();
        byte[] buf = new byte[toRead];
        int n = fs.Read(buf, 0, toRead);
        if (n < toRead)
            Array.Resize(ref buf, n);
        return buf;
    }

    private string PackagePath(UpdateComponent component, string version)
        => Path.Combine(_root, component.ToString().ToLowerInvariant(), version, "package.zip");

    private string ManifestPath => Path.Combine(_root, "manifest.json");

    private void Load()
    {
        try
        {
            if (!File.Exists(ManifestPath))
                return;
            string json = File.ReadAllText(ManifestPath, Encoding.UTF8);
            var m = JsonSerializer.Deserialize<Manifest>(json);
            if (m != null)
                _manifest = m;
        }
        catch
        {
            _manifest = new Manifest();
        }
    }

    private void Save_NoLock()
    {
        var opts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(ManifestPath, JsonSerializer.Serialize(_manifest, opts), Encoding.UTF8);
    }

    public static string Sha256File(string path)
    {
        using var fs = File.OpenRead(path);
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Semver-ish: returns true when remote is strictly greater than local.</summary>
    public static bool IsNewer(string remote, string local)
    {
        if (string.IsNullOrWhiteSpace(remote))
            return false;
        if (string.IsNullOrWhiteSpace(local))
            return true;
        if (string.Equals(remote, local, StringComparison.OrdinalIgnoreCase))
            return false;
        if (Version.TryParse(Normalize(remote), out var rv) && Version.TryParse(Normalize(local), out var lv))
            return rv > lv;
        return string.Compare(remote, local, StringComparison.OrdinalIgnoreCase) > 0;
    }

    private static string Normalize(string v)
    {
        // Allow "0.9.0" style; strip leading 'v'
        v = v.Trim();
        if (v.StartsWith("v", StringComparison.OrdinalIgnoreCase))
            v = v.Substring(1);
        return v;
    }

    public sealed class Manifest
    {
        public ManifestEntry? Client { get; set; }
        public ManifestEntry? Mod { get; set; }
    }

    public sealed class ManifestEntry
    {
        public string Version { get; set; } = "";
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";
        public bool Active { get; set; } = true;
        public long ReleasedUnixMs { get; set; }
    }

    public sealed record ManifestEntryView(UpdateComponent Component, ManifestEntry Entry);
}
