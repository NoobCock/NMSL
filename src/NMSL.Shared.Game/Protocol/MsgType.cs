namespace NMSL.Shared.Protocol
{
    public enum MsgType : byte
    {
        // common
        Ping = 1,
        Pong = 2,
        Error = 3,
        /// <summary>v2: server → any authenticated connection (admin broadcast, system notices).</summary>
        ServerNotice = 5,
        /// <summary>v10: client → server chat line (platform or game).</summary>
        ChatSend = 6,
        /// <summary>v10: server → all authenticated clients (player chat or server broadcast).</summary>
        ChatMessage = 7,

        // platform client: auth
        RegisterRequest = 10,
        LoginRequest = 11,
        LoginResult = 12,
        LogoutRequest = 14,
        ProfileUpdate = 15,
        /// <summary>v12: client → server set procedural avatar seed/style.</summary>
        SetAvatarRequest = 16,
        /// <summary>v12: server → client ack (includes refreshed profile).</summary>
        SetAvatarResponse = 17,
        /// <summary>v13: client → server temporary custom avatar image upload (PNG bytes).</summary>
        UploadAvatarRequest = 18,
        /// <summary>v13: server → client upload result + profile.</summary>
        UploadAvatarResponse = 19,
        /// <summary>v13: client → server request a player's custom avatar image.</summary>
        GetAvatarRequest = 44,
        /// <summary>v13: server → client avatar image bytes (or error).</summary>
        GetAvatarResponse = 45,

        // platform client: queue / match lifecycle
        QueueJoinRequest = 20,
        QueueLeaveRequest = 21,
        QueueStatus = 22,
        MatchFound = 23,
        MatchAccept = 24,
        MatchDecline = 25,
        MatchLaunch = 26,
        MatchCancelled = 27,
        MatchResult = 28,

        // platform client: data queries
        LeaderboardRequest = 30,
        LeaderboardResponse = 31,
        MatchHistoryRequest = 32,
        MatchHistoryResponse = 33,
        ReplayListRequest = 34,
        ReplayListResponse = 35,
        ReplayDownloadRequest = 36,
        ReplayDownloadResponse = 37,
        SpeedrunStartRequest = 38,
        SpeedrunStartResponse = 39,
        OnlineListRequest = 40,
        OnlineListResponse = 41,
        /// <summary>v3: request a duel against a library bot; the normal MatchFound/MatchLaunch flow follows.</summary>
        BotDuelRequest = 42,
        BotDuelResponse = 43,

        // game mod
        GameHello = 60,
        GameHelloAck = 61,
        GameReady = 62,
        CountdownStart = 63,
        Go = 64,
        PosUpdate = 65,
        OpponentPos = 66,
        ProgressUpdate = 67,
        OpponentProgress = 68,
        RunFinished = 69,
        OpponentFinished = 70,
        MatchEnd = 71,
        /// <summary>v8: server → finisher: keep playing spectate until peer finishes / timeout.</summary>
        RunFinishedAck = 75,
        RunAborted = 72,
        ReplayUpload = 73,
        ReplayUploadAck = 74,
        SpeedrunResultAck = 76,
        /// <summary>v9: server → duel game clients: who is connected/ready before countdown.</summary>
        MatchLoadStatus = 77,
        /// <summary>v14: game → server: Ctrl+R soft-reset — restart the attempt clock (not the session cap).</summary>
        RunAttemptReset = 78,

        // rooms / free roam (v5)
        RoomListRequest = 90,
        RoomListResponse = 91,
        RoomJoinRequest = 92,
        RoomJoinResponse = 93,
        RoomLeaveRequest = 94,
        RoomRoster = 95,
        RoomPeerPos = 96,
        RoomPeerLeft = 97,

        // challenges (v2)
        ChallengeCreateRequest = 80,
        ChallengeCreateResponse = 81,
        ChallengeListRequest = 82,
        ChallengeListResponse = 83,
        ChallengeRespondRequest = 84,
        ChallengeRespondResponse = 85,
        ChallengeNotify = 86,
        ChallengeResult = 87,

        // updates (v7) — platform client only; game codec rejects these
        UpdateCheckRequest = 100,
        UpdateCheckResponse = 101,
        UpdateDownloadRequest = 102,
        UpdateDownloadBegin = 103,
        UpdateChunk = 104,
        UpdateChunkRequest = 105,
        UpdateDownloadEnd = 106,
    }

    /// <summary>Which installable component an update package targets.</summary>
    public enum UpdateComponent : byte
    {
        Client = 1,
        Mod = 2,
    }
}
