using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NMSL.Shared.Protocol;

namespace NMSL.Client.Net;

/// <summary>
/// Single-use TcpClient wrapper around the NMSL binary protocol.
/// A background thread pumps <see cref="Framing.ReadMessage"/> and raises typed events
/// (on that background thread — view-models marshal to the UI thread via the Dispatcher).
/// Sends are serialized under a lock; a keep-alive Ping goes out every 15 s.
/// </summary>
public sealed class ServerConnection : IDisposable
{
    public const int PingIntervalMs = 15_000;

    private readonly object _sendLock = new();
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private Timer? _pingTimer;
    private int _disconnectSignaled;
    private volatile bool _disposed;

    static ServerConnection()
    {
        // Install full platform codec before any Framing.Write/Read.
        Codec.EnsureReady();
    }

    public event Action<LoginResult>? LoginResultReceived;
    public event Action<QueueStatus>? QueueStatusReceived;
    public event Action<MatchFound>? MatchFoundReceived;
    public event Action<MatchLaunch>? MatchLaunchReceived;
    public event Action<MatchCancelled>? MatchCancelledReceived;
    public event Action<MatchResultMsg>? MatchResultReceived;
    public event Action<ProfileUpdate>? ProfileUpdateReceived;
    public event Action<SetAvatarResponse>? SetAvatarResponseReceived;
    public event Action<UploadAvatarResponse>? UploadAvatarResponseReceived;
    public event Action<GetAvatarResponse>? GetAvatarResponseReceived;
    public event Action<LeaderboardResponse>? LeaderboardReceived;
    public event Action<MatchHistoryResponse>? MatchHistoryReceived;
    public event Action<ReplayListResponse>? ReplayListReceived;
    public event Action<ReplayDownloadResponse>? ReplayDownloadReceived;
    public event Action<SpeedrunStartResponse>? SpeedrunStartReceived;
    public event Action<BotDuelResponse>? BotDuelResponseReceived;
    public event Action<RoomListResponse>? RoomListReceived;
    public event Action<RoomJoinResponse>? RoomJoinResponseReceived;
    public event Action<ChallengeCreateResponse>? ChallengeCreateResponseReceived;
    public event Action<ChallengeListResponse>? ChallengeListReceived;
    public event Action<ChallengeRespondResponse>? ChallengeRespondReceived;
    public event Action<ChallengeNotify>? ChallengeNotifyReceived;
    public event Action<ChallengeResultMsg>? ChallengeResultReceived;
    public event Action<ServerNotice>? ServerNoticeReceived;
    public event Action<ErrorMsg>? ErrorReceived;
    public event Action<UpdateCheckResponse>? UpdateCheckReceived;
    public event Action<UpdateDownloadBegin>? UpdateDownloadBeginReceived;
    public event Action<UpdateChunk>? UpdateChunkReceived;
    public event Action<UpdateDownloadEnd>? UpdateDownloadEndReceived;
    /// <summary>Raised exactly once, with a human-readable reason.</summary>
    public event Action<string>? Disconnected;

    public bool IsConnected => !_disposed && _stream != null && _tcp is { Connected: true };

    public async Task ConnectAsync(string host, int port)
    {
        if (_tcp != null)
            throw new InvalidOperationException("ServerConnection is single-use; create a new instance to reconnect.");
        var tcp = new TcpClient { NoDelay = true };
        try
        {
            await tcp.ConnectAsync(host, port).ConfigureAwait(false);
        }
        catch
        {
            tcp.Dispose();
            throw;
        }
        _tcp = tcp;
        _stream = tcp.GetStream();
        var reader = new Thread(ReadLoop) { IsBackground = true, Name = "nmsl-client-read" };
        reader.Start();
        _pingTimer = new Timer(
            _ => Send(new Ping { UnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() }),
            null, PingIntervalMs, PingIntervalMs);
    }

    /// <summary>Thread-safe send. Returns false (and signals disconnect) on failure.</summary>
    public bool Send(IMessage message)
    {
        var stream = _stream;
        if (stream == null || _disposed)
            return false;
        try
        {
            lock (_sendLock)
            {
                Framing.WriteMessage(stream, message);
            }
            return true;
        }
        catch (Exception ex)
        {
            SignalDisconnect("Send failed: " + ex.Message);
            return false;
        }
    }

    private void ReadLoop()
    {
        var stream = _stream!;
        try
        {
            while (true)
            {
                IMessage? msg = Framing.ReadMessage(stream);
                if (msg == null)
                {
                    SignalDisconnect("The server closed the connection.");
                    return;
                }
                Dispatch(msg);
            }
        }
        catch (Exception ex)
        {
            SignalDisconnect(_disposed ? "Disconnected." : "Connection lost: " + ex.Message);
        }
    }

    private void Dispatch(IMessage msg)
    {
        switch (msg)
        {
            case Ping ping: Send(new Pong { UnixMs = ping.UnixMs }); break;
            case Pong: break; // keep-alive echo, nothing to do
            case LoginResult m: LoginResultReceived?.Invoke(m); break;
            case QueueStatus m: QueueStatusReceived?.Invoke(m); break;
            case MatchFound m: MatchFoundReceived?.Invoke(m); break;
            case MatchLaunch m: MatchLaunchReceived?.Invoke(m); break;
            case MatchCancelled m: MatchCancelledReceived?.Invoke(m); break;
            case MatchResultMsg m: MatchResultReceived?.Invoke(m); break;
            case ProfileUpdate m: ProfileUpdateReceived?.Invoke(m); break;
            case SetAvatarResponse m: SetAvatarResponseReceived?.Invoke(m); break;
            case UploadAvatarResponse m: UploadAvatarResponseReceived?.Invoke(m); break;
            case GetAvatarResponse m: GetAvatarResponseReceived?.Invoke(m); break;
            case LeaderboardResponse m: LeaderboardReceived?.Invoke(m); break;
            case MatchHistoryResponse m: MatchHistoryReceived?.Invoke(m); break;
            case ReplayListResponse m: ReplayListReceived?.Invoke(m); break;
            case ReplayDownloadResponse m: ReplayDownloadReceived?.Invoke(m); break;
            case SpeedrunStartResponse m: SpeedrunStartReceived?.Invoke(m); break;
            case BotDuelResponse m: BotDuelResponseReceived?.Invoke(m); break;
            case RoomListResponse m: RoomListReceived?.Invoke(m); break;
            case RoomJoinResponse m: RoomJoinResponseReceived?.Invoke(m); break;
            case ChallengeCreateResponse m: ChallengeCreateResponseReceived?.Invoke(m); break;
            case ChallengeListResponse m: ChallengeListReceived?.Invoke(m); break;
            case ChallengeRespondResponse m: ChallengeRespondReceived?.Invoke(m); break;
            case ChallengeNotify m: ChallengeNotifyReceived?.Invoke(m); break;
            case ChallengeResultMsg m: ChallengeResultReceived?.Invoke(m); break;
            case ServerNotice m: ServerNoticeReceived?.Invoke(m); break;
            case ErrorMsg m: ErrorReceived?.Invoke(m); break;
            // ChatMessage is in-game only (mod); platform clients ignore it.
            case UpdateCheckResponse m: UpdateCheckReceived?.Invoke(m); break;
            case UpdateDownloadBegin m: UpdateDownloadBeginReceived?.Invoke(m); break;
            case UpdateChunk m: UpdateChunkReceived?.Invoke(m); break;
            case UpdateDownloadEnd m: UpdateDownloadEndReceived?.Invoke(m); break;
            default: break; // game-side messages are not expected on a platform connection
        }
    }

    private void SignalDisconnect(string reason)
    {
        if (Interlocked.Exchange(ref _disconnectSignaled, 1) != 0)
            return;
        _pingTimer?.Dispose();
        Disconnected?.Invoke(reason);
    }

    public void Dispose()
    {
        _disposed = true;
        _pingTimer?.Dispose();
        try { _stream?.Close(); } catch { /* already gone */ }
        try { _tcp?.Close(); } catch { /* already gone */ }
    }
}
