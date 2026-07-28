using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace NMSL.Client.Services;

/// <summary>
/// Stages NMSL + thin BepInEx library deps into %APPDATA%\NMSLBattlefield\Inject
/// for pure mono injection. The mod DLLs come from the server over TCP (never from
/// a Client\Mod folder). Never writes into the game's BepInEx\plugins folder.
/// </summary>
public static class InjectPayload
{
    public const string ModDllName = "NMSL.Mod.dll";
    public const string SharedDllName = "NMSL.Shared.Game.dll";
    public const string VersionFileName = "version.txt";

    /// <summary>AppData inject root (outside the game install).</summary>
    public static string RootDir =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NMSLBattlefield", "Inject");

    public static string ModDllPath => Path.Combine(RootDir, ModDllName);
    public static string SharedDllPath => Path.Combine(RootDir, SharedDllName);
    public static string VersionPath => Path.Combine(RootDir, VersionFileName);

    /// <summary>Game-local data folder (session.ini) — not under BepInEx.</summary>
    public static string GameDataDir(string gameRoot)
        => Path.Combine(gameRoot.Trim(), "NMSLBattlefield");

    public static string SessionPath(string gameRoot)
        => Path.Combine(GameDataDir(gameRoot), "session.ini");

    public sealed class Result
    {
        public bool Ok { get; init; }
        public string Message { get; init; } = "";
        public string InjectDir { get; init; } = "";
    }

    public static bool IsReady()
    {
        try
        {
            return File.Exists(ModDllPath) && File.Exists(SharedDllPath);
        }
        catch { return false; }
    }

    /// <summary>Version stamp written when the server package was applied (or "0.0.0").</summary>
    public static string LocalVersion()
    {
        if (!IsReady())
            return "0.0.0";
        try
        {
            if (File.Exists(VersionPath))
            {
                string v = File.ReadAllText(VersionPath).Trim();
                if (v.Length > 0)
                    return v;
            }
        }
        catch { /* ignore */ }
        return "0.0.0";
    }

    /// <summary>
    /// Extract a server-delivered mod zip into the inject folder, then stage BepInEx
    /// library deps. Zip must contain NMSL.Mod.dll + NMSL.Shared.Game.dll.
    /// </summary>
    public static Result ApplyServerModZip(string zipPath, string version, string? gamePath = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
                return new Result { Ok = false, Message = "Mod package zip missing." };

            Directory.CreateDirectory(RootDir);
            string extractDir = Path.Combine(RootDir, "_extract_" + Guid.NewGuid().ToString("N"));
            try
            {
                Directory.CreateDirectory(extractDir);
                ZipFile.ExtractToDirectory(zipPath, extractDir, overwriteFiles: true);

                string? modSrc = FindFileRecursive(extractDir, ModDllName);
                string? sharedSrc = FindFileRecursive(extractDir, SharedDllName);
                if (modSrc == null || sharedSrc == null)
                {
                    return new Result
                    {
                        Ok = false,
                        Message = "Mod package zip is missing " + ModDllName + " and/or " + SharedDllName + ".",
                    };
                }

                AtomicCopy(modSrc, ModDllPath);
                AtomicCopy(sharedSrc, SharedDllPath);

                string ver = (version ?? "").Trim();
                if (ver.Length == 0)
                {
                    string? verInZip = FindFileRecursive(extractDir, VersionFileName);
                    if (verInZip != null)
                        ver = File.ReadAllText(verInZip).Trim();
                }
                if (ver.Length == 0)
                    ver = "server";
                File.WriteAllText(VersionPath, ver, new UTF8Encoding(false));
            }
            finally
            {
                try
                {
                    if (Directory.Exists(extractDir))
                        Directory.Delete(extractDir, recursive: true);
                }
                catch { /* ignore */ }
            }

            return FinalizeStaging(gamePath, "Server mod package applied (v" + LocalVersion() + ").");
        }
        catch (Exception ex)
        {
            return new Result { Ok = false, Message = "Apply mod package failed: " + ex.Message };
        }
    }

    /// <summary>
    /// Ensure BepInEx library deps + legacy plugin cleanup when the inject DLLs
    /// are already present (from a prior server download). Does <b>not</b> look
    /// for Client\Mod — use <see cref="ApplyServerModZip"/> or login update pull.
    /// </summary>
    public static Result EnsureStaged(string? gamePath = null)
    {
        try
        {
            if (!IsReady())
            {
                return new Result
                {
                    Ok = false,
                    Message = "NMSL inject payload is not present. Log in to the platform so the "
                        + "server can send the mod, or use CHECK UPDATES / FETCH MOD FROM SERVER.",
                    InjectDir = RootDir,
                };
            }

            return FinalizeStaging(gamePath, "Inject payload ready at " + RootDir
                + " (v" + LocalVersion() + "; Doorstop left enabled for other mods).");
        }
        catch (Exception ex)
        {
            return new Result { Ok = false, Message = "Inject payload stage failed: " + ex.Message };
        }
    }

    public static Task<Result> EnsureStagedAsync(string? gamePath = null, CancellationToken ct = default)
        => Task.Run(() => EnsureStaged(gamePath), ct);

    /// <summary>
    /// Dev/test helper: copy DLLs from an explicit directory into the inject folder
    /// (e.g. LaunchRouteTest / Binaries\Mod). Production clients never use this —
    /// they receive the mod from the server.
    /// </summary>
    public static Result StageFromDirectory(string sourceDir, string? gamePath = null, string? version = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sourceDir) || !Directory.Exists(sourceDir))
                return new Result { Ok = false, Message = "Source directory missing: " + sourceDir };

            string modSrc = Path.Combine(sourceDir, ModDllName);
            string sharedSrc = Path.Combine(sourceDir, SharedDllName);
            if (!File.Exists(modSrc) || !File.Exists(sharedSrc))
            {
                return new Result
                {
                    Ok = false,
                    Message = "Source dir missing " + ModDllName + " / " + SharedDllName + ": " + sourceDir,
                };
            }

            Directory.CreateDirectory(RootDir);
            AtomicCopy(modSrc, ModDllPath);
            AtomicCopy(sharedSrc, SharedDllPath);

            string ver = version ?? "";
            if (ver.Length == 0)
            {
                string vp = Path.Combine(sourceDir, VersionFileName);
                if (File.Exists(vp))
                    ver = File.ReadAllText(vp).Trim();
            }
            if (ver.Length == 0)
                ver = "local";
            File.WriteAllText(VersionPath, ver, new UTF8Encoding(false));

            return FinalizeStaging(gamePath, "Staged inject payload from " + sourceDir);
        }
        catch (Exception ex)
        {
            return new Result { Ok = false, Message = "StageFromDirectory failed: " + ex.Message };
        }
    }

    private static Result FinalizeStaging(string? gamePath, string okMessage)
    {
        StageBepInExLibs(gamePath);

        if (!string.IsNullOrWhiteSpace(gamePath) && ModDeployer.LooksLikeGameFolder(gamePath))
            RemoveLegacyPluginFolder(gamePath!);

        try
        {
            if (!string.IsNullOrWhiteSpace(gamePath))
                DoorstopControl.SetEnabled(gamePath!, true);
        }
        catch { /* ignore */ }

        return new Result
        {
            Ok = true,
            InjectDir = RootDir,
            Message = okMessage,
        };
    }

    private static void StageBepInExLibs(string? gamePath)
    {
        string[] needed = { "BepInEx.dll", "0Harmony.dll" };
        string? coreDir = null;

        if (!string.IsNullOrWhiteSpace(gamePath))
        {
            string g = Path.Combine(gamePath.Trim(), "BepInEx", "core");
            if (Directory.Exists(g) && File.Exists(Path.Combine(g, "BepInEx.dll")))
                coreDir = g;
        }

        if (coreDir == null)
        {
            string next = Path.Combine(AppContext.BaseDirectory, "BepInExPack", "BepInEx", "core");
            if (Directory.Exists(next) && File.Exists(Path.Combine(next, "BepInEx.dll")))
                coreDir = next;
        }

        if (coreDir == null)
        {
            if (needed.All(n => File.Exists(Path.Combine(RootDir, n))))
                return;
            throw new InvalidOperationException(
                "BepInEx core libraries (BepInEx.dll, 0Harmony.dll) not found. "
                + "Install BepInEx into the game (or place Client\\BepInExPack) so injection can load Harmony. "
                + "They are used only as libraries for injection — NMSL itself is not installed into the game.");
        }

        foreach (string n in needed)
        {
            string src = Path.Combine(coreDir, n);
            if (File.Exists(src))
                AtomicCopy(src, Path.Combine(RootDir, n));
        }
    }

    /// <summary>Delete legacy NMSLBattlefield under BepInEx/plugins if present.</summary>
    public static void RemoveLegacyPluginFolder(string gameRoot)
    {
        try
        {
            string legacy = Path.Combine(gameRoot.Trim(), "BepInEx", "plugins", "NMSLBattlefield");
            if (!Directory.Exists(legacy))
                return;
            foreach (string f in Directory.GetFiles(legacy, "NMSL.*.dll"))
            {
                try { File.Delete(f); } catch { /* locked */ }
            }
            try
            {
                if (Directory.GetFiles(legacy, "*.dll").Length == 0
                    && Directory.GetDirectories(legacy).Length == 0)
                    Directory.Delete(legacy, false);
            }
            catch { /* ignore */ }
        }
        catch { /* ignore */ }
    }

    private static string? FindFileRecursive(string root, string fileName)
    {
        try
        {
            string direct = Path.Combine(root, fileName);
            if (File.Exists(direct))
                return direct;
            foreach (string f in Directory.EnumerateFiles(root, fileName, SearchOption.AllDirectories))
                return f;
        }
        catch { /* ignore */ }
        return null;
    }

    private static void AtomicCopy(string src, string dst)
    {
        if (!File.Exists(src))
            throw new FileNotFoundException(src);
        if (File.Exists(dst) && FilesEqualSha256(src, dst))
            return;

        string dir = Path.GetDirectoryName(dst)!;
        Directory.CreateDirectory(dir);
        string tmp = Path.Combine(dir, Path.GetFileName(dst) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            File.Copy(src, tmp, overwrite: true);
            if (File.Exists(dst))
            {
                try
                {
                    File.Replace(tmp, dst, destinationBackupFileName: null, ignoreMetadataErrors: true);
                    tmp = "";
                }
                catch
                {
                    File.Copy(tmp, dst, overwrite: true);
                }
            }
            else
            {
                File.Move(tmp, dst);
                tmp = "";
            }
        }
        finally
        {
            if (tmp.Length > 0)
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { /* ignore */ }
            }
        }
    }

    private static bool FilesEqualSha256(string a, string b)
    {
        try
        {
            using var ha = SHA256.Create();
            using var hb = SHA256.Create();
            using var fa = File.OpenRead(a);
            using var fb = File.OpenRead(b);
            return ha.ComputeHash(fa).AsSpan().SequenceEqual(hb.ComputeHash(fb));
        }
        catch { return false; }
    }
}
