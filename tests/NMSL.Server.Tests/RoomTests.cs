using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>v5 free-roam rooms: join validation, roster pushes, pos fan-out, leave paths.</summary>
public sealed class RoomTests
{
    private static HubFixture NewFixture(int maxPlayers = 4, byte rateHz = 60, bool collision = true)
        => new(c => c.Rooms = new List<RoomConfig>
        {
            new() { Name = "Test Roam", MaxPlayers = maxPlayers, PosRateHz = rateHz, CollisionEnabled = collision },
        });

    private static (ClientSession Session, FakeChannel Channel, RoomJoinResponse Resp) JoinRoom(
        HubFixture f, string name, int roomId = 1)
    {
        var (s, ch) = f.ConnectPlatform(name);
        f.Hub.OnMessage(s, new RoomJoinRequest { RoomId = roomId });
        var resp = ch.Last<RoomJoinResponse>();
        Assert.NotNull(resp);
        return (s, ch, resp!);
    }

    private static (ClientSession Game, FakeChannel GameCh) ConnectGame(HubFixture f, string token)
    {
        var ch = new FakeChannel();
        var s = f.Hub.OnConnected(ch);
        f.Hub.OnMessage(s, new GameHello { GameToken = token });
        var ack = ch.Last<GameHelloAck>();
        Assert.NotNull(ack);
        Assert.True(ack!.Ok, "game hello failed: " + ack.Error);
        return (s, ch);
    }

    /// <summary>Full member: platform join + game hello.</summary>
    private static (ClientSession Plat, FakeChannel PlatCh, ClientSession Game, FakeChannel GameCh) Enter(
        HubFixture f, string name)
    {
        var (plat, platCh, resp) = JoinRoom(f, name);
        Assert.True(resp.Ok, "room join failed: " + resp.Error);
        var (game, gameCh) = ConnectGame(f, resp.GameToken);
        return (plat, platCh, game, gameCh);
    }

    // ---------- listing / join validation ----------

    [Fact]
    public void RoomList_ReturnsConfiguredRooms()
    {
        using var f = NewFixture(maxPlayers: 6, rateHz: 120, collision: true);
        var (s, ch) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(s, new RoomListRequest());
        var resp = ch.Last<RoomListResponse>();
        Assert.NotNull(resp);
        var room = Assert.Single(resp!.Rooms);
        Assert.Equal(1, room.Id);
        Assert.Equal("Test Roam", room.Name);
        Assert.Equal(0, room.PlayerCount);
        Assert.Equal(6, room.MaxPlayers);
        Assert.Equal(120, room.PosRateHz);
        Assert.True(room.CollisionEnabled);
    }

    [Fact]
    public void DefaultConfig_HasOneFreeRoamRoom()
    {
        using var f = new HubFixture();
        var status = Assert.Single(f.Hub.RoomStatuses);
        Assert.Equal("Free Roam", status.Name);
        Assert.Equal(0, status.PlayerCount);
        Assert.Equal(8, status.MaxPlayers);
    }

    [Fact]
    public void Join_UnknownRoom_Rejected()
    {
        using var f = NewFixture();
        var (_, _, resp) = JoinRoom(f, "alice", roomId: 999);
        Assert.False(resp.Ok);
        Assert.Equal("no_such_room", resp.Error);
    }

    [Fact]
    public void Join_Succeeds_WithTokenAndRoomSnapshot()
    {
        using var f = NewFixture();
        var (_, _, resp) = JoinRoom(f, "alice");
        Assert.True(resp.Ok);
        Assert.NotEqual("", resp.GameToken);
        Assert.NotNull(resp.Room);
        Assert.Equal(1, resp.Room!.PlayerCount); // the joiner is counted
        Assert.Equal(4, resp.Room.MaxPlayers);
        Assert.Equal("127.0.0.1", resp.ServerHost);
    }

    [Fact]
    public void Join_Twice_Rejected_AlreadyInRoom()
    {
        using var f = NewFixture();
        var (s, ch, first) = JoinRoom(f, "alice");
        Assert.True(first.Ok);
        f.Hub.OnMessage(s, new RoomJoinRequest { RoomId = 1 });
        var second = ch.Last<RoomJoinResponse>();
        Assert.False(second!.Ok);
        Assert.Equal("already_in_room", second.Error);
    }

    [Fact]
    public void Join_FullRoom_Rejected()
    {
        using var f = NewFixture(maxPlayers: 2);
        Assert.True(JoinRoom(f, "alice").Resp.Ok);
        Assert.True(JoinRoom(f, "bob").Resp.Ok);
        var (_, _, resp) = JoinRoom(f, "carol");
        Assert.False(resp.Ok);
        Assert.Equal("room_full", resp.Error);
    }

    // ---------- game hello + roster ----------

    [Fact]
    public void GameHello_AcksFreeRoam_WithRoomRules()
    {
        using var f = NewFixture(rateHz: 120);
        var (_, _, resp) = JoinRoom(f, "alice");
        var (_, gameCh) = ConnectGame(f, resp.GameToken);

        var ack = gameCh.Last<GameHelloAck>()!;
        Assert.Equal(GameMode.FreeRoam, ack.Mode);
        Assert.Equal("1", ack.ContextId);
        Assert.Equal("alice", ack.YourName);
        // FreeRoam: OpponentName carries the live room display name for the tablist.
        Assert.False(string.IsNullOrEmpty(ack.OpponentName));
        Assert.Equal(120, ack.Rules.PosRateHz);
        Assert.True(ack.Rules.GhostVisible);
        Assert.Equal(0, ack.Rules.CountdownSec);
        Assert.Equal(0, ack.Rules.TimeLimitSec);

        // The first member's roster has no peers (receiver excluded).
        var roster = gameCh.Last<RoomRoster>();
        Assert.NotNull(roster);
        Assert.Equal(1, roster!.RoomId);
        Assert.Empty(roster.Peers);
    }

    [Fact]
    public void SecondJoin_PushesRosterToJoinerAndExistingMembers()
    {
        using var f = NewFixture();
        var (_, _, _, aGameCh) = Enter(f, "alice");
        var (_, _, _, bGameCh) = Enter(f, "bob");

        // Bob (peer 1) sees exactly alice (peer 0).
        var bRoster = bGameCh.Last<RoomRoster>()!;
        var bPeer = Assert.Single(bRoster.Peers);
        Assert.Equal(0, bPeer.PeerId);
        Assert.Equal("alice", bPeer.Username);

        // Alice got an updated roster listing exactly bob — never herself.
        var aRoster = aGameCh.Last<RoomRoster>()!;
        var aPeer = Assert.Single(aRoster.Peers);
        Assert.Equal(1, aPeer.PeerId);
        Assert.Equal("bob", aPeer.Username);
    }

    // ---------- pos fan-out ----------

    [Fact]
    public void PosUpdate_FansOut_ToEveryOtherMember_NotTheSender()
    {
        using var f = NewFixture();
        var (_, _, aGame, aGameCh) = Enter(f, "alice");
        var (_, _, _, bGameCh) = Enter(f, "bob");
        var (_, _, _, cGameCh) = Enter(f, "carol");

        f.Hub.OnMessage(aGame, new PosUpdate { T = 1.5f, PotX = 2f, PotY = 3f, PotRotDeg = 45f, HammerX = 4f, HammerY = 5f });

        foreach (var ch in new[] { bGameCh, cGameCh })
        {
            var pos = Assert.Single(ch.All<RoomPeerPos>());
            Assert.Equal(0, pos.PeerId); // alice's slot
            Assert.Equal(1.5f, pos.T);
            Assert.Equal(2f, pos.PotX);
            Assert.Equal(45f, pos.PotRotDeg);
            Assert.Equal(5f, pos.HammerY);
        }
        Assert.Empty(aGameCh.All<RoomPeerPos>());
    }

    // ---------- leave paths ----------

    [Fact]
    public void Leave_ByPlatformRequest_NotifiesAndClosesGameConn()
    {
        using var f = NewFixture();
        var (aPlat, _, _, aGameCh) = Enter(f, "alice");
        var (_, _, _, bGameCh) = Enter(f, "bob");

        f.Hub.OnMessage(aPlat, new RoomLeaveRequest());

        var left = Assert.Single(bGameCh.All<RoomPeerLeft>());
        Assert.Equal(0, left.PeerId);
        Assert.Empty(bGameCh.Last<RoomRoster>()!.Peers);
        Assert.True(aGameCh.Closed);
        Assert.Equal(1, f.Hub.RoomStatuses[0].PlayerCount);
    }

    [Fact]
    public void Leave_ByPlatformDisconnect_RemovesMember()
    {
        using var f = NewFixture();
        var (aPlat, _, aGame, _) = Enter(f, "alice");
        var (_, _, _, bGameCh) = Enter(f, "bob");

        f.Hub.OnDisconnected(aPlat);

        var left = Assert.Single(bGameCh.All<RoomPeerLeft>());
        Assert.Equal(0, left.PeerId);
        Assert.Equal(1, f.Hub.RoomStatuses[0].PlayerCount);

        // The (closed) game connection dropping afterwards must not double-notify.
        f.Hub.OnDisconnected(aGame);
        Assert.Single(bGameCh.All<RoomPeerLeft>());
    }

    [Fact]
    public void Leave_ByGameDisconnect_RemovesMember_AndAllowsRejoin()
    {
        using var f = NewFixture();
        var (aPlat, aPlatCh, aGame, _) = Enter(f, "alice");
        var (_, _, _, bGameCh) = Enter(f, "bob");

        f.Hub.OnDisconnected(aGame);

        var left = Assert.Single(bGameCh.All<RoomPeerLeft>());
        Assert.Equal(0, left.PeerId);
        Assert.Equal(1, f.Hub.RoomStatuses[0].PlayerCount);

        // Casual room: the same account can immediately join again.
        f.Hub.OnMessage(aPlat, new RoomJoinRequest { RoomId = 1 });
        Assert.True(aPlatCh.Last<RoomJoinResponse>()!.Ok);
    }

    [Fact]
    public void Leave_InvalidatesUnusedToken()
    {
        using var f = NewFixture();
        var (aPlat, _, resp) = JoinRoom(f, "alice");
        Assert.True(resp.Ok);
        f.Hub.OnMessage(aPlat, new RoomLeaveRequest());

        var gameCh = new FakeChannel();
        var game = f.Hub.OnConnected(gameCh);
        f.Hub.OnMessage(game, new GameHello { GameToken = resp.GameToken });
        var ack = gameCh.Last<GameHelloAck>()!;
        Assert.False(ack.Ok);
        Assert.Equal("bad_token", ack.Error);
    }

    [Fact]
    public void FreedSlot_IsReusedByTheNextJoiner()
    {
        using var f = NewFixture();
        var (aPlat, _, _, _) = Enter(f, "alice"); // peer 0
        var (_, _, _, bGameCh) = Enter(f, "bob"); // peer 1

        f.Hub.OnMessage(aPlat, new RoomLeaveRequest());
        var (_, _, _, cGameCh) = Enter(f, "carol");

        // Carol took alice's freed slot 0; bob's roster shows exactly her there.
        var bPeer = Assert.Single(bGameCh.Last<RoomRoster>()!.Peers);
        Assert.Equal(0, bPeer.PeerId);
        Assert.Equal("carol", bPeer.Username);
        var cPeer = Assert.Single(cGameCh.Last<RoomRoster>()!.Peers);
        Assert.Equal(1, cPeer.PeerId);
        Assert.Equal("bob", cPeer.Username);
    }

    // ---------- room vs scored modes ----------

    [Fact]
    public void RoomMember_CannotQueueForDuel()
    {
        using var f = NewFixture();
        var (aPlat, aPlatCh, _, _) = Enter(f, "alice");

        f.Hub.OnMessage(aPlat, new QueueJoinRequest { Mode = GameMode.Duel });

        var err = aPlatCh.Last<ErrorMsg>();
        Assert.NotNull(err);
        Assert.Equal("in_room", err!.Code);
        Assert.Empty(f.Hub.QueueEntries);
    }

    [Fact]
    public void QueuedPlayer_CannotJoinRoom()
    {
        using var f = NewFixture();
        var (s, ch) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(s, new QueueJoinRequest { Mode = GameMode.Duel });
        Assert.True(ch.Last<QueueStatus>()!.InQueue);

        f.Hub.OnMessage(s, new RoomJoinRequest { RoomId = 1 });
        var resp = ch.Last<RoomJoinResponse>()!;
        Assert.False(resp.Ok);
        Assert.Equal("busy", resp.Error);
    }

    [Fact]
    public void PlayerInSpeedrunSession_CannotJoinRoom()
    {
        using var f = NewFixture();
        var (s, ch) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(s, new SpeedrunStartRequest());
        Assert.True(ch.Last<SpeedrunStartResponse>()!.Ok);

        f.Hub.OnMessage(s, new RoomJoinRequest { RoomId = 1 });
        var resp = ch.Last<RoomJoinResponse>()!;
        Assert.False(resp.Ok);
        Assert.Equal("busy", resp.Error);
    }

    [Fact]
    public void RoomMember_CannotStartSpeedrun()
    {
        using var f = NewFixture();
        var (aPlat, aPlatCh, _, _) = Enter(f, "alice");

        f.Hub.OnMessage(aPlat, new SpeedrunStartRequest());

        var resp = aPlatCh.Last<SpeedrunStartResponse>()!;
        Assert.False(resp.Ok);
        Assert.Equal("in_room", resp.Error);
    }

    // ---------- scored messages are meaningless in free roam ----------

    [Fact]
    public void ProgressFinishAndAbort_FromRoomConn_AreIgnoredSilently()
    {
        using var f = NewFixture();
        var (_, _, aGame, aGameCh) = Enter(f, "alice");
        var (_, _, _, bGameCh) = Enter(f, "bob");

        f.Hub.OnMessage(aGame, new ProgressUpdate { MaxAltitude = 50f, ZoneIndex = 3 });
        f.Hub.OnMessage(aGame, new RunFinished { TimeMs = 123_456, FinalAltitude = 300f });
        f.Hub.OnMessage(aGame, new RunAborted { Reason = "quit" });

        Assert.Empty(aGameCh.All<ErrorMsg>());
        Assert.Empty(bGameCh.All<OpponentProgress>());
        Assert.Empty(bGameCh.All<OpponentFinished>());
        Assert.Empty(bGameCh.All<RoomPeerLeft>());
        Assert.Equal(2, f.Hub.RoomStatuses[0].PlayerCount); // alice is still in
    }
}
