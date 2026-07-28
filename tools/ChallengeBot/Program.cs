// Challenge E2E: "challenger" uploads a PB speedrun via a fake game connection,
// challenges "testbot"; the harness plays testbot's client role (accept ->
// download ghost -> session file). The orchestrator then launches the real game,
// which should run a ghost-race (challenger's summit run as the pace ghost).
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Session;

const string GameDir = @"E:\SteamLibrary\steamapps\common\Getting Over It";
const string PbReplayFile = GameDir + @"\BepInEx\plugins\NMSLBattlefield\replays\local-20260726-224912.nmslrpl";
string replaysDir = GameDir + @"\BepInEx\plugins\NMSLBattlefield\replays";
string gameLocalSession = GameDir + @"\BepInEx\plugins\NMSLBattlefield\session.ini";

var dataDir = Path.Combine(AppContext.BaseDirectory, "serverdata");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

var config = new ServerConfig { Port = ProtocolInfo.DefaultServerPort, DataDir = dataDir, AdvertisedHost = "127.0.0.1" };
await using var server = new NmslServer(config);
server.Hub.LogEvent += line => Console.WriteLine($"[hub] {line}");
await server.StartAsync();
Console.WriteLine($"[e2e] challenge server on port {server.Port}");

// --- challenger: platform login, speedrun session, fake game run, PB upload ---
var challenger = Conn.Login(server.Port, "challenger", "The Challenger");
challenger.Send(new SpeedrunStartRequest());
var start = challenger.WaitFor<SpeedrunStartResponse>(15);
if (!start.Ok) { Console.WriteLine("[e2e] FAIL: no speedrun session"); return 1; }

var chalGame = Conn.Raw(server.Port);
chalGame.Send(new GameHello { GameToken = start.GameToken, ModVersion = "challengebot" });
var ack = chalGame.WaitFor<GameHelloAck>(15);
if (!ack.Ok) { Console.WriteLine($"[e2e] FAIL: hello {ack.Error}"); return 1; }
chalGame.Send(new GameReadyMsg());
chalGame.WaitFor<GoMsg>(30);
byte[] pbBytes = File.ReadAllBytes(PbReplayFile);
chalGame.Send(new RunFinished { TimeMs = 62762, FinalAltitude = 469.6f });
chalGame.Send(new ReplayUpload { ContextId = ack.ContextId, Mode = GameMode.Speedrun, DurationMs = 62761, TimeMs = 62762, GzData = pbBytes });
var upAck = chalGame.WaitFor<ReplayUploadAck>(30);
Console.WriteLine($"[e2e] challenger PB uploaded: replay #{upAck.ReplayId}");

// --- testbot: platform login; challenger challenges them ---
var testbot = Conn.Login(server.Port, "testbot", "Test Bot");
challenger.Send(new ChallengeCreateRequest { TargetUsername = "testbot", ReplayId = -1 });
var created = challenger.WaitFor<ChallengeCreateResponse>(15);
if (!created.Ok) { Console.WriteLine($"[e2e] FAIL create: {created.Error}"); return 1; }
Console.WriteLine($"[e2e] challenge #{created.Challenge.Id} created (target time {created.Challenge.TargetTimeMs} ms)");

var notify = testbot.WaitFor<ChallengeNotify>(15);
Console.WriteLine($"[e2e] testbot notified: from {notify.Challenge.FromUsername}, state {notify.Challenge.State}");

// --- testbot accepts; harness performs the client's download+session steps ---
testbot.Send(new ChallengeRespondRequest { ChallengeId = created.Challenge.Id, Accept = true });
var resp = testbot.WaitFor<ChallengeRespondResponse>(15);
if (!resp.Ok) { Console.WriteLine($"[e2e] FAIL accept: {resp.Error}"); return 1; }
Console.WriteLine($"[e2e] accepted: session {resp.SessionId}, ghost replay #{resp.ReplayId}, target {resp.TargetTimeMs} ms");

testbot.Send(new ReplayDownloadRequest { ReplayId = resp.ReplayId });
var dl = testbot.WaitFor<ReplayDownloadResponse>(30);
if (!dl.Ok) { Console.WriteLine($"[e2e] FAIL download: {dl.Error}"); return 1; }
string ghostFile = $"challenge-{created.Challenge.Id}.nmslrpl";
Directory.CreateDirectory(replaysDir);
File.WriteAllBytes(Path.Combine(replaysDir, ghostFile), dl.Data);
Console.WriteLine($"[e2e] ghost replay written: {ghostFile} ({dl.Data.Length} bytes)");

var info = new SessionInfo
{
    ServerHost = "127.0.0.1",
    ServerPort = resp.ServerPort,
    GameToken = resp.GameToken,
    Mode = GameMode.Speedrun,
    ContextId = $"challenge:{created.Challenge.Id}|{ghostFile}",
    PlayerName = "testbot",
};
SessionFile.Save(info);
SessionFile.Save(info, gameLocalSession);
File.WriteAllText(Path.Combine(Path.GetDirectoryName(gameLocalSession)!, "platform.launch"),
    "utc=" + DateTime.UtcNow.ToString("o") + "\nby=ChallengeBot\n");
Console.WriteLine("[e2e] session file written; launch the game now. Holding the server for 5 minutes...");

// Hold the server while the real game runs the ghost-race; report challenge state each minute.
for (int i = 0; i < 30; i++)
{
    Thread.Sleep(10_000);
    try { testbot.Send(new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }); } catch { break; }
    if (i % 6 == 5)
    {
        testbot.Send(new ChallengeListRequest());
        try
        {
            var list = testbot.WaitFor<ChallengeListResponse>(10);
            foreach (var c in list.Challenges)
                Console.WriteLine($"[e2e] challenge #{c.Id}: state={c.State} result={c.ResultTimeMs} ms");
        }
        catch (TimeoutException) { Console.WriteLine("[e2e] list poll timed out"); }
    }
}

SessionFile.Delete();
SessionFile.Delete(gameLocalSession);
Console.WriteLine("[e2e] CHALLENGE E2E OBSERVATION COMPLETE");
return 0;

/// <summary>One TCP connection with a background reader, heartbeats, and typed waits.</summary>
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
                if (msg is not Pong && msg is not QueueStatus && msg is not ProfileUpdate)
                    Console.WriteLine($"[e2e] ({Name}) skipping {msg.Type}");
            }
        }
        throw new TimeoutException($"({Name}) timed out waiting for {typeof(T).Name}");
    }

    private void PingLoop()
    {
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
