using System.Net;
using System.Net.Sockets;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

public class EndToEndTests
{
    /// <summary>Raw framed TCP client speaking the wire protocol, like a real platform client or game mod.</summary>
    private sealed class TestClient : IDisposable
    {
        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;

        public TestClient(int port)
        {
            _tcp = new TcpClient();
            _tcp.Connect(IPAddress.Loopback, port);
            _tcp.ReceiveTimeout = 20_000;
            _tcp.NoDelay = true;
            _stream = _tcp.GetStream();
        }

        public void Send(IMessage message) => Framing.WriteMessage(_stream, message);

        /// <summary>Reads messages, discarding others, until one of type T arrives.</summary>
        public T WaitFor<T>() where T : class, IMessage
        {
            for (int i = 0; i < 500; i++)
            {
                var msg = Framing.ReadMessage(_stream)
                          ?? throw new IOException("Connection closed while waiting for " + typeof(T).Name);
                if (msg is T match)
                    return match;
            }
            throw new TimeoutException("Too many other messages while waiting for " + typeof(T).Name);
        }

        public void Dispose()
        {
            try
            {
                _tcp.Close();
            }
            catch
            {
                // best effort
            }
        }
    }

    [Fact]
    public async Task FullDuel_OverRealSockets()
    {
        using var dir = new TempDir();
        var config = new ServerConfig
        {
            Port = 0, // ephemeral
            DataDir = dir.Path,
            TickIntervalMs = 50,
            DefaultRules = new MatchRules { CountdownSec = 1, TimeLimitSec = 1800 },
        };
        await using var server = new NmslServer(config);
        await server.StartAsync();
        Assert.True(server.Port > 0);

        // --- register + login two platform clients ---
        using var alice = new TestClient(server.Port);
        using var bob = new TestClient(server.Port);
        alice.Send(new RegisterRequest { Username = "alice", PasswordHash = "aaaa" });
        var loginA = alice.WaitFor<LoginResult>();
        Assert.True(loginA.Ok, loginA.Error);
        Assert.Equal(1000, loginA.Profile!.Elo);
        bob.Send(new RegisterRequest { Username = "bob", PasswordHash = "bbbb" });
        Assert.True(bob.WaitFor<LoginResult>().Ok);

        // Heartbeat sanity.
        alice.Send(new Ping { UnixMs = 1 });
        Assert.True(alice.WaitFor<Pong>().UnixMs > 0);

        // --- queue both; server pairs on its tick ---
        alice.Send(new QueueJoinRequest { Mode = GameMode.Duel });
        bob.Send(new QueueJoinRequest { Mode = GameMode.Duel });
        var foundA = alice.WaitFor<MatchFound>();
        var foundB = bob.WaitFor<MatchFound>();
        Assert.Equal(foundA.MatchId, foundB.MatchId);
        Assert.Equal("bob", foundA.Opponent.Username);
        Assert.True(foundA.AcceptDeadlineUnixMs > 0); // v2: absolute accept deadline

        // --- both accept -> MatchLaunch with one-time tokens ---
        alice.Send(new MatchAccept { MatchId = foundA.MatchId });
        bob.Send(new MatchAccept { MatchId = foundB.MatchId });
        var launchA = alice.WaitFor<MatchLaunch>();
        var launchB = bob.WaitFor<MatchLaunch>();
        Assert.Equal(server.Port, launchA.ServerPort);
        Assert.NotEqual(launchA.GameToken, launchB.GameToken);

        // --- fake game mods connect to the same port and authenticate ---
        using var gameA = new TestClient(server.Port);
        using var gameB = new TestClient(server.Port);
        gameA.Send(new GameHello { GameToken = launchA.GameToken, ModVersion = "e2e" });
        var ackA = gameA.WaitFor<GameHelloAck>();
        Assert.True(ackA.Ok, ackA.Error);
        Assert.Equal("alice", ackA.YourName);
        Assert.Equal("bob", ackA.OpponentName);
        gameB.Send(new GameHello { GameToken = launchB.GameToken, ModVersion = "e2e" });
        Assert.True(gameB.WaitFor<GameHelloAck>().Ok);

        // --- ready (free warmup) then client-driven start ---
        gameA.Send(new GameReadyMsg());
        gameB.Send(new GameReadyMsg());
        // Positions relay during warmup (WaitingReady).
        gameA.Send(new PosUpdate { T = 0.1f, PotX = 1f, PotY = 12f, PotRotDeg = 0f, HammerX = 2f, HammerY = 13f });
        Assert.Equal(12f, gameB.WaitFor<OpponentPos>().PotY);
        gameA.Send(new RunAttemptReset());
        gameB.Send(new RunAttemptReset());

        // --- live relay ---
        gameA.Send(new PosUpdate { T = 0.5f, PotX = 1f, PotY = 42f, PotRotDeg = 10f, HammerX = 2f, HammerY = 43f });
        Assert.Equal(42f, gameB.WaitFor<OpponentPos>().PotY);
        gameB.Send(new ProgressUpdate { MaxAltitude = 33f, ZoneIndex = 2 });
        Assert.Equal(33f, gameA.WaitFor<OpponentProgress>().MaxAltitude);

        // --- BestTime: alice finishes first (spectates), bob finishes slower → alice wins ---
        gameA.Send(new RunFinished { TimeMs = 42_000, FinalAltitude = 300f });
        var finishAckA = gameA.WaitFor<RunFinishedAck>();
        Assert.True(finishAckA.SpectateRemaining);
        Assert.Equal(42_000, finishAckA.YourTimeMs);
        Assert.Equal(42_000, gameB.WaitFor<OpponentFinished>().TimeMs);
        gameB.Send(new RunFinished { TimeMs = 55_000, FinalAltitude = 310f });
        var endA = gameA.WaitFor<MatchEnd>();
        Assert.Equal(MatchOutcome.YouWin, endA.Outcome);
        Assert.Equal("alice", endA.WinnerName);
        Assert.Equal(20, endA.EloDelta); // v2: rating change on the in-game HUD
        Assert.Equal(1020, endA.NewElo);
        var endB = gameB.WaitFor<MatchEnd>();
        Assert.Equal(MatchOutcome.YouLose, endB.Outcome);
        Assert.Equal(-20, endB.EloDelta);
        Assert.Equal(980, endB.NewElo);

        var resultA = alice.WaitFor<MatchResultMsg>();
        Assert.Equal(MatchOutcome.YouWin, resultA.Outcome);
        Assert.Equal(20, resultA.EloDelta);
        Assert.Equal(1020, resultA.NewElo);
        Assert.Equal(42_000, resultA.YourTimeMs);
        Assert.Equal(1020, alice.WaitFor<ProfileUpdate>().Profile.Elo);

        var resultB = bob.WaitFor<MatchResultMsg>();
        Assert.Equal(MatchOutcome.YouLose, resultB.Outcome);
        Assert.Equal(-20, resultB.EloDelta);
        var profileB = bob.WaitFor<ProfileUpdate>().Profile;
        Assert.Equal(980, profileB.Elo);
        Assert.Equal(1, profileB.Losses);

        // --- leaderboard reflects the duel ---
        alice.Send(new LeaderboardRequest { Mode = GameMode.Duel });
        var lb = alice.WaitFor<LeaderboardResponse>();
        Assert.Equal(2, lb.Total);
        Assert.Equal("alice", lb.Entries[0].Username);
        Assert.Equal(1020, lb.Entries[0].Elo);

        await server.StopAsync();
    }

    [Fact]
    public async Task FullChallengeRound_OverRealSockets()
    {
        using var dir = new TempDir();
        var config = new ServerConfig
        {
            Port = 0, // ephemeral
            DataDir = dir.Path,
            TickIntervalMs = 50,
            SpeedrunCountdownSec = 0, // keep the test fast
        };
        await using var server = new NmslServer(config);
        await server.StartAsync();

        using var alice = new TestClient(server.Port); // challenger
        using var bob = new TestClient(server.Port); // challenged
        alice.Send(new RegisterRequest { Username = "alice", PasswordHash = "aaaa" });
        Assert.True(alice.WaitFor<LoginResult>().Ok);
        bob.Send(new RegisterRequest { Username = "bob", PasswordHash = "bbbb" });
        Assert.True(bob.WaitFor<LoginResult>().Ok);

        // --- alice runs a speedrun via a fake game conn to seed her best replay ---
        alice.Send(new SpeedrunStartRequest());
        var startA = alice.WaitFor<SpeedrunStartResponse>();
        Assert.True(startA.Ok, startA.Error);

        byte[] aliceGz = ReplayFormatTests.MakeReplay(50, 100_000).ToGzipBytes();
        using (var gameA = new TestClient(server.Port))
        {
            gameA.Send(new GameHello { GameToken = startA.GameToken, ModVersion = "e2e" });
            var ackA = gameA.WaitFor<GameHelloAck>();
            Assert.True(ackA.Ok, ackA.Error);
            Assert.Equal(GameMode.Speedrun, ackA.Mode);
            gameA.Send(new GameReadyMsg());
            gameA.Send(new RunAttemptReset());
            gameA.Send(new RunFinished { TimeMs = 100_000, FinalAltitude = 480f });
            gameA.Send(new ReplayUpload
            {
                ContextId = ackA.ContextId,
                Mode = GameMode.Speedrun,
                DurationMs = 100_000,
                TimeMs = 100_000,
                GzData = aliceGz,
            });
            Assert.True(gameA.WaitFor<ReplayUploadAck>().Ok);
            Assert.True(gameA.WaitFor<SpeedrunResultAck>().Ok);
        }

        // --- alice challenges bob with her best replay; bob is notified live ---
        alice.Send(new ChallengeCreateRequest { TargetUsername = "bob", ReplayId = -1 });
        var created = alice.WaitFor<ChallengeCreateResponse>();
        Assert.True(created.Ok, created.Error);
        Assert.Equal(100_000, created.Challenge!.TargetTimeMs);
        var notified = bob.WaitFor<ChallengeNotify>();
        Assert.Equal(created.Challenge.Id, notified.Challenge.Id);
        Assert.Equal("alice", notified.Challenge.FromUsername);

        // --- bob lists and accepts ---
        bob.Send(new ChallengeListRequest());
        var list = bob.WaitFor<ChallengeListResponse>();
        var pending = Assert.Single(list.Challenges);
        Assert.Equal(ChallengeState.Pending, pending.State);

        bob.Send(new ChallengeRespondRequest { ChallengeId = pending.Id, Accept = true });
        var accepted = bob.WaitFor<ChallengeRespondResponse>();
        Assert.True(accepted.Ok, accepted.Error);
        Assert.Equal(server.Port, accepted.ServerPort);
        Assert.Equal(100_000, accepted.TargetTimeMs);

        // --- bob downloads the challenger replay (the ghost he races) ---
        bob.Send(new ReplayDownloadRequest { ReplayId = accepted.ReplayId });
        var download = bob.WaitFor<ReplayDownloadResponse>();
        Assert.True(download.Ok, download.Error);
        Assert.Equal(aliceGz, download.Data);

        // --- bob's fake game conn runs the ghost race and finishes faster ---
        using var gameB = new TestClient(server.Port);
        gameB.Send(new GameHello { GameToken = accepted.GameToken, ModVersion = "e2e" });
        var ackB = gameB.WaitFor<GameHelloAck>();
        Assert.True(ackB.Ok, ackB.Error);
        Assert.Equal(GameMode.Speedrun, ackB.Mode);
        Assert.Equal(accepted.SessionId, ackB.ContextId);
        gameB.Send(new GameReadyMsg());
        gameB.Send(new RunAttemptReset());
        gameB.Send(new RunFinished { TimeMs = 90_000, FinalAltitude = 480f });
        gameB.Send(new ReplayUpload
        {
            ContextId = ackB.ContextId,
            Mode = GameMode.Speedrun,
            DurationMs = 90_000,
            TimeMs = 90_000,
            GzData = ReplayFormatTests.MakeReplay(45, 90_000).ToGzipBytes(),
        });

        // Normal speedrun handling still applies, then the challenge is adjudicated...
        Assert.True(gameB.WaitFor<SpeedrunResultAck>().Ok);
        var gameResult = gameB.WaitFor<ChallengeResultMsg>();
        Assert.True(gameResult.Beaten);
        Assert.Equal(90_000, gameResult.YourTimeMs);
        Assert.Equal(100_000, gameResult.TargetTimeMs);

        // ...and pushed to both platform clients, plus a notify for the challenger.
        var bobResult = bob.WaitFor<ChallengeResultMsg>();
        Assert.True(bobResult.Beaten);
        var aliceResult = alice.WaitFor<ChallengeResultMsg>();
        Assert.Equal(created.Challenge.Id, aliceResult.ChallengeId);
        var aliceNotify = alice.WaitFor<ChallengeNotify>();
        Assert.Equal(ChallengeState.CompletedBeaten, aliceNotify.Challenge.State);
        Assert.Equal(90_000, aliceNotify.Challenge.ResultTimeMs);

        // --- admin broadcast reaches both platform clients ---
        Assert.Equal(2, server.Broadcast("gg", NoticeLevel.Info));
        Assert.Equal("gg", alice.WaitFor<ServerNotice>().Text);
        Assert.Equal(NoticeLevel.Info, bob.WaitFor<ServerNotice>().Level);

        await server.StopAsync();
    }
}
