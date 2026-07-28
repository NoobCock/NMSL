using System;
using System.Net.Sockets;
using System.Threading;
using BepInEx.Logging;
using NMSL.Shared.Protocol;
using NMSL.Shared.Session;

namespace NMSL.Mod
{
    /// <summary>
    /// Background TCP link to the NMSL server for one session. A worker thread
    /// connects, sends GameHello, then blocks in Framing.ReadMessage; a small ping
    /// thread heartbeats every 10 s. All events are posted to the main-thread queue.
    /// Auto-reconnects up to 3 times with 5 s backoff - widened to 6 attempts x
    /// 3 s while a run is live (RunningGrace, fits the server's 30 s reconnect
    /// grace window); clean server EOF is terminal. No exception may escape into
    /// Unity.
    /// </summary>
    internal sealed class NetClient
    {
        private const int MaxConnectAttempts = 3;
        private const int ReconnectBackoffMs = 5000;
        // Mid-run budget: 6 x 3 s (~21 s worst case incl. connect timeouts)
        // stays inside the server's 30 s reconnect grace window.
        private const int GraceConnectAttempts = 6;
        private const int GraceBackoffMs = 3000;
        private const int PingIntervalMs = 10000;

        private readonly ManualLogSource _log;
        private readonly MainThreadQueue _mainThread;
        private readonly SessionInfo _session;
        private readonly object _sendLock = new object();

        private Thread _workerThread;
        private Thread _pingThread;
        private TcpClient _tcp;
        private NetworkStream _stream;
        private volatile bool _stopRequested;
        private volatile bool _connected;
        private volatile bool _runningGrace;

        /// <summary>Raised on the main thread after the socket connects and GameHello is sent.</summary>
        public event Action Opened;
        /// <summary>Raised on the main thread for every inbound message.</summary>
        public event Action<IMessage> MessageReceived;
        /// <summary>Raised on the main thread once, when the link is gone for good (not after Stop()).</summary>
        public event Action<string> Closed;

        public NetClient(ManualLogSource log, MainThreadQueue mainThread, SessionInfo session)
        {
            _log = log;
            _mainThread = mainThread;
            _session = session;
        }

        public bool IsConnected { get { return _connected; } }

        /// <summary>
        /// Set true by the runtime while state == Running: reconnects then use
        /// the 6 x 3 s grace budget instead of the default 3 x 5 s. Volatile -
        /// written on the main thread, read by the worker between attempts.
        /// </summary>
        public bool RunningGrace
        {
            get { return _runningGrace; }
            set { _runningGrace = value; }
        }

        public void Start()
        {
            var t = new Thread(WorkerLoop);
            t.IsBackground = true;
            t.Name = "NMSL-Net";
            _workerThread = t;
            t.Start();
        }

        /// <summary>Intentional shutdown (session over / component destroyed). Never throws.</summary>
        public void Stop()
        {
            if (_stopRequested)
                return;
            _stopRequested = true;
            CloseSocket();
            var w = _workerThread;
            if (w != null && w.IsAlive && w != Thread.CurrentThread)
            {
                try { w.Join(500); } catch { }
            }
        }

        /// <summary>Thread-safe send; returns false (and forces a reconnect) on failure.</summary>
        public bool Send(IMessage message)
        {
            lock (_sendLock)
            {
                NetworkStream stream = _stream;
                if (stream == null || !_connected)
                    return false;
                try
                {
                    Framing.WriteMessage(stream, message);
                    return true;
                }
                catch (Exception ex)
                {
                    if (!_stopRequested)
                        _log.LogWarning("Send failed (" + message.Type + "): " + ex.Message);
                    CloseSocket(); // unblocks the read loop -> reconnect logic takes over
                    return false;
                }
            }
        }

        private void WorkerLoop()
        {
            bool cleanEof = false;
            // Effective budget of the current retry round; re-read every
            // iteration because RunningGrace flips with the run state. A
            // shrink mid-round (run finished during a retry sequence) just
            // ends the round early - never below what already ran.
            int budget = MaxConnectAttempts;
            try
            {
                for (int attempt = 1; !_stopRequested; attempt++)
                {
                    budget = _runningGrace ? GraceConnectAttempts : MaxConnectAttempts;
                    if (attempt > budget)
                        break;
                    try
                    {
                        _log.LogInfo("Connecting to " + _session.ServerHost + ":" + _session.ServerPort
                            + " (attempt " + attempt + "/" + budget + ")...");
                        var tcp = new TcpClient();
                        tcp.NoDelay = true;
                        tcp.Connect(_session.ServerHost, _session.ServerPort);
                        NetworkStream stream = tcp.GetStream();
                        _tcp = tcp;
                        _stream = stream;
                        _connected = true;
                        attempt = 0; // fresh retry budget after every successful connect
                        _mainThread.Post(delegate { var h = Opened; if (h != null) h(); });
                        lock (_sendLock)
                        {
                            Framing.WriteMessage(stream, new GameHello
                            {
                                GameToken = _session.GameToken,
                                ModVersion = NmslPlugin.PluginVersion,
                            });
                        }
                        _log.LogInfo("Connected; GameHello sent.");
                        StartPingThread();
                        cleanEof = ReadLoop(stream);
                        if (cleanEof)
                            _log.LogInfo("Server closed the connection.");
                    }
                    catch (Exception ex)
                    {
                        if (!_stopRequested)
                            _log.LogWarning("Connection attempt failed: " + ex.Message);
                    }
                    finally
                    {
                        _connected = false;
                        CloseSocket();
                        StopPingThread();
                    }

                    if (_stopRequested || cleanEof)
                        break;
                    budget = _runningGrace ? GraceConnectAttempts : MaxConnectAttempts;
                    if (attempt < budget)
                    {
                        if (_runningGrace)
                            _log.LogInfo("reconnecting within grace window ("
                                + (attempt + 1) + "/" + GraceConnectAttempts + ")");
                        else
                            _log.LogInfo("Retrying in " + (ReconnectBackoffMs / 1000) + " s...");
                        Backoff(_runningGrace ? GraceBackoffMs : ReconnectBackoffMs);
                    }
                }

                if (!_stopRequested)
                {
                    string reason = cleanEof
                        ? "Server closed the connection."
                        : "Connection lost (" + budget + " attempts failed).";
                    _mainThread.Post(delegate { var h = Closed; if (h != null) h(reason); });
                }
            }
            catch (Exception ex)
            {
                _log.LogError("Net worker crashed: " + ex);
            }
        }

        /// <summary>Returns true on clean server EOF, false when interrupted by Stop()/error.</summary>
        private bool ReadLoop(NetworkStream stream)
        {
            while (!_stopRequested)
            {
                IMessage msg = Framing.ReadMessage(stream); // blocking; throws when socket closes
                if (msg == null)
                    return true;
                IMessage captured = msg;
                _mainThread.Post(delegate { var h = MessageReceived; if (h != null) h(captured); });
            }
            return false;
        }

        private void StartPingThread()
        {
            var t = new Thread(PingLoop);
            t.IsBackground = true;
            t.Name = "NMSL-Ping";
            _pingThread = t;
            t.Start();
        }

        private void StopPingThread()
        {
            Thread t = _pingThread;
            _pingThread = null;
            if (t != null && t.IsAlive && t != Thread.CurrentThread)
            {
                try { t.Join(1000); } catch { }
            }
        }

        private void PingLoop()
        {
            try
            {
                int sinceLastPing = 0;
                while (!_stopRequested && _connected)
                {
                    Thread.Sleep(250);
                    sinceLastPing += 250;
                    if (sinceLastPing < PingIntervalMs)
                        continue;
                    sinceLastPing = 0;
                    if (_connected)
                        Send(new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() });
                }
            }
            catch (Exception ex)
            {
                _log.LogDebug("Ping loop ended: " + ex.Message);
            }
        }

        private void Backoff(int ms)
        {
            int waited = 0;
            while (!_stopRequested && waited < ms)
            {
                Thread.Sleep(100);
                waited += 100;
            }
        }

        private void CloseSocket()
        {
            _connected = false;
            NetworkStream stream = _stream;
            _stream = null;
            if (stream != null)
            {
                try { stream.Close(); } catch { }
            }
            TcpClient tcp = _tcp;
            _tcp = null;
            if (tcp != null)
            {
                try { tcp.Close(); } catch { }
            }
        }
    }
}
