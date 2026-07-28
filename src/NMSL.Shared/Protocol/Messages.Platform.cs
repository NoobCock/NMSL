using System;
using System.Collections.Generic;
using System.IO;
using NMSL.Shared.Dto;

namespace NMSL.Shared.Protocol
{
    // ---------- auth ----------

    public class RegisterRequest : IMessage
    {
        public string Username = "";
        public string DisplayName = "";
        /// <summary>Lowercase hex SHA-256 of the password; server re-hashes with PBKDF2+salt.</summary>
        public string PasswordHash = "";
        public MsgType Type { get { return MsgType.RegisterRequest; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(Username); w.WriteStr(DisplayName); w.WriteStr(PasswordHash); }
        public void ReadBody(BinaryReader r) { Username = r.ReadString(); DisplayName = r.ReadString(); PasswordHash = r.ReadString(); }
    }

    public class LoginRequest : IMessage
    {
        public string Username = "";
        public string PasswordHash = "";
        public int ClientProtocolVersion = ProtocolInfo.Version;
        public MsgType Type { get { return MsgType.LoginRequest; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(Username); w.WriteStr(PasswordHash); w.Write(ClientProtocolVersion); }
        public void ReadBody(BinaryReader r) { Username = r.ReadString(); PasswordHash = r.ReadString(); ClientProtocolVersion = r.ReadInt32(); }
    }

    /// <summary>Response to both RegisterRequest and LoginRequest.</summary>
    public class LoginResult : IMessage
    {
        public bool Ok;
        public string Error = "";
        public PlayerProfile Profile; // null when !Ok
        public MsgType Type { get { return MsgType.LoginResult; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write(Profile != null);
            if (Profile != null) Profile.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            if (r.ReadBoolean()) Profile = PlayerProfile.Read(r);
        }
    }

    public class LogoutRequest : IMessage
    {
        public MsgType Type { get { return MsgType.LogoutRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    /// <summary>Server push after anything that changes the profile (match result, PB, ...).</summary>
    public class ProfileUpdate : IMessage
    {
        public PlayerProfile Profile = new PlayerProfile();
        public MsgType Type { get { return MsgType.ProfileUpdate; } }
        public void WriteBody(BinaryWriter w) { Profile.Write(w); }
        public void ReadBody(BinaryReader r) { Profile = PlayerProfile.Read(r); }
    }

    /// <summary>v12: client requests a new procedural avatar.</summary>
    public class SetAvatarRequest : IMessage
    {
        public int Seed;
        public byte Style;
        public MsgType Type { get { return MsgType.SetAvatarRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write(Seed); w.Write(Style); }
        public void ReadBody(BinaryReader r) { Seed = r.ReadInt32(); Style = r.ReadByte(); }
    }

    public class SetAvatarResponse : IMessage
    {
        public bool Ok;
        public string Error = "";
        public PlayerProfile Profile = new PlayerProfile();
        public MsgType Type { get { return MsgType.SetAvatarResponse; } }
        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write(Profile != null);
            if (Profile != null) Profile.Write(w);
        }
        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            if (r.ReadBoolean()) Profile = PlayerProfile.Read(r);
        }
    }

    /// <summary>v13 temporary custom avatar upload (pre-full cosmetics system).</summary>
    public class UploadAvatarRequest : IMessage
    {
        /// <summary>PNG bytes, max ~256 KiB after client resize.</summary>
        public byte[] PngData = Array.Empty<byte>();
        public MsgType Type { get { return MsgType.UploadAvatarRequest; } }
        public void WriteBody(BinaryWriter w) { w.WriteBytes(PngData); }
        public void ReadBody(BinaryReader r) { PngData = r.ReadByteArray(); }
    }

    public class UploadAvatarResponse : IMessage
    {
        public bool Ok;
        public string Error = "";
        public PlayerProfile Profile = new PlayerProfile();
        public MsgType Type { get { return MsgType.UploadAvatarResponse; } }
        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write(Profile != null);
            if (Profile != null) Profile.Write(w);
        }
        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            if (r.ReadBoolean()) Profile = PlayerProfile.Read(r);
        }
    }

    public class GetAvatarRequest : IMessage
    {
        public long PlayerId;
        public MsgType Type { get { return MsgType.GetAvatarRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write(PlayerId); }
        public void ReadBody(BinaryReader r) { PlayerId = r.ReadInt64(); }
    }

    public class GetAvatarResponse : IMessage
    {
        public bool Ok;
        public string Error = "";
        public long PlayerId;
        public int ImageRevision;
        public byte[] PngData = Array.Empty<byte>();
        public MsgType Type { get { return MsgType.GetAvatarResponse; } }
        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write(PlayerId);
            w.Write(ImageRevision);
            w.WriteBytes(PngData);
        }
        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            PlayerId = r.ReadInt64();
            ImageRevision = r.ReadInt32();
            PngData = r.ReadByteArray();
        }
    }

    // ---------- queue / match lifecycle ----------

    public class QueueJoinRequest : IMessage
    {
        public GameMode Mode = GameMode.Duel;
        public MsgType Type { get { return MsgType.QueueJoinRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write((byte)Mode); }
        public void ReadBody(BinaryReader r) { Mode = (GameMode)r.ReadByte(); }
    }

    public class QueueLeaveRequest : IMessage
    {
        public MsgType Type { get { return MsgType.QueueLeaveRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    public class QueueStatus : IMessage
    {
        public bool InQueue;
        public int Position;
        public int QueueSize;
        public long QueuedAtUnixMs;
        public MsgType Type { get { return MsgType.QueueStatus; } }
        public void WriteBody(BinaryWriter w) { w.Write(InQueue); w.Write(Position); w.Write(QueueSize); w.Write(QueuedAtUnixMs); }
        public void ReadBody(BinaryReader r) { InQueue = r.ReadBoolean(); Position = r.ReadInt32(); QueueSize = r.ReadInt32(); QueuedAtUnixMs = r.ReadInt64(); }
    }

    public class MatchFound : IMessage
    {
        public string MatchId = "";
        public PlayerProfile Opponent = new PlayerProfile();
        public int AcceptTimeoutSec = 30;
        /// <summary>v2: absolute server-clock deadline so client countdowns ignore network latency.</summary>
        public long AcceptDeadlineUnixMs;
        public MsgType Type { get { return MsgType.MatchFound; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(MatchId); Opponent.Write(w); w.Write(AcceptTimeoutSec); w.Write(AcceptDeadlineUnixMs); }
        public void ReadBody(BinaryReader r) { MatchId = r.ReadString(); Opponent = PlayerProfile.Read(r); AcceptTimeoutSec = r.ReadInt32(); AcceptDeadlineUnixMs = r.ReadInt64(); }
    }

    public class MatchAccept : IMessage
    {
        public string MatchId = "";
        public MsgType Type { get { return MsgType.MatchAccept; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(MatchId); }
        public void ReadBody(BinaryReader r) { MatchId = r.ReadString(); }
    }

    public class MatchDecline : IMessage
    {
        public string MatchId = "";
        public MsgType Type { get { return MsgType.MatchDecline; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(MatchId); }
        public void ReadBody(BinaryReader r) { MatchId = r.ReadString(); }
    }

    /// <summary>Both players accepted: write the session file, launch the game.</summary>
    public class MatchLaunch : IMessage
    {
        public string MatchId = "";
        public string ServerHost = "";
        public int ServerPort = ProtocolInfo.DefaultServerPort;
        public string GameToken = "";
        public string OpponentName = "";
        public int OpponentElo;
        public GameMode Mode = GameMode.Duel;
        public MatchRules Rules = new MatchRules();
        public MsgType Type { get { return MsgType.MatchLaunch; } }

        public void WriteBody(BinaryWriter w)
        {
            w.WriteStr(MatchId); w.WriteStr(ServerHost); w.Write(ServerPort); w.WriteStr(GameToken);
            w.WriteStr(OpponentName); w.Write(OpponentElo); w.Write((byte)Mode); Rules.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            MatchId = r.ReadString(); ServerHost = r.ReadString(); ServerPort = r.ReadInt32(); GameToken = r.ReadString();
            OpponentName = r.ReadString(); OpponentElo = r.ReadInt32(); Mode = (GameMode)r.ReadByte(); Rules = MatchRules.Read(r);
        }
    }

    public class MatchCancelled : IMessage
    {
        public string MatchId = "";
        public string Reason = "";
        public MsgType Type { get { return MsgType.MatchCancelled; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(MatchId); w.WriteStr(Reason); }
        public void ReadBody(BinaryReader r) { MatchId = r.ReadString(); Reason = r.ReadString(); }
    }

    /// <summary>Personalized result pushed to each platform client after a duel.</summary>
    public class MatchResultMsg : IMessage
    {
        public string MatchId = "";
        public MatchOutcome Outcome = MatchOutcome.None;
        public string WinnerName = "";
        public int EloDelta;
        public int NewElo;
        public long YourTimeMs = -1;
        public long OppTimeMs = -1;
        public float YourMaxAltitude;
        public float OppMaxAltitude;
        public MsgType Type { get { return MsgType.MatchResult; } }

        public void WriteBody(BinaryWriter w)
        {
            w.WriteStr(MatchId); w.Write((byte)Outcome); w.WriteStr(WinnerName); w.Write(EloDelta); w.Write(NewElo);
            w.Write(YourTimeMs); w.Write(OppTimeMs); w.Write(YourMaxAltitude); w.Write(OppMaxAltitude);
        }

        public void ReadBody(BinaryReader r)
        {
            MatchId = r.ReadString(); Outcome = (MatchOutcome)r.ReadByte(); WinnerName = r.ReadString();
            EloDelta = r.ReadInt32(); NewElo = r.ReadInt32();
            YourTimeMs = r.ReadInt64(); OppTimeMs = r.ReadInt64(); YourMaxAltitude = r.ReadSingle(); OppMaxAltitude = r.ReadSingle();
        }
    }

    // ---------- data queries ----------

    public class LeaderboardRequest : IMessage
    {
        public GameMode Mode = GameMode.Duel;
        public int Offset;
        public int Count = 50;
        public MsgType Type { get { return MsgType.LeaderboardRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write((byte)Mode); w.Write(Offset); w.Write(Count); }
        public void ReadBody(BinaryReader r) { Mode = (GameMode)r.ReadByte(); Offset = r.ReadInt32(); Count = r.ReadInt32(); }
    }

    public class LeaderboardResponse : IMessage
    {
        public GameMode Mode = GameMode.Duel;
        public int Total;
        public List<LeaderboardEntry> Entries = new List<LeaderboardEntry>();
        public MsgType Type { get { return MsgType.LeaderboardResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write((byte)Mode); w.Write(Total); w.Write(Entries.Count);
            foreach (var e in Entries) e.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            Mode = (GameMode)r.ReadByte(); Total = r.ReadInt32();
            int n = r.ReadCount();
            Entries = new List<LeaderboardEntry>(n);
            for (int i = 0; i < n; i++) Entries.Add(LeaderboardEntry.Read(r));
        }
    }

    public class MatchHistoryRequest : IMessage
    {
        public int Offset;
        public int Count = 50;
        public MsgType Type { get { return MsgType.MatchHistoryRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write(Offset); w.Write(Count); }
        public void ReadBody(BinaryReader r) { Offset = r.ReadInt32(); Count = r.ReadInt32(); }
    }

    public class MatchHistoryResponse : IMessage
    {
        public int Total;
        public List<MatchRecord> Records = new List<MatchRecord>();
        public MsgType Type { get { return MsgType.MatchHistoryResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Total); w.Write(Records.Count);
            foreach (var m in Records) m.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            Total = r.ReadInt32();
            int n = r.ReadCount();
            Records = new List<MatchRecord>(n);
            for (int i = 0; i < n; i++) Records.Add(MatchRecord.Read(r));
        }
    }

    public class ReplayListRequest : IMessage
    {
        /// <summary>Empty = the requesting player's own replays.</summary>
        public string Username = "";
        /// <summary>255 = all modes.</summary>
        public byte ModeFilter = 255;
        public int Offset;
        public int Count = 50;
        public MsgType Type { get { return MsgType.ReplayListRequest; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(Username); w.Write(ModeFilter); w.Write(Offset); w.Write(Count); }
        public void ReadBody(BinaryReader r) { Username = r.ReadString(); ModeFilter = r.ReadByte(); Offset = r.ReadInt32(); Count = r.ReadInt32(); }
    }

    public class ReplayListResponse : IMessage
    {
        public int Total;
        public List<ReplayMeta> Replays = new List<ReplayMeta>();
        /// <summary>
        /// Echo of <see cref="ReplayListRequest.Username"/> (empty = own list) so
        /// clients can correlate responses when the list is empty.
        /// </summary>
        public string Username = "";
        public MsgType Type { get { return MsgType.ReplayListResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Total); w.Write(Replays.Count);
            foreach (var m in Replays) m.Write(w);
            w.WriteStr(Username);
        }

        public void ReadBody(BinaryReader r)
        {
            Total = r.ReadInt32();
            int n = r.ReadCount();
            Replays = new List<ReplayMeta>(n);
            for (int i = 0; i < n; i++) Replays.Add(ReplayMeta.Read(r));
            // Trailing echo is additive (v14+); older servers omit it.
            if (r.BaseStream.Position < r.BaseStream.Length)
                Username = r.ReadString();
            else
                Username = "";
        }
    }

    public class ReplayDownloadRequest : IMessage
    {
        public long ReplayId;
        public MsgType Type { get { return MsgType.ReplayDownloadRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write(ReplayId); }
        public void ReadBody(BinaryReader r) { ReplayId = r.ReadInt64(); }
    }

    public class ReplayDownloadResponse : IMessage
    {
        public long ReplayId;
        public bool Ok;
        public string Error = "";
        /// <summary>Gzipped replay file bytes (NMSL replay format).</summary>
        public byte[] Data = new byte[0];
        public MsgType Type { get { return MsgType.ReplayDownloadResponse; } }
        public void WriteBody(BinaryWriter w) { w.Write(ReplayId); w.Write(Ok); w.WriteStr(Error); w.WriteBytes(Data); }
        public void ReadBody(BinaryReader r) { ReplayId = r.ReadInt64(); Ok = r.ReadBoolean(); Error = r.ReadString(); Data = r.ReadByteArray(); }
    }

    public class SpeedrunStartRequest : IMessage
    {
        public MsgType Type { get { return MsgType.SpeedrunStartRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    public class SpeedrunStartResponse : IMessage
    {
        public bool Ok;
        public string Error = "";
        public string SessionId = "";
        public string GameToken = "";
        public string ServerHost = "";
        public int ServerPort = ProtocolInfo.DefaultServerPort;
        public MsgType Type { get { return MsgType.SpeedrunStartResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok); w.WriteStr(Error); w.WriteStr(SessionId); w.WriteStr(GameToken); w.WriteStr(ServerHost); w.Write(ServerPort);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean(); Error = r.ReadString(); SessionId = r.ReadString(); GameToken = r.ReadString();
            ServerHost = r.ReadString(); ServerPort = r.ReadInt32();
        }
    }

    /// <summary>v3: duel a library bot of the chosen difficulty. On Ok the normal
    /// MatchFound → accept → MatchLaunch flow follows (the bot auto-accepts).
    /// Bot duels are unrated (EloDelta 0).</summary>
    public class BotDuelRequest : IMessage
    {
        public BotDifficulty Difficulty = BotDifficulty.Casual;
        public MsgType Type { get { return MsgType.BotDuelRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write((byte)Difficulty); }
        public void ReadBody(BinaryReader r) { Difficulty = (BotDifficulty)r.ReadByte(); }
    }

    public class BotDuelResponse : IMessage
    {
        public bool Ok;
        /// <summary>"no_bots" when the library has no enabled replay in that tier.</summary>
        public string Error = "";
        public MsgType Type { get { return MsgType.BotDuelResponse; } }
        public void WriteBody(BinaryWriter w) { w.Write(Ok); w.WriteStr(Error); }
        public void ReadBody(BinaryReader r) { Ok = r.ReadBoolean(); Error = r.ReadString(); }
    }

    public class OnlineListRequest : IMessage
    {
        public MsgType Type { get { return MsgType.OnlineListRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    public class OnlineListResponse : IMessage
    {
        public List<string> Usernames = new List<string>();
        public MsgType Type { get { return MsgType.OnlineListResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Usernames.Count);
            foreach (var u in Usernames) w.WriteStr(u);
        }

        public void ReadBody(BinaryReader r)
        {
            int n = r.ReadCount();
            Usernames = new List<string>(n);
            for (int i = 0; i < n; i++) Usernames.Add(r.ReadString());
        }
    }
}
