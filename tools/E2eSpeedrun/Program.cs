// E2E: real server + platform-client handshake + live game mod picking up the session file.
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using NMSL.Server.Core;
using NMSL.Shared;
using NMSL.Shared.Protocol;
using NMSL.Shared.Session;

var dataDir = Path.Combine(AppContext.BaseDirectory, "serverdata");
if (Directory.Exists(dataDir)) Directory.Delete(dataDir, true);

var config = new ServerConfig { Port = ProtocolInfo.DefaultServerPort, DataDir = dataDir, AdvertisedHost = "127.0.0.1" };
await using var server = new NmslServer(config);
server.Hub.LogEvent += line => Console.WriteLine($"[hub] {line}");
await server.StartAsync();
Console.WriteLine($"[e2e] server started on port {server.Port}");

using var tcp = new TcpClient();
await tcp.ConnectAsync("127.0.0.1", server.Port);
var stream = tcp.GetStream();

string passHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("test-password"))).ToLowerInvariant();
Framing.WriteMessage(stream, new RegisterRequest { Username = "testbot", DisplayName = "Test Bot", PasswordHash = passHash });

SpeedrunStartResponse start = null;
var deadline = DateTime.UtcNow.AddSeconds(15);
bool loggedIn = false;
while (DateTime.UtcNow < deadline && start is null)
{
    var msg = Framing.ReadMessage(stream);
    if (msg is null) { Console.WriteLine("[e2e] server closed connection"); return 1; }
    Console.WriteLine($"[e2e] platform recv: {msg.Type}");
    if (msg is LoginResult lr)
    {
        Console.WriteLine($"[e2e]   login ok={lr.Ok} err='{lr.Error}' user={lr.Profile?.Username} elo={lr.Profile?.Elo}");
        if (!lr.Ok) return 1;
        loggedIn = true;
        Framing.WriteMessage(stream, new SpeedrunStartRequest());
    }
    else if (msg is SpeedrunStartResponse sr)
    {
        start = sr;
    }
}
if (!loggedIn || start is null || !start.Ok) { Console.WriteLine("[e2e] FAIL: no speedrun session"); return 1; }
Console.WriteLine($"[e2e] speedrun session={start.SessionId} token={start.GameToken[..8]}... host={start.ServerHost}:{start.ServerPort}");

var sessionInfo = new SessionInfo
{
    ServerHost = start.ServerHost,
    ServerPort = start.ServerPort,
    GameToken = start.GameToken,
    Mode = GameMode.Speedrun,
    ContextId = start.SessionId,
    PlayerName = "testbot",
};
SessionFile.Save(sessionInfo);
var gameLocal = @"E:\SteamLibrary\steamapps\common\Getting Over It\BepInEx\plugins\NMSLBattlefield\session.ini";
SessionFile.Save(sessionInfo, gameLocal);
File.WriteAllText(Path.Combine(Path.GetDirectoryName(gameLocal)!, "platform.launch"),
    "utc=" + DateTime.UtcNow.ToString("o") + "\nby=E2eSpeedrun\n");
Console.WriteLine($"[e2e] session file written to {SessionFile.DefaultPath} AND {gameLocal}; waiting for the live game mod to pick it up...");

// Keep the server up for 2 min while the game-side flow runs (cold launch: menu auto-start
// + scene load + countdown + some running time); ping every 10s to defeat idle-drop.
for (int i = 0; i < 12; i++)
{
    Thread.Sleep(10_000);
    try { Framing.WriteMessage(stream, new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }); }
    catch (Exception ex) { Console.WriteLine($"[e2e] platform conn dropped: {ex.Message}"); break; }
}

Console.WriteLine("[e2e] done observing; shutting down server (game mod will see a disconnect — expected).");
SessionFile.Delete();
SessionFile.Delete(gameLocal);
return 0;
