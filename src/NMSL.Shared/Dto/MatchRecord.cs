using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    /// <summary>A finished match from the perspective of the requesting player.</summary>
    public class MatchRecord
    {
        public string MatchId = "";
        public GameMode Mode = GameMode.Duel;
        public long StartedUnixMs;
        public string OpponentName = "";
        public MatchOutcome Outcome = MatchOutcome.None;
        public int EloDelta;
        public long YourTimeMs = -1;
        public long OppTimeMs = -1;

        public void Write(BinaryWriter w)
        {
            w.WriteStr(MatchId);
            w.Write((byte)Mode);
            w.Write(StartedUnixMs);
            w.WriteStr(OpponentName);
            w.Write((byte)Outcome);
            w.Write(EloDelta);
            w.Write(YourTimeMs);
            w.Write(OppTimeMs);
        }

        public static MatchRecord Read(BinaryReader r)
        {
            var m = new MatchRecord();
            m.MatchId = r.ReadString();
            m.Mode = (GameMode)r.ReadByte();
            m.StartedUnixMs = r.ReadInt64();
            m.OpponentName = r.ReadString();
            m.Outcome = (MatchOutcome)r.ReadByte();
            m.EloDelta = r.ReadInt32();
            m.YourTimeMs = r.ReadInt64();
            m.OppTimeMs = r.ReadInt64();
            return m;
        }
    }
}
