using NMSL.Shared;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;
using NMSL.Server.Core.Rating;
using NMSL.Shared.Replay;

namespace NMSL.Server.Core;

/// <summary>
/// The brain of the server: connection lifecycle, auth, queue, match state machines,
/// speedrun sessions, query handlers and the admin surface for the WPF host.
/// One global lock guards all state transitions; the ~20 Hz pos relay bypasses it
/// (connection -> connection).
/// </summary>
public sealed class ServerHub
{
    private readonly object _gate = new();
    private readonly ServerConfig _config;
    private readonly Db _db;
    private readonly AccountService _accounts;
    private readonly ReplayStore _replays;
    private readonly AvatarStore _avatars;
    private readonly IClock _clock;

    private readonly List<ClientSession> _sessions = new();
    private readonly Dictionary<long, ClientSession> _platformByPlayer = new();
    private readonly Matchmaker _queue = new();
    private readonly Dictionary<string, MatchSession> _matches = new();
    private readonly Dictionary<string, SpeedrunSession> _runs = new();
    private readonly Dictionary<string, TokenInfo> _tokens = new();
    private readonly RoomManager _rooms;
    private readonly UpdateStore _updates;

    /// <summary>Pending challenges older than this are expired by Tick().</summary>
    private const long ChallengeExpiryMs = 7L * 24 * 3600 * 1000;
    private long _nextChallengeExpiryCheckMs;

    private sealed class TokenInfo
    {
        public MatchSession? Match;
        public int Side;
        public SpeedrunSession? Run;
        public Room? Room;
        public RoomMember? RoomMember;
    }

    public ServerHub(ServerConfig config, Db db, AccountService accounts, ReplayStore replays, IClock clock,
        UpdateStore? updates = null, AvatarStore? avatars = null)
    {
        _config = config;
        _db = db;
        _accounts = accounts;
        _replays = replays;
        _avatars = avatars ?? new AvatarStore(config.DataDir);
        _clock = clock;
        _updates = updates ?? new UpdateStore(config.DataDir);
        _rooms = new RoomManager(config.Rooms);
        Bots = new BotLibrary(db, replays, clock);
        AdvertisedPort = config.Port;
    }

    public UpdateStore Updates => _updates;

    /// <summary>The bot replay library (admin surface + bot duel source).</summary>
    public BotLibrary Bots { get; }

    /// <summary>The actually-bound listen port (NetServer sets this after binding an ephemeral port).</summary>
    public int AdvertisedPort { get; set; }

    // ---------- UI surface ----------

    public event Action<string>? LogEvent;
    public event Action? PlayersChanged;
    public event Action? MatchesChanged;
    public event Action? QueueChanged;
    public event Action? RoomsChanged;

    public IReadOnlyList<OnlinePlayerInfo> OnlinePlayers
    {
        get
        {
            lock (_gate)
            {
                return _sessions
                    .Where(s => s.Kind != ConnKind.Unauthenticated)
                    .Select(s => new OnlinePlayerInfo(s.Username, s.Username, EloOf(s.PlayerId), s.Kind.ToString()))
                    .ToList();
            }
        }
    }

    public IReadOnlyList<QueueEntryInfo> QueueEntries
    {
        get
        {
            lock (_gate)
            {
                return _queue.Entries
                    .OrderBy(e => e.QueuedAtUnixMs)
                    .Select(e => new QueueEntryInfo(e.Username, e.Elo, e.QueuedAtUnixMs))
                    .ToList();
            }
        }
    }

    public IReadOnlyList<ActiveMatchInfo> ActiveMatches
    {
        get
        {
            lock (_gate)
            {
                return _matches.Values
                    .Select(m => new ActiveMatchInfo(m.Id, m.Players[0].Username, m.Players[1].Username, m.State.ToString(), m.CreatedMs))
                    .ToList();
            }
        }
    }

    public IReadOnlyList<RoomStatusInfo> RoomStatuses
    {
        get
        {
            lock (_gate)
            {
                return _rooms.Rooms
                    .Select(r => new RoomStatusInfo(r.Id, r.Name, r.MemberCount, r.MaxPlayers, r.PosRateHz, r.CollisionEnabled))
                    .ToList();
            }
        }
    }

    private int EloOf(long playerId) => playerId < 0 ? 0 : _db.GetPlayerById(playerId)?.Elo ?? 0;

    private void Log(string message) => LogEvent?.Invoke(message);

    /// <summary>
    /// Public log entry for the host / connection layer (file log, tick errors, TCP faults).
    /// Prefer this over silent catch so crashes leave a trail under DataDir/logs.
    /// </summary>
    public void EmitLog(string message) => Log(message);

    /// <summary>
    /// Cap how far a client may under-report finish time vs server wall clock.
    /// Covers RTT + GO delivery delay without letting a forged 1 ms finish stand.
    /// </summary>
    public const long FinishTimeSkewMs = 5_000;

    /// <summary>
    /// Server-authoritative finish time: clients report a timer value, but a
    /// decompiled/modded client can lie low. Floor at server elapsed minus skew.
    /// Inflated client times are kept (self-punishing for leaderboards).
    /// </summary>
    public static long AuthoritativeFinishTimeMs(long clientTimeMs, long startedMs, long nowMs, long skewMs = FinishTimeSkewMs)
    {
        long client = Math.Max(0, clientTimeMs);
        if (startedMs <= 0)
            return client;
        long serverElapsed = Math.Max(0, nowMs - startedMs);
        long floor = Math.Max(0, serverElapsed - Math.Max(0, skewMs));
        return Math.Max(client, floor);
    }

    // ---------- connection lifecycle ----------

    public ClientSession OnConnected(IClientChannel channel)
    {
        var session = new ClientSession(channel, _clock.UnixMs);
        lock (_gate)
        {
            _sessions.Add(session);
        }
        Log($"Connected: {channel.RemoteName}");
        return session;
    }

    public void OnDisconnected(ClientSession s)
    {
        try
        {
            lock (_gate)
            {
                if (!_sessions.Remove(s))
                    return;
                if (s.Kind == ConnKind.Platform)
                    CleanupPlatform(s);
                else if (s.Kind == ConnKind.Game)
                    CleanupGame(s);
            }
            Log($"Disconnected: {s.Channel.RemoteName}");
            PlayersChanged?.Invoke();
        }
        catch (Exception ex)
        {
            // A bad disconnect must not take down the accept/read worker.
            Log($"WARNING: disconnect cleanup failed ({s.Channel.RemoteName}): {ex.GetType().Name}: {ex.Message}");
        }
    }

    public void OnMessage(ClientSession s, IMessage msg)
    {
        s.LastActivityMs = _clock.UnixMs;

        // Fast paths that never take the global lock.
        switch (msg)
        {
            case Ping ping:
                // Echo client stamp so the mod can measure RTT for the hold-Tab delay readout.
                s.Channel.Send(new Pong { UnixMs = ping.UnixMs });
                return;
            case PosUpdate pos:
                // Game connections only — platform clients cannot inject positions.
                if (s.Kind != ConnKind.Game)
                {
                    s.Channel.Send(new ErrorMsg { Code = "unexpected", Message = "PosUpdate requires a game connection." });
                    return;
                }
                if (s.RoomMember != null)
                    FanOutRoomPos(s, pos);
                else
                    RelayPos(s, pos);
                return;
            case ProgressUpdate prog:
                if (s.Kind != ConnKind.Game)
                {
                    s.Channel.Send(new ErrorMsg { Code = "unexpected", Message = "ProgressUpdate requires a game connection." });
                    return;
                }
                HandleProgress(s, prog);
                return;
        }

        // Role gate: protocol layout is public (shared DLL), so the server must not
        // trust connection role by client claims — only by what this TCP session
        // was bound as after login / one-time GameHello token.
        if (!IsMessageAllowedForKind(s.Kind, msg))
        {
            s.Channel.Send(new ErrorMsg
            {
                Code = "unexpected",
                Message = $"Message {msg.Type} not allowed for {s.Kind} connection.",
            });
            return;
        }

        lock (_gate)
        {
            switch (msg)
            {
                case RegisterRequest m: HandleRegister(s, m); break;
                case LoginRequest m: HandleLogin(s, m); break;
                case LogoutRequest: HandleLogout(s); break;
                case SetAvatarRequest m: HandleSetAvatar(s, m); break;
                case UploadAvatarRequest m: HandleUploadAvatar(s, m); break;
                case GetAvatarRequest m: HandleGetAvatar(s, m); break;
                case QueueJoinRequest m: HandleQueueJoin(s, m); break;
                case QueueLeaveRequest: HandleQueueLeave(s); break;
                case BotDuelRequest m: HandleBotDuelRequest(s, m); break;
                case MatchAccept m: HandleAccept(s, m.MatchId); break;
                case MatchDecline m: HandleDecline(s, m.MatchId); break;
                case SpeedrunStartRequest: HandleSpeedrunStart(s); break;
                case LeaderboardRequest m: HandleLeaderboard(s, m); break;
                case MatchHistoryRequest m: HandleMatchHistory(s, m); break;
                case ReplayListRequest m: HandleReplayList(s, m); break;
                case ReplayDownloadRequest m: HandleReplayDownload(s, m); break;
                case OnlineListRequest: HandleOnlineList(s); break;
                case ChallengeCreateRequest m: HandleChallengeCreate(s, m); break;
                case ChallengeListRequest: HandleChallengeList(s); break;
                case ChallengeRespondRequest m: HandleChallengeRespond(s, m); break;
                case RoomListRequest: HandleRoomList(s); break;
                case RoomJoinRequest m: HandleRoomJoin(s, m); break;
                case RoomLeaveRequest: HandleRoomLeave(s); break;
                case GameHello m: HandleGameHello(s, m); break;
                case GameReadyMsg: HandleGameReady(s); break;
                case RunAttemptReset: HandleRunAttemptReset(s); break;
                case RunFinished m: HandleRunFinished(s, m); break;
                case RunAborted m: HandleRunAborted(s, m); break;
                case ReplayUpload m: HandleReplayUpload(s, m); break;
                case ChatSend m: HandleChatSend(s, m); break;
                case UpdateCheckRequest m: HandleUpdateCheck(s, m); break;
                case UpdateDownloadRequest m: HandleUpdateDownload(s, m); break;
                case UpdateChunkRequest m: HandleUpdateChunk(s, m); break;
                default:
                    s.Channel.Send(new ErrorMsg { Code = "unexpected", Message = "Unexpected message type: " + msg.Type });
                    break;
            }
        }
    }

    // ---------- avatar (v12) ----------

    private void HandleSetAvatar(ClientSession s, SetAvatarRequest m)
    {
        if (!RequirePlatform(s) || s.PlayerId <= 0)
            return;
        var spec = new AvatarSpec { Seed = m.Seed, Style = m.Style }.Clamped();
        _db.UpdatePlayerAvatar(s.PlayerId, spec.Seed, spec.Style);
        var row = _db.GetPlayerById(s.PlayerId);
        if (row == null)
        {
            s.Channel.Send(new SetAvatarResponse { Ok = false, Error = "player_missing" });
            return;
        }
        var profile = row.ToProfile();
        s.Channel.Send(new SetAvatarResponse { Ok = true, Profile = profile });
        s.Channel.Send(new ProfileUpdate { Profile = profile });
        Log($"Player {row.Username} set avatar seed={spec.Seed} style={spec.Style}");
    }

    private void HandleUploadAvatar(ClientSession s, UploadAvatarRequest m)
    {
        if (!RequirePlatform(s) || s.PlayerId <= 0)
            return;
        string? err = _avatars.Save(s.PlayerId, m.PngData);
        if (err != null)
        {
            s.Channel.Send(new UploadAvatarResponse { Ok = false, Error = err });
            return;
        }
        var row = _db.GetPlayerById(s.PlayerId);
        if (row == null)
        {
            s.Channel.Send(new UploadAvatarResponse { Ok = false, Error = "player_missing" });
            return;
        }
        int rev = row.AvatarImageRevision + 1;
        if (rev <= 0) rev = 1;
        _db.UpdatePlayerCustomAvatar(s.PlayerId, hasCustom: true, revision: rev);
        row = _db.GetPlayerById(s.PlayerId);
        var profile = row!.ToProfile();
        s.Channel.Send(new UploadAvatarResponse { Ok = true, Profile = profile });
        s.Channel.Send(new ProfileUpdate { Profile = profile });
        Log($"Player {row.Username} uploaded custom avatar ({m.PngData?.Length ?? 0} bytes, rev={rev})");
    }

    private void HandleGetAvatar(ClientSession s, GetAvatarRequest m)
    {
        if (!RequirePlatform(s))
            return;
        long id = m.PlayerId > 0 ? m.PlayerId : s.PlayerId;
        var row = _db.GetPlayerById(id);
        if (row == null || !row.HasCustomAvatar)
        {
            s.Channel.Send(new GetAvatarResponse
            {
                Ok = false,
                Error = "no_avatar",
                PlayerId = id,
            });
            return;
        }
        byte[]? png = _avatars.TryRead(id);
        if (png == null || png.Length == 0)
        {
            s.Channel.Send(new GetAvatarResponse
            {
                Ok = false,
                Error = "missing_file",
                PlayerId = id,
            });
            return;
        }
        s.Channel.Send(new GetAvatarResponse
        {
            Ok = true,
            PlayerId = id,
            ImageRevision = row.AvatarImageRevision,
            PngData = png,
        });
    }

    // ---------- updates (v7) ----------

    private void HandleUpdateCheck(ClientSession s, UpdateCheckRequest m)
    {
        if (!RequirePlatform(s))
            return;
        var resp = new UpdateCheckResponse();
        resp.Offers.Add(_updates.OfferFor(UpdateComponent.Client, m.ClientVersion ?? ""));
        resp.Offers.Add(_updates.OfferFor(UpdateComponent.Mod, m.ModVersion ?? ""));
        s.Channel.Send(resp);
    }

    private void HandleUpdateDownload(ClientSession s, UpdateDownloadRequest m)
    {
        if (!RequirePlatform(s))
            return;
        var (ok, error, entry, path) = _updates.ResolvePackage(m.Component, m.Version ?? "");
        if (!ok || entry == null)
        {
            s.Channel.Send(new UpdateDownloadBegin
            {
                Ok = false,
                Error = error,
                Component = m.Component,
                Version = m.Version ?? "",
            });
            return;
        }
        s.Channel.Send(new UpdateDownloadBegin
        {
            Ok = true,
            Component = m.Component,
            Version = entry.Version,
            Size = entry.Size,
            Sha256 = entry.Sha256,
            ChunkSize = UpdateStore.DefaultChunkSize,
        });
        Log($"Update download begin: {s.Username} {m.Component} v{entry.Version} ({entry.Size} bytes)");
    }

    private void HandleUpdateChunk(ClientSession s, UpdateChunkRequest m)
    {
        if (!RequirePlatform(s))
            return;
        var (ok, error, entry, path) = _updates.ResolvePackage(m.Component, m.Version ?? "");
        if (!ok || entry == null || path == null)
        {
            s.Channel.Send(new UpdateDownloadEnd
            {
                Ok = false,
                Error = error,
                Component = m.Component,
                Version = m.Version ?? "",
            });
            return;
        }
        if (m.Offset >= entry.Size)
        {
            s.Channel.Send(new UpdateDownloadEnd
            {
                Ok = true,
                Component = m.Component,
                Version = entry.Version,
            });
            return;
        }
        byte[] data = _updates.ReadChunk(path, m.Offset, UpdateStore.DefaultChunkSize);
        s.Channel.Send(new UpdateChunk
        {
            Component = m.Component,
            Version = entry.Version,
            Offset = m.Offset,
            Data = data,
        });
        if (m.Offset + data.Length >= entry.Size)
        {
            s.Channel.Send(new UpdateDownloadEnd
            {
                Ok = true,
                Component = m.Component,
                Version = entry.Version,
            });
        }
    }

    /// <summary>
    /// Connection-kind allowlist. Unauthenticated may only authenticate (platform)
    /// or redeem a one-time game token. Platform may never send game run messages;
    /// Game may never send login/queue/admin-style platform ops.
    /// </summary>
    private static bool IsMessageAllowedForKind(ConnKind kind, IMessage msg) => kind switch
    {
        ConnKind.Unauthenticated => msg is RegisterRequest or LoginRequest or GameHello,
        ConnKind.Platform => msg is not (
            GameHello or GameReadyMsg or RunFinished or RunAborted or ReplayUpload or
            PosUpdate or ProgressUpdate or ChatSend),
        ConnKind.Game => msg is
            GameReadyMsg or RunFinished or RunAborted or ReplayUpload or
            RunAttemptReset or
            PosUpdate or ProgressUpdate or ChatSend,
        _ => false,
    };

    // ---------- tick (timers, matchmaking) ----------

    public void Tick()
    {
        List<IClientChannel>? toClose = null;
        lock (_gate)
        {
            long now = _clock.UnixMs;

            // Matchmaking.
            var pairs = _queue.FindPairs(now);
            foreach (var (a, b) in pairs)
                CreateMatch(a, b, now);
            if (pairs.Count > 0)
                QueueChanged?.Invoke();

            // Match deadlines.
            foreach (var m in _matches.Values.ToList())
            {
                switch (m.State)
                {
                    case MatchState.WaitingAccept when now >= m.DeadlineMs:
                        CancelOnAcceptTimeout(m, now);
                        break;
                    case MatchState.Launching when now >= m.DeadlineMs:
                        CancelMatch(m, "launch_timeout", requeueSides: null, now);
                        break;
                    case MatchState.WaitingReady when now >= m.DeadlineMs:
                        CancelMatch(m, "ready_timeout", requeueSides: null, now);
                        break;
                    case MatchState.Countdown when now >= m.GoAtMs:
                        // Legacy: only auto-GO if a countdown was still scheduled (old clients).
                        // New clients never enter Countdown; they send RunAttemptReset.
                        StartRunning(m, now);
                        break;
                    case MatchState.Running:
                        TickRunningMatch(m, now);
                        break;
                }
            }

            // Speedrun deadlines.
            foreach (var r in _runs.Values.ToList())
            {
                // Reconnect grace expiry aborts the run regardless of its state.
                if (r.DisconnectDeadlineMs > 0 && now >= r.DisconnectDeadlineMs)
                {
                    DropSpeedrun(r, "disconnect_grace_expired");
                    continue;
                }
                switch (r.State)
                {
                    case SpeedrunState.WaitingHello when now >= r.DeadlineMs:
                    case SpeedrunState.WaitingReady when now >= r.DeadlineMs:
                        DropSpeedrun(r, "speedrun_timeout");
                        break;
                    case SpeedrunState.Countdown when now >= r.GoAtMs:
                        // Legacy auto-GO for old clients that still received CountdownStart.
                        r.State = SpeedrunState.Running;
                        r.StartedMs = now;
                        {
                            int cap = Divisions.CompetitiveTimeLimitSec(
                                _db.GetPlayerById(r.PlayerId)?.Elo ?? Elo.StartRating);
                            r.DeadlineMs = now + cap * 1000L;
                        }
                        r.GameConn?.Channel.Send(new GoMsg { ServerUnixMs = now });
                        Log($"Speedrun {r.Id} ({r.Username}): go (legacy countdown elapsed)");
                        break;
                    case SpeedrunState.Running when r.DeadlineMs > 0 && now >= r.DeadlineMs:
                        r.GameConn?.Channel.Send(new ErrorMsg
                        {
                            Code = "time_limit",
                            Message = "Session time limit reached — no finish recorded.",
                        });
                        DropSpeedrun(r, "time_limit");
                        break;
                    case SpeedrunState.AwaitingReplay when now >= r.DeadlineMs:
                        r.GameConn?.Channel.Send(new SpeedrunResultAck { Ok = false, TimeMs = r.FinishTimeMs, Error = "replay_timeout" });
                        r.GameConn?.Channel.Send(new ErrorMsg { Code = "replay_timeout", Message = "No replay uploaded in time; run rejected." });
                        DropSpeedrun(r, "replay_timeout");
                        break;
                }
            }

            // Challenge expiry (checked at most once a minute).
            if (now >= _nextChallengeExpiryCheckMs)
            {
                _nextChallengeExpiryCheckMs = now + 60_000;
                foreach (var c in _db.ListPendingChallengesOlderThan(now - ChallengeExpiryMs))
                {
                    _db.UpdateChallengeState(c.Id, (byte)ChallengeState.Expired, -1);
                    Log($"Challenge {c.Id} ({c.FromName} -> {c.ToName}) expired");
                }
            }

            // Idle connections.
            long idleMs = _config.IdleTimeoutSec * 1000L;
            foreach (var s in _sessions)
            {
                if (now - s.LastActivityMs > idleMs)
                {
                    (toClose ??= new List<IClientChannel>()).Add(s.Channel);
                    Log($"Dropping idle connection: {s.Channel.RemoteName}");
                }
            }
        }
        if (toClose != null)
            foreach (var ch in toClose)
                ch.Close();
    }

    // ---------- auth ----------

    private void HandleRegister(ClientSession s, RegisterRequest m)
    {
        if (s.Kind == ConnKind.Game)
        {
            s.Channel.Send(new ErrorMsg { Code = "unexpected", Message = "Game connections cannot register." });
            return;
        }
        var (player, error) = _accounts.Register(m.Username, m.DisplayName, m.PasswordHash);
        if (player == null)
        {
            s.Channel.Send(new LoginResult { Ok = false, Error = error ?? "error" });
            return;
        }
        BecomePlatform(s, player);
        s.Channel.Send(new LoginResult { Ok = true, Profile = player.ToProfile() });
        Log($"Registered: {player.Username}");
    }

    private void HandleLogin(ClientSession s, LoginRequest m)
    {
        if (s.Kind == ConnKind.Game)
        {
            s.Channel.Send(new ErrorMsg { Code = "unexpected", Message = "Game connections cannot login." });
            return;
        }
        if (m.ClientProtocolVersion > ProtocolInfo.Version)
        {
            // A newer client speaking a protocol we don't know — refuse.
            s.Channel.Send(new LoginResult { Ok = false, Error = "protocol_version" });
            return;
        }
        if (m.ClientProtocolVersion < ProtocolInfo.Version)
        {
            // v2 changes are additive, so old clients still work — but flag them.
            Log($"WARNING: {m.Username} logging in with outdated protocol v{m.ClientProtocolVersion} (server v{ProtocolInfo.Version})");
        }
        var (player, error) = _accounts.Login(m.Username, m.PasswordHash);
        if (player == null)
        {
            s.Channel.Send(new LoginResult { Ok = false, Error = error ?? "error" });
            return;
        }
        BecomePlatform(s, player);
        s.Channel.Send(new LoginResult { Ok = true, Profile = player.ToProfile() });
        Log($"Login: {player.Username}");
    }

    private void BecomePlatform(ClientSession s, PlayerRow player)
    {
        // Switching accounts on the same connection: release the old identity first.
        if (s.Kind == ConnKind.Platform)
            CleanupPlatform(s);

        // One platform session per account — kick the older one.
        if (_platformByPlayer.TryGetValue(player.Id, out var old) && old != s)
        {
            old.Channel.Send(new ErrorMsg { Code = "session_replaced", Message = "Logged in from another client." });
            CleanupPlatform(old);
            old.Channel.Close();
            Log($"Kicked older session of {player.Username}");
        }

        s.Kind = ConnKind.Platform;
        s.PlayerId = player.Id;
        s.Username = player.Username;
        s.Restricted = player.Banned;
        _platformByPlayer[player.Id] = s;
        PlayersChanged?.Invoke();
    }

    private void HandleLogout(ClientSession s)
    {
        if (s.Kind == ConnKind.Platform)
        {
            Log($"Logout: {s.Username}");
            CleanupPlatform(s);
            PlayersChanged?.Invoke();
        }
    }

    /// <summary>Releases all platform state; leaves the connection open but unauthenticated.</summary>
    private void CleanupPlatform(ClientSession s)
    {
        if (s.Kind != ConnKind.Platform)
            return;
        if (_queue.Remove(s.PlayerId))
            QueueChanged?.Invoke();
        if (_rooms.TryFindMember(s.PlayerId, out var room, out var roomMember))
            RemoveRoomMember(room, roomMember, "platform disconnect");
        if (_platformByPlayer.TryGetValue(s.PlayerId, out var cur) && cur == s)
            _platformByPlayer.Remove(s.PlayerId);

        // Leaving during the accept phase counts as a decline.
        var pending = _matches.Values.FirstOrDefault(m => m.State == MatchState.WaitingAccept && m.SideOf(s.PlayerId) >= 0);
        if (pending != null)
        {
            int side = pending.SideOf(s.PlayerId);
            CancelMatch(pending, "opponent_left", requeueSides: new[] { 1 - side }, _clock.UnixMs);
        }

        s.Kind = ConnKind.Unauthenticated;
        s.PlayerId = -1;
        s.Username = "";
        s.Restricted = false;
    }

    private void CleanupGame(ClientSession s)
    {
        long now = _clock.UnixMs;
        // Free roam is casual: a game disconnect is an instant leave, no grace.
        if (s.Room is { } room && s.RoomMember is { } roomMember)
            RemoveRoomMember(room, roomMember, "game disconnect");
        if (s.Match is { } m && m.State != MatchState.Done)
        {
            m.GameConns[s.Side] = null;
            var other = m.GameConns[1 - s.Side];
            if (other != null)
                other.Peer = null;
            if (m.State == MatchState.Running && _config.ReconnectGraceSec > 0 && m.GameTokens[s.Side] is { } token)
            {
                // Reconnect grace: hold the match Running (the opponent keeps playing; relayed
                // packets simply stop reaching this side) and make the one-time token valid
                // again so the mod can re-hello onto the same side.
                m.DisconnectDeadlineMs[s.Side] = now + _config.ReconnectGraceSec * 1000L;
                _tokens[token] = new TokenInfo { Match = m, Side = s.Side };
                Log($"Match {m.Id}: {s.Username} game connection lost — reconnect grace {_config.ReconnectGraceSec}s");
            }
            else if (m.State == MatchState.Running)
            {
                // FinishDuel already pushes MatchResult to both platforms (forfeit).
                FinishDuel(m, winnerSide: 1 - s.Side, "forfeit", now);
            }
            else
            {
                CancelMatch(m, "game_disconnect", requeueSides: null, now);
            }
        }
        if (s.Run is { } r)
        {
            s.Run = null;
            if (_runs.ContainsKey(r.Id))
            {
                if (_config.ReconnectGraceSec > 0 && r.GameToken.Length > 0)
                {
                    r.GameConn = null;
                    r.DisconnectDeadlineMs = now + _config.ReconnectGraceSec * 1000L;
                    _tokens[r.GameToken] = new TokenInfo { Run = r };
                    Log($"Speedrun {r.Id} ({r.Username}): game connection lost — reconnect grace {_config.ReconnectGraceSec}s");
                    if (_platformByPlayer.TryGetValue(r.PlayerId, out var pGrace))
                    {
                        pGrace.Channel.Send(new ServerNotice
                        {
                            Level = NoticeLevel.Warning,
                            Text = "Game disconnected — reconnect within " + _config.ReconnectGraceSec + "s or the run is lost.",
                        });
                    }
                }
                else
                {
                    _runs.Remove(r.Id);
                    Log($"Speedrun {r.Id} ({r.Username}) aborted: game disconnected");
                    RevertChallengeToPending(r);
                    if (_platformByPlayer.TryGetValue(r.PlayerId, out var pAbort))
                    {
                        pAbort.Channel.Send(new ServerNotice
                        {
                            Level = NoticeLevel.Alert,
                            Text = "Game disconnected — speedrun aborted.",
                        });
                    }
                }
            }
        }
    }

    // ---------- queue ----------

    private bool RequirePlatform(ClientSession s)
    {
        if (s.Kind == ConnKind.Platform)
            return true;
        s.Channel.Send(new ErrorMsg { Code = "not_authenticated", Message = "Login first." });
        return false;
    }

    /// <summary>
    /// Banned accounts may stay logged in for bot duels and updates, but cannot
    /// enter ranked queue, rooms, speedruns, or challenges.
    /// </summary>
    private bool RequireUnrestricted(ClientSession s)
    {
        if (!RequirePlatform(s))
            return false;
        if (!s.Restricted)
            return true;
        s.Channel.Send(new ErrorMsg
        {
            Code = "banned_bots_only",
            Message = "This account is restricted (ccfst). Only bot duels are available.",
        });
        return false;
    }

    private void HandleQueueJoin(ClientSession s, QueueJoinRequest m)
    {
        if (!RequireUnrestricted(s))
            return;
        if (m.Mode != GameMode.Duel)
        {
            s.Channel.Send(new ErrorMsg { Code = "unsupported_mode", Message = "Only duel queueing is supported." });
            return;
        }
        if (_rooms.TryFindMember(s.PlayerId, out _, out _))
        {
            s.Channel.Send(new ErrorMsg { Code = "in_room", Message = "Leave the free-roam room before queueing." });
            return;
        }
        if (_matches.Values.Any(x => x.State != MatchState.Done && x.SideOf(s.PlayerId) >= 0))
        {
            s.Channel.Send(new ErrorMsg { Code = "already_in_match", Message = "You are already in a match." });
            return;
        }
        if (!_queue.Contains(s.PlayerId))
        {
            int elo = _db.GetPlayerById(s.PlayerId)?.Elo ?? Elo.StartRating;
            _queue.Add(new QueueEntry(s.PlayerId, s.Username, elo, _clock.UnixMs));
            Log($"Queue join: {s.Username} (elo {elo})");
            QueueChanged?.Invoke();
        }
        SendQueueStatus(s);
    }

    private void HandleQueueLeave(ClientSession s)
    {
        if (!RequirePlatform(s))
            return;
        if (_queue.Remove(s.PlayerId))
        {
            Log($"Queue leave: {s.Username}");
            QueueChanged?.Invoke();
        }
        SendQueueStatus(s);
    }

    private void SendQueueStatus(ClientSession s)
    {
        var entry = _queue.Get(s.PlayerId);
        s.Channel.Send(new QueueStatus
        {
            InQueue = entry != null,
            Position = entry == null ? 0 : _queue.PositionOf(s.PlayerId),
            QueueSize = _queue.Count,
            QueuedAtUnixMs = entry?.QueuedAtUnixMs ?? 0,
        });
    }

    // ---------- match lifecycle ----------

    private void CreateMatch(QueueEntry a, QueueEntry b, long now)
    {
        var players = new MatchPlayer[2];
        var entries = new[] { a, b };
        for (int i = 0; i < 2; i++)
        {
            var row = _db.GetPlayerById(entries[i].PlayerId);
            players[i] = new MatchPlayer
            {
                Id = entries[i].PlayerId,
                Username = entries[i].Username,
                DisplayName = row?.DisplayName ?? entries[i].Username,
                Elo = row?.Elo ?? entries[i].Elo,
                QueuedAtMs = entries[i].QueuedAtUnixMs,
            };
        }
        var rules = CloneRulesForDuel(players[0].Elo, players[1].Elo);
        var m = new MatchSession(Guid.NewGuid().ToString("N"), rules, players[0], players[1], now)
        {
            DeadlineMs = now + _config.AcceptTimeoutSec * 1000L,
        };
        _matches[m.Id] = m;
        for (int side = 0; side < 2; side++)
        {
            var oppRow = _db.GetPlayerById(m.Players[1 - side].Id);
            if (_platformByPlayer.TryGetValue(m.Players[side].Id, out var conn))
            {
                conn.Channel.Send(new MatchFound
                {
                    MatchId = m.Id,
                    Opponent = oppRow?.ToProfile() ?? new PlayerProfile { Username = m.Players[1 - side].Username },
                    AcceptTimeoutSec = _config.AcceptTimeoutSec,
                    AcceptDeadlineUnixMs = m.DeadlineMs,
                });
            }
        }
        Log($"Match found: {m.Players[0].Username} vs {m.Players[1].Username} ({m.Id})");
        MatchesChanged?.Invoke();
    }

    /// <summary>
    /// v3 bot duels: pick a random enabled library replay of the tier, bind side B to the
    /// reserved tier account and pre-accept it. From here the flow is the normal
    /// MatchFound → accept → MatchLaunch → hello/ready → countdown → relay pipeline —
    /// wire-indistinguishable for the human side (except EloDelta stays 0).
    /// </summary>
    private void HandleBotDuelRequest(ClientSession s, BotDuelRequest m)
    {
        if (!RequirePlatform(s))
            return;
        if (_rooms.TryFindMember(s.PlayerId, out _, out _))
        {
            s.Channel.Send(new BotDuelResponse { Ok = false, Error = "in_room" });
            return;
        }
        if (_matches.Values.Any(x => x.State != MatchState.Done && x.SideOf(s.PlayerId) >= 0))
        {
            s.Channel.Send(new BotDuelResponse { Ok = false, Error = "already_in_match" });
            return;
        }

        var pick = Bots.PickRandom(m.Difficulty);
        ReplayData? replay = null;
        if (pick != null)
        {
            byte[]? gz = _replays.TryRead(pick.FilePath);
            if (gz == null)
            {
                Log($"Bot duel: library replay {pick.Id} file missing ({pick.FilePath})");
            }
            else
            {
                try
                {
                    replay = ReplayData.FromGzipBytes(gz);
                }
                catch
                {
                    Log($"Bot duel: library replay {pick.Id} unparseable ({pick.FilePath})");
                }
            }
        }
        if (pick == null || replay == null || replay.Header.TimeMs < 0)
        {
            s.Channel.Send(new BotDuelResponse { Ok = false, Error = "no_bots" });
            return;
        }

        if (_queue.Remove(s.PlayerId))
            QueueChanged?.Invoke();

        long now = _clock.UnixMs;
        var botRow = Bots.EnsureTierAccount(m.Difficulty);
        var humanRow = _db.GetPlayerById(s.PlayerId);
        var human = new MatchPlayer
        {
            Id = s.PlayerId,
            Username = s.Username,
            DisplayName = humanRow?.DisplayName ?? s.Username,
            Elo = humanRow?.Elo ?? Elo.StartRating,
            QueuedAtMs = now,
        };
        var bot = new MatchPlayer
        {
            Id = botRow.Id,
            Username = botRow.Username,
            DisplayName = botRow.DisplayName,
            Elo = botRow.Elo,
            QueuedAtMs = now,
        };
        var botRules = CloneRulesForDuel(human.Elo, bot.Elo);
        var match = new MatchSession(Guid.NewGuid().ToString("N"), botRules, human, bot, now)
        {
            DeadlineMs = now + _config.AcceptTimeoutSec * 1000L,
            Bot = new BotPlayer(this, _clock, replay, botRow.Username, botRules.PosRateHz),
        };
        match.Accepted[1] = true; // the bot pre-accepts
        _matches[match.Id] = match;

        s.Channel.Send(new BotDuelResponse { Ok = true });
        s.Channel.Send(new MatchFound
        {
            MatchId = match.Id,
            Opponent = botRow.ToProfile(),
            AcceptTimeoutSec = _config.AcceptTimeoutSec,
            AcceptDeadlineUnixMs = match.DeadlineMs,
        });
        Log($"Bot duel: {s.Username} vs {botRow.Username} (library replay {pick.Id} \"{pick.Label}\", match {match.Id})");
        MatchesChanged?.Invoke();
    }

    private void HandleAccept(ClientSession s, string matchId)
    {
        if (!RequirePlatform(s))
            return;
        if (!_matches.TryGetValue(matchId, out var m) || m.State != MatchState.WaitingAccept)
            return;
        int side = m.SideOf(s.PlayerId);
        if (side < 0 || m.Accepted[side])
            return;
        m.Accepted[side] = true;
        Log($"Match {m.Id}: {s.Username} accepted");
        if (m.Accepted[0] && m.Accepted[1])
            StartLaunching(m, _clock.UnixMs);
    }

    private void HandleDecline(ClientSession s, string matchId)
    {
        if (!RequirePlatform(s))
            return;
        if (!_matches.TryGetValue(matchId, out var m) || m.State != MatchState.WaitingAccept)
            return;
        int side = m.SideOf(s.PlayerId);
        if (side < 0)
            return;
        Log($"Match {m.Id}: {s.Username} declined");
        CancelMatch(m, "declined", requeueSides: new[] { 1 - side }, _clock.UnixMs);
    }

    private void StartLaunching(MatchSession m, long now)
    {
        m.State = MatchState.Launching;
        m.DeadlineMs = now + _config.LaunchTimeoutSec * 1000L;
        for (int side = 0; side < 2; side++)
        {
            string token = NewToken();
            _tokens[token] = new TokenInfo { Match = m, Side = side };
            m.GameTokens[side] = token;
            if (_platformByPlayer.TryGetValue(m.Players[side].Id, out var conn))
            {
                conn.Channel.Send(new MatchLaunch
                {
                    MatchId = m.Id,
                    ServerHost = _config.AdvertisedHost,
                    ServerPort = AdvertisedPort,
                    GameToken = token,
                    OpponentName = m.Players[1 - side].Username,
                    OpponentElo = m.Players[1 - side].Elo,
                    Mode = GameMode.Duel,
                    Rules = m.Rules,
                });
            }
        }
        Log($"Match {m.Id}: both accepted, launching");
        MatchesChanged?.Invoke();

        // Bot duels: side B connects in-process right away (hello + ready via the
        // virtual channel); the reentrant hub calls are safe under the current lock.
        if (m.Bot is { } bot && m.GameTokens[1] is { } botToken)
            bot.Activate(botToken);
    }

    private static string NewToken() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");

    private void CancelOnAcceptTimeout(MatchSession m, long now)
    {
        var requeue = new List<int>();
        for (int side = 0; side < 2; side++)
            if (m.Accepted[side])
                requeue.Add(side);
        Log($"Match {m.Id}: accept timeout");
        CancelMatch(m, "accept_timeout", requeue.ToArray(), now);
    }

    private void CancelMatch(MatchSession m, string reason, int[]? requeueSides, long now)
    {
        m.State = MatchState.Done;
        _matches.Remove(m.Id);
        RemoveTokensFor(m);

        for (int side = 0; side < 2; side++)
        {
            if (_platformByPlayer.TryGetValue(m.Players[side].Id, out var pc))
                pc.Channel.Send(new MatchCancelled { MatchId = m.Id, Reason = reason });
            var gc = m.GameConns[side];
            if (gc != null)
            {
                gc.Peer = null;
                gc.Channel.Send(new MatchEnd { Outcome = MatchOutcome.Aborted, Message = reason });
            }
        }

        bool requeued = false;
        if (requeueSides != null)
        {
            foreach (int side in requeueSides)
            {
                var p = m.Players[side];
                if (_platformByPlayer.TryGetValue(p.Id, out var pc))
                {
                    int elo = _db.GetPlayerById(p.Id)?.Elo ?? p.Elo;
                    if (_queue.Add(new QueueEntry(p.Id, p.Username, elo, p.QueuedAtMs)))
                    {
                        requeued = true;
                        SendQueueStatus(pc);
                        Log($"Requeued {p.Username} after match cancel ({reason})");
                    }
                }
            }
        }

        Log($"Match {m.Id} cancelled: {reason}");
        MatchesChanged?.Invoke();
        if (requeued)
            QueueChanged?.Invoke();
    }

    private void RemoveTokensFor(MatchSession m)
    {
        foreach (var key in _tokens.Where(kv => kv.Value.Match == m).Select(kv => kv.Key).ToList())
            _tokens.Remove(key);
    }

    // ---------- game connections ----------

    private void HandleGameHello(ClientSession s, GameHello m)
    {
        if (s.Kind != ConnKind.Unauthenticated)
        {
            s.Channel.Send(new GameHelloAck { Ok = false, Error = "already_bound" });
            return;
        }
        if (string.IsNullOrEmpty(m.GameToken) || !_tokens.Remove(m.GameToken, out var tok))
        {
            s.Channel.Send(new GameHelloAck { Ok = false, Error = "bad_token" });
            s.Channel.Close();
            return;
        }

        long now = _clock.UnixMs;
        if (tok.Match is { } match)
        {
            // Running is reachable only via a reconnect-grace token (re-registered on disconnect).
            bool rejoin = match.State == MatchState.Running;
            if (match.State != MatchState.Launching && match.State != MatchState.WaitingReady && !rejoin)
            {
                s.Channel.Send(new GameHelloAck { Ok = false, Error = "match_gone" });
                s.Channel.Close();
                return;
            }
            int side = tok.Side;
            s.Kind = ConnKind.Game;
            s.PlayerId = match.Players[side].Id;
            s.Username = match.Players[side].Username;
            s.Match = match;
            s.Side = side;
            match.GameConns[side] = s;
            match.Hello[side] = true;
            match.DisconnectDeadlineMs[side] = 0;
            var other = match.GameConns[1 - side];
            if (other != null)
            {
                s.Peer = other;
                other.Peer = s;
            }
            var youRow = _db.GetPlayerById(match.Players[side].Id);
            var oppRow = _db.GetPlayerById(match.Players[1 - side].Id);
            int youElo = youRow?.Elo ?? match.Players[side].Elo;
            int oppElo = oppRow?.Elo ?? match.Players[1 - side].Elo;
            s.Channel.Send(new GameHelloAck
            {
                Ok = true,
                Mode = GameMode.Duel,
                ContextId = match.Id,
                YourName = s.Username,
                OpponentName = match.Players[1 - side].Username,
                Rules = match.Rules,
                YourElo = youElo,
                YourDivision = Divisions.DisplayFor(youElo, youRow?.Banned ?? false),
                OpponentElo = oppElo,
                OpponentDivision = Divisions.DisplayFor(oppElo, oppRow?.Banned ?? false),
            });
            if (match.State == MatchState.Launching && match.Hello[0] && match.Hello[1])
            {
                match.State = MatchState.WaitingReady;
                match.DeadlineMs = now + _config.ReadyTimeoutSec * 1000L;
                MatchesChanged?.Invoke();
                // a fast-loading side may have sent GameReady before this hello arrived
                TryStartCountdown(match, now);
            }
            // Tell both sides who is connected/ready so the HUD can show load sync.
            if (!rejoin && match.State is MatchState.Launching or MatchState.WaitingReady)
                PushMatchLoadStatus(match, now);
            Log($"Game hello: {s.Username} for match {match.Id}" + (rejoin ? " (reconnected within grace)" : ""));
        }
        else if (tok.Run is { } run)
        {
            if (!_runs.ContainsKey(run.Id))
            {
                s.Channel.Send(new GameHelloAck { Ok = false, Error = "session_gone" });
                s.Channel.Close();
                return;
            }
            bool runRejoin = run.DisconnectDeadlineMs > 0;
            s.Kind = ConnKind.Game;
            s.PlayerId = run.PlayerId;
            s.Username = run.Username;
            s.Run = run;
            run.GameConn = s;
            run.DisconnectDeadlineMs = 0;
            if (run.State == SpeedrunState.WaitingHello)
            {
                run.State = SpeedrunState.WaitingReady;
                run.DeadlineMs = now + _config.ReadyTimeoutSec * 1000L;
            }
            // A grace rejoin keeps whatever state the run was in — the mod preserves its
            // Running state across the reconnect.
            var runRow = _db.GetPlayerById(run.PlayerId);
            int runElo = runRow?.Elo ?? Elo.StartRating;
            int speedCap = Divisions.CompetitiveTimeLimitSec(runElo);
            s.Channel.Send(new GameHelloAck
            {
                Ok = true,
                Mode = GameMode.Speedrun,
                ContextId = run.Id,
                YourName = run.Username,
                OpponentName = "",
                Rules = new MatchRules
                {
                    CountdownSec = _config.SpeedrunCountdownSec,
                    TimeLimitSec = speedCap,
                    GhostVisible = false,
                    WinCondition = WinCondition.BestTime,
                    // Competitive speedrun always 120 Hz (mod also forces this).
                    PosRateHz = 120,
                },
                YourElo = runElo,
                YourDivision = Divisions.DisplayFor(runElo, runRow?.Banned ?? false),
            });
            // Session hard cap from GO is applied when the run enters Running.
            Log($"Game hello: {s.Username} for speedrun {run.Id} (cap {speedCap}s, 120 Hz)"
                + (runRejoin ? " (reconnected within grace)" : ""));
        }
        else if (tok.Room is { } room && tok.RoomMember is { } member)
        {
            if (room.MemberOf(member.PlayerId) != member)
            {
                s.Channel.Send(new GameHelloAck { Ok = false, Error = "session_gone" });
                s.Channel.Close();
                return;
            }
            s.Kind = ConnKind.Game;
            s.PlayerId = member.PlayerId;
            s.Username = member.Username;
            s.Room = room;
            s.RoomMember = member;
            member.GameConn = s;
            room.RebuildFanout();
            s.Channel.Send(new GameHelloAck
            {
                Ok = true,
                Mode = GameMode.FreeRoam,
                ContextId = room.Id.ToString(),
                YourName = member.Username,
                // FreeRoam convention: OpponentName carries the live room display name
                // (tablist title). Empty would fall back to "Room {id}" on the mod.
                OpponentName = room.Name ?? "",
                // Free roam: no countdown/freeze, no time limit — the mod just streams
                // positions at the room's rate and renders peers as live ghosts.
                Rules = new MatchRules
                {
                    PosRateHz = room.PosRateHz,
                    GhostVisible = true,
                    CountdownSec = 0,
                    TimeLimitSec = 0,
                    CollisionEnabled = room.CollisionEnabled, // v6 proper field
                },
                YourElo = member.Elo,
                YourDivision = Divisions.NameFor(member.Elo),
            });
            // Roster to the joiner (peers only) and an updated roster to everyone else.
            foreach (var other in room.Members)
                other.GameConn?.Channel.Send(RosterFor(room, other));
            Log($"Game hello: {s.Username} for room {room.Id} \"{room.Name}\" (peer {member.PeerId})");
        }
        PlayersChanged?.Invoke();
    }

    private void HandleGameReady(ClientSession s)
    {
        long now = _clock.UnixMs;
        // Launching is accepted too: a fast-loading side (game already open on the
        // mountain) sends GameReady before the opponent's hello arrives, and that
        // ready must not be lost — the countdown check re-runs on the second hello.
        if (s.Match is { } m && (m.State == MatchState.WaitingReady || m.State == MatchState.Launching))
        {
            m.Ready[s.Side] = true;
            Log($"Match {m.Id}: {s.Username} ready" + (m.State == MatchState.Launching ? " (early, opponent not connected yet)" : ""));
            // Broadcast load state so the peer HUD shows "opponent ready / waiting".
            PushMatchLoadStatus(m, now);
            TryStartCountdown(m, now);
        }
        else if (s.Run is { } r && r.State == SpeedrunState.WaitingReady)
        {
            // Solo speedrun / challenge: ready means free warmup; client starts via Ctrl+R
            // (RunAttemptReset). No 3-2-1 countdown / forced GO.
            Log($"Speedrun {r.Id} ({r.Username}): ready — waiting for client Ctrl+R start (no countdown)");
        }
    }

    /// <summary>
    /// Push personalized load-sync status to each connected game side.
    /// Countdown still only starts when <see cref="TryStartCountdown"/> sees both Ready.
    /// </summary>
    private void PushMatchLoadStatus(MatchSession m, long now)
    {
        if (m.State is not (MatchState.Launching or MatchState.WaitingReady))
            return;
        int remain = m.DeadlineMs > 0
            ? (int)Math.Max(0, (m.DeadlineMs - now) / 1000L)
            : _config.ReadyTimeoutSec;
        for (int side = 0; side < 2; side++)
        {
            var gc = m.GameConns[side];
            if (gc == null)
                continue;
            gc.Channel.Send(new MatchLoadStatus
            {
                OpponentConnected = m.Hello[1 - side],
                YouReady = m.Ready[side],
                OpponentReady = m.Ready[1 - side],
                ReadyTimeoutSecRemaining = remain,
            });
        }
    }

    private void TryStartCountdown(MatchSession m, long now)
    {
        // Both must have GameHello'd (WaitingReady) AND both GameReady.
        // Clients free-warmup then start with Ctrl+R (RunAttemptReset) — no server 3-2-1 GO.
        if (m.State != MatchState.WaitingReady || !m.Ready[0] || !m.Ready[1])
            return;
        Log($"Match {m.Id}: both ready — client-driven start (Ctrl+R), no countdown/GO");
        MatchesChanged?.Invoke();
    }

    /// <summary>
    /// First client Ctrl+R (or legacy path) opens the scored match window.
    /// Does not broadcast a forced GO countdown; each side's attempt clock is set by the caller.
    /// </summary>
    private void EnsureMatchRunning(MatchSession m, long now)
    {
        if (m.State == MatchState.Running)
            return;
        m.State = MatchState.Running;
        m.StartedMs = now;
        m.DeadlineMs = now + m.Rules.TimeLimitSec * 1000L;
        Log($"Match {m.Id}: scoring window open (session cap {m.Rules.TimeLimitSec}s from first start)");
        MatchesChanged?.Invoke();
    }

    private void StartRunning(MatchSession m, long now)
    {
        // Legacy helper: open scoring window and arm both attempt clocks (tests / bots).
        EnsureMatchRunning(m, now);
        m.AttemptStartedMs[0] = now;
        m.AttemptStartedMs[1] = now;
        var go = new GoMsg { ServerUnixMs = now };
        m.GameConns[0]?.Channel.Send(go);
        m.GameConns[1]?.Channel.Send(go);
        Log($"Match {m.Id}: go (legacy broadcast)");
    }

    private void RelayPos(ClientSession s, PosUpdate pos)
    {
        var m = s.Match;
        // Warmup (WaitingReady) + Countdown + Running: ghost peers during free-roam wait.
        if (m == null || (m.State != MatchState.Running
                          && m.State != MatchState.Countdown
                          && m.State != MatchState.WaitingReady))
            return;
        s.Peer?.Channel.Send(OpponentPos.From(pos));
    }

    private void HandleProgress(ClientSession s, ProgressUpdate prog)
    {
        var m = s.Match;
        if (m == null || m.State != MatchState.Running)
            return;
        if (prog.MaxAltitude > m.MaxAlt[s.Side])
            m.MaxAlt[s.Side] = prog.MaxAltitude;
        s.Peer?.Channel.Send(OpponentProgress.From(prog));
    }

    /// <summary>
    /// Client Ctrl+R: first call starts the scored attempt (opens Running if needed);
    /// later calls soft-reset that player's attempt clock only.
    /// </summary>
    private void HandleRunAttemptReset(ClientSession s)
    {
        if (s.Kind != ConnKind.Game)
            return;
        long now = _clock.UnixMs;

        if (s.Run is { } run
            && (run.State == SpeedrunState.WaitingReady
                || run.State == SpeedrunState.Countdown
                || run.State == SpeedrunState.Running))
        {
            if (run.State != SpeedrunState.Running)
            {
                run.State = SpeedrunState.Running;
                int cap = Divisions.CompetitiveTimeLimitSec(
                    _db.GetPlayerById(run.PlayerId)?.Elo ?? Elo.StartRating);
                run.DeadlineMs = now + cap * 1000L;
                Log($"Speedrun {run.Id} ({run.Username}): scored run started (cap {cap}s)");
            }
            else
                Log($"Speedrun {run.Id} ({run.Username}): attempt clock reset (soft-reset)");
            run.StartedMs = now;
            return;
        }

        if (s.Match is { } match
            && s.Side >= 0 && s.Side < 2
            && (match.State == MatchState.WaitingReady
                || match.State == MatchState.Countdown
                || match.State == MatchState.Running))
        {
            if (match.FinishMs[s.Side] >= 0)
                return;
            if (match.State != MatchState.Running)
                EnsureMatchRunning(match, now);
            match.AttemptStartedMs[s.Side] = now;
            Log($"Match {match.Id}: {s.Username} attempt start/reset at +0s");

            // Bot duel: human (side 0) start/soft-reset arms or rewinds the bot tape.
            // Bot only climbs after the human has loaded and Ctrl+R'd; each reset
            // restarts the library replay from frame 0 (unless the bot already finished).
            if (match.Bot is { } bot && s.Side == 0 && match.FinishMs[1] < 0)
            {
                match.AttemptStartedMs[1] = now;
                bot.RestartPlayback(now);
                Log($"Match {match.Id}: bot playback armed/reset with human attempt");
            }
        }
    }

    private void HandleRunFinished(ClientSession s, RunFinished m)
    {
        long now = _clock.UnixMs;
        if (s.Match is { State: MatchState.Running } match)
        {
            // Ignore double-finish from the same side.
            if (match.FinishMs[s.Side] >= 0)
                return;
            long attemptStart = match.AttemptStartedMs[s.Side] > 0
                ? match.AttemptStartedMs[s.Side]
                : match.StartedMs;
            long timeMs = AuthoritativeFinishTimeMs(m.TimeMs, attemptStart, now);
            if (timeMs != m.TimeMs)
                Log($"Match {match.Id}: {s.Username} finish time adjusted {m.TimeMs} -> {timeMs} ms (server floor)");
            match.FinishMs[s.Side] = timeMs;
            if (m.FinalAltitude > match.MaxAlt[s.Side])
                match.MaxAlt[s.Side] = m.FinalAltitude;
            match.GameConns[1 - s.Side]?.Channel.Send(new OpponentFinished { TimeMs = timeMs });
            Log($"Match {match.Id}: {s.Username} finished in {timeMs} ms");

            bool bothDone = match.FinishMs[0] >= 0 && match.FinishMs[1] >= 0;
            bool bestTime = match.Rules.WinCondition == WinCondition.BestTime;
            if (bestTime && !bothDone)
            {
                // First finisher spectates until peer finishes or session cap.
                s.Channel.Send(new RunFinishedAck { SpectateRemaining = true, YourTimeMs = timeMs });
                Log($"Match {match.Id}: waiting for other side (BestTime)");
                return;
            }
            s.Channel.Send(new RunFinishedAck { SpectateRemaining = false, YourTimeMs = timeMs });
            int winner = bothDone
                ? WinnerByFinishTime(match)
                : s.Side; // FirstToFinish legacy path
            FinishDuel(match, winner, bothDone ? "finish" : "finish", now);
        }
        else if (s.Run is { State: SpeedrunState.Running } run)
        {
            long timeMs = AuthoritativeFinishTimeMs(m.TimeMs, run.StartedMs, now);
            if (timeMs != m.TimeMs)
                Log($"Speedrun {run.Id} ({run.Username}): finish time adjusted {m.TimeMs} -> {timeMs} ms (server floor)");
            run.FinishTimeMs = timeMs;
            run.FinalAltitude = m.FinalAltitude;
            run.State = SpeedrunState.AwaitingReplay;
            run.DeadlineMs = now + _config.ReplayWaitSec * 1000L;
            s.Channel.Send(new RunFinishedAck { SpectateRemaining = false, YourTimeMs = timeMs });
            Log($"Speedrun {run.Id} ({run.Username}): finished in {timeMs} ms, awaiting replay");
        }
    }

    /// <summary>Lower finish time wins; equal times → draw (-1). Assumes both FinishMs &gt;= 0.</summary>
    private static int WinnerByFinishTime(MatchSession m)
    {
        long t0 = m.FinishMs[0], t1 = m.FinishMs[1];
        if (t0 < t1) return 0;
        if (t1 < t0) return 1;
        return -1;
    }

    private MatchRules CloneRulesForDuel(int eloA, int eloB)
    {
        var src = _config.DefaultRules;
        return new MatchRules
        {
            WinCondition = WinCondition.BestTime,
            TimeLimitSec = Divisions.DuelTimeLimitSec(eloA, eloB),
            GhostVisible = src.GhostVisible,
            CountdownSec = src.CountdownSec,
            PosRateHz = src.PosRateHz,
            CollisionEnabled = src.CollisionEnabled,
        };
    }

    private void HandleRunAborted(ClientSession s, RunAborted m)
    {
        if (s.Match is { } match && match.State != MatchState.Done)
        {
            Log($"Match {match.Id}: {s.Username} aborted ({m.Reason})");
            if (match.State == MatchState.Running)
                FinishDuel(match, winnerSide: 1 - s.Side, "forfeit", _clock.UnixMs);
            else
                CancelMatch(match, "aborted", requeueSides: null, _clock.UnixMs);
        }
        else if (s.Run is { } run)
        {
            s.Run = null;
            if (_runs.Remove(run.Id))
            {
                Log($"Speedrun {run.Id} ({run.Username}) aborted: {m.Reason}");
                RevertChallengeToPending(run);
            }
        }
    }

    /// <summary>Running-state timers: reconnect-grace expiry first, then the match time limit.</summary>
    private void TickRunningMatch(MatchSession m, long now)
    {
        long d0 = m.DisconnectDeadlineMs[0], d1 = m.DisconnectDeadlineMs[1];
        bool expired0 = d0 > 0 && now >= d0;
        bool expired1 = d1 > 0 && now >= d1;
        if (expired0 || expired1)
        {
            if (expired0 && expired1 && d0 == d1)
            {
                // Both sides vanished at the same instant — nobody deserves the win.
                Log($"Match {m.Id}: both reconnect graces expired simultaneously — draw");
                FinishDuel(m, winnerSide: -1, "draw", now);
            }
            else
            {
                // With both expired in one tick, the earlier deadline (first to drop) loses.
                int loser = expired0 && expired1 ? (d0 < d1 ? 0 : 1) : expired0 ? 0 : 1;
                Log($"Match {m.Id}: {m.Players[loser].Username} did not reconnect within grace — forfeit");
                FinishDuel(m, winnerSide: 1 - loser, "forfeit", now);
            }
            return;
        }
        if (m.Rules.TimeLimitSec > 0 && now >= m.DeadlineMs)
            AdjudicateTimeout(m, now);
    }

    private void AdjudicateTimeout(MatchSession m, long now)
    {
        bool f0 = m.FinishMs[0] >= 0, f1 = m.FinishMs[1] >= 0;
        if (f0 || f1)
        {
            // At least one finished: finisher(s) win by time (DNF loses).
            int winner = f0 && f1 ? WinnerByFinishTime(m) : f0 ? 0 : 1;
            Log($"Match {m.Id}: time limit — adjudicate by finish time (f0={m.FinishMs[0]} f1={m.FinishMs[1]})");
            FinishDuel(m, winner, winner < 0 ? "draw" : "time_finish", now);
            return;
        }
        float a0 = m.MaxAlt[0], a1 = m.MaxAlt[1];
        int altWinner = a0 > a1 ? 0 : a1 > a0 ? 1 : -1;
        Log($"Match {m.Id}: time limit reached (alt {a0} vs {a1})");
        FinishDuel(m, altWinner, altWinner < 0 ? "draw" : "timeout", now);
    }

    private void FinishDuel(MatchSession m, int winnerSide, string outcomeCode, long now)
    {
        m.State = MatchState.Done;
        _matches.Remove(m.Id);
        RemoveTokensFor(m);

        var p1 = _db.GetPlayerById(m.Players[0].Id);
        var p2 = _db.GetPlayerById(m.Players[1].Id);
        if (p1 == null || p2 == null)
        {
            Log($"Match {m.Id}: player rows missing, dropping result");
            return;
        }

        // Bot duels are unrated: no elo movement, no W/L/duel counters — only the
        // match row (marked is_bot) is recorded.
        bool isBot = m.Bot != null;
        int newA = p1.Elo, newB = p2.Elo, deltaA = 0, deltaB = 0;
        if (!isBot)
        {
            double scoreA = winnerSide == 0 ? 1.0 : winnerSide == 1 ? 0.0 : 0.5;
            (newA, newB) = Elo.Apply(p1.Elo, p2.Elo, scoreA, p1.DuelsPlayed, p2.DuelsPlayed);
            deltaA = newA - p1.Elo;
            deltaB = newB - p2.Elo;
            _db.UpdatePlayerAfterDuel(p1.Id, newA,
                p1.Wins + (winnerSide == 0 ? 1 : 0), p1.Losses + (winnerSide == 1 ? 1 : 0), p1.DuelsPlayed + 1);
            _db.UpdatePlayerAfterDuel(p2.Id, newB,
                p2.Wins + (winnerSide == 1 ? 1 : 0), p2.Losses + (winnerSide == 0 ? 1 : 0), p2.DuelsPlayed + 1);
        }
        _db.InsertMatch(new MatchRow
        {
            Id = m.Id,
            Mode = (byte)GameMode.Duel,
            P1Id = p1.Id,
            P2Id = p2.Id,
            WinnerId = winnerSide == 0 ? p1.Id : winnerSide == 1 ? p2.Id : null,
            Outcome = outcomeCode,
            StartedUnixMs = m.StartedMs,
            EndedUnixMs = now,
            P1TimeMs = m.FinishMs[0],
            P2TimeMs = m.FinishMs[1],
            P1EloDelta = deltaA,
            P2EloDelta = deltaB,
            P1MaxAlt = m.MaxAlt[0],
            P2MaxAlt = m.MaxAlt[1],
            IsBot = isBot,
        });

        string winnerName = winnerSide == 0 ? p1.Username : winnerSide == 1 ? p2.Username : "";
        for (int side = 0; side < 2; side++)
        {
            var outcome = winnerSide < 0 ? MatchOutcome.Draw
                : winnerSide == side ? MatchOutcome.YouWin : MatchOutcome.YouLose;
            long yourT = m.FinishMs[side], oppT = m.FinishMs[1 - side];

            var gc = m.GameConns[side];
            if (gc != null)
            {
                gc.Peer = null;
                gc.Channel.Send(new MatchEnd
                {
                    Outcome = outcome,
                    WinnerName = winnerName,
                    YourTimeMs = yourT,
                    OppTimeMs = oppT,
                    Message = outcomeCode,
                    EloDelta = side == 0 ? deltaA : deltaB,
                    NewElo = side == 0 ? newA : newB,
                });
            }

            if (_platformByPlayer.TryGetValue(m.Players[side].Id, out var pc))
            {
                pc.Channel.Send(new MatchResultMsg
                {
                    MatchId = m.Id,
                    Outcome = outcome,
                    WinnerName = winnerName,
                    EloDelta = side == 0 ? deltaA : deltaB,
                    NewElo = side == 0 ? newA : newB,
                    YourTimeMs = yourT,
                    OppTimeMs = oppT,
                    YourMaxAltitude = m.MaxAlt[side],
                    OppMaxAltitude = m.MaxAlt[1 - side],
                });
                var fresh = _db.GetPlayerById(m.Players[side].Id);
                if (fresh != null)
                    pc.Channel.Send(new ProfileUpdate { Profile = fresh.ToProfile() });
            }
        }

        Log($"Match {m.Id} done ({outcomeCode}): winner={(winnerName.Length == 0 ? "draw" : winnerName)}, elo {p1.Username} {FormatDelta(deltaA)} / {p2.Username} {FormatDelta(deltaB)}");
        MatchesChanged?.Invoke();
        PlayersChanged?.Invoke();
    }

    private static string FormatDelta(int d) => d >= 0 ? "+" + d : d.ToString();

    // ---------- rooms (v5 free roam) ----------

    private void HandleRoomList(ClientSession s)
    {
        if (!RequirePlatform(s))
            return;
        var resp = new RoomListResponse();
        foreach (var room in _rooms.Rooms)
            resp.Rooms.Add(room.ToInfo());
        s.Channel.Send(resp);
    }

    private void HandleRoomJoin(ClientSession s, RoomJoinRequest m)
    {
        if (!RequireUnrestricted(s))
            return;
        var room = _rooms.Get(m.RoomId);
        if (room == null)
        {
            s.Channel.Send(new RoomJoinResponse { Ok = false, Error = "no_such_room" });
            return;
        }
        if (_rooms.TryFindMember(s.PlayerId, out _, out _))
        {
            s.Channel.Send(new RoomJoinResponse { Ok = false, Error = "already_in_room" });
            return;
        }
        // Free roam excludes every scored activity: no joining from the duel queue,
        // an active match, or a speedrun/challenge session.
        if (_queue.Contains(s.PlayerId)
            || _matches.Values.Any(x => x.State != MatchState.Done && x.SideOf(s.PlayerId) >= 0)
            || _runs.Values.Any(r => r.PlayerId == s.PlayerId))
        {
            s.Channel.Send(new RoomJoinResponse { Ok = false, Error = "busy" });
            return;
        }
        if (room.IsFull)
        {
            s.Channel.Send(new RoomJoinResponse { Ok = false, Error = "room_full" });
            return;
        }

        int elo = _db.GetPlayerById(s.PlayerId)?.Elo ?? Elo.StartRating;
        var member = room.Add(s.PlayerId, s.Username, elo, s)!;
        string token = NewToken();
        _tokens[token] = new TokenInfo { Room = room, RoomMember = member };
        member.GameToken = token;
        s.Channel.Send(new RoomJoinResponse
        {
            Ok = true,
            Room = room.ToInfo(),
            GameToken = token,
            ServerHost = _config.AdvertisedHost,
            ServerPort = AdvertisedPort,
        });
        Log($"Room {room.Id} \"{room.Name}\": {s.Username} joined as peer {member.PeerId} ({room.MemberCount}/{room.MaxPlayers})");
        RoomsChanged?.Invoke();
    }

    private void HandleRoomLeave(ClientSession s)
    {
        if (!RequirePlatform(s))
            return;
        if (_rooms.TryFindMember(s.PlayerId, out var room, out var member))
            RemoveRoomMember(room, member, "leave request");
    }

    /// <summary>Everyone in the room except the receiver.</summary>
    private static RoomRoster RosterFor(Room room, RoomMember receiver)
    {
        var roster = new RoomRoster { RoomId = room.Id };
        foreach (var m in room.Members)
        {
            if (m != receiver)
                roster.Peers.Add(new RoomPeerEntry
                {
                    PeerId = m.PeerId,
                    Username = m.Username,
                    Elo = m.Elo,
                    Division = Divisions.NameFor(m.Elo),
                });
        }
        return roster;
    }

    /// <summary>
    /// Room mirror of RelayPos: never takes the global lock. Iterates the room's
    /// stable fan-out snapshot (rebuilt on membership change), skipping the sender.
    /// </summary>
    private static void FanOutRoomPos(ClientSession s, PosUpdate pos)
    {
        var member = s.RoomMember;
        var room = s.Room;
        if (member == null || room == null)
            return;
        var conns = room.Fanout;
        if (conns.Length < 2)
            return;
        var msg = new RoomPeerPos
        {
            PeerId = member.PeerId,
            T = pos.T,
            PotX = pos.PotX,
            PotY = pos.PotY,
            PotRotDeg = pos.PotRotDeg,
            HammerX = pos.HammerX,
            HammerY = pos.HammerY,
        };
        foreach (var conn in conns)
        {
            if (!ReferenceEquals(conn, s))
                conn.Channel.Send(msg);
        }
    }

    /// <summary>
    /// All leave paths (platform RoomLeaveRequest, platform disconnect, game disconnect)
    /// funnel here: frees the slot, invalidates an unused token, closes the game
    /// connection and notifies the remaining members. Idempotent.
    /// </summary>
    private void RemoveRoomMember(Room room, RoomMember member, string reason)
    {
        if (!room.Remove(member))
            return;
        if (member.GameToken.Length > 0)
            _tokens.Remove(member.GameToken);
        // Capture platform before we clear membership so we can push leave state
        // when the *game* drops (platform still thinks it's "IN ROOM").
        var platform = member.PlatformConn
            ?? (_platformByPlayer.TryGetValue(member.PlayerId, out var pc) ? pc : null);
        member.PlatformConn = null;
        var gc = member.GameConn;
        if (gc != null)
        {
            member.GameConn = null;
            gc.Room = null;
            gc.RoomMember = null;
        }
        room.RebuildFanout();
        var left = new RoomPeerLeft { PeerId = member.PeerId };
        foreach (var other in room.Members)
        {
            if (other.GameConn is { } och)
            {
                och.Channel.Send(left);
                och.Channel.Send(RosterFor(room, other));
            }
            // Platform clients of remaining members get a soft roster hint.
            other.PlatformConn?.Channel.Send(new ServerNotice
            {
                Level = NoticeLevel.Info,
                Text = member.Username + " left " + room.Name + " (" + reason + ").",
            });
        }
        // The leaving player's platform UI must clear "IN ROOM" when the game disconnects.
        platform?.Channel.Send(new ServerNotice
        {
            Level = NoticeLevel.Warning,
            Text = "room_left:" + room.Name + "|" + reason,
        });
        // The game connection has no business staying open once its member is out.
        gc?.Channel.Close();
        Log($"Room {room.Id} \"{room.Name}\": {member.Username} left ({reason}, {room.MemberCount}/{room.MaxPlayers})");
        RoomsChanged?.Invoke();
    }

    // ---------- speedrun ----------

    private void HandleSpeedrunStart(ClientSession s)
    {
        if (!RequireUnrestricted(s))
            return;
        if (_rooms.TryFindMember(s.PlayerId, out _, out _))
        {
            s.Channel.Send(new SpeedrunStartResponse { Ok = false, Error = "in_room" });
            return;
        }
        // Replace any previous still-pending session for this player.
        var stale = _runs.Values.FirstOrDefault(r => r.PlayerId == s.PlayerId);
        if (stale != null)
            DropSpeedrun(stale, "replaced");

        long now = _clock.UnixMs;
        var run = new SpeedrunSession(Guid.NewGuid().ToString("N"), s.PlayerId, s.Username, now)
        {
            DeadlineMs = now + _config.LaunchTimeoutSec * 1000L,
        };
        _runs[run.Id] = run;
        string token = NewToken();
        _tokens[token] = new TokenInfo { Run = run };
        run.GameToken = token;
        s.Channel.Send(new SpeedrunStartResponse
        {
            Ok = true,
            SessionId = run.Id,
            GameToken = token,
            ServerHost = _config.AdvertisedHost,
            ServerPort = AdvertisedPort,
        });
        Log($"Speedrun session {run.Id} created for {s.Username}");
    }

    private void DropSpeedrun(SpeedrunSession r, string reason)
    {
        _runs.Remove(r.Id);
        foreach (var key in _tokens.Where(kv => kv.Value.Run == r).Select(kv => kv.Key).ToList())
            _tokens.Remove(key);
        if (r.GameConn is { } gc)
            gc.Run = null;
        Log($"Speedrun {r.Id} ({r.Username}) dropped: {reason}");
        RevertChallengeToPending(r);
    }

    /// <summary>An aborted/timed-out challenge run puts the challenge back to Pending (retryable).</summary>
    private void RevertChallengeToPending(SpeedrunSession r)
    {
        if (r.ChallengeId is not { } cid)
            return;
        var row = _db.GetChallenge(cid);
        if (row == null || (ChallengeState)row.State != ChallengeState.Accepted)
            return;
        _db.UpdateChallengeState(cid, (byte)ChallengeState.Pending, -1);
        Log($"Challenge {cid} ({row.FromName} -> {row.ToName}) reverted to pending: run did not complete");
    }

    // ---------- replays ----------

    private void HandleReplayUpload(ClientSession s, ReplayUpload m)
    {
        if (s.Kind != ConnKind.Game)
        {
            s.Channel.Send(new ReplayUploadAck { Ok = false, Error = "not_game" });
            return;
        }

        string? error = ReplayStore.Validate(m.GzData, out var parsed);
        if (error != null)
        {
            s.Channel.Send(new ReplayUploadAck { Ok = false, Error = error });
            if (s.Run is { State: SpeedrunState.AwaitingReplay } bad && m.ContextId == bad.Id)
            {
                s.Channel.Send(new SpeedrunResultAck { Ok = false, TimeMs = bad.FinishTimeMs, Error = "replay_invalid" });
                DropSpeedrun(bad, "invalid_replay");
            }
            return;
        }

        // Plausibility anticheat: anomalies flag the stored replay; strict mode also
        // rejects speedrun/challenge results (duel outcomes always stand).
        var anomalies = ReplayValidator.Analyze(parsed!);
        bool flagged = anomalies.Count > 0;
        string flagReason = flagged ? ReplayValidator.Describe(anomalies) : "";
        if (flagged)
            Log($"WARNING: replay upload from {s.Username} flagged by anticheat: {flagReason}");

        long now = _clock.UnixMs;
        if (s.Run is { State: SpeedrunState.AwaitingReplay } run && m.ContextId == run.Id)
        {
            CompleteSpeedrun(s, run, m, now, flagged, flagReason);
        }
        else if (s.Match is { } match && m.ContextId == match.Id && match.State == MatchState.Done)
        {
            // Prefer the server-adjudicated finish time over the client-supplied field.
            long sideTime = s.Side >= 0 && s.Side < match.FinishMs.Length && match.FinishMs[s.Side] >= 0
                ? match.FinishMs[s.Side]
                : Math.Max(0, m.TimeMs);
            long replayId = _db.InsertReplay(s.PlayerId, (byte)GameMode.Duel, match.Id, sideTime, m.DurationMs, "", now, flagged, flagReason);
            string path = _replays.Save(replayId, m.GzData);
            _db.UpdateReplayPath(replayId, path);
            s.Channel.Send(new ReplayUploadAck { Ok = true, ReplayId = replayId });
            Log($"Stored duel replay {replayId} for {s.Username} (match {match.Id})"
                + (flagged ? " FLAGGED — duel outcome stands, flag recorded" : ""));
        }
        else
        {
            s.Channel.Send(new ReplayUploadAck { Ok = false, Error = "bad_context" });
        }
    }

    private void CompleteSpeedrun(ClientSession s, SpeedrunSession run, ReplayUpload m, long now, bool flagged, string flagReason)
    {
        _runs.Remove(run.Id);
        s.Run = null;

        // Official finish time = climb duration (RunFinished), never recording length.
        // Cap by uploaded recording duration so pre-fix soft-resets that inflated
        // the server floor cannot write a PB larger than the recorded attempt.
        long finishMs = ResolveSpeedrunFinishMs(run.FinishTimeMs, m.TimeMs, m.DurationMs);
        run.FinishTimeMs = finishMs;

        // The replay + run are stored either way (flagged replays are the cheat evidence).
        long replayId = _db.InsertReplay(run.PlayerId, (byte)GameMode.Speedrun, run.Id, finishMs, m.DurationMs, "", now, flagged, flagReason);
        string path = _replays.Save(replayId, m.GzData);
        _db.UpdateReplayPath(replayId, path);
        _db.InsertSpeedrun(run.PlayerId, finishMs, replayId, now);
        s.Channel.Send(new ReplayUploadAck { Ok = true, ReplayId = replayId });

        if (flagged && _config.AnticheatStrict)
        {
            s.Channel.Send(new SpeedrunResultAck { Ok = false, TimeMs = finishMs, Error = "replay_flagged" });
            Log($"Speedrun {run.Id} ({run.Username}): result REJECTED (replay_flagged), replay {replayId} kept as evidence");
            RevertChallengeToPending(run);
            PlayersChanged?.Invoke();
            return;
        }

        var row = _db.GetPlayerById(run.PlayerId);
        // Flagged runs (non-strict mode) never become the personal best, so leaderboards
        // (which rank players.best_speedrun_ms) exclude them.
        bool pb = !flagged && row != null && finishMs >= 0
            && (row.BestSpeedrunMs < 0 || finishMs < row.BestSpeedrunMs);
        long best = pb ? finishMs : row?.BestSpeedrunMs ?? finishMs;
        if (pb)
            _db.UpdateBestSpeedrun(run.PlayerId, best);
        // Heal any prior PB that was written as recording duration / inflated session wall.
        long recomputed = _db.RecomputeBestSpeedrunMs(run.PlayerId);
        if (recomputed >= 0 && (best < 0 || recomputed < best))
        {
            best = recomputed;
            _db.UpdateBestSpeedrun(run.PlayerId, best);
        }
        int rank = _db.SpeedrunRankFor(best >= 0 ? best : finishMs);

        s.Channel.Send(new SpeedrunResultAck { Ok = true, IsPersonalBest = pb, Rank = rank, TimeMs = finishMs });
        if (_platformByPlayer.TryGetValue(run.PlayerId, out var pc))
        {
            var fresh = _db.GetPlayerById(run.PlayerId);
            if (fresh != null)
                pc.Channel.Send(new ProfileUpdate { Profile = fresh.ToProfile() });
        }
        Log($"Speedrun {run.Id} ({run.Username}): finish {finishMs} ms (client={m.TimeMs} duration={m.DurationMs}), pb={pb}, rank={rank}, replay {replayId}");

        if (run.ChallengeId is { } cid)
            CompleteChallenge(s, run, cid);

        PlayersChanged?.Invoke();
    }

    /// <summary>
    /// Pick the climb finish time for storage/PB. Never treats recording duration
    /// as the primary score; only uses it to correct soft-reset inflation where the
    /// server attempt clock was not restarted and exceeds the uploaded recording.
    /// Does not lower a valid server floor when the client under-reports (anticheat).
    /// </summary>
    public static long ResolveSpeedrunFinishMs(long serverFinishMs, long clientTimeMs, long durationMs)
    {
        long t = serverFinishMs;
        if (t < 0)
            t = clientTimeMs >= 0 ? clientTimeMs : -1;
        if (t < 0)
            return -1;

        // Soft-reset (or similar): server floor is whole-session wall time, but the
        // recording only covers this attempt. Prefer client time when it agrees with
        // the recording length; otherwise cap at duration (never trust a tiny client
        // under-report that doesn't match the tape).
        const long slackMs = 2000;
        const long agreeMs = 5000;
        if (durationMs > 0 && t > durationMs + slackMs)
        {
            if (clientTimeMs >= 0
                && clientTimeMs >= durationMs - agreeMs
                && clientTimeMs <= durationMs + slackMs)
                return clientTimeMs;
            return durationMs;
        }
        return t;
    }

    /// <summary>Adjudicates a finished challenge run: persists the outcome and pushes results.</summary>
    private void CompleteChallenge(ClientSession gameConn, SpeedrunSession run, long challengeId)
    {
        var ch = _db.GetChallenge(challengeId);
        if (ch == null || (ChallengeState)ch.State != ChallengeState.Accepted)
        {
            Log($"Challenge {challengeId}: run {run.Id} finished but the challenge is gone/not accepted, ignoring");
            return;
        }

        bool beaten = run.FinishTimeMs < ch.TargetTimeMs;
        ch.State = (byte)(beaten ? ChallengeState.CompletedBeaten : ChallengeState.CompletedFailed);
        ch.ResultTimeMs = run.FinishTimeMs;
        _db.UpdateChallengeState(ch.Id, ch.State, ch.ResultTimeMs);

        var result = new ChallengeResultMsg
        {
            ChallengeId = ch.Id,
            Beaten = beaten,
            YourTimeMs = run.FinishTimeMs,
            TargetTimeMs = ch.TargetTimeMs,
        };
        gameConn.Channel.Send(result);
        if (_platformByPlayer.TryGetValue(ch.ToId, out var toConn))
            toConn.Channel.Send(result);
        if (_platformByPlayer.TryGetValue(ch.FromId, out var fromConn))
        {
            fromConn.Channel.Send(result);
            fromConn.Channel.Send(new ChallengeNotify { Challenge = ToInfo(ch) });
        }
        Log($"Challenge {ch.Id}: {ch.ToName} {(beaten ? "beat" : "failed to beat")} {ch.FromName}'s {ch.TargetTimeMs} ms with {run.FinishTimeMs} ms");
    }

    // ---------- challenges ----------

    private static ChallengeInfo ToInfo(ChallengeRow c) => new()
    {
        Id = c.Id,
        FromUsername = c.FromName,
        ToUsername = c.ToName,
        ReplayId = c.ReplayId,
        TargetTimeMs = c.TargetTimeMs,
        State = (ChallengeState)c.State,
        CreatedUnixMs = c.CreatedUnixMs,
        ResultTimeMs = c.ResultTimeMs,
    };

    private void HandleChallengeCreate(ClientSession s, ChallengeCreateRequest m)
    {
        if (!RequireUnrestricted(s))
            return;

        var target = _db.GetPlayerByUsername(m.TargetUsername);
        if (target == null)
        {
            s.Channel.Send(new ChallengeCreateResponse { Ok = false, Error = "no_such_player" });
            return;
        }
        if (target.Id == s.PlayerId)
        {
            s.Channel.Send(new ChallengeCreateResponse { Ok = false, Error = "self_challenge" });
            return;
        }

        // -1 = the challenger's best speedrun replay; otherwise it must be a finished replay of theirs.
        ReplayRow? replay = m.ReplayId < 0
            ? _db.GetBestSpeedrunReplay(s.PlayerId)
            : _db.GetReplay(m.ReplayId);
        if (replay == null)
        {
            s.Channel.Send(new ChallengeCreateResponse { Ok = false, Error = "no_replay" });
            return;
        }
        if (replay.PlayerId != s.PlayerId)
        {
            s.Channel.Send(new ChallengeCreateResponse { Ok = false, Error = "not_yours" });
            return;
        }
        if (replay.TimeMs < 0)
        {
            s.Channel.Send(new ChallengeCreateResponse { Ok = false, Error = "replay_not_finished" });
            return;
        }

        long now = _clock.UnixMs;
        long id = _db.InsertChallenge(s.PlayerId, target.Id, replay.Id, replay.TimeMs, (byte)ChallengeState.Pending, now);
        var row = _db.GetChallenge(id);
        if (row == null)
        {
            s.Channel.Send(new ChallengeCreateResponse { Ok = false, Error = "challenge_gone" });
            return;
        }
        s.Channel.Send(new ChallengeCreateResponse { Ok = true, Challenge = ToInfo(row) });
        if (_platformByPlayer.TryGetValue(target.Id, out var tc))
            tc.Channel.Send(new ChallengeNotify { Challenge = ToInfo(row) });
        Log($"Challenge {id}: {s.Username} -> {target.Username} (replay {replay.Id}, target {replay.TimeMs} ms)");
    }

    private void HandleChallengeList(ClientSession s)
    {
        if (!RequirePlatform(s))
            return;
        var resp = new ChallengeListResponse();
        foreach (var row in _db.ListChallengesFor(s.PlayerId))
            resp.Challenges.Add(ToInfo(row));
        s.Channel.Send(resp);
    }

    private void HandleChallengeRespond(ClientSession s, ChallengeRespondRequest m)
    {
        if (!RequireUnrestricted(s))
            return;

        var row = _db.GetChallenge(m.ChallengeId);
        if (row == null)
        {
            s.Channel.Send(new ChallengeRespondResponse { Ok = false, Error = "challenge_gone", ChallengeId = m.ChallengeId });
            return;
        }
        if (row.ToId != s.PlayerId)
        {
            s.Channel.Send(new ChallengeRespondResponse { Ok = false, Error = "not_yours", ChallengeId = row.Id });
            return;
        }
        if ((ChallengeState)row.State != ChallengeState.Pending)
        {
            s.Channel.Send(new ChallengeRespondResponse { Ok = false, Error = "not_pending", ChallengeId = row.Id });
            return;
        }

        if (!m.Accept)
        {
            row.State = (byte)ChallengeState.Declined;
            _db.UpdateChallengeState(row.Id, row.State, -1);
            s.Channel.Send(new ChallengeRespondResponse { Ok = true, ChallengeId = row.Id });
            if (_platformByPlayer.TryGetValue(row.FromId, out var fc))
                fc.Channel.Send(new ChallengeNotify { Challenge = ToInfo(row) });
            Log($"Challenge {row.Id}: {s.Username} declined {row.FromName}'s challenge");
            return;
        }

        // Accept: spin up a speedrun session bound to the challenge, like HandleSpeedrunStart.
        if (_rooms.TryFindMember(s.PlayerId, out _, out _))
        {
            s.Channel.Send(new ChallengeRespondResponse { Ok = false, Error = "in_room", ChallengeId = row.Id });
            return;
        }
        var stale = _runs.Values.FirstOrDefault(r => r.PlayerId == s.PlayerId);
        if (stale != null)
            DropSpeedrun(stale, "replaced");

        long now = _clock.UnixMs;
        var run = new SpeedrunSession(Guid.NewGuid().ToString("N"), s.PlayerId, s.Username, now)
        {
            DeadlineMs = now + _config.LaunchTimeoutSec * 1000L,
            ChallengeId = row.Id,
        };
        _runs[run.Id] = run;
        string token = NewToken();
        _tokens[token] = new TokenInfo { Run = run };
        run.GameToken = token;
        _db.UpdateChallengeState(row.Id, (byte)ChallengeState.Accepted, -1);
        s.Channel.Send(new ChallengeRespondResponse
        {
            Ok = true,
            ChallengeId = row.Id,
            SessionId = run.Id,
            GameToken = token,
            ServerHost = _config.AdvertisedHost,
            ServerPort = AdvertisedPort,
            ReplayId = row.ReplayId,
            TargetTimeMs = row.TargetTimeMs,
        });
        Log($"Challenge {row.Id}: {s.Username} accepted, ghost-race session {run.Id} (target {row.TargetTimeMs} ms)");
    }

    // ---------- queries ----------

    private static int ClampCount(int count) => Math.Clamp(count, 1, 200);

    private void HandleLeaderboard(ClientSession s, LeaderboardRequest m)
    {
        if (!RequirePlatform(s))
            return;
        int offset = Math.Max(0, m.Offset);
        int count = ClampCount(m.Count);
        var resp = new LeaderboardResponse { Mode = m.Mode };
        if (m.Mode == GameMode.Speedrun)
        {
            var (rows, total) = _db.SpeedrunLeaderboard(offset, count);
            resp.Total = total;
            for (int i = 0; i < rows.Count; i++)
                resp.Entries.Add(ToEntry(rows[i], offset + i + 1, rows[i].BestSpeedrunMs));
        }
        else
        {
            var (rows, total) = _db.DuelLeaderboard(offset, count);
            resp.Total = total;
            for (int i = 0; i < rows.Count; i++)
                resp.Entries.Add(ToEntry(rows[i], offset + i + 1, -1));
        }
        s.Channel.Send(resp);
    }

    private static LeaderboardEntry ToEntry(PlayerRow row, int rank, long bestTimeMs) => new()
    {
        Rank = rank,
        Username = row.Username,
        DisplayName = row.DisplayName,
        Elo = row.Elo,
        Wins = row.Wins,
        Losses = row.Losses,
        BestTimeMs = bestTimeMs,
        Division = Divisions.DisplayFor(row.Elo, row.Banned),
    };

    private void HandleMatchHistory(ClientSession s, MatchHistoryRequest m)
    {
        if (!RequirePlatform(s))
            return;
        var (rows, total) = _db.GetMatchesFor(s.PlayerId, Math.Max(0, m.Offset), ClampCount(m.Count));
        var resp = new MatchHistoryResponse { Total = total };
        foreach (var row in rows)
        {
            bool isP1 = row.P1Id == s.PlayerId;
            MatchOutcome outcome = row.Outcome == "draw" ? MatchOutcome.Draw
                : row.WinnerId == s.PlayerId ? MatchOutcome.YouWin
                : row.WinnerId == null ? MatchOutcome.Aborted
                : MatchOutcome.YouLose;
            resp.Records.Add(new MatchRecord
            {
                MatchId = row.Id,
                Mode = (GameMode)row.Mode,
                StartedUnixMs = row.StartedUnixMs,
                OpponentName = isP1 ? row.P2Name : row.P1Name,
                Outcome = outcome,
                EloDelta = isP1 ? row.P1EloDelta : row.P2EloDelta,
                YourTimeMs = isP1 ? row.P1TimeMs : row.P2TimeMs,
                OppTimeMs = isP1 ? row.P2TimeMs : row.P1TimeMs,
            });
        }
        s.Channel.Send(resp);
    }

    private void HandleReplayList(ClientSession s, ReplayListRequest m)
    {
        if (!RequirePlatform(s))
            return;
        long? playerId = string.IsNullOrEmpty(m.Username)
            ? s.PlayerId
            : _db.GetPlayerByUsername(m.Username)?.Id;
        var resp = new ReplayListResponse { Username = m.Username ?? "" };
        if (playerId != null)
        {
            var (rows, total) = _db.ListReplays(playerId.Value, m.ModeFilter, Math.Max(0, m.Offset), ClampCount(m.Count));
            resp.Total = total;
            foreach (var row in rows)
            {
                resp.Replays.Add(new ReplayMeta
                {
                    Id = row.Id,
                    Username = row.Username,
                    Mode = (GameMode)row.Mode,
                    TimeMs = row.TimeMs,
                    DurationMs = row.DurationMs,
                    CreatedUnixMs = row.CreatedUnixMs,
                    ContextId = row.ContextId,
                });
            }
        }
        s.Channel.Send(resp);
    }

    private void HandleReplayDownload(ClientSession s, ReplayDownloadRequest m)
    {
        if (!RequirePlatform(s))
            return;
        var row = _db.GetReplay(m.ReplayId);
        byte[]? data = row == null ? null : _replays.TryRead(row.FilePath);
        s.Channel.Send(new ReplayDownloadResponse
        {
            ReplayId = m.ReplayId,
            Ok = data != null,
            Error = data != null ? "" : "not_found",
            Data = data ?? Array.Empty<byte>(),
        });
    }

    private void HandleOnlineList(ClientSession s)
    {
        if (!RequirePlatform(s))
            return;
        var resp = new OnlineListResponse();
        foreach (var p in _platformByPlayer.Values)
            resp.Usernames.Add(p.Username);
        s.Channel.Send(resp);
    }

    // ---------- admin (WPF host) ----------

    private void Audit(string action, string target, string detail = "")
        => _db.InsertAudit(_clock.UnixMs, action, target, detail);

    public bool SetElo(string username, int elo)
    {
        lock (_gate)
        {
            var row = _db.GetPlayerByUsername(username);
            if (row == null)
                return false;
            _db.SetElo(row.Id, Math.Max(Elo.Floor, elo));
            if (_platformByPlayer.TryGetValue(row.Id, out var pc))
            {
                var fresh = _db.GetPlayerById(row.Id);
                if (fresh != null)
                    pc.Channel.Send(new ProfileUpdate { Profile = fresh.ToProfile() });
            }
            Audit("set_elo", row.Username, $"{row.Elo} -> {Math.Max(Elo.Floor, elo)}");
            Log($"Admin: set elo of {row.Username} to {Math.Max(Elo.Floor, elo)}");
        }
        PlayersChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Admin override of a player's personal-best climb time (milliseconds).
    /// Pass <paramref name="bestMs"/> &lt; 0 to clear the PB (shows as "no PB yet").
    /// </summary>
    public bool SetBestSpeedrun(string username, long bestMs)
    {
        lock (_gate)
        {
            var row = _db.GetPlayerByUsername(username);
            if (row == null)
                return false;
            long prev = row.BestSpeedrunMs;
            long next = bestMs < 0 ? -1 : bestMs;
            _db.UpdateBestSpeedrun(row.Id, next);
            if (_platformByPlayer.TryGetValue(row.Id, out var pc))
            {
                var fresh = _db.GetPlayerById(row.Id);
                if (fresh != null)
                    pc.Channel.Send(new ProfileUpdate { Profile = fresh.ToProfile() });
            }
            Audit("set_best_speedrun", row.Username, $"{prev} -> {next}");
            Log($"Admin: set best speedrun of {row.Username} to {next} ms (was {prev})");
        }
        PlayersChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Bans with optional reason/expiry. Account may still log in (division "ccfst",
    /// bot duels only). Evicts queue/rooms/scored sessions and pushes ProfileUpdate.
    /// </summary>
    public bool Ban(string username, string reason = "", long untilUnixMs = 0)
    {
        lock (_gate)
        {
            var row = _db.GetPlayerByUsername(username);
            if (row == null)
                return false;
            _db.SetBanned(row.Id, true, reason, untilUnixMs);
            row.Banned = true;
            row.BanReason = reason ?? "";
            row.BanUntilUnixMs = untilUnixMs;
            RestrictLiveSessionLocked(row);
            string reasonText = reason ?? "";
            Audit("ban", row.Username,
                (reasonText.Length > 0 ? reasonText : "(no reason)")
                + (untilUnixMs > 0 ? $", until unix_ms {untilUnixMs}" : ", permanent")
                + " (login allowed; bots only)");
            Log($"Admin: banned {row.Username} (ccfst / bots only)"
                + (reasonText.Length > 0 ? $" ({reasonText})" : "")
                + (untilUnixMs > 0 ? $" until {DateTimeOffset.FromUnixTimeMilliseconds(untilUnixMs):u}" : ""));
        }
        PlayersChanged?.Invoke();
        return true;
    }

    public bool Unban(string username)
    {
        lock (_gate)
        {
            var row = _db.GetPlayerByUsername(username);
            if (row == null)
                return false;
            _db.SetBanned(row.Id, false);
            row.Banned = false;
            row.BanReason = "";
            row.BanUntilUnixMs = 0;
            if (_platformByPlayer.TryGetValue(row.Id, out var pc))
            {
                pc.Restricted = false;
                pc.Channel.Send(new ProfileUpdate { Profile = row.ToProfile() });
                pc.Channel.Send(new ServerNotice
                {
                    Level = NoticeLevel.Info,
                    Text = "Your account restriction has been lifted.",
                });
            }
            Audit("unban", row.Username);
            Log($"Admin: unbanned {row.Username}");
        }
        PlayersChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Marks the platform session restricted, drops queue/room/scored activity,
    /// cancels accept-phase matches, and pushes the ccfst profile.
    /// </summary>
    private void RestrictLiveSessionLocked(PlayerRow row)
    {
        if (_platformByPlayer.TryGetValue(row.Id, out var pc))
        {
            pc.Restricted = true;
            if (_queue.Remove(row.Id))
                QueueChanged?.Invoke();
            if (_rooms.TryFindMember(row.Id, out var room, out var member))
                RemoveRoomMember(room, member, "banned");
            var pending = _matches.Values.FirstOrDefault(
                m => m.State == MatchState.WaitingAccept && m.SideOf(row.Id) >= 0);
            if (pending != null)
            {
                int side = pending.SideOf(row.Id);
                CancelMatch(pending, "banned", requeueSides: new[] { 1 - side }, _clock.UnixMs);
            }
            // Drop in-progress speedrun/challenge sessions.
            foreach (var run in _runs.Values.Where(r => r.PlayerId == row.Id).ToList())
                DropSpeedrun(run, "banned");
            pc.Channel.Send(new ProfileUpdate { Profile = row.ToProfile() });
            pc.Channel.Send(new ServerNotice
            {
                Level = NoticeLevel.Warning,
                Text = "Account restricted (ccfst). Only bot duels are available."
                    + (row.BanReason.Length > 0 ? " Reason: " + row.BanReason : ""),
            });
            // Close any game connection still bound for this player (non-bot).
            foreach (var s in _sessions.Where(x => x.Kind == ConnKind.Game && x.PlayerId == row.Id).ToList())
            {
                s.Channel.Send(new ErrorMsg { Code = "banned_bots_only", Message = "Restricted account." });
                s.Channel.Close();
            }
        }
    }

    public bool Kick(string username)
    {
        IClientChannel? toClose = null;
        lock (_gate)
        {
            var pc = _platformByPlayer.Values.FirstOrDefault(
                p => string.Equals(p.Username, username, StringComparison.OrdinalIgnoreCase));
            if (pc == null)
                return false;
            pc.Channel.Send(new ErrorMsg { Code = "kicked", Message = "Kicked by admin." });
            CleanupPlatform(pc);
            toClose = pc.Channel;
            Audit("kick", username);
            Log($"Admin: kicked {username}");
        }
        toClose.Close();
        PlayersChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Closes every live session (platform and game) of the player after sending the
    /// error. Must run under the gate; channels are collected for closing outside it.
    /// </summary>
    private void KickSessionsLocked(long playerId, string code, string message, List<IClientChannel> toClose)
    {
        foreach (var s in _sessions.Where(x => x.PlayerId == playerId && x.Kind != ConnKind.Unauthenticated).ToList())
        {
            s.Channel.Send(new ErrorMsg { Code = code, Message = message });
            if (s.Kind == ConnKind.Platform)
                CleanupPlatform(s);
            toClose.Add(s.Channel);
        }
    }

    /// <summary>Kicks all live sessions of a player (admin: password reset). Returns the session count.</summary>
    public int KickAllSessions(long playerId, string code, string message)
    {
        List<IClientChannel> toClose = new();
        lock (_gate)
        {
            KickSessionsLocked(playerId, code, message, toClose);
        }
        foreach (var ch in toClose)
            ch.Close();
        if (toClose.Count > 0)
            PlayersChanged?.Invoke();
        return toClose.Count;
    }

    /// <summary>
    /// Account-deletion cascade: leaves the queue and any room, cancels active matches as
    /// aborted, drops speedrun/challenge sessions and closes every live session. The db
    /// tombstone itself is written by AdminService afterwards.
    /// </summary>
    public void PurgePlayer(long playerId, string reason)
    {
        List<IClientChannel> toClose = new();
        lock (_gate)
        {
            if (_queue.Remove(playerId))
                QueueChanged?.Invoke();
            if (_rooms.TryFindMember(playerId, out var room, out var member))
                RemoveRoomMember(room, member, reason);
            long now = _clock.UnixMs;
            foreach (var m in _matches.Values.Where(x => x.State != MatchState.Done && x.SideOf(playerId) >= 0).ToList())
                CancelMatch(m, "aborted", requeueSides: null, now);
            foreach (var r in _runs.Values.Where(r => r.PlayerId == playerId).ToList())
                DropSpeedrun(r, reason);
            KickSessionsLocked(playerId, "account_deleted", "Your account has been deleted.", toClose);
        }
        foreach (var ch in toClose)
            ch.Close();
        PlayersChanged?.Invoke();
    }

    /// <summary>Pushes the player's current db profile to their live platform session, if any.</summary>
    public void PushProfile(long playerId)
    {
        lock (_gate)
        {
            if (_platformByPlayer.TryGetValue(playerId, out var pc))
            {
                var fresh = _db.GetPlayerById(playerId);
                if (fresh != null)
                    pc.Channel.Send(new ProfileUpdate { Profile = fresh.ToProfile() });
            }
        }
    }

    private const int ChatMaxChars = 200;
    private const long ChatMinIntervalMs = 800;

    private void HandleChatSend(ClientSession s, ChatSend m)
    {
        // Live chat is in-game only (NMSL.Mod). Platform clients cannot send.
        if (s.Kind != ConnKind.Game || string.IsNullOrEmpty(s.Username))
        {
            s.Channel.Send(new ErrorMsg { Code = "unexpected", Message = "Chat is available in-game only." });
            return;
        }
        string text = SanitizeChat(m.Text);
        if (text.Length == 0)
            return;
        long now = _clock.UnixMs;
        if (s.LastChatMs > 0 && now - s.LastChatMs < ChatMinIntervalMs)
        {
            s.Channel.Send(new ErrorMsg { Code = "chat_rate", Message = "Slow down — chat rate limited." });
            return;
        }
        s.LastChatMs = now;
        FanOutChat(new ChatMessage
        {
            From = s.Username,
            Text = text,
            IsServer = false,
            UnixMs = now,
        });
        Log($"Chat {s.Username}: {text}");
    }

    private static string SanitizeChat(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "";
        // Strip control chars (keep common whitespace), collapse length.
        var sb = new System.Text.StringBuilder(raw.Length);
        foreach (char c in raw.Trim())
        {
            if (c == '\n' || c == '\r' || c == '\t')
                sb.Append(' ');
            else if (!char.IsControl(c))
                sb.Append(c);
            if (sb.Length >= ChatMaxChars)
                break;
        }
        return sb.ToString().Trim();
    }

    /// <summary>Deliver a chat line to every in-game (mod) connection.</summary>
    private int FanOutChat(ChatMessage msg)
    {
        List<ClientSession> targets;
        lock (_gate)
        {
            targets = _sessions.Where(x => x.Kind == ConnKind.Game).ToList();
        }
        foreach (var t in targets)
            t.Channel.Send(msg);
        return targets.Count;
    }

    /// <summary>
    /// Admin/system broadcast: ServerNotice banners on platform clients plus an
    /// in-game chat line (IsServer / From=SERVER) to every connected mod.
    /// </summary>
    public int Broadcast(string text, NoticeLevel level)
    {
        string clean = SanitizeChat(text);
        if (clean.Length == 0)
            return 0;
        List<ClientSession> platforms;
        lock (_gate)
        {
            platforms = _sessions.Where(x => x.Kind == ConnKind.Platform).ToList();
        }
        var notice = new ServerNotice { Level = level, Text = clean };
        foreach (var t in platforms)
            t.Channel.Send(notice);
        int chatN = FanOutChat(new ChatMessage
        {
            From = "SERVER",
            Text = clean,
            IsServer = true,
            UnixMs = _clock.UnixMs,
        });
        Audit("broadcast", "*", $"[{level}] {clean}");
        Log($"Admin broadcast [{level}] notice={platforms.Count} in-game chat={chatN}: {clean}");
        return platforms.Count;
    }

    // ---------- admin: live settings + rooms ----------

    /// <summary>
    /// Applies new default rules live. The old DefaultRules instance is left untouched —
    /// in-flight matches hold a reference to it and keep their original rules.
    /// </summary>
    public void ApplyDefaults(MatchRules rules, bool anticheatStrict, int reconnectGraceSec)
    {
        lock (_gate)
        {
            _config.DefaultRules = rules;
            _config.AnticheatStrict = anticheatStrict;
            _config.ReconnectGraceSec = Math.Max(0, reconnectGraceSec);
            Audit("settings", "defaults",
                $"timeLimit={rules.TimeLimitSec}s countdown={rules.CountdownSec}s posRate={rules.PosRateHz}Hz "
                + $"anticheatStrict={anticheatStrict} reconnectGrace={_config.ReconnectGraceSec}s");
            Log($"Admin: defaults applied (timeLimit {rules.TimeLimitSec}s, countdown {rules.CountdownSec}s, "
                + $"posRate {rules.PosRateHz} Hz, anticheatStrict {anticheatStrict}, reconnectGrace {_config.ReconnectGraceSec}s)");
        }
    }

    /// <summary>Adds a free-roam room live; it is joinable immediately. Returns its id.</summary>
    public int AddRoom(RoomConfig cfg)
    {
        int id;
        lock (_gate)
        {
            var room = _rooms.Add(cfg);
            if (!_config.Rooms.Contains(cfg))
                _config.Rooms.Add(cfg);
            id = room.Id;
            Audit("room_add", room.Name, $"id={room.Id} max={room.MaxPlayers} rate={room.PosRateHz}Hz collision={room.CollisionEnabled}");
            Log($"Admin: room {room.Id} \"{room.Name}\" added ({room.MaxPlayers} players, {room.PosRateHz} Hz, collision {(room.CollisionEnabled ? "on" : "off")})");
        }
        RoomsChanged?.Invoke();
        return id;
    }

    /// <summary>The live config of a room (admin edit prefill), or null when the id is gone.</summary>
    public RoomConfig? GetRoomConfig(int id)
    {
        lock (_gate)
        {
            return _rooms.Get(id)?.Config;
        }
    }

    /// <summary>Removes a room live; current members are kicked out with a ServerNotice.</summary>
    public bool RemoveRoom(int id)
    {
        lock (_gate)
        {
            var room = _rooms.Get(id);
            if (room == null)
                return false;
            EvictRoomMembersLocked(room, $"Room \"{room.Name}\" was closed by an admin.");
            _rooms.Remove(id);
            _config.Rooms.Remove(room.Config);
            Audit("room_remove", room.Name, $"id={id}");
            Log($"Admin: room {id} \"{room.Name}\" removed");
        }
        RoomsChanged?.Invoke();
        return true;
    }

    /// <summary>
    /// Edits a room live by replacing it under the same id (slot count/rate/collision are
    /// per-stay immutable, so current members are kicked out with a ServerNotice and rejoin).
    /// </summary>
    public bool EditRoom(int id, RoomConfig cfg)
    {
        lock (_gate)
        {
            var room = _rooms.Get(id);
            if (room == null)
                return false;
            EvictRoomMembersLocked(room, $"Room \"{room.Name}\" was reconfigured by an admin — rejoin from the room list.");
            _rooms.Replace(id, cfg);
            int index = _config.Rooms.IndexOf(room.Config);
            if (index >= 0)
                _config.Rooms[index] = cfg;
            else
                _config.Rooms.Add(cfg);
            Audit("room_edit", cfg.Name, $"id={id} max={cfg.MaxPlayers} rate={cfg.PosRateHz}Hz collision={cfg.CollisionEnabled}");
            Log($"Admin: room {id} reconfigured to \"{cfg.Name}\" ({cfg.MaxPlayers} players, {cfg.PosRateHz} Hz, collision {(cfg.CollisionEnabled ? "on" : "off")})");
        }
        RoomsChanged?.Invoke();
        return true;
    }

    private void EvictRoomMembersLocked(Room room, string noticeText)
    {
        foreach (var member in room.Members.ToList())
        {
            member.PlatformConn?.Channel.Send(new ServerNotice { Level = NoticeLevel.Warning, Text = noticeText });
            RemoveRoomMember(room, member, "room closed by admin");
        }
    }
}
