using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

public class ChallengeTests
{
    private static long SeedSpeedrunReplay(HubFixture f, long playerId, long timeMs)
        => f.Db.InsertReplay(playerId, (byte)GameMode.Speedrun, "seeded", timeMs, Math.Max(timeMs, 0), "", f.Clock.UnixMs);

    private static (ClientSession S, FakeChannel Ch, long Id) Player(HubFixture f, string name)
    {
        var (s, ch) = f.ConnectPlatform(name);
        return (s, ch, f.Db.GetPlayerByUsername(name)!.Id);
    }

    private static ChallengeCreateResponse Create(HubFixture f, ClientSession from, FakeChannel fromCh, string target, long replayId = -1)
    {
        f.Hub.OnMessage(from, new ChallengeCreateRequest { TargetUsername = target, ReplayId = replayId });
        var resp = fromCh.Last<ChallengeCreateResponse>();
        Assert.NotNull(resp);
        return resp;
    }

    private static ChallengeRespondResponse Respond(HubFixture f, ClientSession who, FakeChannel ch, long id, bool accept)
    {
        f.Hub.OnMessage(who, new ChallengeRespondRequest { ChallengeId = id, Accept = accept });
        var resp = ch.Last<ChallengeRespondResponse>();
        Assert.NotNull(resp);
        return resp;
    }

    /// <summary>Connects a fake game conn for an accepted challenge and drives it to Running.</summary>
    private static (ClientSession Game, FakeChannel GameCh) StartChallengeRun(HubFixture f, ChallengeRespondResponse accept)
    {
        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = accept.GameToken, ModVersion = "test" });
        var ack = gch.Last<GameHelloAck>();
        Assert.NotNull(ack);
        Assert.True(ack.Ok, ack.Error);
        Assert.Equal(GameMode.Speedrun, ack.Mode);
        Assert.Equal(accept.SessionId, ack.ContextId);
        f.Hub.OnMessage(gs, new GameReadyMsg());
        f.Hub.OnMessage(gs, new RunAttemptReset());
        return (gs, gch);
    }

    private static void FinishChallengeRun(HubFixture f, ClientSession game, string sessionId, long timeMs)
    {
        f.Hub.OnMessage(game, new RunFinished { TimeMs = timeMs, FinalAltitude = 480f });
        f.Hub.OnMessage(game, new ReplayUpload
        {
            ContextId = sessionId,
            Mode = GameMode.Speedrun,
            DurationMs = timeMs,
            TimeMs = timeMs,
            GzData = ReplayFormatTests.MakeReplay(30, timeMs).ToGzipBytes(),
        });
    }

    // ---------- create ----------

    [Fact]
    public void Create_WithBestReplay_PersistsAndNotifiesTarget()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (_, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 120_000);
        long bestReplay = SeedSpeedrunReplay(f, aliceId, 90_000); // faster => the "best" one

        var resp = Create(f, a, ach, "bob"); // ReplayId -1 = best speedrun replay
        Assert.True(resp.Ok, resp.Error);
        Assert.NotNull(resp.Challenge);
        Assert.Equal("alice", resp.Challenge.FromUsername);
        Assert.Equal("bob", resp.Challenge.ToUsername);
        Assert.Equal(bestReplay, resp.Challenge.ReplayId);
        Assert.Equal(90_000, resp.Challenge.TargetTimeMs);
        Assert.Equal(ChallengeState.Pending, resp.Challenge.State);
        Assert.Equal(-1, resp.Challenge.ResultTimeMs);

        var notify = bch.Last<ChallengeNotify>();
        Assert.NotNull(notify);
        Assert.Equal(resp.Challenge.Id, notify.Challenge.Id);
        Assert.Equal(ChallengeState.Pending, notify.Challenge.State);

        var row = f.Db.GetChallenge(resp.Challenge.Id);
        Assert.NotNull(row);
        Assert.Equal((byte)ChallengeState.Pending, row.State);
        Assert.Equal(90_000, row.TargetTimeMs);
    }

    [Fact]
    public void Create_ValidationErrors()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (_, _, bobId) = Player(f, "bob");

        Assert.Equal("no_such_player", Create(f, a, ach, "ghost").Error);
        Assert.Equal("self_challenge", Create(f, a, ach, "alice").Error);
        Assert.Equal("no_replay", Create(f, a, ach, "bob").Error); // -1 with no speedrun replays
        Assert.Equal("no_replay", Create(f, a, ach, "bob", 9999).Error); // nonexistent id

        long bobsReplay = SeedSpeedrunReplay(f, bobId, 80_000);
        Assert.Equal("not_yours", Create(f, a, ach, "bob", bobsReplay).Error);

        long unfinished = SeedSpeedrunReplay(f, aliceId, -1);
        Assert.Equal("replay_not_finished", Create(f, a, ach, "bob", unfinished).Error);
    }

    // ---------- list ----------

    [Fact]
    public void List_BothDirections_NewestFirst()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, bobId) = Player(f, "bob");
        var (c, cch, carolId) = Player(f, "carol");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        SeedSpeedrunReplay(f, bobId, 85_000);
        SeedSpeedrunReplay(f, carolId, 80_000);

        long first = Create(f, a, ach, "bob").Challenge.Id; // alice -> bob
        f.Clock.Advance(1000);
        long second = Create(f, b, bch, "alice").Challenge.Id; // bob -> alice
        f.Clock.Advance(1000);
        Create(f, c, cch, "bob"); // carol -> bob: not alice's business

        f.Hub.OnMessage(a, new ChallengeListRequest());
        var list = ach.Last<ChallengeListResponse>();
        Assert.NotNull(list);
        Assert.Equal(2, list.Challenges.Count);
        Assert.Equal(second, list.Challenges[0].Id); // newest first
        Assert.Equal(first, list.Challenges[1].Id);
    }

    // ---------- respond ----------

    [Fact]
    public void Respond_ValidationErrors()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;

        Assert.Equal("challenge_gone", Respond(f, b, bch, 4242, true).Error);
        Assert.Equal("not_yours", Respond(f, a, ach, id, true).Error); // the challenger can't accept it

        Assert.True(Respond(f, b, bch, id, false).Ok); // decline...
        Assert.Equal("not_pending", Respond(f, b, bch, id, true).Error); // ...then it's no longer pending
    }

    [Fact]
    public void Decline_PersistsAndNotifiesChallenger()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;

        var resp = Respond(f, b, bch, id, accept: false);
        Assert.True(resp.Ok, resp.Error);
        Assert.Equal(id, resp.ChallengeId);
        Assert.Equal((byte)ChallengeState.Declined, f.Db.GetChallenge(id)!.State);

        var notify = ach.Last<ChallengeNotify>();
        Assert.NotNull(notify);
        Assert.Equal(ChallengeState.Declined, notify.Challenge.State);
    }

    [Fact]
    public void Accept_CreatesBoundSpeedrunSession()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        long replayId = SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;

        var resp = Respond(f, b, bch, id, accept: true);
        Assert.True(resp.Ok, resp.Error);
        Assert.Equal(id, resp.ChallengeId);
        Assert.NotEmpty(resp.SessionId);
        Assert.NotEmpty(resp.GameToken);
        Assert.Equal(f.Config.AdvertisedHost, resp.ServerHost);
        Assert.Equal(f.Hub.AdvertisedPort, resp.ServerPort);
        Assert.Equal(replayId, resp.ReplayId);
        Assert.Equal(90_000, resp.TargetTimeMs);
        Assert.Equal((byte)ChallengeState.Accepted, f.Db.GetChallenge(id)!.State);

        // The token binds a real speedrun session.
        StartChallengeRun(f, resp);
    }

    // ---------- completion ----------

    [Fact]
    public void Complete_FasterThanTarget_IsBeaten()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;
        var accept = Respond(f, b, bch, id, accept: true);
        var (game, gch) = StartChallengeRun(f, accept);

        FinishChallengeRun(f, game, accept.SessionId, 80_000);

        // Normal speedrun handling still applies.
        var runAck = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(runAck);
        Assert.True(runAck.Ok);

        // Runner's game conn + both platform conns get the result; challenger also gets a notify.
        foreach (var ch in new[] { gch, bch, ach })
        {
            var result = ch.Last<ChallengeResultMsg>();
            Assert.NotNull(result);
            Assert.Equal(id, result.ChallengeId);
            Assert.True(result.Beaten);
            Assert.Equal(80_000, result.YourTimeMs);
            Assert.Equal(90_000, result.TargetTimeMs);
        }
        var notify = ach.Last<ChallengeNotify>();
        Assert.NotNull(notify);
        Assert.Equal(ChallengeState.CompletedBeaten, notify.Challenge.State);
        Assert.Equal(80_000, notify.Challenge.ResultTimeMs);

        var row = f.Db.GetChallenge(id)!;
        Assert.Equal((byte)ChallengeState.CompletedBeaten, row.State);
        Assert.Equal(80_000, row.ResultTimeMs);
    }

    [Fact]
    public void Complete_SlowerThanTarget_IsFailed()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;
        var accept = Respond(f, b, bch, id, accept: true);
        var (game, gch) = StartChallengeRun(f, accept);

        FinishChallengeRun(f, game, accept.SessionId, 100_000);

        var result = gch.Last<ChallengeResultMsg>();
        Assert.NotNull(result);
        Assert.False(result.Beaten);
        Assert.Equal(100_000, result.YourTimeMs);
        var row = f.Db.GetChallenge(id)!;
        Assert.Equal((byte)ChallengeState.CompletedFailed, row.State);
        Assert.Equal(100_000, row.ResultTimeMs);
    }

    // ---------- abort / revert ----------

    [Fact]
    public void AbortedRun_RevertsChallengeToPending_AndIsRetryable()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;
        var accept = Respond(f, b, bch, id, accept: true);
        var (game, _) = StartChallengeRun(f, accept);

        f.Hub.OnMessage(game, new RunAborted { Reason = "quit" });
        var row = f.Db.GetChallenge(id)!;
        Assert.Equal((byte)ChallengeState.Pending, row.State);
        Assert.Equal(-1, row.ResultTimeMs);

        // Retry: accept again, disconnect the game mid-run -> pending again once the
        // reconnect grace window runs out.
        var accept2 = Respond(f, b, bch, id, accept: true);
        Assert.True(accept2.Ok, accept2.Error);
        var (game2, _) = StartChallengeRun(f, accept2);
        f.Hub.OnDisconnected(game2);
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L + 1);
        f.Hub.Tick();
        Assert.Equal((byte)ChallengeState.Pending, f.Db.GetChallenge(id)!.State);

        // Third try completes.
        var accept3 = Respond(f, b, bch, id, accept: true);
        var (game3, gch3) = StartChallengeRun(f, accept3);
        FinishChallengeRun(f, game3, accept3.SessionId, 70_000);
        Assert.True(gch3.Last<ChallengeResultMsg>()!.Beaten);
        Assert.Equal((byte)ChallengeState.CompletedBeaten, f.Db.GetChallenge(id)!.State);
    }

    [Fact]
    public void ReplayTimeout_RevertsChallenge_AndSetsAckErrorCode()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;
        var accept = Respond(f, b, bch, id, accept: true);
        var (game, gch) = StartChallengeRun(f, accept);

        f.Hub.OnMessage(game, new RunFinished { TimeMs = 80_000 });
        f.Clock.Advance(f.Config.ReplayWaitSec * 1000L + 1);
        f.Hub.Tick();

        var ack = gch.Last<SpeedrunResultAck>()!;
        Assert.False(ack.Ok);
        Assert.Equal("replay_timeout", ack.Error);
        Assert.Equal((byte)ChallengeState.Pending, f.Db.GetChallenge(id)!.State);
    }

    // ---------- expiry ----------

    [Fact]
    public void PendingChallenges_ExpireAfterSevenDays()
    {
        using var f = new HubFixture();
        var (a, ach, aliceId) = Player(f, "alice");
        var (b, bch, _) = Player(f, "bob");
        SeedSpeedrunReplay(f, aliceId, 90_000);
        long id = Create(f, a, ach, "bob").Challenge.Id;

        f.Clock.Advance(7L * 24 * 3600 * 1000 - 1000);
        f.Hub.Tick();
        Assert.Equal((byte)ChallengeState.Pending, f.Db.GetChallenge(id)!.State); // not yet

        f.Clock.Advance(2000 + 60_000); // past 7 days (plus the once-a-minute check throttle)
        f.Hub.Tick();
        Assert.Equal((byte)ChallengeState.Expired, f.Db.GetChallenge(id)!.State);

        Assert.Equal("not_pending", Respond(f, b, bch, id, true).Error);
    }

    // ---------- broadcast ----------

    [Fact]
    public void Broadcast_ReachesPlatformConnectionsOnly()
    {
        using var f = new HubFixture();
        var (_, ach, _) = Player(f, "alice");
        var (bp, bch, _) = Player(f, "bob");

        // A game connection must not receive notices — only platform conns do.
        f.Hub.OnMessage(bp, new SpeedrunStartRequest());
        var start = bch.Last<SpeedrunStartResponse>()!;
        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = start.GameToken });
        Assert.True(gch.Last<GameHelloAck>()!.Ok);

        int n = f.Hub.Broadcast("maintenance at midnight", NoticeLevel.Warning);
        Assert.Equal(2, n);
        var notice = ach.Last<ServerNotice>();
        Assert.NotNull(notice);
        Assert.Equal(NoticeLevel.Warning, notice.Level);
        Assert.Equal("maintenance at midnight", notice.Text);
        Assert.NotNull(bch.Last<ServerNotice>());
        Assert.Null(gch.Last<ServerNotice>());
    }
}
