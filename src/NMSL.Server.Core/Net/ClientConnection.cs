using System.IO;
using System.Net.Sockets;
using NMSL.Shared.Protocol;

namespace NMSL.Server.Core;

/// <summary>
/// One TCP client. A worker task runs the blocking read loop (Framing.ReadMessage);
/// writes are serialized under a per-connection lock. Send never throws — a failed
/// write closes the connection and the read loop notices.
/// </summary>
public sealed class ClientConnection : IClientChannel
{
    private readonly TcpClient _tcp;
    private readonly NetworkStream _stream;
    private readonly object _writeLock = new();
    private volatile bool _open = true;

    public ClientConnection(TcpClient tcp)
    {
        _tcp = tcp;
        _tcp.NoDelay = true;
        _stream = tcp.GetStream();
        string remote;
        try
        {
            remote = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
        }
        catch
        {
            remote = "?";
        }
        RemoteName = remote;
    }

    public string RemoteName { get; }

    public bool IsOpen => _open;

    public void Send(IMessage message)
    {
        if (!_open)
            return;
        try
        {
            lock (_writeLock)
            {
                Framing.WriteMessage(_stream, message);
            }
        }
        catch
        {
            Close();
        }
    }

    public void Close()
    {
        _open = false;
        try
        {
            _tcp.Close();
        }
        catch
        {
            // best effort
        }
    }

    /// <summary>Blocking; call from a dedicated worker task.</summary>
    internal void RunReadLoop(ServerHub hub)
    {
        var session = hub.OnConnected(this);
        try
        {
            while (_open)
            {
                IMessage? msg;
                try
                {
                    msg = Framing.ReadMessage(_stream);
                }
                catch (Exception ex) when (IsBenignDisconnect(ex))
                {
                    // Game/client quit, kill, sleep, RST — expected. One quiet line, no stack.
                    break;
                }
                catch (Exception ex)
                {
                    hub.EmitLog($"[net] {RemoteName} read failed: {ex.GetType().Name}: {ex.Message}");
                    break;
                }
                if (msg is null)
                    break; // clean EOF
                try
                {
                    hub.OnMessage(session, msg);
                }
                catch (Exception ex)
                {
                    hub.EmitLog($"[net] {RemoteName} handler fault on {msg.Type}: {ex.GetType().Name}: {ex.Message}");
                    hub.EmitLog(ex.ToString());
                    break;
                }
            }
        }
        catch (Exception ex) when (IsBenignDisconnect(ex))
        {
            // swallow
        }
        catch (Exception ex)
        {
            hub.EmitLog($"[net] {RemoteName} connection loop fault: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            Close();
            try
            {
                hub.OnDisconnected(session);
            }
            catch (Exception ex)
            {
                // Disconnect cleanup must never kill the accept worker.
                try { hub.EmitLog($"[net] {RemoteName} disconnect handler fault: {ex.GetType().Name}: {ex.Message}"); }
                catch { /* ignore */ }
            }
        }
    }

    /// <summary>
    /// Hard kill of the game process, sleep, cable yank, and clean TCP FIN all
    /// surface as one of these — not server bugs.
    /// </summary>
    private static bool IsBenignDisconnect(Exception ex)
    {
        for (Exception? cur = ex; cur != null; cur = cur.InnerException!)
        {
            if (cur is EndOfStreamException or IOException or SocketException or ObjectDisposedException)
                return true;
            // Aggregate from async wrappers
            if (cur is AggregateException agg)
            {
                foreach (var inner in agg.InnerExceptions)
                {
                    if (IsBenignDisconnect(inner))
                        return true;
                }
            }
        }
        return false;
    }
}
