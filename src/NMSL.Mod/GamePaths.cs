using System;
using System.IO;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Game-local NMSL data paths for the pure-inject layout.
    /// Primary root: <c>&lt;GameInstall&gt;\NMSLBattlefield\</c> (next to the exe),
    /// never <c>BepInEx\plugins\</c>.
    /// </summary>
    internal static class GamePaths
    {
        /// <summary>
        /// Getting Over It install root (parent of GettingOverIt_Data).
        /// Falls back to current directory if Unity data path is unavailable.
        /// </summary>
        public static string GameRoot
        {
            get
            {
                try
                {
                    string data = Application.dataPath;
                    if (!string.IsNullOrEmpty(data))
                    {
                        DirectoryInfo parent = Directory.GetParent(data);
                        if (parent != null)
                            return parent.FullName;
                    }
                }
                catch
                {
                    // fall through
                }
                try
                {
                    return Directory.GetCurrentDirectory();
                }
                catch
                {
                    return ".";
                }
            }
        }

        /// <summary><c>&lt;GameRoot&gt;\NMSLBattlefield</c></summary>
        public static string DataDir
        {
            get { return Path.Combine(GameRoot, "NMSLBattlefield"); }
        }

        public static string SessionIni
        {
            get { return Path.Combine(DataDir, "session.ini"); }
        }

        public static string PlatformLaunchMarker
        {
            get { return Path.Combine(DataDir, "platform.launch"); }
        }

        /// <summary>
        /// Replay files for watch / spectate / inspect / challenge ghosts /
        /// local save. Client writes downloads here; mod reads the same folder.
        /// </summary>
        public static string ReplaysDir
        {
            get { return Path.Combine(DataDir, "replays"); }
        }
    }
}
