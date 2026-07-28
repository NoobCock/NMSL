namespace NMSL.Server.Core;

/// <summary>
/// Temporary on-disk custom avatar store (PNG files). Full cosmetics system later.
/// Files: dataDir/avatars/{playerId}.png
/// </summary>
public sealed class AvatarStore
{
    public const int MaxPngBytes = 256 * 1024;
    public const int MaxEdgePx = 128;

    public string AvatarsDir { get; }

    public AvatarStore(string dataDir)
    {
        AvatarsDir = Path.Combine(dataDir, "avatars");
        Directory.CreateDirectory(AvatarsDir);
    }

    public string PathFor(long playerId) => Path.Combine(AvatarsDir, playerId + ".png");

    public bool Exists(long playerId) => File.Exists(PathFor(playerId));

    public byte[]? TryRead(long playerId)
    {
        try
        {
            string path = PathFor(playerId);
            if (!File.Exists(path))
                return null;
            return File.ReadAllBytes(path);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns error code or null on success.</summary>
    public string? Save(long playerId, byte[]? png)
    {
        if (png == null || png.Length == 0)
            return "empty";
        if (png.Length > MaxPngBytes)
            return "too_large";
        // Minimal PNG magic check
        if (png.Length < 8
            || png[0] != 0x89 || png[1] != 0x50 || png[2] != 0x4E || png[3] != 0x47)
            return "not_png";
        try
        {
            string path = PathFor(playerId);
            File.WriteAllBytes(path, png);
            return null;
        }
        catch
        {
            return "write_failed";
        }
    }

    public void Delete(long playerId)
    {
        try
        {
            string path = PathFor(playerId);
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // best effort
        }
    }
}
