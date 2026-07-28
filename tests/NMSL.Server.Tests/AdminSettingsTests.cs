using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// Settings tab backend: live room add/remove/edit through the hub (removed rooms kick
/// their members with a ServerNotice), live default-rules application, and server.ini
/// persistence roundtrips.
/// </summary>
public sealed class AdminSettingsTests
{
    // ---------- live rooms ----------

    [Fact]
    public void AddRoom_AppearsLive_AndIsJoinable()
    {
        using var f = new HubFixture();
        int id = f.Hub.AddRoom(new RoomConfig { Name = "Arena", MaxPlayers = 4, PosRateHz = 60, CollisionEnabled = true });
        Assert.Equal(2, id);
        Assert.Equal(2, f.Hub.RoomStatuses.Count);
        Assert.Equal(2, f.Config.Rooms.Count); // config stays in sync for persistence

        var (s, ch) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(s, new RoomJoinRequest { RoomId = id });
        var resp = ch.Last<RoomJoinResponse>();
        Assert.NotNull(resp);
        Assert.True(resp!.Ok, resp.Error);
        Assert.Equal("Arena", resp.Room.Name);
        Assert.Equal(60, resp.Room.PosRateHz);
        Assert.True(resp.Room.CollisionEnabled);
    }

    [Fact]
    public void RemoveRoom_KicksMembersWithNotice_ClosesGameConn()
    {
        using var f = new HubFixture();
        var (sPlat, chPlat) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(sPlat, new RoomJoinRequest { RoomId = 1 });
        var join = chPlat.Last<RoomJoinResponse>()!;
        Assert.True(join.Ok);

        // Bind the in-game connection too.
        var chGame = new FakeChannel();
        var sGame = f.Hub.OnConnected(chGame);
        f.Hub.OnMessage(sGame, new GameHello { GameToken = join.GameToken });
        Assert.True(chGame.Last<GameHelloAck>()!.Ok);

        Assert.True(f.Hub.RemoveRoom(1));

        // Platform gets a structured room_left notice so the client clears "IN ROOM"
        // (may also see an earlier admin-kick notice; Last is the leave fallback).
        var notice = chPlat.Last<ServerNotice>();
        Assert.NotNull(notice);
        Assert.True(
            notice!.Text.Contains("room_left:", StringComparison.Ordinal)
            || notice.Text.Contains("closed by an admin", StringComparison.OrdinalIgnoreCase),
            "expected room_left or admin close notice, got: " + notice.Text);
        Assert.True(chGame.Closed);
        Assert.Empty(f.Hub.RoomStatuses);
        Assert.Empty(f.Config.Rooms);

        // The removed room is no longer joinable.
        f.Hub.OnMessage(sPlat, new RoomJoinRequest { RoomId = 1 });
        Assert.Equal("no_such_room", chPlat.Last<RoomJoinResponse>()!.Error);
    }

    [Fact]
    public void EditRoom_KeepsId_KicksMembers_AppliesNewConfig()
    {
        using var f = new HubFixture();
        var (sPlat, chPlat) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(sPlat, new RoomJoinRequest { RoomId = 1 });
        Assert.True(chPlat.Last<RoomJoinResponse>()!.Ok);

        Assert.True(f.Hub.EditRoom(1, new RoomConfig { Name = "Rebuilt", MaxPlayers = 2, PosRateHz = 120, CollisionEnabled = true }));

        Assert.NotNull(chPlat.Last<ServerNotice>()); // evicted with a notice
        var status = Assert.Single(f.Hub.RoomStatuses);
        Assert.Equal(1, status.Id);
        Assert.Equal("Rebuilt", status.Name);
        Assert.Equal(0, status.PlayerCount);
        Assert.Equal(2, status.MaxPlayers);
        Assert.Equal(120, status.PosRateHz);
        Assert.True(status.CollisionEnabled);
        var cfg = Assert.Single(f.Config.Rooms);
        Assert.Equal("Rebuilt", cfg.Name);
    }

    // ---------- live defaults ----------

    [Fact]
    public void ApplyDefaults_AffectsConfig_ButNotInFlightMatches()
    {
        using var f = new HubFixture();
        var oldRules = f.Config.DefaultRules;

        f.Hub.ApplyDefaults(
            new MatchRules { TimeLimitSec = 600, CountdownSec = 3, PosRateHz = 120 },
            anticheatStrict: false, reconnectGraceSec: 10);

        Assert.NotSame(oldRules, f.Config.DefaultRules); // in-flight matches keep their instance
        Assert.Equal(600, f.Config.DefaultRules.TimeLimitSec);
        Assert.Equal(3, f.Config.DefaultRules.CountdownSec);
        Assert.Equal(120, f.Config.DefaultRules.PosRateHz);
        Assert.False(f.Config.AnticheatStrict);
        Assert.Equal(10, f.Config.ReconnectGraceSec);
        Assert.Contains(f.Admin.ListAudit(0, 10).Rows, a => a.Action == "settings");
    }

    // ---------- server.ini persistence ----------

    [Fact]
    public void ServerIni_Roundtrip_PreservesDefaultsAndRooms()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "server.ini");
        var config = new ServerConfig
        {
            Port = 25000,
            AdvertisedHost = "192.168.1.10",
            AnticheatStrict = false,
            ReconnectGraceSec = 45,
            DefaultRules = new MatchRules { TimeLimitSec = 900, CountdownSec = 7, PosRateHz = 60 },
            Rooms = new List<RoomConfig>
            {
                new() { Name = "Chill Zone", MaxPlayers = 12, PosRateHz = 20, CollisionEnabled = false },
                new() { Name = "Shove Pit", MaxPlayers = 4, PosRateHz = 120, CollisionEnabled = true },
            },
        };

        ServerIni.Save(config, path);
        var loaded = ServerIni.Load(path);

        Assert.Equal(25000, loaded.Port);
        Assert.Equal("192.168.1.10", loaded.AdvertisedHost);
        Assert.False(loaded.AnticheatStrict);
        Assert.Equal(45, loaded.ReconnectGraceSec);
        Assert.Equal(900, loaded.DefaultRules.TimeLimitSec);
        Assert.Equal(7, loaded.DefaultRules.CountdownSec);
        Assert.Equal(60, loaded.DefaultRules.PosRateHz);
        Assert.Equal(2, loaded.Rooms.Count);
        Assert.Equal("Chill Zone", loaded.Rooms[0].Name);
        Assert.Equal(12, loaded.Rooms[0].MaxPlayers);
        Assert.False(loaded.Rooms[0].CollisionEnabled);
        Assert.Equal("Shove Pit", loaded.Rooms[1].Name);
        Assert.Equal(4, loaded.Rooms[1].MaxPlayers);
        Assert.Equal(120, loaded.Rooms[1].PosRateHz);
        Assert.True(loaded.Rooms[1].CollisionEnabled);
    }

    [Fact]
    public void ServerIni_LegacyTwoKeyFile_LoadsWithDefaults()
    {
        using var dir = new TempDir();
        string path = Path.Combine(dir.Path, "server.ini");
        File.WriteAllText(path, "port=24999\nadvertisedHost=10.0.0.5\nunknownKey=whatever\n");

        var loaded = ServerIni.Load(path);
        Assert.Equal(24999, loaded.Port);
        Assert.Equal("10.0.0.5", loaded.AdvertisedHost);
        // Everything else keeps its defaults, including the single Free Roam room.
        Assert.True(loaded.AnticheatStrict);
        Assert.Equal(1800, loaded.DefaultRules.TimeLimitSec);
        var room = Assert.Single(loaded.Rooms);
        Assert.Equal("Free Roam", room.Name);
    }

    [Fact]
    public void ServerIni_MissingFile_YieldsDefaults()
    {
        using var dir = new TempDir();
        var loaded = ServerIni.Load(Path.Combine(dir.Path, "does-not-exist.ini"));
        Assert.Equal(NMSL.Shared.ProtocolInfo.DefaultServerPort, loaded.Port);
        Assert.Single(loaded.Rooms);
    }
}
