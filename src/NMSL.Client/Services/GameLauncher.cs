using System.Diagnostics;
using System.IO;
using NMSL.Shared;
using NMSL.Shared.Session;

namespace NMSL.Client.Services;

/// <summary>
/// Platform launch:
/// 1) Ensure NMSL inject payload is present under %APPDATA%\NMSLBattlefield\Inject
///    (downloaded from the server on login — never from Client\Mod).
/// 2) Write session under &lt;Game&gt;\NMSLBattlefield\.
/// 3) Start the game <b>via Steam</b> (required — direct exe crashes / skips Steam).
/// 4) Wait until GettingOverIt is alive with Mono loaded, then mono-inject NMSL.
/// Doorstop stays enabled so BepInEx + other mods keep working.
/// </summary>
public sealed class GameLauncher
{
    public const string GameProcessName = "GettingOverIt";

    private readonly ClientSettings _settings;
    private readonly string _username;

    public GameLauncher(ClientSettings settings, string username)
    {
        _settings = settings;
        _username = username;
    }

    public string GameDataDir => InjectPayload.GameDataDir(_settings.GamePath);

    public string ReplaysDir => Path.Combine(GameDataDir, "replays");

    public bool GamePathLooksValid => ModDeployer.LooksLikeGameFolder(_settings.GamePath);

    public bool IsModReady =>
        GamePathLooksValid && InjectPayload.IsReady();

    public Task<InjectPayload.Result> EnsurePayloadAsync(CancellationToken ct = default)
        => InjectPayload.EnsureStagedAsync(_settings.GamePath, ct);

    public async Task WriteSessionAndLaunchAsync(
        string serverHost, int serverPort, string gameToken, GameMode mode, string contextId,
        CancellationToken ct = default)
    {
        var result = await LaunchRouteAsync(serverHost, serverPort, gameToken, mode, contextId, ct)
            .ConfigureAwait(true);
        if (!result.Ok)
            throw new InvalidOperationException(result.Summary);
    }

    /// <summary>Full launch route with structured result (used by automated tests).</summary>
    public async Task<LaunchRouteResult> LaunchRouteAsync(
        string serverHost, int serverPort, string gameToken, GameMode mode, string contextId,
        CancellationToken ct = default)
    {
        var r = new LaunchRouteResult();
        try
        {
            if (!GamePathLooksValid)
            {
                r.Fail("Game folder is not a Getting Over It install.");
                return r;
            }

            r.GameRoot = Path.GetFullPath(_settings.GamePath.Trim());

            var stage = await EnsurePayloadAsync(ct).ConfigureAwait(false);
            r.PayloadStaged = stage.Ok;
            r.PayloadDir = stage.InjectDir;
            if (!stage.Ok)
            {
                r.Fail(stage.Message
                    + " Log in so the client can download the mod package from the server first.");
                return r;
            }

            try { DoorstopControl.SetEnabled(r.GameRoot, true); }
            catch (Exception ex) { r.Notes.Add("Doorstop enable: " + ex.Message); }
            r.DoorstopEnabled = DoorstopControl.IsEnabled(r.GameRoot);

            string resolvedHost = string.IsNullOrWhiteSpace(serverHost) || serverHost == "0.0.0.0"
                ? _settings.Host
                : serverHost;
            var info = new SessionInfo
            {
                ServerHost = resolvedHost,
                ServerPort = serverPort,
                GameToken = gameToken,
                Mode = mode,
                ContextId = contextId,
                PlayerName = _username,
            };

            SessionFile.Save(info);
            Directory.CreateDirectory(GameDataDir);
            string sessionPath = InjectPayload.SessionPath(r.GameRoot);
            SessionFile.Save(info, sessionPath);
            // Stage custom avatar PNG for the in-game hold-Tab roster.
            AvatarDiskCache.StageForGame(GameDataDir);
            File.WriteAllText(Path.Combine(GameDataDir, "platform.launch"),
                "utc=" + DateTime.UtcNow.ToString("o") + "\nby=NMSL.Client\ninject=1\n");
            r.SessionPath = sessionPath;
            r.SessionWritten = File.Exists(sessionPath);

            // Snapshot PIDs before Steam start so we can detect a new game process.
            var before = SnapshotGamePids();
            r.LaunchViaSteam = true;
            LaunchViaSteam();
            r.SteamLaunchIssued = true;

            Process? proc = await WaitForNewGameProcessAsync(before, TimeSpan.FromSeconds(90), ct)
                .ConfigureAwait(false);
            if (proc == null)
            {
                r.Fail("Steam was started but GettingOverIt.exe never appeared (90s). "
                    + "Is Steam running and logged in?");
                return r;
            }

            r.GamePid = proc.Id;
            r.Notes.Add("Game PID " + proc.Id);

            // Inject as soon as title screen is up:
            //   Mono mapped + Unity game window present (UnityWndClass / title).
            // Avoid fixed multi-second delays that leave the user staring at the menu.
            bool ready = await WaitForTitleScreenReadyAsync(proc, TimeSpan.FromSeconds(90), ct)
                .ConfigureAwait(false);
            if (!ready || proc.HasExited)
            {
                r.Fail("Game never reached title screen ready (PID " + proc.Id
                    + "). Mono/window wait failed or process died.");
                return r;
            }
            r.SurvivedStartup = true;
            r.MonoReady = true;
            r.Notes.Add("Title screen ready — injecting immediately.");

            try
            {
                using var inj = new MonoInjector(proc);
                inj.Inject(InjectPayload.ModDllPath, "NMSL.Mod", "NmslEntry", "Inject");
                r.InjectAttempted = true;
            }
            catch (Exception ex)
            {
                r.InjectAttempted = true;
                r.InjectError = ex.Message;
                // Do not treat inject failure as total failure if game still lives —
                // but report clearly.
                await Task.Delay(2000, ct).ConfigureAwait(false);
                proc.Refresh();
                if (proc.HasExited)
                {
                    r.Fail("NMSL inject crashed the game: " + ex.Message);
                    return r;
                }
                r.Fail("NMSL inject failed (game still running): " + ex.Message);
                return r;
            }

            await Task.Delay(3000, ct).ConfigureAwait(false);
            proc.Refresh();
            if (proc.HasExited)
            {
                r.Fail("Game crashed within 3s after NMSL inject.");
                return r;
            }

            r.InjectOk = true;
            r.GameStillAlive = true;
            r.Ok = true;
            r.Summary = "OK: Steam launch PID " + proc.Id
                + ", Doorstop=" + r.DoorstopEnabled
                + ", Mono ready, NMSL injected, process alive.";
            return r;
        }
        catch (Exception ex)
        {
            r.Fail(ex.Message);
            return r;
        }
    }

    private static HashSet<int> SnapshotGamePids()
    {
        var set = new HashSet<int>();
        try
        {
            foreach (var p in Process.GetProcessesByName(GameProcessName))
            {
                try { set.Add(p.Id); } catch { /* ignore */ }
                finally { try { p.Dispose(); } catch { /* ignore */ } }
            }
        }
        catch { /* ignore */ }
        return set;
    }

    private static void LaunchViaSteam()
    {
        Process.Start(new ProcessStartInfo("steam://rungameid/" + ProtocolInfo.SteamAppId)
        {
            UseShellExecute = true,
        });
    }

    private static async Task<Process?> WaitForNewGameProcessAsync(
        HashSet<int> before, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        // Steam often reuses an already-running game instead of starting a new PID.
        // When the pre-launch snapshot is non-empty, only wait a short grace for a
        // brand-new process, then accept the live PID so re-launch (view/match/room)
        // does not block for the full timeout after session.ini was already written.
        TimeSpan reuseAfter = before.Count > 0 ? TimeSpan.FromSeconds(2) : timeout;

        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                Process? liveExisting = null;
                foreach (var p in Process.GetProcessesByName(GameProcessName))
                {
                    try
                    {
                        if (p.HasExited)
                        {
                            try { p.Dispose(); } catch { /* ignore */ }
                            continue;
                        }

                        if (!before.Contains(p.Id))
                        {
                            if (liveExisting != null)
                                try { liveExisting.Dispose(); } catch { /* ignore */ }
                            return p;
                        }

                        if (liveExisting == null)
                            liveExisting = p;
                        else
                            try { p.Dispose(); } catch { /* ignore */ }
                    }
                    catch
                    {
                        try { p.Dispose(); } catch { /* ignore */ }
                    }
                }

                if (liveExisting != null && sw.Elapsed >= reuseAfter)
                    return liveExisting;

                if (liveExisting != null)
                    try { liveExisting.Dispose(); } catch { /* ignore */ }
            }
            catch { /* ignore */ }
            await Task.Delay(500, ct).ConfigureAwait(false);
        }

        // Fallback: any live game process (user already had it open / Steam reused).
        try
        {
            foreach (var p in Process.GetProcessesByName(GameProcessName))
            {
                try
                {
                    if (!p.HasExited)
                        return p;
                }
                catch
                {
                    try { p.Dispose(); } catch { /* ignore */ }
                }
            }
        }
        catch { /* ignore */ }
        return null;
    }

    /// <summary>
    /// Ready when: process alive, mono-2.0-bdwgc mapped, and the real Unity game
    /// window exists (title screen after engine load). Polls ~every 100ms.
    /// </summary>
    private static async Task<bool> WaitForTitleScreenReadyAsync(
        Process proc, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        bool monoSeen = false;
        bool windowSeen = false;
        // Require window + mono for a couple consecutive polls so we don't inject
        // on a half-created HWND.
        int readyHits = 0;
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                proc.Refresh();
                if (proc.HasExited)
                    return false;

                if (!monoSeen)
                    monoSeen = MonoInjector.IsMonoLoaded(proc);
                if (!windowSeen)
                    windowSeen = GameWindowProbe.HasGameWindow(proc.Id);

                if (monoSeen && windowSeen)
                {
                    readyHits++;
                    if (readyHits >= 2)
                        return true;
                }
                else
                {
                    readyHits = 0;
                }
            }
            catch { /* ignore */ }
            await Task.Delay(100, ct).ConfigureAwait(false);
        }
        return monoSeen && windowSeen;
    }

    public void DeleteSessionFiles()
    {
        SessionFile.Delete();
        try
        {
            string p = InjectPayload.SessionPath(_settings.GamePath);
            if (File.Exists(p))
                File.Delete(p);
        }
        catch { /* ignore */ }
    }

    /// <summary>
    /// Unified offline viewer (Watch / Spectate / Inspect are in-game modes).
    /// Session context: <c>view:file1[;file2…]</c>.
    /// </summary>
    public Task LaunchViewAsync(string[] replayFileNames, CancellationToken ct = default)
        => WriteSessionAndLaunchAsync(_settings.Host, _settings.Port, "", GameMode.Practice,
            "view:" + string.Join(";", replayFileNames), ct);

    /// <summary>Legacy alias — opens unified View.</summary>
    public Task LaunchReplayAsync(string replayFileName, CancellationToken ct = default)
        => LaunchViewAsync(new[] { replayFileName }, ct);

    /// <summary>Legacy alias — opens unified View (multi-file).</summary>
    public Task LaunchSpectateAsync(string[] replayFileNames, CancellationToken ct = default)
        => LaunchViewAsync(replayFileNames, ct);

    /// <summary>Legacy alias — opens unified View.</summary>
    public Task LaunchInspectAsync(string replayFileName, CancellationToken ct = default)
        => LaunchViewAsync(new[] { replayFileName }, ct);
}

/// <summary>Structured result for automated full-route launch tests.</summary>
public sealed class LaunchRouteResult
{
    public bool Ok { get; set; }
    public string Summary { get; set; } = "";
    public string GameRoot { get; set; } = "";
    public string PayloadDir { get; set; } = "";
    public string SessionPath { get; set; } = "";
    public bool PayloadStaged { get; set; }
    public bool DoorstopEnabled { get; set; }
    public bool SessionWritten { get; set; }
    public bool LaunchViaSteam { get; set; }
    public bool SteamLaunchIssued { get; set; }
    public int GamePid { get; set; }
    public bool SurvivedStartup { get; set; }
    public bool MonoReady { get; set; }
    public bool InjectAttempted { get; set; }
    public bool InjectOk { get; set; }
    public string? InjectError { get; set; }
    public bool GameStillAlive { get; set; }
    public List<string> Notes { get; } = new();

    public void Fail(string summary)
    {
        Ok = false;
        Summary = summary;
    }

    public string FormatReport()
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine(Ok ? "PASS" : "FAIL");
        sb.AppendLine(Summary);
        sb.AppendLine("  gameRoot=" + GameRoot);
        sb.AppendLine("  payloadStaged=" + PayloadStaged + " dir=" + PayloadDir);
        sb.AppendLine("  doorstopEnabled=" + DoorstopEnabled);
        sb.AppendLine("  sessionWritten=" + SessionWritten + " path=" + SessionPath);
        sb.AppendLine("  steamLaunch=" + SteamLaunchIssued);
        sb.AppendLine("  pid=" + GamePid);
        sb.AppendLine("  survivedStartup=" + SurvivedStartup);
        sb.AppendLine("  monoReady=" + MonoReady);
        sb.AppendLine("  injectAttempted=" + InjectAttempted + " injectOk=" + InjectOk);
        if (!string.IsNullOrEmpty(InjectError))
            sb.AppendLine("  injectError=" + InjectError);
        sb.AppendLine("  gameStillAlive=" + GameStillAlive);
        foreach (string n in Notes)
            sb.AppendLine("  note: " + n);
        return sb.ToString();
    }
}
