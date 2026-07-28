using System.Net;
using System.Net.Sockets;

namespace NMSL.Server.Core;

/// <summary>
/// TcpListener accept loop feeding ServerHub, plus the periodic tick timer.
/// One port serves platform clients and game mods alike.
/// </summary>
public sealed class NetServer
{
    private readonly ServerConfig _config;
    private readonly ServerHub _hub;
    private readonly List<ClientConnection> _connections = new();

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private Timer? _tickTimer;

    public NetServer(ServerConfig config, ServerHub hub)
    {
        _config = config;
        _hub = hub;
    }

    /// <summary>Actual bound port (differs from config when config.Port is 0).</summary>
    public int Port { get; private set; }

    public bool IsRunning => _listener != null;

    public Task StartAsync()
    {
        if (_listener != null)
            return Task.CompletedTask;
        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, _config.Port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _hub.AdvertisedPort = Port;
        _acceptTask = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _tickTimer = new Timer(_ => SafeTick(), null, _config.TickIntervalMs, _config.TickIntervalMs);
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        var listener = _listener;
        if (listener == null)
            return;
        _listener = null;
        _tickTimer?.Dispose();
        _tickTimer = null;
        _cts?.Cancel();
        try
        {
            listener.Stop();
        }
        catch
        {
            // best effort
        }
        List<ClientConnection> conns;
        lock (_connections)
        {
            conns = _connections.ToList();
            _connections.Clear();
        }
        foreach (var c in conns)
            c.Close();
        if (_acceptTask != null)
        {
            try
            {
                await _acceptTask.ConfigureAwait(false);
            }
            catch
            {
                // best effort
            }
        }
        _acceptTask = null;
        _cts?.Dispose();
        _cts = null;
    }

    private void SafeTick()
    {
        try
        {
            _hub.Tick();
        }
        catch (Exception ex)
        {
            // The tick must never kill the timer; surface the problem in the log.
            try
            {
                _hubTickErrorLogged?.Invoke(ex);
            }
            catch
            {
                // ignore
            }
        }
    }

    private Action<Exception>? _hubTickErrorLogged;

    /// <summary>Optional callback for unexpected tick failures (wired by the host UI).</summary>
    public event Action<Exception> TickError
    {
        add => _hubTickErrorLogged += value;
        remove => _hubTickErrorLogged -= value;
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener;
        while (listener != null && !ct.IsCancellationRequested)
        {
            System.Net.Sockets.TcpClient tcp;
            try
            {
                tcp = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                break; // listener stopped or cancelled
            }
            var conn = new ClientConnection(tcp);
            lock (_connections)
            {
                _connections.Add(conn);
            }
            _ = Task.Run(() =>
            {
                try
                {
                    conn.RunReadLoop(_hub);
                }
                finally
                {
                    lock (_connections)
                    {
                        _connections.Remove(conn);
                    }
                }
            }, CancellationToken.None);
        }
    }
}
