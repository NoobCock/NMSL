using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

public class MatchStateMachineTests
{
    private sealed record Duel(
        HubFixture F,
        ClientSession P1, FakeChannel C1,
        ClientSession P2, FakeChannel C2,
        string MatchId);

    private sealed record RunningDuel(
        Duel D,
        ClientSession G1, FakeChannel GC1,
        ClientSession G2, FakeChannel GC2);

    private static (ClientSession, FakeChannel) QueuePlayer(HubFixture f, string name)
    {
        var (s, c) = f.ConnectPlatform(name);
        f.Hub.OnMessage(s, new QueueJoinRequest { Mode = GameMode.Duel });
        var qs = c.Last<QueueStatus>();
        Assert.NotNull(qs);
        Assert.True(qs.InQueue);
        return (s, c);
    }

    private static Duel Pair(HubFixture f)
    {
        var (p1, c1) = QueuePlayer(f, "alice");
        var (p2, c2) = QueuePlayer(f, "bob");
        f.Hub.Tick();
        var mf1 = c1.Last<MatchFound>();
        var mf2 = c2.Last<MatchFound>();
        Assert.NotNull(mf1);
        Assert.NotNull(mf2);
        Assert.Equal(mf1.MatchId, mf2.MatchId);
        Assert.Equal("bob", mf1.Opponent.Username);
        Assert.Equal("alice", mf2.Opponent.Username);
        return new Duel(f, p1, c1, p2, c2, mf1.MatchId);
    }

    private static RunningDuel ToRunning(Duel d)
    {
        var f = d.F;
        f.Hub.OnMessage(d.P1, new MatchAccept { MatchId = d.MatchId });
        f.Hub.OnMessage(d.P2, new MatchAccept { MatchId = d.MatchId });
        var l1 = d.C1.Last<MatchLaunch>();
        var l2 = d.C2.Last<MatchLaunch>();
        Assert.NotNull(l1);
        Assert.NotNull(l2);
        Assert.NotEqual(l1.GameToken, l2.GameToken);

        var gc1 = new FakeChannel();
        var g1 = f.Hub.OnConnected(gc1);
        var gc2 = new FakeChannel();
        var g2 = f.Hub.OnConnected(gc2);
        f.Hub.OnMessage(g1, new GameHello { GameToken = l1.GameToken, ModVersion = "test" });
        f.Hub.OnMessage(g2, new GameHello { GameToken = l2.GameToken, ModVersion = "test" });
        var ack1 = gc1.Last<GameHelloAck>();
        Assert.NotNull(ack1);
        Assert.True(ack1.Ok);
        Assert.Equal("alice", ack1.YourName);
        Assert.Equal("bob", ack1.OpponentName);
        Assert.True(gc2.Last<GameHelloAck>()!.Ok);

        f.Hub.OnMessage(g1, new GameReadyMsg());
        Assert.Null(gc1.Last<CountdownStart>()); // needs both — and no countdown ever
        f.Hub.OnMessage(g2, new GameReadyMsg());
        // Client-driven start: no server 3-2-1 / GO.
        Assert.Null(gc1.Last<CountdownStart>());
        Assert.Null(gc2.Last<CountdownStart>());
        Assert.Null(gc1.Last<GoMsg>());

        // Each side starts scoring with RunAttemptReset (Ctrl+R).
        f.Hub.OnMessage(g1, new RunAttemptReset());
        f.Hub.OnMessage(g2, new RunAttemptReset());
        return new RunningDuel(d, g1, gc1, g2, gc2);
    }

    [Fact]
    public void LoadSync_WarmupUntilBothReady_ThenCountdown_PosRelayedInWarmup()
    {
        using var f = new HubFixture();
        var d = Pair(f);
        f.Hub.OnMessage(d.P1, new MatchAccept { MatchId = d.MatchId });
        f.Hub.OnMessage(d.P2, new MatchAccept { MatchId = d.MatchId });
        var l1 = d.C1.Last<MatchLaunch>()!;
        var l2 = d.C2.Last<MatchLaunch>()!;

        var gc1 = new FakeChannel();
        var g1 = f.Hub.OnConnected(gc1);
        f.Hub.OnMessage(g1, new GameHello { GameToken = l1.GameToken, ModVersion = "test" });
        // Alice connected alone: she sees opponent not connected.
        var stAlice = gc1.Last<MatchLoadStatus>();
        Assert.NotNull(stAlice);
        Assert.False(stAlice.OpponentConnected);
        Assert.False(stAlice.YouReady);
        Assert.False(stAlice.OpponentReady);

        var gc2 = new FakeChannel();
        var g2 = f.Hub.OnConnected(gc2);
        f.Hub.OnMessage(g2, new GameHello { GameToken = l2.GameToken, ModVersion = "test" });
        // After both hello, both should see opponent connected.
        Assert.True(gc1.Last<MatchLoadStatus>()!.OpponentConnected);
        Assert.True(gc2.Last<MatchLoadStatus>()!.OpponentConnected);

        // Only alice ready → still warmup (no countdown); bob sees opponent ready.
        f.Hub.OnMessage(g1, new GameReadyMsg());
        Assert.Null(gc1.Last<CountdownStart>());
        Assert.Null(gc2.Last<CountdownStart>());
        var stBob = gc2.Last<MatchLoadStatus>()!;
        Assert.True(stBob.OpponentReady);
        Assert.False(stBob.YouReady);
        Assert.True(gc1.Last<MatchLoadStatus>()!.YouReady);
        Assert.False(gc1.Last<MatchLoadStatus>()!.OpponentReady);

        // Warmup: positions relay while WaitingReady (free-roam wait).
        f.Hub.OnMessage(g1, new PosUpdate { T = 0.1f, PotX = 1f, PotY = 12f, PotRotDeg = 0f, HammerX = 2f, HammerY = 13f });
        Assert.Equal(12f, gc2.Last<OpponentPos>()!.PotY);

        // Bob ready → still no countdown; client starts with Ctrl+R.
        f.Hub.OnMessage(g2, new GameReadyMsg());
        Assert.Null(gc1.Last<CountdownStart>());
        Assert.Null(gc2.Last<CountdownStart>());
        f.Hub.OnMessage(g1, new RunAttemptReset());
        f.Hub.OnMessage(g2, new RunAttemptReset());
    }

    [Fact]
    public void Chat_PlayerMessage_InGameOnly_FansOutToGameConnections()
    {
        using var f = new HubFixture();
        // Two duel game connections + one platform (platform must not receive chat).
        var run = ToRunning(Pair(f));
        var (plat, platCh) = f.ConnectPlatform("spectator");

        f.Hub.OnMessage(run.G1, new ChatSend { Text = "  hello world  " });
        var m1 = run.GC1.Last<ChatMessage>();
        var m2 = run.GC2.Last<ChatMessage>();
        Assert.NotNull(m1);
        Assert.NotNull(m2);
        Assert.Equal("alice", m1.From);
        Assert.Equal("hello world", m1.Text);
        Assert.False(m1.IsServer);
        Assert.Equal("hello world", m2.Text);
        Assert.Null(platCh.Last<ChatMessage>());

        // Platform chat is rejected.
        f.Hub.OnMessage(plat, new ChatSend { Text = "from platform" });
        Assert.Equal("unexpected", platCh.Last<ErrorMsg>()!.Code);
    }

    [Fact]
    public void Chat_AdminBroadcast_NoticeToPlatform_ChatToGame()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));
        var (_, platCh) = f.ConnectPlatform("lobby");
        int n = f.Hub.Broadcast("maintenance soon", NoticeLevel.Warning);
        Assert.True(n >= 1); // at least the lobby platform client
        var notice = platCh.Last<ServerNotice>();
        Assert.NotNull(notice);
        Assert.Equal("maintenance soon", notice.Text);
        Assert.Null(platCh.Last<ChatMessage>()); // chat is in-game only
        var chat = run.GC1.Last<ChatMessage>();
        Assert.NotNull(chat);
        Assert.True(chat.IsServer);
        Assert.Equal("SERVER", chat.From);
        Assert.Equal("maintenance soon", chat.Text);
        Assert.Equal("maintenance soon", run.GC2.Last<ChatMessage>()!.Text);
    }

    [Fact]
    public void HappyPath_BestTime_FasterFinishWinsAfterBothDone()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));

        // First finish does NOT end the match under BestTime — spectate remaining.
        f.Hub.OnMessage(run.G1, new RunFinished { TimeMs = 30_000, FinalAltitude = 250f });
        Assert.Null(run.GC1.Last<MatchEnd>());
        var ack1 = run.GC1.Last<RunFinishedAck>();
        Assert.NotNull(ack1);
        Assert.True(ack1.SpectateRemaining);
        Assert.Equal(30_000, ack1.YourTimeMs);
        Assert.Equal(30_000, run.GC2.Last<OpponentFinished>()!.TimeMs);

        // Slower second finish ends the match; lower time wins.
        f.Hub.OnMessage(run.G2, new RunFinished { TimeMs = 45_000, FinalAltitude = 260f });
        var end1 = run.GC1.Last<MatchEnd>();
        Assert.NotNull(end1);
        Assert.Equal(MatchOutcome.YouWin, end1.Outcome);
        Assert.Equal("alice", end1.WinnerName);
        Assert.Equal(30_000, end1.YourTimeMs);
        Assert.Equal(45_000, end1.OppTimeMs);

        var end2 = run.GC2.Last<MatchEnd>();
        Assert.Equal(MatchOutcome.YouLose, end2!.Outcome);
        Assert.Equal(45_000, end2.YourTimeMs);
        Assert.Equal(30_000, end2.OppTimeMs);

        var r1 = run.D.C1.Last<MatchResultMsg>();
        Assert.NotNull(r1);
        Assert.Equal(MatchOutcome.YouWin, r1.Outcome);
        Assert.Equal(20, r1.EloDelta);
        Assert.Equal(1020, r1.NewElo);
        Assert.Equal(1020, run.D.C1.Last<ProfileUpdate>()!.Profile.Elo);

        var r2 = run.D.C2.Last<MatchResultMsg>();
        Assert.Equal(MatchOutcome.YouLose, r2!.Outcome);
        Assert.Equal(-20, r2.EloDelta);

        var alice = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(1020, alice.Elo);
        Assert.Equal(1, alice.Wins);
        Assert.Equal(0, alice.Losses);
        Assert.Equal(1, alice.DuelsPlayed);
        var bob = f.Db.GetPlayerByUsername("bob")!;
        Assert.Equal(980, bob.Elo);
        Assert.Equal(1, bob.Losses);
        Assert.Empty(f.Hub.ActiveMatches);

        // Personalized match history.
        f.Hub.OnMessage(run.D.P2, new MatchHistoryRequest());
        var hist = run.D.C2.Last<MatchHistoryResponse>()!;
        Assert.Equal(1, hist.Total);
        var rec = Assert.Single(hist.Records);
        Assert.Equal(MatchOutcome.YouLose, rec.Outcome);
        Assert.Equal("alice", rec.OpponentName);
        Assert.Equal(-20, rec.EloDelta);
        Assert.Equal(30_000, rec.OppTimeMs);
    }

    [Fact]
    public void BestTime_FasterSecondFinishStillWins()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));

        f.Hub.OnMessage(run.G1, new RunFinished { TimeMs = 50_000, FinalAltitude = 480f });
        Assert.True(run.GC1.Last<RunFinishedAck>()!.SpectateRemaining);
        f.Hub.OnMessage(run.G2, new RunFinished { TimeMs = 40_000, FinalAltitude = 480f });

        Assert.Equal(MatchOutcome.YouLose, run.GC1.Last<MatchEnd>()!.Outcome);
        Assert.Equal(MatchOutcome.YouWin, run.GC2.Last<MatchEnd>()!.Outcome);
        Assert.Equal("bob", run.GC1.Last<MatchEnd>()!.WinnerName);
    }

    [Fact]
    public void BestTime_OneFinishThenTimeout_FinisherWins()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));
        f.Hub.OnMessage(run.G1, new RunFinished { TimeMs = 20_000, FinalAltitude = 480f });
        Assert.Null(run.GC1.Last<MatchEnd>());

        // Default start Elo → 30 min division cap on the match rules.
        f.Clock.Advance(30 * 60 * 1000L);
        f.Hub.Tick();

        Assert.Equal(MatchOutcome.YouWin, run.GC1.Last<MatchEnd>()!.Outcome);
        Assert.Equal(MatchOutcome.YouLose, run.GC2.Last<MatchEnd>()!.Outcome);
        Assert.Equal("time_finish", run.GC1.Last<MatchEnd>()!.Message);
    }

    [Fact]
    public void GameHelloAck_CarriesDivisionTimeCapAndBestTime()
    {
        using var f = new HubFixture();
        var (p1, c1) = QueuePlayer(f, "alice");
        var (p2, c2) = QueuePlayer(f, "bob");
        // Raise alice into Blastbolt (5 min) before pairing so CreateMatch snapshots the cap.
        f.Db.SetElo(f.Db.GetPlayerByUsername("alice")!.Id, 2100);
        // Re-queue with updated elo is not required — CreateMatch reloads Elo from DB.
        f.Hub.Tick();
        var mf1 = c1.Last<MatchFound>();
        Assert.NotNull(mf1);
        f.Hub.OnMessage(p1, new MatchAccept { MatchId = mf1.MatchId });
        f.Hub.OnMessage(p2, new MatchAccept { MatchId = mf1.MatchId });
        var l1 = c1.Last<MatchLaunch>()!;
        var gc1 = new FakeChannel();
        var g1 = f.Hub.OnConnected(gc1);
        f.Hub.OnMessage(g1, new GameHello { GameToken = l1.GameToken, ModVersion = "test" });
        var ack = gc1.Last<GameHelloAck>()!;
        Assert.True(ack.Ok);
        Assert.Equal(WinCondition.BestTime, ack.Rules.WinCondition);
        // Stricter of 2100 (5 min) and 1000 (30 min) = 5 min.
        Assert.Equal(5 * 60, ack.Rules.TimeLimitSec);
    }

    [Fact]
    public void PosAndProgress_AreRelayedToTheOpponent()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));

        f.Hub.OnMessage(run.G1, new PosUpdate { T = 1.5f, PotX = 3f, PotY = 44f, PotRotDeg = 90f, HammerX = 4f, HammerY = 45f });
        var pos = run.GC2.Last<OpponentPos>();
        Assert.NotNull(pos);
        Assert.Equal(44f, pos.PotY);
        Assert.Null(run.GC1.Last<OpponentPos>()); // never echoed back

        f.Hub.OnMessage(run.G2, new ProgressUpdate { MaxAltitude = 77f, ZoneIndex = 4 });
        var prog = run.GC1.Last<OpponentProgress>();
        Assert.NotNull(prog);
        Assert.Equal(77f, prog.MaxAltitude);
        Assert.Equal(4, prog.ZoneIndex);
    }

    [Fact]
    public void Decline_CancelsAndRequeuesTheOtherPlayer()
    {
        using var f = new HubFixture();
        var d = Pair(f);
        f.Hub.OnMessage(d.P1, new MatchAccept { MatchId = d.MatchId });
        f.Hub.OnMessage(d.P2, new MatchDecline { MatchId = d.MatchId });

        Assert.Equal("declined", d.C1.Last<MatchCancelled>()!.Reason);
        Assert.NotNull(d.C2.Last<MatchCancelled>());
        Assert.Contains(f.Hub.QueueEntries, e => e.Username == "alice");
        Assert.DoesNotContain(f.Hub.QueueEntries, e => e.Username == "bob");
        Assert.Empty(f.Hub.ActiveMatches);
        // No elo movement for a cancelled match.
        Assert.Equal(1000, f.Db.GetPlayerByUsername("alice")!.Elo);
        Assert.Equal(0, f.Db.GetPlayerByUsername("alice")!.DuelsPlayed);
    }

    [Fact]
    public void AcceptTimeout_RequeuesOnlyTheAccepter()
    {
        using var f = new HubFixture();
        var d = Pair(f);
        f.Hub.OnMessage(d.P1, new MatchAccept { MatchId = d.MatchId });
        f.Clock.Advance(f.Config.AcceptTimeoutSec * 1000L + 1);
        f.Hub.Tick();

        Assert.Equal("accept_timeout", d.C1.Last<MatchCancelled>()!.Reason);
        Assert.Contains(f.Hub.QueueEntries, e => e.Username == "alice");
        Assert.DoesNotContain(f.Hub.QueueEntries, e => e.Username == "bob");
        Assert.Empty(f.Hub.ActiveMatches);
    }

    [Fact]
    public void GameDisconnect_WhileRunning_WithGraceDisabled_IsInstantForfeit()
    {
        // ReconnectGraceSec = 0 restores the pre-phase-10 instant forfeit;
        // grace-window behavior is covered by ReconnectGraceTests.
        using var f = new HubFixture(c => c.ReconnectGraceSec = 0);
        var run = ToRunning(Pair(f));
        f.Hub.OnDisconnected(run.G2);

        var end = run.GC1.Last<MatchEnd>();
        Assert.NotNull(end);
        Assert.Equal(MatchOutcome.YouWin, end.Outcome);
        Assert.Equal("forfeit", end.Message);
        Assert.Equal(MatchOutcome.YouWin, run.D.C1.Last<MatchResultMsg>()!.Outcome);
        Assert.Equal(MatchOutcome.YouLose, run.D.C2.Last<MatchResultMsg>()!.Outcome);
        Assert.Equal(1, f.Db.GetPlayerByUsername("bob")!.Losses);
        Assert.Equal(1020, f.Db.GetPlayerByUsername("alice")!.Elo);
    }

    [Fact]
    public void RunAborted_WhileRunning_IsForfeit()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));
        f.Hub.OnMessage(run.G1, new RunAborted { Reason = "rage quit" });

        Assert.Equal(MatchOutcome.YouLose, run.GC1.Last<MatchEnd>()!.Outcome);
        Assert.Equal(MatchOutcome.YouWin, run.GC2.Last<MatchEnd>()!.Outcome);
        Assert.Equal(1, f.Db.GetPlayerByUsername("alice")!.Losses);
    }

    [Fact]
    public void TimeLimit_HigherMaxAltitudeWins()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));
        f.Hub.OnMessage(run.G1, new ProgressUpdate { MaxAltitude = 120f, ZoneIndex = 5 });
        f.Hub.OnMessage(run.G2, new ProgressUpdate { MaxAltitude = 80f, ZoneIndex = 3 });

        f.Clock.Advance(f.Config.DefaultRules.TimeLimitSec * 1000L);
        f.Hub.Tick();

        var end1 = run.GC1.Last<MatchEnd>();
        Assert.NotNull(end1);
        Assert.Equal(MatchOutcome.YouWin, end1.Outcome);
        Assert.Equal("timeout", end1.Message);
        Assert.Equal(MatchOutcome.YouLose, run.GC2.Last<MatchEnd>()!.Outcome);
        var res1 = run.D.C1.Last<MatchResultMsg>()!;
        Assert.Equal(120f, res1.YourMaxAltitude);
        Assert.Equal(80f, res1.OppMaxAltitude);
    }

    [Fact]
    public void TimeLimit_EqualAltitude_IsDraw()
    {
        using var f = new HubFixture();
        var run = ToRunning(Pair(f));
        f.Hub.OnMessage(run.G1, new ProgressUpdate { MaxAltitude = 50f });
        f.Hub.OnMessage(run.G2, new ProgressUpdate { MaxAltitude = 50f });

        f.Clock.Advance(f.Config.DefaultRules.TimeLimitSec * 1000L);
        f.Hub.Tick();

        Assert.Equal(MatchOutcome.Draw, run.GC1.Last<MatchEnd>()!.Outcome);
        Assert.Equal(MatchOutcome.Draw, run.GC2.Last<MatchEnd>()!.Outcome);
        var res = run.D.C1.Last<MatchResultMsg>()!;
        Assert.Equal(MatchOutcome.Draw, res.Outcome);
        Assert.Equal(0, res.EloDelta);
        var alice = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(1000, alice.Elo);
        Assert.Equal(0, alice.Wins);
        Assert.Equal(0, alice.Losses);
        Assert.Equal(1, alice.DuelsPlayed);
    }

    [Fact]
    public void BadGameToken_IsRejected()
    {
        using var f = new HubFixture();
        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = "bogus" });
        var ack = gch.Last<GameHelloAck>();
        Assert.NotNull(ack);
        Assert.False(ack.Ok);
        Assert.True(gch.Closed);
    }

    [Fact]
    public void GameToken_IsOneTime()
    {
        using var f = new HubFixture();
        var d = Pair(f);
        f.Hub.OnMessage(d.P1, new MatchAccept { MatchId = d.MatchId });
        f.Hub.OnMessage(d.P2, new MatchAccept { MatchId = d.MatchId });
        string token = d.C1.Last<MatchLaunch>()!.GameToken;

        var gc1 = new FakeChannel();
        f.Hub.OnMessage(f.Hub.OnConnected(gc1), new GameHello { GameToken = token });
        Assert.True(gc1.Last<GameHelloAck>()!.Ok);

        var gc2 = new FakeChannel();
        f.Hub.OnMessage(f.Hub.OnConnected(gc2), new GameHello { GameToken = token });
        Assert.False(gc2.Last<GameHelloAck>()!.Ok);
    }

    [Fact]
    public void SecondLogin_KicksOlderSession()
    {
        using var f = new HubFixture();
        var (s1, c1) = f.ConnectPlatform("alice");
        Assert.Equal(ConnKind.Platform, s1.Kind);

        var c2 = new FakeChannel();
        var s2 = f.Hub.OnConnected(c2);
        f.Hub.OnMessage(s2, new LoginRequest { Username = "alice", PasswordHash = "cafebabe" });
        Assert.True(c2.Last<LoginResult>()!.Ok);
        Assert.Equal("session_replaced", c1.Last<ErrorMsg>()!.Code);
        Assert.True(c1.Closed);
        Assert.Equal(ConnKind.Unauthenticated, s1.Kind);
    }
}
