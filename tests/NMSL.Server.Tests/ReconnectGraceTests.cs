using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// Phase-10 reconnect grace: a game connection that drops mid-session may re-hello with
/// its original token within ServerConfig.ReconnectGraceSec before forfeit/abort.
/// </summary>
public class ReconnectGraceTests
{
    private sealed record RunningDuel(
        HubFixture F,
        ClientSession P1, FakeChannel C1,
        ClientSession P2, FakeChannel C2,
        string MatchId,
        ClientSession G1, FakeChannel GC1, string Token1,
        ClientSession G2, FakeChannel GC2, string Token2);

    /// <summary>Queue, pair, accept, hello, ready and countdown two players into a Running duel.</summary>
    private static RunningDuel ToRunningDuel(HubFixture f)
    {
        var (p1, c1) = f.ConnectPlatform("alice");
        var (p2, c2) = f.ConnectPlatform("bob");
        f.Hub.OnMessage(p1, new QueueJoinRequest { Mode = GameMode.Duel });
        f.Hub.OnMessage(p2, new QueueJoinRequest { Mode = GameMode.Duel });
        f.Hub.Tick();
        string matchId = c1.Last<MatchFound>()!.MatchId;
        f.Hub.OnMessage(p1, new MatchAccept { MatchId = matchId });
        f.Hub.OnMessage(p2, new MatchAccept { MatchId = matchId });
        string token1 = c1.Last<MatchLaunch>()!.GameToken;
        string token2 = c2.Last<MatchLaunch>()!.GameToken;

        var (g1, gc1) = ConnectGame(f, token1);
        var (g2, gc2) = ConnectGame(f, token2);
        f.Hub.OnMessage(g1, new GameReadyMsg());
        f.Hub.OnMessage(g2, new GameReadyMsg());
        f.Hub.OnMessage(g1, new RunAttemptReset());
        f.Hub.OnMessage(g2, new RunAttemptReset());
        return new RunningDuel(f, p1, c1, p2, c2, matchId, g1, gc1, token1, g2, gc2, token2);
    }

    private static (ClientSession, FakeChannel) ConnectGame(HubFixture f, string token)
    {
        var ch = new FakeChannel();
        var s = f.Hub.OnConnected(ch);
        f.Hub.OnMessage(s, new GameHello { GameToken = token, ModVersion = "test" });
        var ack = ch.Last<GameHelloAck>();
        Assert.NotNull(ack);
        Assert.True(ack.Ok, ack.Error);
        return (s, ch);
    }

    // ---------- duels ----------

    [Fact]
    public void DuelDrop_ReHelloWithinGrace_ResumesAndCompletes()
    {
        using var f = new HubFixture();
        var d = ToRunningDuel(f);

        f.Hub.OnDisconnected(d.G2);

        // No forfeit: the match stays Running and the opponent keeps playing.
        Assert.Null(d.GC1.Last<MatchEnd>());
        var active = Assert.Single(f.Hub.ActiveMatches);
        Assert.Equal("Running", active.State);

        // Relay to the dead side is simply dropped.
        int before = d.GC2.All<OpponentPos>().Count;
        f.Hub.OnMessage(d.G1, new PosUpdate { PotY = 12f });
        Assert.Equal(before, d.GC2.All<OpponentPos>().Count);

        // Re-hello with the same one-time token rebinds the side.
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L - 1000);
        f.Hub.Tick();
        var (g2b, gc2b) = ConnectGame(f, d.Token2);
        var ack = gc2b.Last<GameHelloAck>()!;
        Assert.Equal(GameMode.Duel, ack.Mode);
        Assert.Equal("bob", ack.YourName);
        Assert.Equal("alice", ack.OpponentName);

        // Relay resumes both ways.
        f.Hub.OnMessage(d.G1, new PosUpdate { PotY = 44f });
        Assert.Equal(44f, gc2b.Last<OpponentPos>()!.PotY);
        f.Hub.OnMessage(g2b, new PosUpdate { PotY = 55f });
        Assert.Equal(55f, d.GC1.Last<OpponentPos>()!.PotY);

        // The grace no longer expires, and the match completes normally.
        f.Clock.Advance(f.Config.ReconnectGraceSec * 2000L);
        f.Hub.Tick();
        Assert.Single(f.Hub.ActiveMatches);
        // BestTime: both sides must finish (or DNF at cap). Bob finishes faster.
        f.Hub.OnMessage(g2b, new RunFinished { TimeMs = 60_000, FinalAltitude = 480f });
        Assert.True(gc2b.Last<RunFinishedAck>()!.SpectateRemaining);
        f.Hub.OnMessage(d.G1, new RunFinished { TimeMs = 90_000, FinalAltitude = 400f });
        Assert.Equal(MatchOutcome.YouWin, gc2b.Last<MatchEnd>()!.Outcome);
        Assert.Equal(MatchOutcome.YouLose, d.GC1.Last<MatchEnd>()!.Outcome);
        Assert.Equal(1020, f.Db.GetPlayerByUsername("bob")!.Elo);
        Assert.Empty(f.Hub.ActiveMatches);
    }

    [Fact]
    public void DuelDrop_GraceExpiry_Forfeits()
    {
        using var f = new HubFixture();
        var d = ToRunningDuel(f);

        f.Hub.OnDisconnected(d.G2);
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L - 1);
        f.Hub.Tick();
        Assert.Null(d.GC1.Last<MatchEnd>()); // still within grace

        f.Clock.Advance(2);
        f.Hub.Tick();
        var end = d.GC1.Last<MatchEnd>();
        Assert.NotNull(end);
        Assert.Equal(MatchOutcome.YouWin, end.Outcome);
        Assert.Equal("forfeit", end.Message);
        Assert.Equal(1, f.Db.GetPlayerByUsername("bob")!.Losses);
        Assert.Empty(f.Hub.ActiveMatches);

        // The re-registered token died with the match.
        var ch = new FakeChannel();
        var s = f.Hub.OnConnected(ch);
        f.Hub.OnMessage(s, new GameHello { GameToken = d.Token2 });
        Assert.False(ch.Last<GameHelloAck>()!.Ok);
    }

    [Fact]
    public void BothDrop_EarlierDeadlineLoses()
    {
        using var f = new HubFixture();
        var d = ToRunningDuel(f);

        f.Hub.OnDisconnected(d.G2); // bob first
        f.Clock.Advance(5000);
        f.Hub.OnDisconnected(d.G1); // alice 5 s later
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L + 5000);
        f.Hub.Tick(); // both deadlines have passed in one tick — bob's expired first

        var res1 = d.C1.Last<MatchResultMsg>();
        Assert.NotNull(res1);
        Assert.Equal(MatchOutcome.YouWin, res1.Outcome);
        Assert.Equal(MatchOutcome.YouLose, d.C2.Last<MatchResultMsg>()!.Outcome);
        Assert.Equal(1, f.Db.GetPlayerByUsername("bob")!.Losses);
    }

    [Fact]
    public void BothDrop_SimultaneousExpiry_IsDraw()
    {
        using var f = new HubFixture();
        var d = ToRunningDuel(f);

        f.Hub.OnDisconnected(d.G1);
        f.Hub.OnDisconnected(d.G2); // same clock instant -> identical deadlines
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L + 1);
        f.Hub.Tick();

        var res = d.C1.Last<MatchResultMsg>();
        Assert.NotNull(res);
        Assert.Equal(MatchOutcome.Draw, res.Outcome);
        Assert.Equal(MatchOutcome.Draw, d.C2.Last<MatchResultMsg>()!.Outcome);
        var alice = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(1000, alice.Elo);
        Assert.Equal(0, alice.Wins + alice.Losses);
        Assert.Equal(1, alice.DuelsPlayed);
    }

    // ---------- speedruns ----------

    private static (ClientSession Platform, FakeChannel PlatformCh, ClientSession Game, FakeChannel GameCh, string SessionId, string Token)
        ToRunningSpeedrun(HubFixture f, string name = "runner")
    {
        var (ps, pc) = f.ConnectPlatform(name);
        f.Hub.OnMessage(ps, new SpeedrunStartRequest());
        var resp = pc.Last<SpeedrunStartResponse>()!;
        var (gs, gch) = ConnectGame(f, resp.GameToken);
        f.Hub.OnMessage(gs, new GameReadyMsg());
        f.Hub.OnMessage(gs, new RunAttemptReset());
        return (ps, pc, gs, gch, resp.SessionId, resp.GameToken);
    }

    [Fact]
    public void SpeedrunDrop_ReHelloWithinGrace_Resumes()
    {
        using var f = new HubFixture();
        var (_, _, game, _, sessionId, token) = ToRunningSpeedrun(f);

        f.Hub.OnDisconnected(game);
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L - 1000);
        f.Hub.Tick(); // still held

        var (game2, gch2) = ConnectGame(f, token);
        var ack = gch2.Last<GameHelloAck>()!;
        Assert.Equal(GameMode.Speedrun, ack.Mode);
        Assert.Equal(sessionId, ack.ContextId);

        // The rebound run completes like any other.
        f.Hub.OnMessage(game2, new RunFinished { TimeMs = 90_000, FinalAltitude = 480f });
        f.Hub.OnMessage(game2, new ReplayUpload { ContextId = sessionId, GzData = ReplayFormatTests.MakeReplay().ToGzipBytes() });
        var result = gch2.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.True(result.Ok, result.Error);
        Assert.True(result.IsPersonalBest);
        Assert.Equal(90_000, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);
    }

    [Fact]
    public void SpeedrunDrop_GraceExpiry_Aborts()
    {
        using var f = new HubFixture();
        var (_, _, game, _, _, token) = ToRunningSpeedrun(f);

        f.Hub.OnDisconnected(game);
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L + 1);
        f.Hub.Tick();

        // Session and token are gone.
        var ch = new FakeChannel();
        var s = f.Hub.OnConnected(ch);
        f.Hub.OnMessage(s, new GameHello { GameToken = token });
        Assert.False(ch.Last<GameHelloAck>()!.Ok);
        Assert.Equal(-1, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);
    }

    // ---------- challenges ----------

    [Fact]
    public void ChallengeDrop_RevertsToPending_OnlyAfterExpiry()
    {
        using var f = new HubFixture();
        var (a, ach) = f.ConnectPlatform("alice");
        var (b, bch) = f.ConnectPlatform("bob");
        long aliceId = f.Db.GetPlayerByUsername("alice")!.Id;
        f.Db.InsertReplay(aliceId, (byte)GameMode.Speedrun, "seeded", 90_000, 90_000, "", f.Clock.UnixMs);
        f.Hub.OnMessage(a, new ChallengeCreateRequest { TargetUsername = "bob", ReplayId = -1 });
        long id = ach.Last<ChallengeCreateResponse>()!.Challenge!.Id;
        f.Hub.OnMessage(b, new ChallengeRespondRequest { ChallengeId = id, Accept = true });
        var accept = bch.Last<ChallengeRespondResponse>()!;
        Assert.True(accept.Ok, accept.Error);

        var (game, _) = ConnectGame(f, accept.GameToken);
        f.Hub.OnMessage(game, new GameReadyMsg());
        f.Hub.OnMessage(game, new RunAttemptReset());

        // A drop inside the grace window keeps the challenge Accepted (the run is held).
        f.Hub.OnDisconnected(game);
        f.Hub.Tick();
        Assert.Equal((byte)ChallengeState.Accepted, f.Db.GetChallenge(id)!.State);

        // Only grace expiry reverts it to Pending — and it is retryable again.
        f.Clock.Advance(f.Config.ReconnectGraceSec * 1000L + 1);
        f.Hub.Tick();
        Assert.Equal((byte)ChallengeState.Pending, f.Db.GetChallenge(id)!.State);
        f.Hub.OnMessage(b, new ChallengeRespondRequest { ChallengeId = id, Accept = true });
        Assert.True(bch.Last<ChallengeRespondResponse>()!.Ok);
    }
}
