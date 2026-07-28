// Live bot-duel E2E: import a real replay into the bot library, request a bot
// duel as testbot, accept, write the session file — the orchestrator launches
// the real game, which should fight the bot's live ghost.
using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Session;

const string GameDir = @"E:\SteamLibrary\steamapps\common\Getting Over It";
const string BotSourceReplay = @"G:\Repo\NMSLBattleField\tests\NMSL.Server.Tests\Fixtures\legit-53s-run.nmslrpl";
string gameLocalSession = GameDir + @"\BepInEx\plugins\NMSLBattlefield\session.ini";

var dataDir = Path.Combine(AppContext.BaseDirectory, "serverdata");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

var config = new ServerConfig { Port = ProtocolInfo.DefaultServerPort, DataDir = dataDir, AdvertisedHost = "127.0.0.1" };
await using var server = new NmslServer(config);
server.Hub.LogEvent += line => Console.WriteLine($"[hub] {line}");
await server.StartAsync();
Console.WriteLine($"[e2e] bot-duel server on port {server.Port}");

// seed the bot library with the real 53.5 s winning climb (< 2 min => Elite band)
var (row, importError) = server.Bots.ImportFile(BotSourceReplay, "Summit Racer", "ZHYU-donation", null);
Console.WriteLine($"[e2e] bot import: ok={row is not null} error='{importError}' tier={row?.Difficulty} time={row?.TimeMs} ms");
if (row is null) return 1;

var testbot = Conn.Login(server.Port, "testbot", "Test Bot");
testbot.Send(new BotDuelRequest { Difficulty = (BotDifficulty)row.Difficulty });
var resp = testbot.WaitFor<BotDuelResponse>(15);
if (!resp.Ok) { Console.WriteLine($"[e2e] FAIL bot duel: {resp.Error}"); return 1; }

var found = testbot.WaitFor<MatchFound>(15);
Console.WriteLine($"[e2e] match found vs {found.Opponent.Username} ({found.Opponent.Elo} elo)");
testbot.Send(new MatchAccept { MatchId = found.MatchId });
var launch = testbot.WaitFor<MatchLaunch>(30);
Console.WriteLine($"[e2e] MatchLaunch received; writing session file for the real game");

var info = new SessionInfo
{
    ServerHost = "127.0.0.1",
    ServerPort = launch.ServerPort,
    GameToken = launch.GameToken,
    Mode = GameMode.Duel,
    ContextId = launch.MatchId,
    PlayerName = "testbot",
};
SessionFile.Save(info);
SessionFile.Save(info, gameLocalSession);
File.WriteAllText(Path.Combine(Path.GetDirectoryName(gameLocalSession)!, "platform.launch"),
    "utc=" + DateTime.UtcNow.ToString("o") + "\nby=BotDuelE2E\n");
Console.WriteLine("[e2e] session written; launch the game. Holding the server for 4 minutes...");

var result = default(MatchResultMsg);
var stopAt = DateTime.UtcNow.AddMinutes(4);
while (DateTime.UtcNow < stopAt && result is null)
{
    try { result = testbot.WaitFor<MatchResultMsg>(10); }
    catch (TimeoutException) { testbot.Send(new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }); }
}
if (result is not null)
    Console.WriteLine($"[e2e] RESULT: {result.Outcome} winner={result.WinnerName} eloDelta={result.EloDelta} newElo={result.NewElo}");
else
    Console.WriteLine("[e2e] no result within the window (game not launched or match still running)");

SessionFile.Delete();
SessionFile.Delete(gameLocalSession);
Console.WriteLine("[e2e] BOT DUEL E2E COMPLETE");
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

    public static Conn Login(int port, string user, string display)
    {
        var tcp = new TcpClient();
        tcp.Connect("127.0.0.1", port);
        var c = new Conn(tcp) { Name = user };
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("pw-" + user))).ToLowerInvariant();
        c.Send(new RegisterRequest { Username = user, DisplayName = display, PasswordHash = hash });
        var lr = c.WaitFor<LoginResult>(15);
        if (!lr.Ok) throw new Exception($"login failed: {lr.Error}");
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
