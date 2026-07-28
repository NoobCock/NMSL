using System.Diagnostics;
using NMSL.Client.Services;
using NMSL.Shared;
using NMSL.Shared.Session;

// Full-route automated test:
// stage inject payload → Doorstop ON → Steam launch → wait mono → inject → process alive
// Exit 0 = PASS, 1 = FAIL

const string DefaultGameDir = @"E:\SteamLibrary\steamapps\common\Getting Over It";

string gameDir = args.Length > 0 ? args[0] : DefaultGameDir;
if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NMSL_GAME_DIR")))
    gameDir = Environment.GetEnvironmentVariable("NMSL_GAME_DIR")!;

Console.WriteLine("=== NMSL LaunchRouteTest ===");
Console.WriteLine("gameDir=" + gameDir);
Console.WriteLine("time=" + DateTime.Now.ToString("o"));

// 0) Preflight
if (!ModDeployer.LooksLikeGameFolder(gameDir))
{
    Console.WriteLine("FAIL: not a GOI game folder");
    return 1;
}

// 1) Ensure doorstop was not left disabled
DoorstopControl.SetEnabled(gameDir, true);
bool doorstop = DoorstopControl.IsEnabled(gameDir);
Console.WriteLine("doorstop.enabled=" + doorstop);
if (!doorstop)
{
    Console.WriteLine("FAIL: could not enable Doorstop");
    return 1;
}

// 2) Stage inject payload (AppData, not plugins).
// Production clients get this from the server; the route test stages from Binaries/Mod or build output.
string? modSrc = FindLocalModDir();
if (modSrc == null)
{
    Console.WriteLine("FAIL: no local mod source for test (Binaries\\Mod or NMSL.Mod bin). "
        + "Build NMSL.Mod first. Production clients download from the server instead.");
    return 1;
}
var stage = InjectPayload.StageFromDirectory(modSrc, gameDir, version: "route-test");
Console.WriteLine("payload: " + stage.Message + " (from " + modSrc + ")");
if (!stage.Ok)
{
    Console.WriteLine("FAIL: " + stage.Message);
    return 1;
}

// 3) Assert NMSL not in BepInEx plugins
string plugins = Path.Combine(gameDir, "BepInEx", "plugins");
if (Directory.Exists(plugins))
{
    var nmslDlls = Directory.GetFiles(plugins, "NMSL*.dll", SearchOption.AllDirectories);
    if (nmslDlls.Length > 0)
    {
        Console.WriteLine("WARN: leftover NMSL dlls under plugins (cleaning):");
        foreach (var f in nmslDlls)
        {
            Console.WriteLine("  " + f);
            try { File.Delete(f); } catch (Exception ex) { Console.WriteLine("  delete failed: " + ex.Message); }
        }
        nmslDlls = Directory.GetFiles(plugins, "NMSL*.dll", SearchOption.AllDirectories);
        if (nmslDlls.Length > 0)
        {
            Console.WriteLine("FAIL: could not remove NMSL from plugins");
            return 1;
        }
    }
}
Console.WriteLine("plugins: no NMSL*.dll (good)");

// 4) Kill existing game so we get a clean Steam launch
foreach (var p in Process.GetProcessesByName(GameLauncher.GameProcessName))
{
    try
    {
        Console.WriteLine("killing existing PID " + p.Id);
        p.Kill();
        p.WaitForExit(10000);
    }
    catch (Exception ex)
    {
        Console.WriteLine("kill note: " + ex.Message);
    }
}
await Task.Delay(2000);

// 5) Full route via GameLauncher
var settings = new ClientSettings { GamePath = gameDir, Host = "127.0.0.1", Port = ProtocolInfo.DefaultServerPort };
var launcher = new GameLauncher(settings, "LaunchRouteTest");

Console.WriteLine("running LaunchRouteAsync (Steam + inject)...");
var result = await launcher.LaunchRouteAsync(
    "127.0.0.1",
    ProtocolInfo.DefaultServerPort,
    gameToken: "route-test-" + DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
    mode: GameMode.Practice,
    contextId: "route-test",
    ct: CancellationToken.None);

Console.WriteLine(result.FormatReport());

// 6) Extra: process still alive after report
bool alive = false;
try
{
    if (result.GamePid > 0)
    {
        var p = Process.GetProcessById(result.GamePid);
        alive = !p.HasExited;
    }
}
catch { alive = false; }
Console.WriteLine("post-check alive=" + alive);

if (!result.Ok || !alive)
{
    Console.WriteLine("=== FAIL ===");
    return 1;
}

Console.WriteLine("=== PASS ===");
return 0;

static string? FindLocalModDir()
{
    string baseDir = AppContext.BaseDirectory;
    var candidates = new List<string>
    {
        Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "Binaries", "Mod")),
        Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "Binaries", "Mod")),
        Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "NMSL.Mod", "bin", "Release", "net472")),
        Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "src", "NMSL.Mod", "bin", "Debug", "net472")),
    };
    try
    {
        var dir = new DirectoryInfo(baseDir);
        for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
        {
            candidates.Add(Path.Combine(dir.FullName, "Binaries", "Mod"));
            candidates.Add(Path.Combine(dir.FullName, "src", "NMSL.Mod", "bin", "Release", "net472"));
            candidates.Add(Path.Combine(dir.FullName, "src", "NMSL.Mod", "bin", "Debug", "net472"));
        }
    }
    catch { /* ignore */ }

    foreach (string c in candidates)
    {
        try
        {
            string full = Path.GetFullPath(c);
            if (File.Exists(Path.Combine(full, "NMSL.Mod.dll"))
                && File.Exists(Path.Combine(full, "NMSL.Shared.Game.dll")))
                return full;
        }
        catch { /* try next */ }
    }
    return null;
}
