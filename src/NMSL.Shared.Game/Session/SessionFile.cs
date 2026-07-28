using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace NMSL.Shared.Session
{
    /// <summary>What the platform client hands to the in-game mod for one match/session.</summary>
    public class SessionInfo
    {
        public string ServerHost = "127.0.0.1";
        public int ServerPort = ProtocolInfo.DefaultServerPort;
        public string GameToken = "";
        public GameMode Mode = GameMode.Practice;
        public string ContextId = "";
        public string PlayerName = "";
        public long WrittenUnixMs;
        /// <summary>v2: sessions older than this are stale (crash leftovers) and must not be consumed. 0 = no expiry.</summary>
        public long ExpiresUnixMs;
    }

    /// <summary>
    /// Simple key=value handshake file at %APPDATA%\NMSLBattlefield\session.ini.
    /// The client writes it before launching the game; the mod watches and consumes it.
    /// </summary>
    public static class SessionFile
    {
        /// <summary>Default session TTL written by Save when the caller sets no expiry (10 minutes).</summary>
        public const long DefaultTtlMs = 10 * 60 * 1000;

        public static string DefaultDir
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "NMSLBattlefield");
            }
        }

        public static string DefaultPath
        {
            get { return Path.Combine(DefaultDir, "session.ini"); }
        }

        public static void Save(SessionInfo info, string path = null)
        {
            path = path ?? DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            info.WrittenUnixMs = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
            if (info.ExpiresUnixMs <= 0)
                info.ExpiresUnixMs = info.WrittenUnixMs + DefaultTtlMs;
            var sb = new StringBuilder();
            sb.Append("server=").Append(info.ServerHost).Append('\n');
            sb.Append("port=").Append(info.ServerPort.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("token=").Append(info.GameToken).Append('\n');
            sb.Append("mode=").Append((byte)info.Mode).Append('\n');
            sb.Append("contextId=").Append(info.ContextId).Append('\n');
            sb.Append("player=").Append(info.PlayerName).Append('\n');
            sb.Append("writtenUnixMs=").Append(info.WrittenUnixMs.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("expiresUnixMs=").Append(info.ExpiresUnixMs.ToString(CultureInfo.InvariantCulture)).Append('\n');
            // write-then-rename so the mod's watcher never sees a half-written file
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, sb.ToString(), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Delete(path);
            File.Move(tmp, path);
        }

        public static SessionInfo TryLoad(string path = null)
        {
            path = path ?? DefaultPath;
            try
            {
                if (!File.Exists(path))
                    return null;
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    dict[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                }
                var info = new SessionInfo();
                string v;
                if (dict.TryGetValue("server", out v)) info.ServerHost = v;
                if (dict.TryGetValue("port", out v)) info.ServerPort = int.Parse(v, CultureInfo.InvariantCulture);
                if (dict.TryGetValue("token", out v)) info.GameToken = v;
                if (dict.TryGetValue("mode", out v)) info.Mode = (GameMode)byte.Parse(v, CultureInfo.InvariantCulture);
                if (dict.TryGetValue("contextId", out v)) info.ContextId = v;
                if (dict.TryGetValue("player", out v)) info.PlayerName = v;
                if (dict.TryGetValue("writtenUnixMs", out v)) info.WrittenUnixMs = long.Parse(v, CultureInfo.InvariantCulture);
                if (dict.TryGetValue("expiresUnixMs", out v)) info.ExpiresUnixMs = long.Parse(v, CultureInfo.InvariantCulture);
                return info;
            }
            catch
            {
                return null;
            }
        }

        public static void Delete(string path = null)
        {
            path = path ?? DefaultPath;
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
                // best effort
            }
        }
    }
}
