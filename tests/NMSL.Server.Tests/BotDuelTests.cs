using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// End-to-end bot duels over the state-machine fakes: BotDuelRequest → MatchFound →
/// accept → MatchLaunch → game hello/ready → countdown → the bot's live 20 Hz stream →
/// finish, both ways. The bot streams on its own real 50 ms timer, so stream/finish
/// assertions poll with a generous timeout while the hub clock stays fake.
/// </summary>
public class BotDuelTests
{
    private const long BotTimeMs = 240_000; // 4 min → Expert band, but we import explicitly

    private sealed record BotDuel(
        HubFixture F,
        ClientSession Platform, FakeChannel PlatformCh,
        ClientSession Game, FakeChannel GameCh,
        string MatchId, ReplayData Replay);

    private static void WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Timed out waiting for: " + what);
            Thread.Sleep(10);
        }
    }

    private static ReplayData ImportBot(HubFixture f, TempDir dir, BotDifficulty tier)
    {
        var replay = BotLibraryTests.CleanReplay(BotTimeMs, frames: 600);
        string path = BotLibraryTests.WriteReplayFile(dir, "donation.nmslrpl", replay);
        var (row, error) = f.Hub.Bots.ImportFile(path, "donation", "donor", tier);
        Assert.Null(error);
        Assert.NotNull(row);
        return replay;
    }

    /// <summary>Runs the full pre-Go flow and returns with the match Running (GoMsg received).</summary>
    private static BotDuel StartBotDuel(HubFixture f, TempDir dir, BotDifficulty tier = BotDifficulty.Skilled)
    {
        var replay = ImportBot(f, dir, tier);
        var (p, pc) = f.ConnectPlatform("alice");

        f.Hub.OnMessage(p, new BotDuelRequest { Difficulty = tier });
        var resp = pc.Last<BotDuelResponse>();
        Assert.NotNull(resp);
        Assert.True(resp.Ok, resp.Error);

        // The human sees a byte-normal MatchFound with the bot's tier profile.
        var found = pc.Last<MatchFound>();
        Assert.NotNull(found);
        Assert.Equal(BotLibrary.UsernameFor(tier), found.Opponent.Username);
        Assert.Equal(BotLibrary.EloFor(tier), found.Opponent.Elo);

        // The bot pre-accepted, so the human's accept launches immediately.
        f.Hub.OnMessage(p, new MatchAccept { MatchId = found.MatchId });
        var launch = pc.Last<MatchLaunch>();
        Assert.NotNull(launch);
        Assert.NotEmpty(launch.GameToken);
        Assert.Equal(BotLibrary.UsernameFor(tier), launch.OpponentName);
        Assert.Equal(BotLibrary.EloFor(tier), launch.OpponentElo);

        var gch = new FakeChannel();
        var g = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(g, new GameHello { GameToken = launch.GameToken, ModVersion = "test" });
        var ack = gch.Last<GameHelloAck>();
        Assert.NotNull(ack);
        Assert.True(ack.Ok, ack.Error);
        Assert.Equal("alice", ack.YourName);
        Assert.Equal(BotLibrary.UsernameFor(tier), ack.OpponentName);

        // The bot already hello'd and readied; human ready then Ctrl+R-style start.
        Assert.Null(gch.Last<CountdownStart>());
        f.Hub.OnMessage(g, new GameReadyMsg());
        Assert.Null(gch.Last<CountdownStart>());
        f.Hub.OnMessage(g, new RunAttemptReset());
        return new BotDuel(f, p, pc, g, gch, found.MatchId, replay);
    }

    [Fact]
    public void EmptyTier_ReturnsNoBots()
    {
        using var f = new HubFixture();
        var (p, pc) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(p, new BotDuelRequest { Difficulty = BotDifficulty.Elite });
        var resp = pc.Last<BotDuelResponse>();
        Assert.NotNull(resp);
        Assert.False(resp.Ok);
        Assert.Equal("no_bots", resp.Error);
        Assert.Null(pc.Last<MatchFound>());
        Assert.Empty(f.Hub.ActiveMatches);
    }

    [Fact]
    public void BotStream_IsRelayedToTheHumanGameConnection()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var duel = StartBotDuel(f, dir);

        // The bot's 50 ms timer streams the replay as PosUpdate; the hub relays it to
        // the human game connection as OpponentPos (the live ghost feed).
        WaitUntil(() => duel.GameCh.All<OpponentPos>().Count > 0, "OpponentPos from the bot stream");
        var pos = duel.GameCh.All<OpponentPos>()[0];
        // The fake clock is frozen at Go, so the bot must be streaming frame 0.
        Assert.Equal(duel.Replay.Frames[0].PotY, pos.PotY);
        Assert.Equal(duel.Replay.Frames[0].PotX, pos.PotX);

        WaitUntil(() => duel.GameCh.All<OpponentProgress>().Count > 0, "OpponentProgress from the bot stream");
    }

    [Fact]
    public void BotDoesNotStream_UntilHumanCtrlR()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var replay = ImportBot(f, dir, BotDifficulty.Skilled);
        var (p, pc) = f.ConnectPlatform("alice");
        f.Hub.OnMessage(p, new BotDuelRequest { Difficulty = BotDifficulty.Skilled });
        var found = pc.Last<MatchFound>()!;
        f.Hub.OnMessage(p, new MatchAccept { MatchId = found.MatchId });
        var launch = pc.Last<MatchLaunch>()!;

        var gch = new FakeChannel();
        var g = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(g, new GameHello { GameToken = launch.GameToken, ModVersion = "test" });
        f.Hub.OnMessage(g, new GameReadyMsg());
        // Human loaded and ready, but has NOT Ctrl+R'd yet — bot must stay idle.
        Thread.Sleep(120);
        Assert.Empty(gch.All<OpponentPos>());

        f.Hub.OnMessage(g, new RunAttemptReset());
        WaitUntil(() => gch.All<OpponentPos>().Count > 0, "bot stream after human Ctrl+R");
        Assert.Equal(replay.Frames[0].PotY, gch.All<OpponentPos>()[0].PotY);
    }

    [Fact]
    public void HumanSoftReset_RestartsBotTapeFromFrame0()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var duel = StartBotDuel(f, dir);

        WaitUntil(() => duel.GameCh.All<OpponentPos>().Count > 0, "initial bot stream");
        // Advance deep into the bot climb.
        f.Clock.Advance(30_000);
        WaitUntil(() =>
        {
            var all = duel.GameCh.All<OpponentPos>();
            return all.Count > 0 && all[^1].T > 1f;
        }, "bot advanced past T=1");

        // Human soft-reset: bot should rewind and stream near frame 0 again.
        f.Hub.OnMessage(duel.Game, new RunAttemptReset());
        WaitUntil(() =>
        {
            var all = duel.GameCh.All<OpponentPos>();
            return all.Count > 0 && all[^1].T < 0.5f
                && Math.Abs(all[^1].PotY - duel.Replay.Frames[0].PotY) < 0.01f;
        }, "bot rewound after human soft-reset");
    }

    [Fact]
    public void HumanFinishesFirst_BestTime_WinsAfterBotFinishes_Unrated()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var duel = StartBotDuel(f, dir);

        // Human finishes first: BestTime waits for the bot (spectate remaining).
        f.Hub.OnMessage(duel.Game, new RunFinished { TimeMs = 10_000, FinalAltitude = 480f });
        Assert.Null(duel.GameCh.Last<MatchEnd>());
        var ack = duel.GameCh.Last<RunFinishedAck>();
        Assert.NotNull(ack);
        Assert.True(ack.SpectateRemaining);
        Assert.Equal(10_000, ack.YourTimeMs);

        // Bot completes its replay; lower human time wins.
        f.Clock.Advance(BotTimeMs + 500);
        WaitUntil(() => duel.GameCh.Last<MatchEnd>() != null, "MatchEnd after both finishes");

        var end = duel.GameCh.Last<MatchEnd>();
        Assert.NotNull(end);
        Assert.Equal(MatchOutcome.YouWin, end.Outcome);
        Assert.Equal("alice", end.WinnerName);
        Assert.Equal(10_000, end.YourTimeMs);
        Assert.Equal(BotTimeMs, end.OppTimeMs);
        Assert.Equal(0, end.EloDelta);
        Assert.Equal(1000, end.NewElo);

        var result = duel.PlatformCh.Last<MatchResultMsg>();
        Assert.NotNull(result);
        Assert.Equal(MatchOutcome.YouWin, result.Outcome);
        Assert.Equal(0, result.EloDelta);
        Assert.Equal(1000, result.NewElo);

        // No rating movement, no W/L/duel counters for either side.
        var alice = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(1000, alice.Elo);
        Assert.Equal(0, alice.Wins);
        Assert.Equal(0, alice.Losses);
        Assert.Equal(0, alice.DuelsPlayed);
        var bot = f.Db.GetPlayerByUsername("BOT Skilled")!;
        Assert.Equal(BotLibrary.EloFor(BotDifficulty.Skilled), bot.Elo);
        Assert.Equal(0, bot.Wins + bot.Losses + bot.DuelsPlayed);

        // The match row is recorded and marked is_bot.
        var (matches, _) = f.Db.GetMatchesFor(alice.Id, 0, 10);
        var row = Assert.Single(matches);
        Assert.True(row.IsBot);
        Assert.Equal(alice.Id, row.WinnerId);
        Assert.Equal("finish", row.Outcome);
        Assert.Equal("BOT Skilled", row.P2Name);
        Assert.Equal(0, row.P1EloDelta);
        Assert.Empty(f.Hub.ActiveMatches);

        // The bot duel never leaks onto the rated leaderboard.
        Assert.Equal(0, f.Db.DuelLeaderboard(0, 50).Total);
    }

    [Fact]
    public void BotFinishesFirst_HumanDnfAtCap_YouLose_Unrated()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var duel = StartBotDuel(f, dir);

        // Bot finishes first; under BestTime the match stays open until the human
        // finishes or the division time cap (30 min at start Elo).
        f.Clock.Advance(BotTimeMs + 500);
        WaitUntil(() => duel.GameCh.Last<OpponentFinished>() != null, "OpponentFinished from bot");
        Assert.Null(duel.GameCh.Last<MatchEnd>());
        Assert.Equal(BotTimeMs, duel.GameCh.Last<OpponentFinished>()!.TimeMs);

        // Session cap from GO (stricter of human 30m and bot tier elo cap).
        f.Clock.Advance(30 * 60 * 1000L);
        f.Hub.Tick();

        var end = duel.GameCh.Last<MatchEnd>();
        Assert.NotNull(end);
        Assert.Equal(MatchOutcome.YouLose, end.Outcome);
        Assert.Equal("BOT Skilled", end.WinnerName);
        Assert.Equal(BotTimeMs, end.OppTimeMs);
        Assert.Equal(0, end.EloDelta);

        var result = duel.PlatformCh.Last<MatchResultMsg>();
        Assert.NotNull(result);
        Assert.Equal(MatchOutcome.YouLose, result.Outcome);
        Assert.Equal(0, result.EloDelta);

        // Unrated: nothing moved for the human despite the loss.
        var alice = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(1000, alice.Elo);
        Assert.Equal(0, alice.Losses);
        Assert.Equal(0, alice.DuelsPlayed);

        var (matches, _) = f.Db.GetMatchesFor(alice.Id, 0, 10);
        var row = Assert.Single(matches);
        Assert.True(row.IsBot);
        Assert.Equal(f.Db.GetPlayerByUsername("BOT Skilled")!.Id, row.WinnerId);
        Assert.Empty(f.Hub.ActiveMatches);
    }

    [Fact]
    public void HumanDisconnect_WithGraceDisabled_ForfeitsToTheBot_Unrated()
    {
        using var f = new HubFixture(c => c.ReconnectGraceSec = 0);
        using var dir = new TempDir();
        var duel = StartBotDuel(f, dir);

        f.Hub.OnDisconnected(duel.Game);

        var result = duel.PlatformCh.Last<MatchResultMsg>();
        Assert.NotNull(result);
        Assert.Equal(MatchOutcome.YouLose, result.Outcome);
        Assert.Equal(0, result.EloDelta);
        var alice = f.Db.GetPlayerByUsername("alice")!;
        Assert.Equal(1000, alice.Elo);
        Assert.Equal(0, alice.Losses);
        var (matches, _) = f.Db.GetMatchesFor(alice.Id, 0, 10);
        var row = Assert.Single(matches);
        Assert.True(row.IsBot);
        Assert.Equal("forfeit", row.Outcome);
        Assert.Empty(f.Hub.ActiveMatches);
    }

    [Fact]
    public void SecondBotDuel_WhileInMatch_IsRejected()
    {
        using var f = new HubFixture();
        using var dir = new TempDir();
        var duel = StartBotDuel(f, dir);

        f.Hub.OnMessage(duel.Platform, new BotDuelRequest { Difficulty = BotDifficulty.Skilled });
        var resp = duel.PlatformCh.Last<BotDuelResponse>();
        Assert.NotNull(resp);
        Assert.False(resp.Ok);
        Assert.Equal("already_in_match", resp.Error);
    }
}
