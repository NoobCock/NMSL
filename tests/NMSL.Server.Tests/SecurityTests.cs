using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// Server-side trust boundary: finish times and connection roles are not client-authoritative.
/// </summary>
public class SecurityTests
{
    [Theory]
    [InlineData(90_000, 1_000, 91_000, 90_000)]   // client slightly under wall clock → keep client
    [InlineData(1, 0, 60_000, 55_000)]             // forged 1 ms after 60 s → floor at elapsed-skew
    [InlineData(120_000, 0, 60_000, 120_000)]      // inflated client time kept (self-punishing)
    [InlineData(-5, 0, 10_000, 5_000)]             // negative client → 0 then floor
    public void AuthoritativeFinishTime_FloorsUnderReports(long client, long startedOffset, long nowOffset, long expected)
    {
        const long t0 = 1_000_000;
        long got = ServerHub.AuthoritativeFinishTimeMs(client, t0 + startedOffset, t0 + nowOffset);
        Assert.Equal(expected, got);
    }

    [Theory]
    // server, client, duration → expected finish (PB storage)
    [InlineData(55_000, 1, 55_000, 55_000)]           // cheat under-report: keep server floor
    [InlineData(800_000, 90_000, 91_000, 90_000)]      // soft-reset inflation: use client ≈ duration
    [InlineData(800_000, 1, 91_000, 91_000)]           // soft-reset + cheat client: cap at duration
    [InlineData(90_000, 90_000, 90_500, 90_000)]       // normal run: keep server/client
    [InlineData(-1, 90_000, 90_000, 90_000)]           // missing server finish: use client
    public void ResolveSpeedrunFinish_UsesAttemptNotRecordingLength(
        long server, long client, long duration, long expected)
    {
        Assert.Equal(expected, ServerHub.ResolveSpeedrunFinishMs(server, client, duration));
    }

    [Fact]
    public void Speedrun_ForgedLowFinishTime_IsRaisedToServerFloor()
    {
        using var f = new HubFixture();
        var (ps, pc) = f.ConnectPlatform("cheater");
        f.Hub.OnMessage(ps, new SpeedrunStartRequest());
        var resp = pc.Last<SpeedrunStartResponse>()!;
        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = resp.GameToken, ModVersion = "test" });
        f.Hub.OnMessage(gs, new GameReadyMsg());
        // Client Ctrl+R starts scored run (no server countdown).
        f.Hub.OnMessage(gs, new RunAttemptReset());

        // Wall-clock 60 s of run; client claims 1 ms.
        f.Clock.Advance(60_000);
        f.Hub.OnMessage(gs, new RunFinished { TimeMs = 1, FinalAltitude = 480f });

        var gz = ReplayFormatTests.MakeReplay(30, 55_000).ToGzipBytes();
        f.Hub.OnMessage(gs, new ReplayUpload
        {
            ContextId = resp.SessionId,
            Mode = GameMode.Speedrun,
            DurationMs = 55_000,
            TimeMs = 1,
            GzData = gz,
        });

        var result = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.True(result.Ok, result.Error);
        // 60s elapsed − 5s skew = 55_000
        Assert.Equal(55_000, result.TimeMs);
        Assert.Equal(55_000, f.Db.GetPlayerByUsername("cheater")!.BestSpeedrunMs);
    }

    [Fact]
    public void PlatformConnection_CannotSendRunFinished()
    {
        using var f = new HubFixture();
        var (ps, pc) = f.ConnectPlatform("plat");
        f.Hub.OnMessage(ps, new RunFinished { TimeMs = 1, FinalAltitude = 999f });
        var err = pc.Last<ErrorMsg>();
        Assert.NotNull(err);
        Assert.Equal("unexpected", err.Code);
    }

    [Fact]
    public void GameConnection_CannotSendLogin()
    {
        using var f = new HubFixture();
        var (ps, pc) = f.ConnectPlatform("runner");
        f.Hub.OnMessage(ps, new SpeedrunStartRequest());
        var token = pc.Last<SpeedrunStartResponse>()!.GameToken;
        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = token, ModVersion = "test" });
        Assert.True(gch.Last<GameHelloAck>()!.Ok);

        f.Hub.OnMessage(gs, new LoginRequest { Username = "hacker", PasswordHash = "x" });
        var err = gch.Last<ErrorMsg>();
        Assert.NotNull(err);
        Assert.Equal("unexpected", err.Code);
    }
}
