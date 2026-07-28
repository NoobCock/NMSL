using System.Diagnostics;
using System.IO.Compression;
using System.Text;

namespace NMSL.Updater;

/// <summary>
/// External self-updater for NMSL.Client. The client cannot overwrite its own
/// running binaries, so it copies this program to %TEMP%, exits, and we:
///   1) wait for the client process to exit
///   2) wipe previous client binaries in the install folder
///   3) extract the new package zip into that folder
///   4) relaunch the client (optionally with --after-update for auto-login)
/// </summary>
internal static class Program
{
    private const int DefaultWaitMs = 120_000;

    private static int Main(string[] args)
    {
        try
        {
            var opt = Options.Parse(args);
            if (opt == null)
            {
                PrintUsage();
                return 2;
            }

            Console.WriteLine("NMSL Updater");
            Console.WriteLine("  zip    : " + opt.ZipPath);
            Console.WriteLine("  target : " + opt.TargetDir);
            if (opt.WaitPid > 0)
                Console.WriteLine("  wait  : pid " + opt.WaitPid);

            if (!File.Exists(opt.ZipPath))
            {
                Console.Error.WriteLine("ERROR: zip not found: " + opt.ZipPath);
                return 3;
            }

            if (opt.WaitPid > 0 && !WaitForProcessExit(opt.WaitPid, opt.WaitMs))
            {
                Console.Error.WriteLine("ERROR: timed out waiting for client process " + opt.WaitPid);
                return 4;
            }

            // Extra beat so file handles are fully released on Windows.
            Thread.Sleep(400);

            Directory.CreateDirectory(opt.TargetDir);
            Console.WriteLine("Cleaning previous client binaries…");
            CleanClientBinaries(opt.TargetDir);

            Console.WriteLine("Extracting package…");
            ExtractZipOverwrite(opt.ZipPath, opt.TargetDir);

            if (opt.DeleteZip)
            {
                try { File.Delete(opt.ZipPath); }
                catch { /* ignore */ }
            }

            string relaunch = opt.RelaunchPath;
            if (string.IsNullOrWhiteSpace(relaunch))
                relaunch = Path.Combine(opt.TargetDir, "NMSL.Client.exe");

            if (!File.Exists(relaunch))
            {
                Console.Error.WriteLine("ERROR: relaunch exe missing: " + relaunch);
                return 5;
            }

            Console.WriteLine("Launching " + relaunch);
            var psi = new ProcessStartInfo
            {
                FileName = relaunch,
                WorkingDirectory = Path.GetDirectoryName(relaunch) ?? opt.TargetDir,
                UseShellExecute = true,
            };
            foreach (string a in opt.RelaunchArgs)
                psi.ArgumentList.Add(a);

            Process.Start(psi);
            Console.WriteLine("Done.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("ERROR: " + ex);
            try
            {
                Console.Error.WriteLine("Press Enter to close…");
                Console.ReadLine();
            }
            catch { /* ignore */ }
            return 1;
        }
    }

    private static bool WaitForProcessExit(int pid, int waitMs)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(waitMs);
        }
        catch (ArgumentException)
        {
            // Already gone.
            return true;
        }
    }

    /// <summary>
    /// Remove previous published client bits so orphaned DLLs cannot mix versions.
    /// Leaves user data alone (settings live under %APPDATA%).
    /// </summary>
    private static void CleanClientBinaries(string targetDir)
    {
        string[] exact =
        {
            "NMSL.Client.exe",
            "NMSL.Client.dll",
            "NMSL.Client.pdb",
            "NMSL.Client.deps.json",
            "NMSL.Client.runtimeconfig.json",
            "NMSL.Shared.dll",
            "NMSL.Shared.pdb",
            "NMSL.Shared.Game.dll",
            "NMSL.Shared.Game.pdb",
            "NMSL.Updater.exe",
            "NMSL.Updater.dll",
            "NMSL.Updater.pdb",
            "NMSL.Updater.deps.json",
            "NMSL.Updater.runtimeconfig.json",
            "version.txt",
            "pending-update.txt",
        };

        foreach (string name in exact)
        {
            string path = Path.Combine(targetDir, name);
            TryDeleteFile(path);
        }

        // Drop a previous half-applied extract if present.
        string pending = Path.Combine(targetDir, "pending-client-update");
        if (Directory.Exists(pending))
        {
            try { Directory.Delete(pending, true); }
            catch { /* ignore */ }
        }
    }

    private static void ExtractZipOverwrite(string zipPath, string targetDir)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var entry in zip.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName) || entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            // Zip slip guard.
            string dest = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
            string root = Path.GetFullPath(targetDir)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(dest.TrimEnd('\\', '/'), root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Zip entry escapes target: " + entry.FullName);
            }

            string? parent = Path.GetDirectoryName(dest);
            if (!string.IsNullOrEmpty(parent))
                Directory.CreateDirectory(parent);

            // Retry a few times — AV can briefly lock new files.
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    entry.ExtractToFile(dest, overwrite: true);
                    break;
                }
                catch (IOException) when (attempt < 10)
                {
                    Thread.Sleep(150);
                }
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
        for (int attempt = 0; attempt < 15; attempt++)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            NMSL.Updater — replace NMSL.Client from a package zip

            Usage:
              NMSL.Updater --zip <package.zip> --target <clientDir> [options]

            Options:
              --wait-pid <pid>     Wait for this process to exit before replacing
              --wait-ms <ms>       Max wait (default 120000)
              --relaunch <path>    Exe to start after extract (default <target>\NMSL.Client.exe)
              --relaunch-arg <a>   Argument for relaunch (repeatable)
              --delete-zip         Delete the package zip after a successful extract
            """);
    }

    private sealed class Options
    {
        public string ZipPath = "";
        public string TargetDir = "";
        public int WaitPid;
        public int WaitMs = DefaultWaitMs;
        public string RelaunchPath = "";
        public List<string> RelaunchArgs = new();
        public bool DeleteZip;

        public static Options? Parse(string[] args)
        {
            var o = new Options();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                string? Next() => i + 1 < args.Length ? args[++i] : null;

                switch (a)
                {
                    case "--zip":
                        o.ZipPath = Next() ?? "";
                        break;
                    case "--target":
                        o.TargetDir = Next() ?? "";
                        break;
                    case "--wait-pid":
                        int.TryParse(Next(), out o.WaitPid);
                        break;
                    case "--wait-ms":
                        int.TryParse(Next(), out o.WaitMs);
                        break;
                    case "--relaunch":
                        o.RelaunchPath = Next() ?? "";
                        break;
                    case "--relaunch-arg":
                        string? ra = Next();
                        if (!string.IsNullOrEmpty(ra))
                            o.RelaunchArgs.Add(ra);
                        break;
                    case "--delete-zip":
                        o.DeleteZip = true;
                        break;
                    case "-h":
                    case "--help":
                        return null;
                    default:
                        Console.Error.WriteLine("Unknown argument: " + a);
                        return null;
                }
            }

            if (string.IsNullOrWhiteSpace(o.ZipPath) || string.IsNullOrWhiteSpace(o.TargetDir))
                return null;
            o.ZipPath = Path.GetFullPath(o.ZipPath);
            o.TargetDir = Path.GetFullPath(o.TargetDir);
            if (o.WaitMs <= 0)
                o.WaitMs = DefaultWaitMs;
            return o;
        }
    }
}
