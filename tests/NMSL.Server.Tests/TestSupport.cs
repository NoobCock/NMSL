using NMSL.Server.Core;
using NMSL.Shared.Protocol;
using Xunit;

namespace NMSL.Server.Tests;

internal sealed class FakeClock : IClock
{
    public long UnixMs { get; set; } = 1_700_000_000_000;
    public void Advance(long ms) => UnixMs += ms;
}

internal sealed class FakeChannel : IClientChannel
{
    private readonly List<IMessage> _sent = new();

    public bool Closed { get; private set; }
    public string RemoteName => "fake";
    public bool IsOpen => !Closed;

    public void Send(IMessage message)
    {
        lock (_sent)
        {
            _sent.Add(message);
        }
    }

    public void Close() => Closed = true;

    public List<IMessage> Sent
    {
        get
        {
            lock (_sent)
            {
                return _sent.ToList();
            }
        }
    }

    public T? Last<T>() where T : class, IMessage => Sent.OfType<T>().LastOrDefault();

    public List<T> All<T>() where T : IMessage => Sent.OfType<T>().ToList();
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } =
        System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nmsl-tests", Guid.NewGuid().ToString("N"));

    public TempDir()
    {
        Directory.CreateDirectory(Path);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch
        {
            // best effort; temp dir
        }
    }
}

/// <summary>ServerHub + real Db in a temp dir, driven by a fake clock and fake channels — no sockets.</summary>
internal sealed class HubFixture : IDisposable
{
    public TempDir Dir { get; } = new();
    public FakeClock Clock { get; } = new();
    public ServerConfig Config { get; }
    public Db Db { get; }
    public AccountService Accounts { get; }
    public ReplayStore Replays { get; }
    public ServerHub Hub { get; }
    public AdminService Admin { get; }

    public HubFixture(Action<ServerConfig>? configure = null)
    {
        NMSL.Shared.Protocol.Codec.EnsureReady();
        Config = new ServerConfig
        {
            DataDir = Dir.Path,
            IdleTimeoutSec = 1_000_000, // keep the fake-clock jumps from tripping the idle reaper
        };
        configure?.Invoke(Config);
        Db = new Db(System.IO.Path.Combine(Dir.Path, "nmsl.db"));
        Accounts = new AccountService(Db, Clock);
        Replays = new ReplayStore(Dir.Path);
        Hub = new ServerHub(Config, Db, Accounts, Replays, Clock);
        Admin = new AdminService(Db, Accounts, Replays, Hub, Clock);
    }

    public (ClientSession Session, FakeChannel Channel) ConnectPlatform(string username)
    {
        var ch = new FakeChannel();
        var s = Hub.OnConnected(ch);
        Hub.OnMessage(s, new RegisterRequest { Username = username, PasswordHash = "cafebabe" });
        var result = ch.Last<LoginResult>();
        Assert.NotNull(result);
        Assert.True(result.Ok, "register failed: " + result.Error);
        return (s, ch);
    }

    public void Dispose()
    {
        Db.Dispose();
        Dir.Dispose();
    }
}
