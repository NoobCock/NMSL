using System.Globalization;
using System.Text;
using NMSL.Shared.Dto;

namespace NMSL.Server.Core;

/// <summary>
/// server.ini persistence (key=value, one per line) for the admin-editable parts of
/// <see cref="ServerConfig"/>. Extends the original two-key format (port, advertisedHost)
/// additively: unknown keys are ignored, a missing/unreadable file yields defaults, and
/// rooms are numbered blocks (room.1.name=..., room.1.maxPlayers=..., ...).
/// </summary>
public static class ServerIni
{
    /// <summary>Next to the server executable (not AppData).</summary>
    public static string DefaultPath => Path.Combine(AppContext.BaseDirectory, "server.ini");

    /// <summary>Loads settings into a fresh ServerConfig (DataDir keeps its default).</summary>
    public static ServerConfig Load(string? path = null)
    {
        var config = new ServerConfig();
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
                return config;

            var rooms = new SortedDictionary<int, RoomConfig>();
            bool anyRoomKey = false;
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0)
                    continue;
                string key = line[..eq].Trim();
                string value = line[(eq + 1)..].Trim();
                string lower = key.ToLowerInvariant();
                switch (lower)
                {
                    case "port":
                        if (TryInt(value, out int port) && port is >= 0 and <= 65535)
                            config.Port = port;
                        break;
                    case "advertisedhost":
                        if (value.Length > 0)
                            config.AdvertisedHost = value;
                        break;
                    case "timelimitsec":
                        if (TryInt(value, out int tl) && tl >= 0)
                            config.DefaultRules.TimeLimitSec = tl;
                        break;
                    case "countdownsec":
                        if (TryInt(value, out int cd) && cd is >= 0 and <= 60)
                            config.DefaultRules.CountdownSec = cd;
                        break;
                    case "posratehz":
                        if (TryInt(value, out int hz) && hz is > 0 and <= 255)
                            config.DefaultRules.PosRateHz = (byte)hz;
                        break;
                    case "anticheatstrict":
                        if (TryBool(value, out bool strict))
                            config.AnticheatStrict = strict;
                        break;
                    case "reconnectgracesec":
                        if (TryInt(value, out int grace) && grace >= 0)
                            config.ReconnectGraceSec = grace;
                        break;
                    default:
                        if (lower.StartsWith("room.", StringComparison.Ordinal))
                        {
                            anyRoomKey = true;
                            ParseRoomKey(rooms, lower, value);
                        }
                        break;
                }
            }
            // A legacy file with no room keys keeps the default single Free Roam room.
            if (anyRoomKey)
                config.Rooms = rooms.Values.ToList();
        }
        catch
        {
            // Unreadable settings file: fall back to defaults.
        }
        return config;
    }

    private static void ParseRoomKey(SortedDictionary<int, RoomConfig> rooms, string lowerKey, string value)
    {
        // room.<n>.<field>
        string[] parts = lowerKey.Split('.');
        if (parts.Length != 3 || !TryInt(parts[1], out int n) || n < 1)
            return;
        if (!rooms.TryGetValue(n, out var room))
            rooms[n] = room = new RoomConfig();
        switch (parts[2])
        {
            case "name":
                if (value.Length > 0)
                    room.Name = value;
                break;
            case "maxplayers":
                if (TryInt(value, out int max) && max is >= 1 and <= 255)
                    room.MaxPlayers = max;
                break;
            case "posratehz":
                if (TryInt(value, out int hz) && hz is > 0 and <= 255)
                    room.PosRateHz = (byte)hz;
                break;
            case "collision":
                if (TryBool(value, out bool col))
                    room.CollisionEnabled = col;
                break;
        }
    }

    public static void Save(ServerConfig config, string? path = null)
    {
        path ??= DefaultPath;
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        Append(sb, "port", config.Port);
        sb.Append("advertisedHost=").Append(config.AdvertisedHost).Append('\n');
        Append(sb, "timeLimitSec", config.DefaultRules.TimeLimitSec);
        Append(sb, "countdownSec", config.DefaultRules.CountdownSec);
        Append(sb, "posRateHz", config.DefaultRules.PosRateHz);
        sb.Append("anticheatStrict=").Append(config.AnticheatStrict ? "true" : "false").Append('\n');
        Append(sb, "reconnectGraceSec", config.ReconnectGraceSec);
        int n = 1;
        foreach (var room in config.Rooms)
        {
            sb.Append($"room.{n}.name=").Append(room.Name.Replace('\n', ' ').Replace('\r', ' ')).Append('\n');
            Append(sb, $"room.{n}.maxPlayers", room.MaxPlayers);
            Append(sb, $"room.{n}.posRateHz", room.PosRateHz);
            sb.Append($"room.{n}.collision=").Append(room.CollisionEnabled ? "true" : "false").Append('\n');
            n++;
        }
        File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
    }

    private static void Append(StringBuilder sb, string key, long value)
        => sb.Append(key).Append('=').Append(value.ToString(CultureInfo.InvariantCulture)).Append('\n');

    private static bool TryInt(string s, out int value)
        => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryBool(string s, out bool value)
    {
        switch (s.ToLowerInvariant())
        {
            case "true" or "1" or "yes" or "on":
                value = true;
                return true;
            case "false" or "0" or "no" or "off":
                value = false;
                return true;
            default:
                value = false;
                return false;
        }
    }
}
