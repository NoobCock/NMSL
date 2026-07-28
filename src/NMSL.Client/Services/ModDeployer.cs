using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;

namespace NMSL.Client.Services;

/// <summary>
/// Pure-inject readiness helpers for the Getting Over It install.
/// NMSL DLLs are <b>not</b> stored next to the client and are <b>not</b> copied into
/// BepInEx\plugins — the server sends the mod package; the client stages it under
/// %APPDATA%\NMSLBattlefield\Inject and mono-injects on platform launch.
/// </summary>
public static class ModDeployer
{
    /// <summary>Pinned BepInEx 5.4.x win-x64 pack (Unity Mono / Doorstop 3).</summary>
    public const string BepInExVersion = "5.4.23.2";

    public const string BepInExZipName = "BepInEx_win_x64_" + BepInExVersion + ".zip";

    public const string BepInExDownloadUrl =
        "https://github.com/BepInEx/BepInEx/releases/download/v" + BepInExVersion + "/" + BepInExZipName;

    public const string PluginFolderName = "NMSLBattlefield";
    public const string ModDllName = "NMSL.Mod.dll";
    /// <summary>Game-only shared surface (no login/queue protocol types).</summary>
    public const string SharedDllName = "NMSL.Shared.Game.dll";

    private static readonly string[] PluginDllNames = { ModDllName, SharedDllName };

    private static readonly string[] GameExeNames =
    {
        "GettingOverIt.exe",
        "Getting Over It.exe",
    };

    private static readonly object Gate = new();
    private static string? _cachedReadyPath;
    private static bool _cachedReady;

    public sealed class Result
    {
        public bool Ok { get; init; }
        public string Message { get; init; } = "";
        public bool InstalledBepInEx { get; init; }
        public bool UpdatedMod { get; init; }
        public bool HashRepaired { get; init; }
        public string PluginDir { get; init; } = "";
    }

    /// <summary>True when <paramref name="gamePath"/> looks like a Getting Over It install.</summary>
    public static bool LooksLikeGameFolder(string? gamePath)
    {
        if (string.IsNullOrWhiteSpace(gamePath))
            return false;
        try
        {
            string root = gamePath.Trim();
            if (!Directory.Exists(root))
                return false;
            if (GameExeNames.Any(n => File.Exists(Path.Combine(root, n))))
                return true;
            return File.Exists(Path.Combine(root, "UnityPlayer.dll"))
                   && Directory.Exists(Path.Combine(root, "GettingOverIt_Data"));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Pure-inject readiness: valid game folder + inject payload staged under AppData.
    /// Does NOT require BepInEx plugins in the game directory.
    /// </summary>
    public static bool IsFullyInstalled(string? gamePath)
    {
        if (!LooksLikeGameFolder(gamePath))
            return false;
        string root;
        try { root = Path.GetFullPath(gamePath!.Trim()); }
        catch { return false; }

        lock (Gate)
        {
            if (_cachedReadyPath != null
                && string.Equals(_cachedReadyPath, root, StringComparison.OrdinalIgnoreCase))
                return _cachedReady;
        }

        // Stage payload if missing; never write into game plugins.
        bool ready = InjectPayload.IsReady() || InjectPayload.EnsureStaged(root).Ok;
        lock (Gate)
        {
            _cachedReadyPath = root;
            _cachedReady = ready;
        }
        return ready;
    }

    public static void InvalidateReadyCache()
    {
        lock (Gate)
        {
            _cachedReadyPath = null;
            _cachedReady = false;
        }
    }

    public static bool IsBepInExPresent(string gamePath)
    {
        try
        {
            string root = gamePath.Trim();
            return File.Exists(Path.Combine(root, "winhttp.dll"))
                   && File.Exists(Path.Combine(root, "doorstop_config.ini"))
                   && File.Exists(Path.Combine(root, "BepInEx", "core", "BepInEx.Preloader.dll"));
        }
        catch
        {
            return false;
        }
    }

    public static bool IsPluginPresent(string gamePath)
    {
        try
        {
            string dir = PluginDir(gamePath);
            return PluginDllNames.All(n => File.Exists(Path.Combine(dir, n)));
        }
        catch
        {
            return false;
        }
    }

    public static string PluginDir(string gamePath)
        => Path.Combine(gamePath.Trim(), "BepInEx", "plugins", PluginFolderName);

    /// <summary>Background-friendly entry point (preferred from UI / launch paths).</summary>
    public static Task<Result> EnsureInstalledAsync(string? gamePath, CancellationToken ct = default)
        => Task.Run(() => EnsureInstalled(gamePath), ct);

    /// <summary>
    /// Pure inject: finalize AppData inject payload (must already have been received
    /// from the server) and strip any legacy NMSL DLLs from game BepInEx\plugins.
    /// Does NOT install BepInEx into the game and does NOT look for Client\Mod.
    /// </summary>
    public static Result EnsureInstalled(string? gamePath)
    {
        InvalidateReadyCache();

        if (!LooksLikeGameFolder(gamePath))
        {
            return new Result
            {
                Ok = false,
                Message = "Game folder is not a Getting Over It install "
                    + "(expected GettingOverIt.exe or UnityPlayer.dll + GettingOverIt_Data).",
            };
        }

        string root = Path.GetFullPath(gamePath!.Trim());
        try
        {
            var stage = InjectPayload.EnsureStaged(root);
            if (!stage.Ok)
            {
                return new Result
                {
                    Ok = false,
                    Message = stage.Message,
                };
            }

            // Doorstop must stay ON so BepInEx and third-party mods keep working.
            try { DoorstopControl.SetEnabled(root, true); }
            catch { /* non-fatal */ }

            lock (Gate)
            {
                _cachedReadyPath = root;
                _cachedReady = true;
            }

            return new Result
            {
                Ok = true,
                InstalledBepInEx = false,
                UpdatedMod = true,
                HashRepaired = false,
                PluginDir = stage.InjectDir,
                Message = "Pure inject ready (v" + InjectPayload.LocalVersion() + "). Payload: "
                    + stage.InjectDir
                    + " — received from server; not under BepInEx\\plugins; "
                    + "Doorstop/BepInEx left enabled for your other mods.",
            };
        }
        catch (Exception ex)
        {
            InvalidateReadyCache();
            return new Result
            {
                Ok = false,
                Message = "Inject payload stage failed: " + ex.Message,
            };
        }
    }

    private static string BuildOkMessage(bool installedLoader, bool updatedMod, bool repaired, string root)
    {
        var sb = new StringBuilder();
        if (installedLoader)
            sb.Append("Installed BepInEx " + BepInExVersion + ". ");
        else
            sb.Append("BepInEx present. ");
        if (repaired)
            sb.Append("Restored plugin DLLs (hash mismatch / tamper). ");
        else if (updatedMod)
            sb.Append("Installed / refreshed NMSL plugin (SHA-256 verified). ");
        else
            sb.Append("NMSL plugin SHA-256 verified OK. ");
        sb.Append("Doorstop default OFF (Steam = vanilla; platform enables inject per launch). ");
        sb.Append("Target: ").Append(PluginDir(root));
        return sb.ToString().Trim();
    }

    // ---------- BepInEx pack ----------

    private static string ResolveBepInExPackDir()
    {
        string baseDir = AppContext.BaseDirectory;
        string nextToClient = Path.Combine(baseDir, "BepInExPack");
        if (IsValidPackDir(nextToClient))
            return nextToClient;

        string sibling = Path.GetFullPath(Path.Combine(baseDir, "..", "BepInExPack"));
        if (IsValidPackDir(sibling))
            return sibling;

        string zipBeside = Path.Combine(baseDir, BepInExZipName);
        if (!File.Exists(zipBeside))
            zipBeside = Path.Combine(baseDir, "BepInEx_win_x64.zip");

        string cacheRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NMSLBattlefield", "Client", "cache");
        string extractDir = Path.Combine(cacheRoot, "BepInExPack-" + BepInExVersion);
        if (IsValidPackDir(extractDir))
            return extractDir;

        string zipPath = File.Exists(zipBeside)
            ? zipBeside
            : DownloadBepInExZip(Path.Combine(cacheRoot, BepInExZipName));

        ExtractPackZip(zipPath, extractDir);
        if (!IsValidPackDir(extractDir))
            throw new InvalidOperationException(
                "Downloaded/extracted BepInEx pack is missing doorstop or BepInEx.Preloader.dll.");
        return extractDir;
    }

    private static bool IsValidPackDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir))
                return false;
            if (File.Exists(Path.Combine(dir, "BepInEx", "core", "BepInEx.Preloader.dll")))
                return true;
            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                if (File.Exists(Path.Combine(sub, "BepInEx", "core", "BepInEx.Preloader.dll")))
                    return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string NormalizePackRoot(string packDir)
    {
        if (File.Exists(Path.Combine(packDir, "BepInEx", "core", "BepInEx.Preloader.dll")))
            return packDir;
        foreach (var sub in Directory.EnumerateDirectories(packDir))
        {
            if (File.Exists(Path.Combine(sub, "BepInEx", "core", "BepInEx.Preloader.dll")))
                return sub;
        }
        throw new InvalidOperationException("BepInEx pack root not found under " + packDir);
    }

    private static string DownloadBepInExZip(string destZip)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destZip)!);
        string temp = destZip + ".partial";
        try
        {
            if (File.Exists(temp))
                File.Delete(temp);

            // Fully synchronous on the worker thread — never call this on the UI thread.
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("NMSL.Client/" + BepInExVersion);
            using var response = http.GetAsync(BepInExDownloadUrl, HttpCompletionOption.ResponseHeadersRead)
                .ConfigureAwait(false).GetAwaiter().GetResult();
            response.EnsureSuccessStatusCode();
            using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.SequentialScan))
            {
                response.Content.CopyToAsync(fs).ConfigureAwait(false).GetAwaiter().GetResult();
            }
            if (File.Exists(destZip))
                File.Delete(destZip);
            File.Move(temp, destZip);
            return destZip;
        }
        catch (Exception ex)
        {
            try { if (File.Exists(temp)) File.Delete(temp); } catch { /* ignore */ }
            throw new InvalidOperationException(
                "Could not download BepInEx from GitHub (" + BepInExDownloadUrl + "): " + ex.Message
                + ". Place an extracted BepInExPack folder next to NMSL.Client.exe, or the zip "
                + BepInExZipName + ", and retry.",
                ex);
        }
    }

    private static void ExtractPackZip(string zipPath, string extractDir)
    {
        if (Directory.Exists(extractDir))
            Directory.Delete(extractDir, recursive: true);
        Directory.CreateDirectory(extractDir);
        ZipFile.ExtractToDirectory(zipPath, extractDir);
    }

    private static void InstallBepInExFromPack(string packDir, string gameRoot)
    {
        string srcRoot = NormalizePackRoot(packDir);

        CopyIfMissing(Path.Combine(srcRoot, "winhttp.dll"), Path.Combine(gameRoot, "winhttp.dll"));
        CopyIfMissing(Path.Combine(srcRoot, "doorstop_config.ini"), Path.Combine(gameRoot, "doorstop_config.ini"));
        string verSrc = Path.Combine(srcRoot, ".doorstop_version");
        if (File.Exists(verSrc))
            CopyIfMissing(verSrc, Path.Combine(gameRoot, ".doorstop_version"));

        string bepinSrc = Path.Combine(srcRoot, "BepInEx");
        string bepinDst = Path.Combine(gameRoot, "BepInEx");
        if (!Directory.Exists(bepinSrc))
            throw new InvalidOperationException("Pack is missing the BepInEx\\ folder.");
        CopyDirectoryMissingOnly(bepinSrc, bepinDst);

        Directory.CreateDirectory(Path.Combine(bepinDst, "plugins"));
        Directory.CreateDirectory(Path.Combine(bepinDst, "config"));
        Directory.CreateDirectory(Path.Combine(bepinDst, "patchers"));
    }

    private static void CopyIfMissing(string src, string dst)
    {
        if (!File.Exists(src) || File.Exists(dst))
            return;
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        File.Copy(src, dst, overwrite: false);
    }

    private static void CopyDirectoryMissingOnly(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.EnumerateFiles(srcDir))
        {
            string dest = Path.Combine(dstDir, Path.GetFileName(file));
            if (!File.Exists(dest))
                File.Copy(file, dest, overwrite: false);
        }
        foreach (var sub in Directory.EnumerateDirectories(srcDir))
            CopyDirectoryMissingOnly(sub, Path.Combine(dstDir, Path.GetFileName(sub)));
    }

    /// <summary>
    /// True when inject payload exists under AppData (server-delivered). No longer
    /// compares against a Client\Mod source tree.
    /// </summary>
    public static bool IsPluginAuthentic(string gamePath) => InjectPayload.IsReady();
}
