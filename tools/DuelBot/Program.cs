// Full duel E2E: real server + real game (testbot) vs a simulated opponent
// (duelbot) that streams a recorded replay as its live position feed.
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;
using NMSL.Shared.Session;

const string GameDir = @"E:\SteamLibrary\steamapps\common\Getting Over It";
const string ReplayFile = GameDir + @"\BepInEx\plugins\NMSLBattlefield\replays\local-20260726-224912.nmslrpl";
string gameLocalSession = GameDir + @"\BepInEx\plugins\NMSLBattlefield\session.ini";

var dataDir = Path.Combine(AppContext.BaseDirectory, "serverdata");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

var config = new ServerConfig { Port = ProtocolInfo.DefaultServerPort, DataDir = dataDir, AdvertisedHost = "127.0.0.1" };
await using var server = new NmslServer(config);
server.Hub.LogEvent += line => Console.WriteLine($"[hub] {line}");
await server.StartAsync();
Console.WriteLine($"[e2e] duel server on port {server.Port}");

var replay = ReplayData.LoadFile(ReplayFile);
Console.WriteLine($"[e2e] bot script: {replay.Frames.Count} frames @ {replay.Header.TickHz} Hz, time {replay.Header.TimeMs} ms");

var testbot = Conn.Login(server.Port, "testbot", "Test Bot");
var duelbot = Conn.Login(server.Port, "duelbot", "Duel Bot");

testbot.Send(new QueueJoinRequest { Mode = GameMode.Duel });
duelbot.Send(new QueueJoinRequest { Mode = GameMode.Duel });
Console.WriteLine("[e2e] both queued");

var tbFound = testbot.WaitFor<MatchFound>(30);
var dbFound = duelbot.WaitFor<MatchFound>(30);
Console.WriteLine($"[e2e] match found: {tbFound.MatchId} (testbot vs {tbFound.Opponent.Username})");
testbot.Send(new MatchAccept { MatchId = tbFound.MatchId });
duelbot.Send(new MatchAccept { MatchId = dbFound.MatchId });

var tbLaunch = testbot.WaitFor<MatchLaunch>(30);
var dbLaunch = duelbot.WaitFor<MatchLaunch>(30);
Console.WriteLine("[e2e] both got MatchLaunch; writing session file for the REAL game (testbot side)");

var info = new SessionInfo
{
    ServerHost = "127.0.0.1",
    ServerPort = tbLaunch.ServerPort,
    GameToken = tbLaunch.GameToken,
    Mode = GameMode.Duel,
    ContextId = tbLaunch.MatchId,
    PlayerName = "testbot",
};
SessionFile.Save(info);
SessionFile.Save(info, gameLocalSession);
File.WriteAllText(Path.Combine(Path.GetDirectoryName(gameLocalSession)!, "platform.launch"),
    "utc=" + DateTime.UtcNow.ToString("o") + "\nby=DuelBot\n");

// duelbot's game connection: hello -> ready -> (countdown/go) -> stream replay -> finish
var botGame = Conn.Raw(server.Port);
botGame.Send(new GameHello { GameToken = dbLaunch.GameToken, ModVersion = "duelbot" });
var ack = botGame.WaitFor<GameHelloAck>(15);
if (!ack.Ok) { Console.WriteLine($"[e2e] FAIL bot hello: {ack.Error}"); return 1; }
botGame.Send(new GameReadyMsg());
Console.WriteLine("[e2e] bot game connection ready; waiting for the real game to launch + ready (up to 5 min)...");

var go = botGame.WaitFor<GoMsg>(300);
Console.WriteLine("[e2e] GO received - bot streaming replay as live positions");

// stream at 20 Hz on the replay clock; 1 Hz progress; finish at the recorded time
float tickHz = replay.Header.TickHz <= 0 ? 30f : replay.Header.TickHz;
long finishMs = replay.Header.TimeMs > 0 ? replay.Header.TimeMs : (long)(replay.Frames.Count * 1000f / tickHz);
float maxAlt = 0f;
var sw = System.Diagnostics.Stopwatch.StartNew();
long nextProgressMs = 0;
while (sw.ElapsedMilliseconds < finishMs)
{
    float t = sw.ElapsedMilliseconds / 1000f;
    int idx = Math.Min(replay.Frames.Count - 1, (int)(t * tickHz));
    var f = replay.Frames[idx];
    maxAlt = Math.Max(maxAlt, f.PotY);
    botGame.Send(new PosUpdate { T = t, PotX = f.PotX, PotY = f.PotY, PotRotDeg = f.PotRotDeg, HammerX = f.HammerX, HammerY = f.HammerY });
    if (sw.ElapsedMilliseconds >= nextProgressMs)
    {
        nextProgressMs += 1000;
        botGame.Send(new ProgressUpdate { MaxAltitude = maxAlt, ZoneIndex = ZoneIndex(maxAlt) });
    }
    Thread.Sleep(50);
}
botGame.Send(new RunFinished { TimeMs = finishMs, FinalAltitude = maxAlt });
Console.WriteLine($"[e2e] bot finished in {finishMs} ms (maxAlt {maxAlt:0.0})");

var botEnd = botGame.WaitFor<MatchEnd>(60);
Console.WriteLine($"[e2e] bot MatchEnd: {botEnd.Outcome} winner={botEnd.WinnerName}");
var tbResult = testbot.WaitFor<MatchResultMsg>(60);
Console.WriteLine($"[e2e] testbot platform result: {tbResult.Outcome} winner={tbResult.WinnerName} eloDelta={tbResult.EloDelta} newElo={tbResult.NewElo}");
var dbResult = duelbot.WaitFor<MatchResultMsg>(60);
Console.WriteLine($"[e2e] duelbot platform result: {dbResult.Outcome} winner={dbResult.WinnerName} eloDelta={dbResult.EloDelta} newElo={dbResult.NewElo}");

Console.WriteLine("[e2e] holding 25 s for the real game's duel replay upload...");
Thread.Sleep(25_000);
SessionFile.Delete();
SessionFile.Delete(gameLocalSession);
Console.WriteLine("[e2e] DUEL E2E COMPLETE");
return 0;

static byte ZoneIndex(float y)
{
    float[] th = { 7f, 82f, 123f, 162f, 216f, 249f, 281f, 317f, 359f, 470f };
    byte z = 0;
    for (int i = 0; i < th.Length; i++) { if (y >= th[i]) z = (byte)(i + 1); else break; }
    return z;
}

/// <summary>One TCP connection with a background reader and typed waits.</summary>
sealed class Conn
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly BlockingCollection<IMessage> _inbox = new();
    private readonly object _writeLock = new();
    public string Name = "";

    private Conn(TcpClient tcp)
    {
        _tcp = tcp;
        _stream = tcp.GetStream();
        new Thread(ReadLoop) { IsBackground = true }.Start();
        new Thread(PingLoop) { IsBackground = true }.Start();
    }

    private void PingLoop()
    {
        // the server drops connections silent >60s; keep every bot connection warm
        try
        {
            while (true)
            {
                Thread.Sleep(15_000);
                Send(new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
            }
        }
        catch { /* connection closed */ }
    }

    public static Conn Raw(int port)
    {
        var tcp = new TcpClient();
        tcp.Connect("127.0.0.1", port);
        return new Conn(tcp);
    }

    public static Conn Login(int port, string user, string display)
    {
        var c = Raw(port);
        c.Name = user;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pw-" + user))).ToLowerInvariant();
        c.Send(new RegisterRequest { Username = user, DisplayName = display, PasswordHash = hash });
        var lr = c.WaitFor<LoginResult>(15);
        if (!lr.Ok) throw new Exception($"login failed for {user}: {lr.Error}");
        Console.WriteLine($"[e2e] {user} logged in (elo {lr.Profile.Elo})");
        return c;
    }

    public void Send(IMessage msg)
    {
        lock (_writeLock)
            Framing.WriteMessage(_stream, msg);
    }

    public T WaitFor<T>(int timeoutSec) where T : class, IMessage
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSec);
        while (DateTime.UtcNow < deadline)
        {
            if (_inbox.TryTake(out var msg, 500))
            {
                if (msg is T match)
                    return match;
                if (msg is not Pong && msg is not QueueStatus && msg is not ProfileUpdate && msg is not OpponentPos && msg is not OpponentProgress)
                    Console.WriteLine($"[e2e] ({Name}) skipping {msg.Type}");
            }
        }
        throw new TimeoutException($"({Name}) timed out waiting for {typeof(T).Name}");
    }

    private void ReadLoop()
    {
        try
        {
            while (true)
            {
                var msg = Framing.ReadMessage(_stream);
                if (msg is null) break;
                if (msg is Ping p) { Send(new Pong { UnixMs = p.UnixMs }); continue; }
                _inbox.Add(msg);
            }
        }
        catch { /* connection closed */ }
    }
}
