using System.IO;
using NMSL.Shared.Dto;

// ChallengeResult is delivered on the game connection after a ghost-race.
// Other challenge messages stay in NMSL.Shared (platform only).

namespace NMSL.Shared.Protocol
{
    public class ChallengeResultMsg : IMessage
    {
        public long ChallengeId;
        public bool Beaten;
        public long YourTimeMs = -1;
        public long TargetTimeMs = -1;
        public MsgType Type { get { return MsgType.ChallengeResult; } }
        public void WriteBody(System.IO.BinaryWriter w) { w.Write(ChallengeId); w.Write(Beaten); w.Write(YourTimeMs); w.Write(TargetTimeMs); }
        public void ReadBody(System.IO.BinaryReader r) { ChallengeId = r.ReadInt64(); Beaten = r.ReadBoolean(); YourTimeMs = r.ReadInt64(); TargetTimeMs = r.ReadInt64(); }
    }

    /// <summary>First message from the in-game mod, authenticating with a one-time token.</summary>
    public class GameHello : IMessage
    {
        public string GameToken = "";
        public string ModVersion = "";
        public MsgType Type { get { return MsgType.GameHello; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(GameToken); w.WriteStr(ModVersion); }
        public void ReadBody(BinaryReader r) { GameToken = r.ReadString(); ModVersion = r.ReadString(); }
    }

    public class GameHelloAck : IMessage
    {
        public bool Ok;
        public string Error = "";
        public GameMode Mode = GameMode.Duel;
        public string ContextId = "";
        public string YourName = "";
        public string OpponentName = "";
        public MatchRules Rules = new MatchRules();
        /// <summary>v11: local player ladder snapshot for the hold-Tab roster.</summary>
        public int YourElo;
        public string YourDivision = "";
        /// <summary>v11: opponent ladder snapshot (duel); 0 / empty when solo or free-roam.</summary>
        public int OpponentElo;
        public string OpponentDivision = "";
        public MsgType Type { get { return MsgType.GameHelloAck; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok); w.WriteStr(Error); w.Write((byte)Mode); w.WriteStr(ContextId);
            w.WriteStr(YourName); w.WriteStr(OpponentName); Rules.Write(w);
            w.Write(YourElo); w.WriteStr(YourDivision);
            w.Write(OpponentElo); w.WriteStr(OpponentDivision);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean(); Error = r.ReadString(); Mode = (GameMode)r.ReadByte(); ContextId = r.ReadString();
            YourName = r.ReadString(); OpponentName = r.ReadString(); Rules = MatchRules.Read(r);
            YourElo = r.ReadInt32(); YourDivision = r.ReadString();
            OpponentElo = r.ReadInt32(); OpponentDivision = r.ReadString();
        }
    }

    /// <summary>Mod signals: scene loaded, player located, ready to start.</summary>
    public class GameReadyMsg : IMessage
    {
        public MsgType Type { get { return MsgType.GameReady; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    /// <summary>
    /// v9: server → each duel game client while waiting for both sides to load.
    /// Countdown only begins once both <see cref="YouReady"/> and
    /// <see cref="OpponentReady"/> are true (server-side gate).
    /// </summary>
    public class MatchLoadStatus : IMessage
    {
        public bool OpponentConnected;
        public bool YouReady;
        public bool OpponentReady;
        /// <summary>Seconds left on the ready timeout (0 if unknown).</summary>
        public int ReadyTimeoutSecRemaining;
        public MsgType Type { get { return MsgType.MatchLoadStatus; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(OpponentConnected);
            w.Write(YouReady);
            w.Write(OpponentReady);
            w.Write(ReadyTimeoutSecRemaining);
        }

        public void ReadBody(BinaryReader r)
        {
            OpponentConnected = r.ReadBoolean();
            YouReady = r.ReadBoolean();
            OpponentReady = r.ReadBoolean();
            ReadyTimeoutSecRemaining = r.ReadInt32();
        }
    }

    public class CountdownStart : IMessage
    {
        public int Seconds = 5;
        public MsgType Type { get { return MsgType.CountdownStart; } }
        public void WriteBody(BinaryWriter w) { w.Write(Seconds); }
        public void ReadBody(BinaryReader r) { Seconds = r.ReadInt32(); }
    }

    public class GoMsg : IMessage
    {
        public long ServerUnixMs;
        public MsgType Type { get { return MsgType.Go; } }
        public void WriteBody(BinaryWriter w) { w.Write(ServerUnixMs); }
        public void ReadBody(BinaryReader r) { ServerUnixMs = r.ReadInt64(); }
    }

    /// <summary>
    /// v14: client soft-reset (Ctrl+R). Server restarts the attempt clock used for
    /// authoritative finish times so PB/finish measure this attempt, not wall time
    /// since the original GO. Session time limit is unchanged.
    /// </summary>
    public class RunAttemptReset : IMessage
    {
        public MsgType Type { get { return MsgType.RunAttemptReset; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    /// <summary>~20 Hz position stream, mod → server; relayed to the opponent as OpponentPos.</summary>
    public class PosUpdate : IMessage
    {
        /// <summary>Seconds since Go.</summary>
        public float T;
        public float PotX, PotY, PotRotDeg, HammerX, HammerY;
        public MsgType Type { get { return MsgType.PosUpdate; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(T); w.Write(PotX); w.Write(PotY); w.Write(PotRotDeg); w.Write(HammerX); w.Write(HammerY);
        }

        public void ReadBody(BinaryReader r)
        {
            T = r.ReadSingle(); PotX = r.ReadSingle(); PotY = r.ReadSingle();
            PotRotDeg = r.ReadSingle(); HammerX = r.ReadSingle(); HammerY = r.ReadSingle();
        }
    }

    public class OpponentPos : IMessage
    {
        public float T;
        public float PotX, PotY, PotRotDeg, HammerX, HammerY;
        public MsgType Type { get { return MsgType.OpponentPos; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(T); w.Write(PotX); w.Write(PotY); w.Write(PotRotDeg); w.Write(HammerX); w.Write(HammerY);
        }

        public void ReadBody(BinaryReader r)
        {
            T = r.ReadSingle(); PotX = r.ReadSingle(); PotY = r.ReadSingle();
            PotRotDeg = r.ReadSingle(); HammerX = r.ReadSingle(); HammerY = r.ReadSingle();
        }

        public static OpponentPos From(PosUpdate p)
        {
            return new OpponentPos { T = p.T, PotX = p.PotX, PotY = p.PotY, PotRotDeg = p.PotRotDeg, HammerX = p.HammerX, HammerY = p.HammerY };
        }
    }

    /// <summary>~1 Hz progress stream, mod → server; relayed as OpponentProgress and used for timeout adjudication.</summary>
    public class ProgressUpdate : IMessage
    {
        public float MaxAltitude;
        public byte ZoneIndex;
        public MsgType Type { get { return MsgType.ProgressUpdate; } }
        public void WriteBody(BinaryWriter w) { w.Write(MaxAltitude); w.Write(ZoneIndex); }
        public void ReadBody(BinaryReader r) { MaxAltitude = r.ReadSingle(); ZoneIndex = r.ReadByte(); }
    }

    public class OpponentProgress : IMessage
    {
        public float MaxAltitude;
        public byte ZoneIndex;
        public MsgType Type { get { return MsgType.OpponentProgress; } }
        public void WriteBody(BinaryWriter w) { w.Write(MaxAltitude); w.Write(ZoneIndex); }
        public void ReadBody(BinaryReader r) { MaxAltitude = r.ReadSingle(); ZoneIndex = r.ReadByte(); }

        public static OpponentProgress From(ProgressUpdate p)
        {
            return new OpponentProgress { MaxAltitude = p.MaxAltitude, ZoneIndex = p.ZoneIndex };
        }
    }

    public class RunFinished : IMessage
    {
        public long TimeMs;
        public float FinalAltitude;
        public MsgType Type { get { return MsgType.RunFinished; } }
        public void WriteBody(BinaryWriter w) { w.Write(TimeMs); w.Write(FinalAltitude); }
        public void ReadBody(BinaryReader r) { TimeMs = r.ReadInt64(); FinalAltitude = r.ReadSingle(); }
    }

    public class OpponentFinished : IMessage
    {
        public long TimeMs;
        public MsgType Type { get { return MsgType.OpponentFinished; } }
        public void WriteBody(BinaryWriter w) { w.Write(TimeMs); }
        public void ReadBody(BinaryReader r) { TimeMs = r.ReadInt64(); }
    }

    /// <summary>
    /// v8: server → local finisher after RunFinished. When SpectateRemaining is true,
    /// suppress vanilla credits and follow the opponent until MatchEnd.
    /// </summary>
    public class RunFinishedAck : IMessage
    {
        public bool SpectateRemaining;
        public long YourTimeMs = -1;
        public MsgType Type { get { return MsgType.RunFinishedAck; } }
        public void WriteBody(BinaryWriter w) { w.Write(SpectateRemaining); w.Write(YourTimeMs); }
        public void ReadBody(BinaryReader r) { SpectateRemaining = r.ReadBoolean(); YourTimeMs = r.ReadInt64(); }
    }

    /// <summary>Server → mod: the match is over (win, loss, forfeit, timeout).</summary>
    public class MatchEnd : IMessage
    {
        public MatchOutcome Outcome = MatchOutcome.None;
        public string WinnerName = "";
        public long YourTimeMs = -1;
        public long OppTimeMs = -1;
        public string Message = "";
        /// <summary>v2: rating change for the in-game HUD.</summary>
        public int EloDelta;
        public int NewElo;
        public MsgType Type { get { return MsgType.MatchEnd; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write((byte)Outcome); w.WriteStr(WinnerName); w.Write(YourTimeMs); w.Write(OppTimeMs); w.WriteStr(Message);
            w.Write(EloDelta); w.Write(NewElo);
        }

        public void ReadBody(BinaryReader r)
        {
            Outcome = (MatchOutcome)r.ReadByte(); WinnerName = r.ReadString();
            YourTimeMs = r.ReadInt64(); OppTimeMs = r.ReadInt64(); Message = r.ReadString();
            EloDelta = r.ReadInt32(); NewElo = r.ReadInt32();
        }
    }

    public class RunAborted : IMessage
    {
        public string Reason = "";
        public MsgType Type { get { return MsgType.RunAborted; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(Reason); }
        public void ReadBody(BinaryReader r) { Reason = r.ReadString(); }
    }

    /// <summary>Mod → server after a run: the full gzipped replay file.</summary>
    public class ReplayUpload : IMessage
    {
        /// <summary>Match id or speedrun session id.</summary>
        public string ContextId = "";
        public GameMode Mode = GameMode.Speedrun;
        public long DurationMs;
        /// <summary>Finish time; -1 for unfinished runs.</summary>
        public long TimeMs = -1;
        public byte[] GzData = new byte[0];
        public MsgType Type { get { return MsgType.ReplayUpload; } }

        public void WriteBody(BinaryWriter w)
        {
            w.WriteStr(ContextId); w.Write((byte)Mode); w.Write(DurationMs); w.Write(TimeMs); w.WriteBytes(GzData);
        }

        public void ReadBody(BinaryReader r)
        {
            ContextId = r.ReadString(); Mode = (GameMode)r.ReadByte(); DurationMs = r.ReadInt64(); TimeMs = r.ReadInt64(); GzData = r.ReadByteArray();
        }
    }

    public class ReplayUploadAck : IMessage
    {
        public bool Ok;
        public string Error = "";
        public long ReplayId = -1;
        public MsgType Type { get { return MsgType.ReplayUploadAck; } }
        public void WriteBody(BinaryWriter w) { w.Write(Ok); w.WriteStr(Error); w.Write(ReplayId); }
        public void ReadBody(BinaryReader r) { Ok = r.ReadBoolean(); Error = r.ReadString(); ReplayId = r.ReadInt64(); }
    }

    /// <summary>Server → mod after a speedrun RunFinished.</summary>
    public class SpeedrunResultAck : IMessage
    {
        public bool Ok;
        public bool IsPersonalBest;
        public int Rank = -1;
        public long TimeMs;
        /// <summary>v2: rejection reason code when !Ok ("replay_timeout", "replay_invalid", ...).</summary>
        public string Error = "";
        public MsgType Type { get { return MsgType.SpeedrunResultAck; } }
        public void WriteBody(BinaryWriter w) { w.Write(Ok); w.Write(IsPersonalBest); w.Write(Rank); w.Write(TimeMs); w.WriteStr(Error); }
        public void ReadBody(BinaryReader r) { Ok = r.ReadBoolean(); IsPersonalBest = r.ReadBoolean(); Rank = r.ReadInt32(); TimeMs = r.ReadInt64(); Error = r.ReadString(); }
    }
}
