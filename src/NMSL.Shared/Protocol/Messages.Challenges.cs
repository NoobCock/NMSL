using System.Collections.Generic;
using System.IO;
using NMSL.Shared.Dto;

namespace NMSL.Shared.Protocol
{
    /// <summary>Create a challenge against another player. ReplayId -1 = use my best speedrun replay.</summary>
    public class ChallengeCreateRequest : IMessage
    {
        public string TargetUsername = "";
        public long ReplayId = -1;
        public MsgType Type { get { return MsgType.ChallengeCreateRequest; } }
        public void WriteBody(BinaryWriter w) { w.WriteStr(TargetUsername); w.Write(ReplayId); }
        public void ReadBody(BinaryReader r) { TargetUsername = r.ReadString(); ReplayId = r.ReadInt64(); }
    }

    public class ChallengeCreateResponse : IMessage
    {
        public bool Ok;
        public string Error = "";
        public ChallengeInfo Challenge; // null when !Ok
        public MsgType Type { get { return MsgType.ChallengeCreateResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok);
            w.WriteStr(Error);
            w.Write(Challenge != null);
            if (Challenge != null) Challenge.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean();
            Error = r.ReadString();
            if (r.ReadBoolean()) Challenge = ChallengeInfo.Read(r);
        }
    }

    /// <summary>All challenges involving the requesting player (both directions).</summary>
    public class ChallengeListRequest : IMessage
    {
        public MsgType Type { get { return MsgType.ChallengeListRequest; } }
        public void WriteBody(BinaryWriter w) { }
        public void ReadBody(BinaryReader r) { }
    }

    public class ChallengeListResponse : IMessage
    {
        public List<ChallengeInfo> Challenges = new List<ChallengeInfo>();
        public MsgType Type { get { return MsgType.ChallengeListResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Challenges.Count);
            foreach (var c in Challenges) c.Write(w);
        }

        public void ReadBody(BinaryReader r)
        {
            int n = r.ReadCount();
            Challenges = new List<ChallengeInfo>(n);
            for (int i = 0; i < n; i++) Challenges.Add(ChallengeInfo.Read(r));
        }
    }

    /// <summary>Accept (launches a ghost-race session) or decline a pending challenge.</summary>
    public class ChallengeRespondRequest : IMessage
    {
        public long ChallengeId;
        public bool Accept;
        public MsgType Type { get { return MsgType.ChallengeRespondRequest; } }
        public void WriteBody(BinaryWriter w) { w.Write(ChallengeId); w.Write(Accept); }
        public void ReadBody(BinaryReader r) { ChallengeId = r.ReadInt64(); Accept = r.ReadBoolean(); }
    }

    /// <summary>On accept: everything the client needs to launch the ghost-race run.</summary>
    public class ChallengeRespondResponse : IMessage
    {
        public bool Ok;
        public string Error = "";
        public long ChallengeId;
        public string SessionId = "";
        public string GameToken = "";
        public string ServerHost = "";
        public int ServerPort = ProtocolInfo.DefaultServerPort;
        /// <summary>The challenger replay to download and race against.</summary>
        public long ReplayId = -1;
        public long TargetTimeMs = -1;
        public MsgType Type { get { return MsgType.ChallengeRespondResponse; } }

        public void WriteBody(BinaryWriter w)
        {
            w.Write(Ok); w.WriteStr(Error); w.Write(ChallengeId); w.WriteStr(SessionId); w.WriteStr(GameToken);
            w.WriteStr(ServerHost); w.Write(ServerPort); w.Write(ReplayId); w.Write(TargetTimeMs);
        }

        public void ReadBody(BinaryReader r)
        {
            Ok = r.ReadBoolean(); Error = r.ReadString(); ChallengeId = r.ReadInt64(); SessionId = r.ReadString();
            GameToken = r.ReadString(); ServerHost = r.ReadString(); ServerPort = r.ReadInt32();
            ReplayId = r.ReadInt64(); TargetTimeMs = r.ReadInt64();
        }
    }

    /// <summary>Push: to the target when challenged, to the challenger when completed.</summary>
    public class ChallengeNotify : IMessage
    {
        public ChallengeInfo Challenge = new ChallengeInfo();
        public MsgType Type { get { return MsgType.ChallengeNotify; } }
        public void WriteBody(BinaryWriter w) { Challenge.Write(w); }
        public void ReadBody(BinaryReader r) { Challenge = ChallengeInfo.Read(r); }
    }

    /// <summary>Push to the runner's game connection (and both platform clients) after the run.</summary>
    // ChallengeResultMsg lives in NMSL.Shared.Game (game connection receives it).
}
