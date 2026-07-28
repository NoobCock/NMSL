// Free-roam live E2E: a shove-enabled room with a fake member ("roambot")
// endlessly climbing a recorded replay; the real game joins as testbot and
// should see roambot's live peer ghost (with physical colliders).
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
const string LoopReplay = @"G:\Repo\NMSLBattleField\tests\NMSL.Server.Tests\Fixtures\legit-53s-run.nmslrpl";
string gameLocalSession = GameDir + @"\BepInEx\plugins\NMSLBattlefield\session.ini";

var dataDir = Path.Combine(AppContext.BaseDirectory, "serverdata");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

var config = new ServerConfig { Port = ProtocolInfo.DefaultServerPort, DataDir = dataDir, AdvertisedHost = "127.0.0.1" };
config.Rooms.Clear();
config.Rooms.Add(new RoomConfig { Name = "Shove Zone", MaxPlayers = 8, PosRateHz = 60, CollisionEnabled = true });
await using var server = new NmslServer(config);
server.Hub.LogEvent += line => Console.WriteLine($"[hub] {line}");
await server.StartAsync();
Console.WriteLine($"[e2e] room server on port {server.Port} (60 Hz, collision ON)");

var replay = ReplayData.LoadFile(LoopReplay);
float tickHz = replay.Header.TickHz <= 0 ? 30f : replay.Header.TickHz;

// roambot: join the room, then its game conn streams the replay on loop
var roambot = Conn.Login(server.Port, "roambot", "Roam Bot");
roambot.Send(new RoomJoinRequest { RoomId = 1 });
var rbJoin = roambot.WaitFor<RoomJoinResponse>(15);
if (!rbJoin.Ok) { Console.WriteLine($"[e2e] FAIL roambot join: {rbJoin.Error}"); return 1; }
var rbGame = Conn.Raw(server.Port);
rbGame.Send(new GameHello { GameToken = rbJoin.GameToken, ModVersion = "roambot" });
var rbAck = rbGame.WaitFor<GameHelloAck>(15);
Console.WriteLine($"[e2e] roambot in room: mode={rbAck.Mode} ctx={rbAck.ContextId} rate={rbAck.Rules.PosRateHz} collisionConv={(byte)rbAck.Rules.WinCondition}");

var streaming = true;
new Thread(() =>
{
    var sw = System.Diagnostics.Stopwatch.StartNew();
    while (streaming)
    {
        float t = (float)(sw.Elapsed.TotalSeconds);
        int idx = (int)(t * tickHz) % replay.Frames.Count; // loop forever
        var f = replay.Frames[idx];
        try
        {
            rbGame.Send(new PosUpdate { T = t, PotX = f.PotX, PotY = f.PotY, PotRotDeg = f.PotRotDeg, HammerX = f.HammerX, HammerY = f.HammerY });
        }
        catch { break; }
        Thread.Sleep(16); // ~60 Hz
    }
}) { IsBackground = true }.Start();
Console.WriteLine("[e2e] roambot streaming its climb on loop at ~60 Hz");

// testbot: join and hand the session to the real game
var testbot = Conn.Login(server.Port, "testbot", "Test Bot");
testbot.Send(new RoomJoinRequest { RoomId = 1 });
var tbJoin = testbot.WaitFor<RoomJoinResponse>(15);
if (!tbJoin.Ok) { Console.WriteLine($"[e2e] FAIL testbot join: {tbJoin.Error}"); return 1; }
var info = new SessionInfo
{
    ServerHost = "127.0.0.1",
    ServerPort = tbJoin.ServerPort,
    GameToken = tbJoin.GameToken,
    Mode = GameMode.FreeRoam,
    ContextId = "1",
    PlayerName = "testbot",
};
SessionFile.Save(info);
SessionFile.Save(info, gameLocalSession);
File.WriteAllText(Path.Combine(Path.GetDirectoryName(gameLocalSession)!, "platform.launch"),
    "utc=" + DateTime.UtcNow.ToString("o") + "\nby=RoomBot\n");
Console.WriteLine("[e2e] testbot session written; launch the game. Holding the room for 3 minutes...");

for (int i = 0; i < 18; i++)
{
    Thread.Sleep(10_000);
    try { testbot.Send(new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }); } catch { break; }
}

streaming = false;
SessionFile.Delete();
SessionFile.Delete(gameLocalSession);
Console.WriteLine("[e2e] FREE ROAM E2E OBSERVATION COMPLETE");
return 0;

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
        if (!lr.Ok) throw new Exception($"login failed: {lr.Error}");
        Console.WriteLine($"[e2e] {user} logged in");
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
                if (msg is not Pong && msg is not QueueStatus && msg is not ProfileUpdate
                    && msg is not RoomRoster && msg is not RoomPeerPos && msg is not RoomPeerLeft)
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
        catch { }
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
        catch { }
    }
}
