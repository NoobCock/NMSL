using System;
using System.IO;
using BepInEx.Logging;

namespace NMSL.Mod
{
    /// <summary>
    /// Platform-only activation gate. Steam launches (no marker / no env) leave a
    /// BepInEx-loaded plugin inert when applicable. Pure inject always calls
    /// <see cref="NmslEntry.Inject"/> which skips this gate.
    /// Marker lives under <c>&lt;Game&gt;\NMSLBattlefield\platform.launch</c>.
    /// </summary>
    internal static class PlatformLaunch
    {
        public const string EnvVar = "NMSL_LAUNCH";
        public const string MarkerFileName = "platform.launch";
        private static readonly TimeSpan MarkerMaxAge = TimeSpan.FromHours(6);

        public static string MarkerPath
        {
            get { return GamePaths.PlatformLaunchMarker; }
        }

        public static bool ShouldActivate(ManualLogSource log)
        {
            try
            {
                string env = Environment.GetEnvironmentVariable(EnvVar);
                if (!string.IsNullOrEmpty(env)
                    && (env == "1" || env.Equals("true", StringComparison.OrdinalIgnoreCase)
                        || env.Equals("yes", StringComparison.OrdinalIgnoreCase)))
                {
                    if (log != null)
                        log.LogInfo("Platform launch: env " + EnvVar + "=" + env + " — NMSL active.");
                    return true;
                }

                string path = MarkerPath;
                if (!File.Exists(path))
                {
                    if (log != null)
                        log.LogInfo("No platform launch marker (" + path
                            + ") and no " + EnvVar + " — NMSL idle.");
                    return false;
                }

                DateTime writeUtc = File.GetLastWriteTimeUtc(path);
                TimeSpan age = DateTime.UtcNow - writeUtc;
                if (age < TimeSpan.Zero)
                    age = TimeSpan.Zero;
                if (age > MarkerMaxAge)
                {
                    if (log != null)
                        log.LogInfo("Platform launch marker stale (age "
                            + (int)age.TotalMinutes + " min) — NMSL idle.");
                    return false;
                }

                if (log != null)
                    log.LogInfo("Platform launch marker OK (age "
                        + (int)age.TotalSeconds + "s) — NMSL active.");
                return true;
            }
            catch (Exception ex)
            {
                if (log != null)
                    log.LogWarning("Platform launch check failed (defaulting to idle): " + ex.Message);
                return false;
            }
        }

        public static string MarkerPathForGame(string dataDir)
        {
            return Path.Combine(dataDir, MarkerFileName);
        }

        public static void WriteMarker(string dataDir)
        {
            Directory.CreateDirectory(dataDir);
            string path = MarkerPathForGame(dataDir);
            File.WriteAllText(path, "utc=" + DateTime.UtcNow.ToString("o") + "\n");
        }
    }
}
