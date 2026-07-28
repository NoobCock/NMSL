using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;
using Xunit;

namespace NMSL.Server.Tests;

/// <summary>
/// Anticheat wiring: flagged replays are stored as evidence, excluded from leaderboards,
/// and (in strict mode) reject speedrun/challenge results while duel outcomes stand.
/// Uses synthetic NMSLRPL2 tapes (legacy RPL1 fixtures are reject-only evidence).
/// </summary>
public class AnticheatTests
{
    private static byte[] CheatedGz
    {
        get
        {
            // Start at spawn, then a +380 cheat TELEPORT (past TeleportUpUnits=250).
            var data = new ReplayData
            {
                Header =
                {
                    Version = ReplayData.CurrentVersion,
                    Mode = GameMode.Speedrun,
                    Player = "cheater",
                    TickHz = ReplayData.DefaultTickHz,
                    TimeMs = 16_270,
                    DurationMs = 16_270,
                },
            };
            data.Frames.Add(ReplayFormatTests.MakeTeleport(-44.28f, -2.42f, 0f, -43.3f, -2.0f));
            for (int i = 1; i < 80; i++)
                data.Frames.Add(ReplayFrame.MakeInput(100f, 5f));
            data.Frames.Add(ReplayFormatTests.MakeTeleport(46f, 350f, 0f, 47f, 353f)); // +352-ish
            for (int i = 0; i < 20; i++)
                data.Frames.Add(ReplayFrame.MakeInput(50f, 0f));
            return data.ToGzipBytes();
        }
    }

    private static byte[] LegitGz
    {
        get
        {
            var data = ReplayFormatTests.MakeReplay(200, 53_536);
            data.Header.TimeMs = 53_536;
            data.Header.DurationMs = 53_536;
            data.Header.Player = "runner";
            return data.ToGzipBytes();
        }
    }

    private static (ClientSession Platform, FakeChannel PlatformCh, ClientSession Game, FakeChannel GameCh, string SessionId)
        StartSpeedrun(HubFixture f, string name = "runner")
    {
        var (ps, pc) = f.ConnectPlatform(name);
        f.Hub.OnMessage(ps, new SpeedrunStartRequest());
        var resp = pc.Last<SpeedrunStartResponse>()!;
        var gch = new FakeChannel();
        var gs = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(gs, new GameHello { GameToken = resp.GameToken, ModVersion = "test" });
        Assert.True(gch.Last<GameHelloAck>()!.Ok);
        f.Hub.OnMessage(gs, new GameReadyMsg());
        f.Hub.OnMessage(gs, new RunAttemptReset());
        return (ps, pc, gs, gch, resp.SessionId);
    }

    private static void FinishAndUpload(HubFixture f, ClientSession game, string sessionId, long timeMs, byte[] gz)
    {
        f.Hub.OnMessage(game, new RunFinished { TimeMs = timeMs, FinalAltitude = 480f });
        f.Hub.OnMessage(game, new ReplayUpload
        {
            ContextId = sessionId,
            Mode = GameMode.Speedrun,
            DurationMs = timeMs,
            TimeMs = timeMs,
            GzData = gz,
        });
    }

    [Fact]
    public void Strict_FlaggedSpeedrun_IsRejected_AndOffLeaderboard()
    {
        using var f = new HubFixture();
        Assert.True(f.Config.AnticheatStrict); // strict is the default
        var (platform, pc, game, gch, sessionId) = StartSpeedrun(f);

        FinishAndUpload(f, game, sessionId, 16_270, CheatedGz);

        // The replay is stored as evidence...
        var upload = gch.Last<ReplayUploadAck>();
        Assert.NotNull(upload);
        Assert.True(upload.Ok, upload.Error);
        var row = f.Db.GetReplay(upload.ReplayId)!;
        Assert.True(row.Flagged);
        Assert.Contains("TELEPORT_UP", row.FlagReason);
        Assert.True(File.Exists(row.FilePath));

        // ...but the result is rejected and nothing counts.
        var result = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.False(result.Ok);
        Assert.Equal("replay_flagged", result.Error);
        Assert.Equal(-1, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);

        f.Hub.OnMessage(platform, new LeaderboardRequest { Mode = GameMode.Speedrun });
        var lb = pc.Last<LeaderboardResponse>()!;
        Assert.Equal(0, lb.Total);
        Assert.Empty(lb.Entries);

        // Flagged replays are also skipped as challenge targets ("best speedrun replay").
        Assert.Null(f.Db.GetBestSpeedrunReplay(row.PlayerId));
    }

    [Fact]
    public void Strict_LegitSpeedrun_Passes()
    {
        using var f = new HubFixture();
        var (platform, pc, game, gch, sessionId) = StartSpeedrun(f);

        FinishAndUpload(f, game, sessionId, 53_536, LegitGz);

        var result = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.True(result.Ok, result.Error);
        Assert.True(result.IsPersonalBest);
        Assert.Equal(1, result.Rank);
        var row = f.Db.GetReplay(gch.Last<ReplayUploadAck>()!.ReplayId)!;
        Assert.False(row.Flagged);
        Assert.Equal("", row.FlagReason);

        f.Hub.OnMessage(platform, new LeaderboardRequest { Mode = GameMode.Speedrun });
        var entry = Assert.Single(pc.Last<LeaderboardResponse>()!.Entries);
        Assert.Equal("runner", entry.Username);
        Assert.Equal(53_536, entry.BestTimeMs);
    }

    [Fact]
    public void NonStrict_FlaggedSpeedrun_IsAcceptedButOffLeaderboard()
    {
        using var f = new HubFixture(c => c.AnticheatStrict = false);
        var (platform, pc, game, gch, sessionId) = StartSpeedrun(f);

        FinishAndUpload(f, game, sessionId, 16_270, CheatedGz);

        var result = gch.Last<SpeedrunResultAck>();
        Assert.NotNull(result);
        Assert.True(result.Ok, result.Error);
        Assert.False(result.IsPersonalBest); // never a PB, so it can't rank

        Assert.True(f.Db.GetReplay(gch.Last<ReplayUploadAck>()!.ReplayId)!.Flagged);
        Assert.Equal(-1, f.Db.GetPlayerByUsername("runner")!.BestSpeedrunMs);
        f.Hub.OnMessage(platform, new LeaderboardRequest { Mode = GameMode.Speedrun });
        Assert.Empty(pc.Last<LeaderboardResponse>()!.Entries);
    }

    [Fact]
    public void Strict_FlaggedChallengeRun_StaysPendingAndRetryable()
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

        var gch = new FakeChannel();
        var game = f.Hub.OnConnected(gch);
        f.Hub.OnMessage(game, new GameHello { GameToken = accept.GameToken });
        Assert.True(gch.Last<GameHelloAck>()!.Ok);
        f.Hub.OnMessage(game, new GameReadyMsg());
        f.Hub.OnMessage(game, new RunAttemptReset());

        FinishAndUpload(f, game, accept.SessionId!, 16_270, CheatedGz);

        var result = gch.Last<SpeedrunResultAck>()!;
        Assert.False(result.Ok);
        Assert.Equal("replay_flagged", result.Error);
        Assert.Null(gch.Last<ChallengeResultMsg>()); // never adjudicated
        Assert.Equal((byte)ChallengeState.Pending, f.Db.GetChallenge(id)!.State);

        // Retryable: bob can accept again.
        f.Hub.OnMessage(b, new ChallengeRespondRequest { ChallengeId = id, Accept = true });
        Assert.True(bch.Last<ChallengeRespondResponse>()!.Ok);
    }

    [Fact]
    public void LegacyRpl1Upload_IsRejectedAsInvalid()
    {
        using var f = new HubFixture();
        var (_, _, game, gch, sessionId) = StartSpeedrun(f);
        string path = ReplayValidatorTests.FixturePath("legit-53s-run.nmslrpl");
        if (!File.Exists(path))
            return;

        f.Hub.OnMessage(game, new RunFinished { TimeMs = 53_000, FinalAltitude = 480f });
        f.Hub.OnMessage(game, new ReplayUpload
        {
            ContextId = sessionId,
            Mode = GameMode.Speedrun,
            DurationMs = 53_000,
            TimeMs = 53_000,
            GzData = File.ReadAllBytes(path),
        });

        var upload = gch.Last<ReplayUploadAck>();
        Assert.NotNull(upload);
        Assert.False(upload.Ok);
        Assert.Equal("legacy_rpl1", upload.Error);
    }

    [Fact]
    public void ReplaysSchema_MigratesAdditively_FromPreFlagDatabase()
    {
        using var dir = new TempDir();
        string dbPath = Path.Combine(dir.Path, "old.db");

        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={dbPath}"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE replays(
                  id INTEGER PRIMARY KEY AUTOINCREMENT,
                  player_id INTEGER NOT NULL,
                  mode INTEGER NOT NULL,
                  context_id TEXT NOT NULL,
                  time_ms INTEGER NOT NULL DEFAULT -1,
                  duration_ms INTEGER NOT NULL DEFAULT 0,
                  file_path TEXT NOT NULL DEFAULT '',
                  created_unix_ms INTEGER NOT NULL);
                INSERT INTO replays(player_id, mode, context_id, time_ms, duration_ms, file_path, created_unix_ms)
                VALUES(1, 1, 'old-ctx', 90000, 90000, '', 0);
                """;
            cmd.ExecuteNonQuery();
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        using var db = new Db(dbPath);
        db.InsertPlayer(new PlayerRow { Username = "vet", DisplayName = "vet", PassHash = "x", PassSalt = "y", Elo = 1000 });

        var old = db.GetReplay(1);
        Assert.NotNull(old);
        Assert.False(old.Flagged);
        Assert.Equal("", old.FlagReason);

        long id = db.InsertReplay(1, (byte)GameMode.Speedrun, "new-ctx", 80_000, 80_000, "", 1, flagged: true, flagReason: "TELEPORT_UP@f1(test)");
        var fresh = db.GetReplay(id)!;
        Assert.True(fresh.Flagged);
        Assert.Equal("TELEPORT_UP@f1(test)", fresh.FlagReason);

        Assert.Equal(1, db.GetBestSpeedrunReplay(1)!.Id);
    }

    [Fact]
    public void FlaggedDuelReplay_IsRecorded_ButOutcomeStands()
    {
        using var f = new HubFixture();
        var (p1, c1) = f.ConnectPlatform("alice");
        var (p2, c2) = f.ConnectPlatform("bob");
        f.Hub.OnMessage(p1, new QueueJoinRequest { Mode = GameMode.Duel });
        f.Hub.OnMessage(p2, new QueueJoinRequest { Mode = GameMode.Duel });
        f.Hub.Tick();
        string matchId = c1.Last<MatchFound>()!.MatchId;
        f.Hub.OnMessage(p1, new MatchAccept { MatchId = matchId });
        f.Hub.OnMessage(p2, new MatchAccept { MatchId = matchId });
        var gc1 = new FakeChannel();
        var g1 = f.Hub.OnConnected(gc1);
        f.Hub.OnMessage(g1, new GameHello { GameToken = c1.Last<MatchLaunch>()!.GameToken });
        var gc2 = new FakeChannel();
        var g2 = f.Hub.OnConnected(gc2);
        f.Hub.OnMessage(g2, new GameHello { GameToken = c2.Last<MatchLaunch>()!.GameToken });
        f.Hub.OnMessage(g1, new GameReadyMsg());
        f.Hub.OnMessage(g2, new GameReadyMsg());
        f.Hub.OnMessage(g1, new RunAttemptReset());
        f.Hub.OnMessage(g2, new RunAttemptReset());

        f.Hub.OnMessage(g1, new RunFinished { TimeMs = 16_270, FinalAltitude = 480f });
        Assert.True(gc1.Last<RunFinishedAck>()!.SpectateRemaining);
        f.Hub.OnMessage(g2, new RunFinished { TimeMs = 90_000, FinalAltitude = 400f });
        Assert.Equal(MatchOutcome.YouWin, gc1.Last<MatchEnd>()!.Outcome);
        f.Hub.OnMessage(g1, new ReplayUpload { ContextId = matchId, Mode = GameMode.Duel, TimeMs = 16_270, DurationMs = 16_270, GzData = CheatedGz });

        var upload = gc1.Last<ReplayUploadAck>()!;
        Assert.True(upload.Ok, upload.Error);
        var row = f.Db.GetReplay(upload.ReplayId)!;
        Assert.True(row.Flagged);
        Assert.Contains("TELEPORT_UP", row.FlagReason);

        Assert.Equal(1020, f.Db.GetPlayerByUsername("alice")!.Elo);
        Assert.Equal(1, f.Db.GetPlayerByUsername("alice")!.Wins);
        var (matches, _) = f.Db.GetMatchesFor(row.PlayerId, 0, 10);
        var m = Assert.Single(matches);
        Assert.Equal("finish", m.Outcome);
        Assert.Equal(row.PlayerId, m.WinnerId);
    }
}
