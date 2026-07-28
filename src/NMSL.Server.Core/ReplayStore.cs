using System.IO.Compression;
using System.Text;
using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

/// <summary>Replay files on disk at dataDir\replays\{id}.nmslrpl (already gzipped by the mod).</summary>
public sealed class ReplayStore
{
    public const long MaxReplayBytes = 32L * 1024 * 1024;

    private static readonly byte[] MagicV1 = Encoding.ASCII.GetBytes("NMSLRPL1");
    private static readonly byte[] MagicV2 = Encoding.ASCII.GetBytes("NMSLRPL2");

    public string ReplaysDir { get; }

    public ReplayStore(string dataDir)
    {
        ReplaysDir = Path.Combine(dataDir, "replays");
        Directory.CreateDirectory(ReplaysDir);
    }

    public string PathFor(long replayId) => Path.Combine(ReplaysDir, replayId + ".nmslrpl");

    /// <summary>Returns an error code ("empty", "too_large", "legacy_rpl1", "unparseable") or null when the upload is acceptable.</summary>
    public static string? Validate(byte[]? gzData) => Validate(gzData, out _);

    /// <summary>As <see cref="Validate(byte[])"/>, but hands out the parsed replay so callers can analyze it without re-parsing.</summary>
    public static string? Validate(byte[]? gzData, out ReplayData? parsed)
    {
        parsed = null;
        if (gzData == null || gzData.Length == 0)
            return "empty";
        if (gzData.Length > MaxReplayBytes)
            return "too_large";

        // Fast path: reject NMSLRPL1 before full parse so the client sees a clear code.
        try
        {
            if (PeekMagicIsV1(gzData))
                return "legacy_rpl1";
        }
        catch
        {
            // fall through to FromGzipBytes
        }

        try
        {
            parsed = ReplayData.FromGzipBytes(gzData);
            return null;
        }
        catch (InvalidDataException ex) when (ex.Message.IndexOf("NMSLRPL1", StringComparison.Ordinal) >= 0)
        {
            return "legacy_rpl1";
        }
        catch (InvalidDataException ex) when (
            ex.Message.IndexOf("Unsupported NMSLRPL2 version", StringComparison.Ordinal) >= 0)
        {
            return "unsupported_version";
        }
        catch
        {
            return "unparseable";
        }
    }

    public string Save(long replayId, byte[] gzData)
    {
        string path = PathFor(replayId);
        File.WriteAllBytes(path, gzData);
        return path;
    }

    public byte[]? TryRead(string filePath)
    {
        try
        {
            return File.Exists(filePath) ? File.ReadAllBytes(filePath) : null;
        }
        catch
        {
            return null;
        }
    }

    private static bool PeekMagicIsV1(byte[] gzData)
    {
        using var ms = new MemoryStream(gzData);
        using var gz = new GZipStream(ms, CompressionMode.Decompress);
        var buf = new byte[MagicV1.Length];
        int n = 0;
        while (n < buf.Length)
        {
            int r = gz.Read(buf, n, buf.Length - n);
            if (r <= 0)
                break;
            n += r;
        }
        if (n < MagicV1.Length)
            return false;
        for (int i = 0; i < MagicV1.Length; i++)
        {
            if (buf[i] != MagicV1[i])
                return false;
        }
        return true;
    }
}
