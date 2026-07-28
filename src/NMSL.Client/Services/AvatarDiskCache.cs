using System.IO;

namespace NMSL.Client.Services;

/// <summary>
/// Persists the local player's custom avatar PNG so the in-game mod can show it
/// on the hold-Tab roster (game socket has no platform GetAvatar path).
/// Files:
/// <list type="bullet">
/// <item><c>%APPDATA%\NMSLBattlefield\local_avatar.png</c> — always updated after fetch/upload</item>
/// <item><c>&lt;Game&gt;\NMSLBattlefield\local_avatar.png</c> — staged on each platform launch</item>
/// </list>
/// </summary>
public static class AvatarDiskCache
{
    public const string FileName = "local_avatar.png";

    public static string AppDataDir =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "NMSLBattlefield");

    public static string AppDataAvatarPath => Path.Combine(AppDataDir, FileName);

    /// <summary>Write/replace the cached PNG (null or empty clears the cache).</summary>
    public static void SaveLocal(byte[]? png)
    {
        try
        {
            Directory.CreateDirectory(AppDataDir);
            string path = AppDataAvatarPath;
            if (png == null || png.Length == 0)
            {
                if (File.Exists(path))
                    File.Delete(path);
                return;
            }
            string tmp = path + ".tmp";
            File.WriteAllBytes(tmp, png);
            if (File.Exists(path))
                File.Delete(path);
            File.Move(tmp, path);
        }
        catch
        {
            // best effort — UI still has in-memory image
        }
    }

    /// <summary>
    /// Copy the AppData cache into the game-local data folder the mod reads
    /// (<c>GamePaths.DataDir</c> / inject game data dir).
    /// </summary>
    public static void StageForGame(string gameDataDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gameDataDir))
                return;
            Directory.CreateDirectory(gameDataDir);
            string dest = Path.Combine(gameDataDir, FileName);
            string src = AppDataAvatarPath;
            if (!File.Exists(src))
            {
                if (File.Exists(dest))
                    File.Delete(dest);
                return;
            }
            File.Copy(src, dest, overwrite: true);
        }
        catch
        {
            // launch still proceeds without custom avatar
        }
    }

    public static void ClearStaged(string gameDataDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(gameDataDir))
                return;
            string dest = Path.Combine(gameDataDir, FileName);
            if (File.Exists(dest))
                File.Delete(dest);
        }
        catch { /* ignore */ }
    }
}
