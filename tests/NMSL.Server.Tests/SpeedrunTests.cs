using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

public class SpeedrunTests
{
    private static (ClientSession Game, FakeChannel GameCh, string SessionId, FakeChannel PlatformCh, ClientSession Platform)
        StartRun(HubFixture f, string name = "runner")
    {
        var (ps, pc) = f.ConnectPlatform(name);
        f.Hub.OnMessage(ps, new SpeedrunStartRequest());
        var resp = pc.Last<SpeedrunStartResponse>();
        Assert.NotNull(resp);
        Assert.True(resp.Ok);
        Assert.NotEmpty(resp.GameToken);
        Assert.NotEmpty(resp.SessionId);

        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = resp.GameToken, ModVersion = "test" });
        var ack = gch.Last<GameHelloAck>();
        Assert.NotNull(ack);
        Assert.True(ack.Ok);
        Assert.Equal(GameMode.Speedrun, ack.Mode);
        Assert.Equal(resp.SessionId, ack.ContextId);
        return (gs, gch, resp.SessionId, pc, ps);
    }

    private static void ToRunning(HubFixture f, ClientSession game, FakeChannel gch)
    {
        f.Hub.OnMessage(game, new GameReadyMsg());
        Assert.Null(gch.Last<CountdownStart>());
        f.Hub.OnMessage(game, new RunAttemptReset());
        Assert.Null(gch.Last<GoMsg>()); // client-driven start; no forced GO
    }

    [Fact]
    public void FullRun_WithReplay_UpdatesLeaderboardAndProfile()
    {
        using var f = new HubFixture();
        var (game, gch, sessionId, pc, platform) = StartRun(f);
        ToRunning(f, game, gch);

        f.Hub.OnMessage(game, new RunFinished { TimeMs = 90_000, FinalAltitude = 400f });
        Assert.Null(gch.Last<SpeedrunResultAck>()); // held until the replay arrives

        var gz = ReplayFormatTests.MakeReplay(60, 90_000).ToGzipBytes();
        f.Hub.OnMessage(game, new ReplayUpload
        {
            ContextId = sessionId,
            Mode = GameMode.Speedrun,
            DurationMs = 90_000,
            TimeMs = 90_000,
            GzData = gz,
        });

        var upload = gch.Last<ReplayUploadAck>();
        Assert.NotNull(upload);
        Assert.True(upload.Ok, upload.Error);
        Assert.True(upload.ReplayId > 0);

        var result = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.True(result.Ok);
        Assert.True(result.IsPersonalBest);
        Assert.Equal(1, result.Rank);
        Assert.Equal(90_000, result.TimeMs);

        Assert.Equal(90_000, pc.Last<ProfileUpdate>()!.Profile.BestSpeedrunMs);
        Assert.Equal(90_000, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);

        // The replay is on disk and downloadable via the platform connection.
        var row = f.Db.GetReplay(upload.ReplayId);
        Assert.NotNull(row);
        Assert.True(File.Exists(row.FilePath));
        f.Hub.OnMessage(platform, new ReplayDownloadRequest { ReplayId = upload.ReplayId });
        var dl = pc.Last<ReplayDownloadResponse>()!;
        Assert.True(dl.Ok);
        Assert.Equal(gz, dl.Data);

        // Speedrun leaderboard shows the run.
        f.Hub.OnMessage(platform, new LeaderboardRequest { Mode = GameMode.Speedrun });
        var lb = pc.Last<LeaderboardResponse>()!;
        var entry = Assert.Single(lb.Entries);
        Assert.Equal("runner", entry.Username);
        Assert.Equal(90_000, entry.BestTimeMs);
    }

    [Fact]
    public void SecondSlowerRun_IsNotPersonalBest()
    {
        using var f = new HubFixture();
        var (game, gch, sessionId, pc, platform) = StartRun(f);
        ToRunning(f, game, gch);
        f.Hub.OnMessage(game, new RunFinished { TimeMs = 90_000 });
        f.Hub.OnMessage(game, new ReplayUpload { ContextId = sessionId, GzData = ReplayFormatTests.MakeReplay().ToGzipBytes() });
        Assert.True(gch.Last<SpeedrunResultAck>()!.IsPersonalBest);

        // Second, slower run through a fresh session.
        f.Hub.OnMessage(platform, new SpeedrunStartRequest());
        var resp2 = pc.Last<SpeedrunStartResponse>()!;
        var gch2 = new FakeChannel();
        var game2 = f.Hub.OnConnected(gch2);
        f.Hub.OnMessage(game2, new GameHello { GameToken = resp2.GameToken });
        ToRunning(f, game2, gch2);
        f.Hub.OnMessage(game2, new RunFinished { TimeMs = 120_000 });
        f.Hub.OnMessage(game2, new ReplayUpload { ContextId = resp2.SessionId, GzData = ReplayFormatTests.MakeReplay().ToGzipBytes() });

        var result2 = gch2.Last<SpeedrunResultAck>()!;
        Assert.True(result2.Ok);
        Assert.False(result2.IsPersonalBest);
        Assert.Equal(90_000, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);
    }

    [Fact]
    public void MissingReplay_RejectsTheRunAfterTimeout()
    {
        using var f = new HubFixture();
        var (game, gch, _, _, _) = StartRun(f);
        ToRunning(f, game, gch);
        f.Hub.OnMessage(game, new RunFinished { TimeMs = 90_000 });

        f.Clock.Advance(f.Config.ReplayWaitSec * 1000L + 1);
        f.Hub.Tick();

        var result = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.False(result.Ok);
        Assert.Equal("replay_timeout", result.Error);
        Assert.Equal(-1, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);
        Assert.Equal("replay_timeout", gch.Last<ErrorMsg>()!.Code);
    }

    [Fact]
    public void CorruptReplay_IsRejected()
    {
        using var f = new HubFixture();
        var (game, gch, sessionId, _, _) = StartRun(f);
        ToRunning(f, game, gch);
        f.Hub.OnMessage(game, new RunFinished { TimeMs = 90_000 });
        f.Hub.OnMessage(game, new ReplayUpload { ContextId = sessionId, GzData = new byte[] { 1, 2, 3 } });

        var upload = gch.Last<ReplayUploadAck>();
        Assert.NotNull(upload);
        Assert.False(upload.Ok);
        Assert.Equal("unparseable", upload.Error);
        var result = gch.Last<SpeedrunResultAck>()!;
        Assert.False(result.Ok);
        Assert.Equal("replay_invalid", result.Error);
        Assert.Equal(-1, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);
    }
}
