using System.Diagnostics;
using System.IO;
using System.Windows;
using NMSL.Shared;

namespace NMSL.Client.Services;

/// <summary>
/// Hands a downloaded client package zip to an external <c>NMSL.Updater</c>
/// process (copied to %TEMP% so it survives wiping the install folder), then
/// shuts down this process so files can be replaced.
/// </summary>
public static class ClientSelfUpdate
{
    public const string AfterUpdateArg = "--after-update";
    public const string UpdaterExeName = "NMSL.Updater.exe";

    /// <summary>
    /// Local client version reported to the server. Prefers <c>version.txt</c>
    /// next to the exe (set by packaging / the last self-update) over the compiled
    /// constant. Keep the full string including any <c>+content</c> suffix so it
    /// matches the server's published package id.
    /// </summary>
    public static string LocalVersion()
    {
        try
        {
            string path = Path.Combine(AppContext.BaseDirectory, "version.txt");
            if (File.Exists(path))
            {
                string v = File.ReadAllText(path).Trim();
                if (v.Length > 0)
                    return v;
            }
        }
        catch { /* fall through */ }
        return AppVersions.Client;
    }

    public static bool UpdaterPresent()
    {
        return File.Exists(Path.Combine(AppContext.BaseDirectory, UpdaterExeName));
    }

    /// <summary>
    /// Stage the updater under %TEMP%, start it waiting on our PID, return true
    /// if launch succeeded (caller should exit immediately).
    /// </summary>
    public static bool TryLaunchAndExit(string packageZipPath, string newVersion)
    {
        try
        {
            string clientDir = Path.GetFullPath(AppContext.BaseDirectory
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar);
            string clientExe = Path.Combine(clientDir, "NMSL.Client.exe");
            string updaterSrc = Path.Combine(clientDir, UpdaterExeName);
            if (!File.Exists(updaterSrc))
                return false;
            if (!File.Exists(packageZipPath))
                return false;

            string work = Path.Combine(
                Path.GetTempPath(),
                "NMSL-Update-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);

            // Copy the whole updater host (exe + managed deps) so it runs from TEMP
            // while we delete the install-dir updater.
            foreach (string name in new[]
                     {
                         "NMSL.Updater.exe",
                         "NMSL.Updater.dll",
                         "NMSL.Updater.deps.json",
                         "NMSL.Updater.runtimeconfig.json",
                         "NMSL.Updater.pdb",
                     })
            {
                string src = Path.Combine(clientDir, name);
                if (File.Exists(src))
                    File.Copy(src, Path.Combine(work, name), overwrite: true);
            }

            string updaterExe = Path.Combine(work, UpdaterExeName);
            if (!File.Exists(updaterExe))
                return false;

            // Keep a durable copy of the zip next to the temp updater (install dir
            // may be wiped / partial).
            string zipCopy = Path.Combine(work, "package.zip");
            File.Copy(packageZipPath, zipCopy, overwrite: true);

            var psi = new ProcessStartInfo
            {
                FileName = updaterExe,
                WorkingDirectory = work,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            psi.ArgumentList.Add("--zip");
            psi.ArgumentList.Add(zipCopy);
            psi.ArgumentList.Add("--target");
            psi.ArgumentList.Add(clientDir.TrimEnd('\\', '/'));
            psi.ArgumentList.Add("--wait-pid");
            psi.ArgumentList.Add(Environment.ProcessId.ToString());
            psi.ArgumentList.Add("--relaunch");
            psi.ArgumentList.Add(clientExe);
            psi.ArgumentList.Add("--relaunch-arg");
            psi.ArgumentList.Add(AfterUpdateArg);
            psi.ArgumentList.Add("--delete-zip");

            // Log intent for support.
            try
            {
                string log = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NMSLBattlefield", "update.log");
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                File.AppendAllText(log,
                    DateTime.Now.ToString("s") + " launching updater for v" + newVersion
                    + " zip=" + zipCopy + " target=" + clientDir + Environment.NewLine);
            }
            catch { /* ignore */ }

            Process.Start(psi);

            // Shut down the WPF app so file locks release for the updater.
            try
            {
                if (Application.Current != null)
                    Application.Current.Shutdown();
                else
                    Environment.Exit(0);
            }
            catch
            {
                Environment.Exit(0);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool HasAfterUpdateFlag(string[]? args)
    {
        if (args == null)
            return false;
        foreach (string a in args)
        {
            if (string.Equals(a, AfterUpdateArg, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
