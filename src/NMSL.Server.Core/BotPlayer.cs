using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

/// <summary>
/// A virtual game-side participant that makes a library replay play a duel. It plugs
/// into the existing match machinery as an in-process <see cref="IClientChannel"/>
/// (the same shape as the test fakes): once the match reaches Launching it "connects"
/// via <see cref="ServerHub.OnConnected"/>, auto-GameHellos with its side's token and
/// auto-GameReadies. After Go it streams the replay frames as PosUpdate (20 Hz) and
/// ProgressUpdate (1 Hz).
///
/// NMSLRPL2 motor tapes: PosUpdate streams pot/tip display slots from each frame
/// (INPUT carries a serialized display track; TELEPORT uses RB0/RB5). Live multiplayer
/// PosUpdate stays tip-based at PosRateHz — network is a display feed, not a motor tape.
/// RPL1 cannot load (parser rejects).
///
/// The hub Tick runs at 1 Hz — far too coarse for a 20 Hz stream — so the bot owns a
/// 50 ms <see cref="Timer"/> whose callback only calls <see cref="ServerHub.OnMessage"/>
/// fast paths plus one final RunFinished at the replay's finish time.
///
/// Lock ordering: the hub lock may be held while taking the bot lock (Activate, Send),
/// never the reverse — the timer callback always releases the bot lock before calling
/// into the hub.
/// </summary>
internal sealed class BotPlayer : IClientChannel
{
    private readonly int _timerPeriodMs;
    private const int ProgressIntervalMs = 1000;
    private const int PingIntervalMs = 5000;

    private static readonly float[] ZoneThresholds =
    {
        7f, 82f, 123f, 162f, 216f, 249f, 281f, 317f, 359f, 470f,
    };

    private readonly object _lock = new();
    private readonly ServerHub _hub;
    private readonly IClock _clock;
    private readonly string _username;
    private readonly List<ReplayFrame> _frames;
    private readonly float[] _maxAltUpTo;
    private readonly float _tickHz;
    private readonly long _finishTimeMs;

    private ClientSession? _session;
    private Timer? _timer;
    private long _goUnixMs = -1;
    private long _lastPosElapsedMs = -1;
    private long _lastProgressElapsedMs = -1;
    private long _lastPingUnixMs;
    private bool _finishSent;
    private bool _disposed;

    public BotPlayer(ServerHub hub, IClock clock, ReplayData replay, string username, byte posRateHz = 20)
    {
        if (replay == null)
            throw new ArgumentNullException(nameof(replay));
        if (replay.Header.Version != ReplayData.CurrentVersion)
            throw new InvalidDataException(
                "BotPlayer requires NMSLRPL2 (version " + ReplayData.CurrentVersion
                + "); got version " + replay.Header.Version);
        if (replay.Frames == null || replay.Frames.Count == 0)
            throw new InvalidDataException("BotPlayer: replay has no frames.");

        _hub = hub;
        _clock = clock;
        _username = username;
        int rate = posRateHz > 0 ? Math.Clamp(posRateHz, (byte)10, (byte)120) : 20;
        _timerPeriodMs = Math.Max(8, 1000 / rate);
        _frames = replay.Frames;
        _finishTimeMs = Math.Max(0, replay.Header.TimeMs);
        float hz = replay.Header.TickHz;
        _tickHz = hz is < 5f or > 240f ? ReplayData.DefaultTickHz : hz;
        _maxAltUpTo = new float[_frames.Count];
        float max = float.MinValue;
        for (int i = 0; i < _frames.Count; i++)
        {
            // Forward-filled pot Y from TELEPORT keyframes (see ReplayData.FromGzipBytes).
            max = Math.Max(max, _frames[i].PotY);
            _maxAltUpTo[i] = max == float.MinValue ? 0f : max;
        }
    }

    public string RemoteName => "bot:" + _username;

    public bool IsOpen
    {
        get
        {
            lock (_lock)
            {
                return !_disposed;
            }
        }
    }

    public void Activate(string gameToken)
    {
        var session = _hub.OnConnected(this);
        lock (_lock)
        {
            if (_disposed)
                return;
            _session = session;
            _lastPingUnixMs = _clock.UnixMs;
        }
        _hub.OnMessage(session, new GameHello { GameToken = gameToken, ModVersion = "bot" });
        _hub.OnMessage(session, new GameReadyMsg());
        _hub.OnMessage(session, new RunAttemptReset());
        lock (_lock)
        {
            if (_goUnixMs < 0)
                _goUnixMs = _clock.UnixMs;
            if (!_disposed && _timer == null)
                _timer = new Timer(_ => Pump(), null, _timerPeriodMs, _timerPeriodMs);
        }
    }

    public void Send(IMessage message)
    {
        switch (message)
        {
            case GoMsg go:
                lock (_lock)
                {
                    if (_goUnixMs < 0)
                        _goUnixMs = go.ServerUnixMs;
                }
                break;
            case MatchEnd:
                Shutdown(notifyHub: true);
                break;
        }
    }

    public void Close() => Shutdown(notifyHub: true);

    private void Pump()
    {
        ClientSession? session;
        long go;
        lock (_lock)
        {
            if (_disposed || _session == null)
                return;
            session = _session;
            go = _goUnixMs;
        }

        long now = _clock.UnixMs;
        if (go < 0)
        {
            bool ping = false;
            lock (_lock)
            {
                if (!_disposed && now - _lastPingUnixMs >= PingIntervalMs)
                {
                    _lastPingUnixMs = now;
                    ping = true;
                }
            }
            if (ping)
                _hub.OnMessage(session, new Ping { UnixMs = now });
            return;
        }

        long elapsed = Math.Max(0, now - go);
        bool sendPos = false, sendProgress = false, sendFinish = false;
        lock (_lock)
        {
            if (_disposed || _finishSent)
                return;
            if (elapsed != _lastPosElapsedMs)
            {
                _lastPosElapsedMs = elapsed;
                sendPos = true;
            }
            if (_lastProgressElapsedMs < 0 || elapsed - _lastProgressElapsedMs >= ProgressIntervalMs)
            {
                _lastProgressElapsedMs = elapsed;
                sendProgress = true;
            }
            if (elapsed >= _finishTimeMs)
            {
                _finishSent = true;
                sendFinish = true;
            }
        }

        int idx = FrameIndexAt(elapsed);
        if (sendPos && idx >= 0)
        {
            var f = _frames[idx];
            _hub.OnMessage(session, new PosUpdate
            {
                T = elapsed / 1000f,
                PotX = f.PotX,
                PotY = f.PotY,
                PotRotDeg = f.PotRotDeg,
                HammerX = f.HammerX,
                HammerY = f.HammerY,
            });
        }
        if (sendProgress && idx >= 0)
        {
            float alt = _maxAltUpTo[idx];
            _hub.OnMessage(session, new ProgressUpdate { MaxAltitude = alt, ZoneIndex = ZoneIndexFor(alt) });
        }
        if (sendFinish)
        {
            float finalAlt = _frames.Count > 0 ? _maxAltUpTo[_frames.Count - 1] : 0f;
            _hub.OnMessage(session, new RunFinished { TimeMs = _finishTimeMs, FinalAltitude = finalAlt });
        }
    }

    private int FrameIndexAt(long elapsedMs)
    {
        if (_frames.Count == 0)
            return -1;
        long idx = (long)(elapsedMs * _tickHz / 1000f);
        return (int)Math.Clamp(idx, 0, _frames.Count - 1);
    }

    private static byte ZoneIndexFor(float y)
    {
        byte zone = 0;
        for (int i = 0; i < ZoneThresholds.Length && y >= ZoneThresholds[i]; i++)
            zone = (byte)(i + 1);
        return zone;
    }

    private void Shutdown(bool notifyHub)
    {
        Timer? timer;
        ClientSession? session;
        lock (_lock)
        {
            if (_disposed)
                return;
            _disposed = true;
            timer = _timer;
            _timer = null;
            session = _session;
            _session = null;
        }
        timer?.Dispose();
        if (notifyHub && session != null)
            _hub.OnDisconnected(session);
    }
}
