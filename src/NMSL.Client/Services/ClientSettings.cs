using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using NMSL.Shared;

namespace NMSL.Client.Services;

/// <summary>
/// Simple key=value settings at %APPDATA%\NMSLBattlefield\client.ini.
/// Password (if remembered) is DPAPI-encrypted for the current Windows user.
/// </summary>
public sealed class ClientSettings
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = ProtocolInfo.DefaultServerPort;
    public bool RememberUsername { get; set; } = true;
    public string Username { get; set; } = "";
    public bool RememberPassword { get; set; }
    /// <summary>Plain password held only in memory after load/decrypt; never written raw.</summary>
    public string RememberedPassword { get; set; } = "";

    /// <summary>
    /// Game install folder. Session + replay files under
    /// <c>GamePath\NMSLBattlefield\</c> (pure-inject layout).
    /// </summary>
    public string GamePath { get; set; } = @"E:\SteamLibrary\steamapps\common\Getting Over It";

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NMSLBattlefield");

    public static string FilePath => Path.Combine(Dir, "client.ini");

    public static ClientSettings Load()
    {
        var s = new ClientSettings();
        string? passwordBlob = null;
        try
        {
            if (!File.Exists(FilePath))
                return s;
            foreach (var line in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                string key = line.Substring(0, eq).Trim();
                string val = line.Substring(eq + 1).Trim();
                switch (key.ToLowerInvariant())
                {
                    case "host":
                        if (val.Length > 0) s.Host = val;
                        break;
                    case "port":
                        if (int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out int p) && p > 0 && p < 65536)
                            s.Port = p;
                        break;
                    case "rememberusername":
                        s.RememberUsername = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "username":
                        s.Username = val;
                        break;
                    case "rememberpassword":
                        s.RememberPassword = val == "1" || val.Equals("true", StringComparison.OrdinalIgnoreCase);
                        break;
                    case "passwordblob":
                        passwordBlob = val;
                        break;
                    case "gamepath":
                        if (val.Length > 0) s.GamePath = val;
                        break;
                }
            }
            if (s.RememberPassword && !string.IsNullOrEmpty(passwordBlob))
                s.RememberedPassword = Unprotect(passwordBlob) ?? "";
            if (!s.RememberPassword)
                s.RememberedPassword = "";
            // Remember password implies we need a username.
            if (s.RememberPassword)
                s.RememberUsername = true;
        }
        catch
        {
            // unreadable settings fall back to defaults
        }
        return s;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            if (RememberPassword)
                RememberUsername = true;
            var sb = new StringBuilder();
            sb.Append("host=").Append(Host).Append('\n');
            sb.Append("port=").Append(Port.ToString(CultureInfo.InvariantCulture)).Append('\n');
            sb.Append("rememberUsername=").Append(RememberUsername ? "1" : "0").Append('\n');
            sb.Append("username=").Append(RememberUsername ? Username : "").Append('\n');
            sb.Append("rememberPassword=").Append(RememberPassword ? "1" : "0").Append('\n');
            if (RememberPassword && !string.IsNullOrEmpty(RememberedPassword))
                sb.Append("passwordBlob=").Append(Protect(RememberedPassword) ?? "").Append('\n');
            else
                sb.Append("passwordBlob=\n");
            sb.Append("gamePath=").Append(GamePath).Append('\n');
            File.WriteAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // best effort
        }
    }

    private static string? Protect(string plain)
    {
        try
        {
            byte[] raw = Encoding.UTF8.GetBytes(plain ?? "");
            byte[] enc = ProtectedData.Protect(raw, optionalEntropy: Entropy, scope: DataProtectionScope.CurrentUser);
            return Convert.ToBase64String(enc);
        }
        catch
        {
            return null;
        }
    }

    private static string? Unprotect(string blob)
    {
        try
        {
            byte[] enc = Convert.FromBase64String(blob);
            byte[] raw = ProtectedData.Unprotect(enc, optionalEntropy: Entropy, scope: DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(raw);
        }
        catch
        {
            return null;
        }
    }

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("NMSL.Client.v1.password");
}
