using System.Security.Cryptography;
using System.Text;

namespace NMSL.Client.Services;

public static class PasswordHash
{
    /// <summary>
    /// Client-side SHA-256, lowercase hex — what goes over the wire instead of the
    /// plaintext password. The server re-hashes it with PBKDF2 + salt.
    /// </summary>
    public static string Sha256Hex(string password)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(password ?? ""));
        var sb = new StringBuilder(hash.Length * 2);
        foreach (byte b in hash)
            sb.Append(b.ToString("x2"));
        return sb.ToString();
    }
}
