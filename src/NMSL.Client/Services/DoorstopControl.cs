using System.IO;
using System.Text;

namespace NMSL.Client.Services;

/// <summary>
/// Reads/writes Unity Doorstop in the game folder. Doorstop should stay
/// <c>enabled=true</c> whenever the user has BepInEx mods (console, modpack, …).
/// NMSL does not use Doorstop for itself — it mono-injects after launch — but
/// must never leave Doorstop disabled or every other BepInEx mod breaks.
/// </summary>
public static class DoorstopControl
{
    public const string ConfigFileName = "doorstop_config.ini";

    public static string ConfigPath(string gameRoot)
        => Path.Combine(gameRoot.Trim(), ConfigFileName);

    public static bool IsEnabled(string gameRoot)
    {
        try
        {
            string path = ConfigPath(gameRoot);
            if (!File.Exists(path))
                return false;
            foreach (string line in File.ReadAllLines(path))
            {
                string t = line.Trim();
                if (t.StartsWith("enabled", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = t.IndexOf('=');
                    if (eq < 0) continue;
                    string v = t.Substring(eq + 1).Trim();
                    return v.Equals("true", StringComparison.OrdinalIgnoreCase)
                           || v == "1";
                }
            }
        }
        catch
        {
            // ignore
        }
        return false;
    }

    /// <summary>Set Doorstop enabled flag, preserving other keys when possible.</summary>
    public static void SetEnabled(string gameRoot, bool enabled)
    {
        string path = ConfigPath(gameRoot);
        string enabledLine = "enabled=" + (enabled ? "true" : "false");

        if (!File.Exists(path))
        {
            // Minimal doorstop config if missing (BepInEx pack should have written it).
            File.WriteAllText(path,
                "[UnityDoorstop]\n"
                + enabledLine + "\n"
                + "targetAssembly=BepInEx\\core\\BepInEx.Preloader.dll\n"
                + "redirectOutputLog=false\n"
                + "ignoreDisableSwitch=false\n"
                + "dllSearchPathOverride=\n",
                Encoding.UTF8);
            return;
        }

        var lines = new List<string>(File.ReadAllLines(path));
        bool found = false;
        for (int i = 0; i < lines.Count; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith("enabled", StringComparison.OrdinalIgnoreCase)
                && t.Contains("="))
            {
                // Keep indentation if any
                int idx = lines[i].IndexOf("enabled", StringComparison.OrdinalIgnoreCase);
                string prefix = idx > 0 ? lines[i].Substring(0, idx) : "";
                lines[i] = prefix + enabledLine;
                found = true;
                break;
            }
        }
        if (!found)
            lines.Insert(0, enabledLine);
        File.WriteAllLines(path, lines);
    }
}
