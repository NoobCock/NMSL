using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using NMSL.Server.Core.Rating;

namespace NMSL.Server.Core;

/// <summary>
/// Registration and login. The client sends a lowercase-hex SHA-256 of the password;
/// the server re-hashes that with PBKDF2 (SHA-256, 100k iterations, 16-byte random salt).
/// Errors are short codes: "invalid_username", "invalid_password", "name_taken",
/// "bad_credentials", "banned".
/// </summary>
public sealed partial class AccountService
{
    public const int Pbkdf2Iterations = 100_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    [GeneratedRegex("^[A-Za-z0-9_]{3,20}$")]
    private static partial Regex UsernameRegex();

    private readonly Db _db;
    private readonly IClock _clock;

    public AccountService(Db db, IClock clock)
    {
        _db = db;
        _clock = clock;
    }

    public (PlayerRow? Player, string? Error) Register(string username, string displayName, string passwordHash)
    {
        username = (username ?? "").Trim();
        if (!UsernameRegex().IsMatch(username))
            return (null, "invalid_username");
        if (string.IsNullOrWhiteSpace(passwordHash))
            return (null, "invalid_password");
        displayName = string.IsNullOrWhiteSpace(displayName) ? username : displayName.Trim();
        if (displayName.Length > 40)
            displayName = displayName[..40];

        if (_db.GetPlayerByUsername(username) != null)
            return (null, "name_taken");

        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(passwordHash, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, HashBytes);
        var row = new PlayerRow
        {
            Username = username,
            DisplayName = displayName,
            PassHash = Convert.ToHexString(hash),
            PassSalt = Convert.ToHexString(salt),
            Elo = Elo.StartRating,
            BestSpeedrunMs = -1,
            CreatedUnixMs = _clock.UnixMs,
        };
        try
        {
            row.Id = _db.InsertPlayer(row);
        }
        catch (SqliteException)
        {
            // Lost a race on the unique username index.
            return (null, "name_taken");
        }
        return (row, null);
    }

    public (PlayerRow? Player, string? Error) Login(string username, string passwordHash)
    {
        var row = _db.GetPlayerByUsername((username ?? "").Trim());
        if (row == null)
            return (null, "bad_credentials");

        byte[] salt;
        byte[] stored;
        try
        {
            salt = Convert.FromHexString(row.PassSalt);
            stored = Convert.FromHexString(row.PassHash);
        }
        catch (FormatException)
        {
            return (null, "bad_credentials");
        }

        byte[] computed = Rfc2898DeriveBytes.Pbkdf2(passwordHash ?? "", salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, stored.Length);
        if (!CryptographicOperations.FixedTimeEquals(computed, stored))
            return (null, "bad_credentials");
        if (row.Banned)
        {
            // Timed bans auto-lift once expired; permanent bans (until = 0) never do.
            // Active bans still allow login: profile Division becomes "ccfst" and
            // ServerHub only permits bot duels for restricted accounts.
            if (row.BanUntilUnixMs > 0 && _clock.UnixMs >= row.BanUntilUnixMs)
            {
                _db.SetBanned(row.Id, false);
                _db.InsertAudit(_clock.UnixMs, "ban_autolift", row.Username,
                    $"timed ban expired at login (was: {row.BanReason})");
                row.Banned = false;
                row.BanReason = "";
                row.BanUntilUnixMs = 0;
            }
        }
        return (row, null);
    }

    /// <summary>
    /// Admin password reset: re-hashes with a fresh salt through the same PBKDF2 pipeline
    /// as registration. Like the client, the caller passes the lowercase-hex SHA-256 of
    /// the new plaintext password.
    /// </summary>
    public bool SetPassword(long playerId, string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(passwordHash) || _db.GetPlayerById(playerId) == null)
            return false;
        byte[] salt = RandomNumberGenerator.GetBytes(SaltBytes);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(passwordHash, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, HashBytes);
        _db.SetPassword(playerId, Convert.ToHexString(hash), Convert.ToHexString(salt));
        return true;
    }
}
