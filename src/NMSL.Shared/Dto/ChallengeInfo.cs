using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    /// <summary>A "beat my time" challenge from one player to another (v2).</summary>
    public class ChallengeInfo
    {
        public long Id;
        public string FromUsername = "";
        public string ToUsername = "";
        /// <summary>The challenger's replay the target races against.</summary>
        public long ReplayId = -1;
        /// <summary>The time to beat (the challenger replay's finish time).</summary>
        public long TargetTimeMs = -1;
        public ChallengeState State = ChallengeState.Pending;
        public long CreatedUnixMs;
        /// <summary>Target's result time; -1 until completed (or when the run didn't finish).</summary>
        public long ResultTimeMs = -1;

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.WriteStr(FromUsername);
            w.WriteStr(ToUsername);
            w.Write(ReplayId);
            w.Write(TargetTimeMs);
            w.Write((byte)State);
            w.Write(CreatedUnixMs);
            w.Write(ResultTimeMs);
        }

        public static ChallengeInfo Read(BinaryReader r)
        {
            var c = new ChallengeInfo();
            c.Id = r.ReadInt64();
            c.FromUsername = r.ReadString();
            c.ToUsername = r.ReadString();
            c.ReplayId = r.ReadInt64();
            c.TargetTimeMs = r.ReadInt64();
            c.State = (ChallengeState)r.ReadByte();
            c.CreatedUnixMs = r.ReadInt64();
            c.ResultTimeMs = r.ReadInt64();
            return c;
        }
    }
}
