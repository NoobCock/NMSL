using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    public class LeaderboardEntry
    {
        public int Rank;
        public string Username = "";
        public string DisplayName = "";
        public int Elo;
        public int Wins;
        public int Losses;
        /// <summary>Speedrun leaderboards only; -1 otherwise.</summary>
        public long BestTimeMs = -1;
        /// <summary>Server-authored division label (or "ccfst" when banned).</summary>
        public string Division = "";

        public void Write(BinaryWriter w)
        {
            w.Write(Rank);
            w.WriteStr(Username);
            w.WriteStr(DisplayName);
            w.Write(Elo);
            w.Write(Wins);
            w.Write(Losses);
            w.Write(BestTimeMs);
            w.WriteStr(Division);
        }

        public static LeaderboardEntry Read(BinaryReader r)
        {
            var e = new LeaderboardEntry();
            e.Rank = r.ReadInt32();
            e.Username = r.ReadString();
            e.DisplayName = r.ReadString();
            e.Elo = r.ReadInt32();
            e.Wins = r.ReadInt32();
            e.Losses = r.ReadInt32();
            e.BestTimeMs = r.ReadInt64();
            e.Division = r.ReadString();
            return e;
        }
    }
}
