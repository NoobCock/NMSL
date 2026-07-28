using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    public class ReplayMeta
    {
        public long Id;
        public string Username = "";
        public GameMode Mode = GameMode.Speedrun;
        /// <summary>Finish time for the run this replay records; -1 for unfinished runs.</summary>
        public long TimeMs = -1;
        public long DurationMs;
        public long CreatedUnixMs;
        /// <summary>Match id or speedrun session id the replay belongs to.</summary>
        public string ContextId = "";

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.WriteStr(Username);
            w.Write((byte)Mode);
            w.Write(TimeMs);
            w.Write(DurationMs);
            w.Write(CreatedUnixMs);
            w.WriteStr(ContextId);
        }

        public static ReplayMeta Read(BinaryReader r)
        {
            var m = new ReplayMeta();
            m.Id = r.ReadInt64();
            m.Username = r.ReadString();
            m.Mode = (GameMode)r.ReadByte();
            m.TimeMs = r.ReadInt64();
            m.DurationMs = r.ReadInt64();
            m.CreatedUnixMs = r.ReadInt64();
            m.ContextId = r.ReadString();
            return m;
        }
    }
}
