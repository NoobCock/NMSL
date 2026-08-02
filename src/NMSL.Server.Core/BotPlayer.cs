using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

/// <summary>
/// A virtual game-side participant that makes a library replay play a duel. It plugs
/// into the existing match machinery as an in-process <see cref="IClientChannel"/>
/// (the same shape as the test fakes): once the match reaches Launching it "connects"
/// via <see cref="ServerHub.OnConnected"/>, auto-GameHellos with its side's token and
/// auto-GameReadies. Playback starts only on human Ctrl+R (<see cref="RestartPlayback"/>);
/// each human soft-reset rewinds the tape to frame 0.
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
    /// <summary>Wall ms per tape frame (from DurationMs or 1000/TickHz).</summary>
    private readonly double _msPerFrame;
    /// <summary>
    /// First frame to play (after get-out-of-pot stillness, if any). Never skips past
    /// the first real climb motion — only a short stationary intro prefix.
    /// </summary>
    private readonly int _startFrame;
    /// <summary>Official finish time for RunFinished (game timer / PB).</summary>
    private readonly long _finishTimeMs;
    /// <summary>How long to stream from _startFrame until the last frame (ms).</summary>
    private readonly long _playbackDurationMs;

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
        float hz = replay.Header.TickHz;
        _tickHz = hz is < 5f or > 240f ? ReplayData.DefaultTickHz : hz;

        // Prefer DurationMs/frameCount for timeline so a wrong TickHz cannot fast-forward
        // through the first seconds of the tape (the "auto-skip" bug). Fall back to
        // 1000/TickHz when DurationMs is missing or wildly inconsistent.
        int n = _frames.Count;
        double fromHz = 1000.0 / _tickHz;
        double fromDuration = replay.Header.DurationMs > 0 && n > 1
            ? (double)replay.Header.DurationMs / (n - 1)
            : 0;
        if (fromDuration > 0 && fromDuration > fromHz * 0.35 && fromDuration < fromHz * 2.5)
            _msPerFrame = fromDuration;
        else
            _msPerFrame = fromHz;

        // Start at first frame after a short stationary "in pot / get-out" prefix.
        // Do not use game-timer / fast-start offsets (those invent 5–6s that never
        // existed on the tape). Cap intro skip at 8s of frames.
        _startFrame = DetectPostAnimationStart(_frames, _msPerFrame);

        long framesAfterStart = Math.Max(0, n - 1 - _startFrame);
        _playbackDurationMs = (long)Math.Round(framesAfterStart * _msPerFrame);
        // Scoring finish: official TimeMs when set, else end of playable tape.
        long timeMs = Math.Max(0, replay.Header.TimeMs);
        _finishTimeMs = timeMs > 0 ? timeMs : Math.Max(1, _playbackDurationMs);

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
            // Do not arm playback here — wait for human Ctrl+R (RestartPlayback).
            _goUnixMs = -1;
            _finishSent = false;
            _lastPosElapsedMs = -1;
            _lastProgressElapsedMs = -1;
        }
        // Hello + Ready only so the match load sync can complete while the human
        // is still loading / free-warming. No RunAttemptReset (would open scoring
        // and start the bot climb before the human is ready).
        _hub.OnMessage(session, new GameHello { GameToken = gameToken, ModVersion = "bot" });
        _hub.OnMessage(session, new GameReadyMsg());
        lock (_lock)
        {
            if (!_disposed && _timer == null)
                _timer = new Timer(_ => Pump(), null, _timerPeriodMs, _timerPeriodMs);
        }
    }

    /// <summary>
    /// Human Ctrl+R (first start or soft-reset): rewind the tape to frame 0 and
    /// arm the bot attempt clock at <paramref name="nowUnixMs"/>. No-op if the bot
    /// has already finished this match (FinishMs latched on the hub).
    /// </summary>
    public void RestartPlayback(long nowUnixMs)
    {
        lock (_lock)
        {
            if (_disposed)
                return;
            _goUnixMs = nowUnixMs;
            _lastPosElapsedMs = -1;
            _lastProgressElapsedMs = -1;
            _finishSent = false;
        }
    }

    /// <summary>True once RestartPlayback has armed the current attempt.</summary>
    public bool PlaybackArmed
    {
        get
        {
            lock (_lock)
            {
                return _goUnixMs >= 0 && !_disposed;
            }
        }
    }

    public void Send(IMessage message)
    {
        switch (message)
        {
            case GoMsg go:
                // Legacy path only: new bot duels wait for human Ctrl+R, not GoMsg.
                // If a Go arrives before human start, treat it as the arm signal.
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
            // Finish when the playable tape is exhausted or official TimeMs is reached
        // (whichever is later enough to show the full climb from _startFrame).
        long finishAt = Math.Max(_finishTimeMs, _playbackDurationMs);
        if (elapsed >= finishAt)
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
                // T is attempt-relative (0 at human Ctrl+R), not game-timer with fast-start.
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
            // Score uses official TimeMs (PB / best-time), not wall duration.
            _hub.OnMessage(session, new RunFinished { TimeMs = _finishTimeMs, FinalAltitude = finalAlt });
        }
    }

    private int FrameIndexAt(long elapsedMs)
    {
        if (_frames.Count == 0)
            return -1;
        // Map wall attempt time onto frames starting at _startFrame (post get-out-of-pot).
        // Duration-based _msPerFrame avoids TickHz mislabel fast-forwarding the intro.
        long offset = (long)(elapsedMs / _msPerFrame);
        long idx = _startFrame + offset;
        if (idx < _startFrame)
            idx = _startFrame;
        if (idx > _frames.Count - 1)
            idx = _frames.Count - 1;
        return (int)idx;
    }

    /// <summary>
    /// If the tape begins with a stationary pot (in-pot / get-out animation) for
    /// 0.5–8s, start playback at the first motion frame. Fast-start tapes (immediate
    /// motion) return 0 — never invent a 5–6s skip from the community timer.
    /// </summary>
    private static int DetectPostAnimationStart(List<ReplayFrame> frames, double msPerFrame)
    {
        if (frames == null || frames.Count < 8 || msPerFrame < 1e-3)
            return 0;

        float x0 = frames[0].PotX;
        float y0 = frames[0].PotY;
        int firstMotion = 0;
        for (int i = 1; i < frames.Count; i++)
        {
            float dx = Math.Abs(frames[i].PotX - x0);
            float dy = Math.Abs(frames[i].PotY - y0);
            if (dx > 0.2f || dy > 0.35f)
            {
                firstMotion = i;
                break;
            }
            firstMotion = i;
        }

        double stillMs = firstMotion * msPerFrame;
        // Only treat as intro if we saw a clear stationary prefix (not noise).
        if (stillMs < 500 || stillMs > 8000)
            return 0;

        // Start at first motion (= animation complete / climb begins). Cap skip 8s.
        int maxSkip = (int)(8000 / msPerFrame);
        if (firstMotion > maxSkip)
            firstMotion = maxSkip;
        if (firstMotion >= frames.Count)
            firstMotion = Math.Max(0, frames.Count - 1);
        return firstMotion;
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
