using NMSL.Shared;

namespace NMSL.Server.Core;

/// <summary>
/// Composition root and admin API for the WPF host: wires config -> db -> services ->
/// hub -> listener. Bind the UI to Hub events/snapshots; call the admin passthroughs here.
/// </summary>
public sealed class NmslServer : IAsyncDisposable
{
    private readonly NetServer _net;
    private readonly ServerFileLog _fileLog;

    public NmslServer(ServerConfig? config = null, IClock? clock = null, ServerFileLog? fileLog = null)
    {
        // Wire full platform codec into Framing (mod-only processes keep GameCodec).
        NMSL.Shared.Protocol.Codec.EnsureReady();
        Config = config ?? new ServerConfig();
        Clock = clock ?? new SystemClock();
        _fileLog = fileLog ?? new ServerFileLog(Path.Combine(Config.DataDir, "logs"));
        FileLog = _fileLog;
        Db = new Db(Path.Combine(Config.DataDir, "nmsl.db"));
        Accounts = new AccountService(Db, Clock);
        Replays = new ReplayStore(Config.DataDir);
        Avatars = new AvatarStore(Config.DataDir);
        Updates = new UpdateStore(Config.DataDir);
        // Host the inject payload for clients: zip Server\Mod (or Binaries\Mod) into updates/.
        var modBootstrap = Updates.BootstrapModFromNearby(AppContext.BaseDirectory);
        // Host the desktop client package for self-update on version mismatch.
        var clientBootstrap = Updates.BootstrapClientFromNearby(AppContext.BaseDirectory);
        Hub = new ServerHub(Config, Db, Accounts, Replays, Clock, Updates, Avatars);
        // Mirror every hub line to the durable daily log file.
        Hub.LogEvent += line => _fileLog.Write(line);
        Admin = new AdminService(Db, Accounts, Replays, Hub, Clock);
        _net = new NetServer(Config, Hub);
        _net.TickError += ex =>
        {
            _fileLog.WriteException("[tick] unhandled", ex);
            Hub.EmitLog("[tick] unhandled: " + ex.GetType().Name + ": " + ex.Message);
        };
        Hub.EmitLog("[server] file log: " + _fileLog.TodayPath);
        Hub.EmitLog("[server] mod package: " + modBootstrap.Message
            + (modBootstrap.Ok ? "" : " — clients cannot inject until a mod is published"));
        Hub.EmitLog("[server] client package: " + clientBootstrap.Message
            + (clientBootstrap.Ok ? "" : " — clients cannot self-update until a client package is published"));
    }

    public ServerConfig Config { get; }
    public IClock Clock { get; }
    public Db Db { get; }
    public AccountService Accounts { get; }
    public ReplayStore Replays { get; }
    public AvatarStore Avatars { get; }
    public ServerHub Hub { get; }

    /// <summary>Published client/mod update packages under DataDir/updates.</summary>
    public UpdateStore Updates { get; }

    /// <summary>Durable daily log under DataDir/logs (same instance the hub writes to).</summary>
    public ServerFileLog FileLog { get; }

    /// <summary>Account/replay/audit admin surface for the WPF host.</summary>
    public AdminService Admin { get; }

    /// <summary>The bot replay library (admin surface for the WPF host).</summary>
    public BotLibrary Bots => Hub.Bots;

    /// <summary>Actual bound port once started (supports ephemeral config.Port = 0).</summary>
    public int Port => _net.Port;

    public bool IsRunning => _net.IsRunning;

    public Task StartAsync() => _net.StartAsync();

    public Task StopAsync() => _net.StopAsync();

    // Admin passthroughs (snapshots and events live on Hub).
    public bool SetElo(string username, int elo) => Hub.SetElo(username, elo);
    public bool SetBestSpeedrun(string username, long bestMs) => Hub.SetBestSpeedrun(username, bestMs);
    public bool Ban(string username, string reason = "", long untilUnixMs = 0) => Hub.Ban(username, reason, untilUnixMs);
    public bool Unban(string username) => Hub.Unban(username);
    public bool Kick(string username) => Hub.Kick(username);

    /// <summary>Sends a ServerNotice to every online platform client. Returns the receiver count.</summary>
    public int Broadcast(string text, NoticeLevel level) => Hub.Broadcast(text, level);

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        Db.Dispose();
        _fileLog.Dispose();
    }
}
