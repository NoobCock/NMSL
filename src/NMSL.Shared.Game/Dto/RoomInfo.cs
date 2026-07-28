using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    /// <summary>A live multiplayer room (v5 free roam; battleground modes later).</summary>
    public class RoomInfo
    {
        public int Id;
        public string Name = "";
        public byte PlayerCount;
        public byte MaxPlayers = 8;
        /// <summary>Peer position fan-out rate (see MatchRules.PosRateHz semantics).</summary>
        public byte PosRateHz = 20;
        /// <summary>When true, clients keep physical colliders on peer ghosts so
        /// players can shove each other (one-way push per client — each side is
        /// pushed by the others' kinematic bodies; classic GOI-multiplayer feel).</summary>
        public bool CollisionEnabled;

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.WriteStr(Name);
            w.Write(PlayerCount);
            w.Write(MaxPlayers);
            w.Write(PosRateHz);
            w.Write(CollisionEnabled);
        }

        public static RoomInfo Read(BinaryReader r)
        {
            var m = new RoomInfo();
            m.Id = r.ReadInt32();
            m.Name = r.ReadString();
            m.PlayerCount = r.ReadByte();
            m.MaxPlayers = r.ReadByte();
            m.PosRateHz = r.ReadByte();
            m.CollisionEnabled = r.ReadBoolean();
            return m;
        }
    }
}
