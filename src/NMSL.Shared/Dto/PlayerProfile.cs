using System.IO;
using NMSL.Shared.Protocol;

namespace NMSL.Shared.Dto
{
    public class PlayerProfile
    {
        public long Id;
        public string Username = "";
        public string DisplayName = "";
        public int Elo;
        public int Wins;
        public int Losses;
        public int DuelsPlayed;
        /// <summary>-1 when the player has no recorded speedrun.</summary>
        public long BestSpeedrunMs = -1;

        /// <summary>
        /// Server-authored division label (e.g. Chimney…Blastbolt, or "ccfst" when banned).
        /// Clients must not recompute this from Elo.
        /// </summary>
        public string Division = "";

        /// <summary>True when the account is restricted (bot duels only).</summary>
        public bool Banned;

        /// <summary>v12: procedural avatar seed/style.</summary>
        public AvatarSpec Avatar = AvatarSpec.Default;

        public void Write(BinaryWriter w)
        {
            w.Write(Id);
            w.WriteStr(Username);
            w.WriteStr(DisplayName);
            w.Write(Elo);
            w.Write(Wins);
            w.Write(Losses);
            w.Write(DuelsPlayed);
            w.Write(BestSpeedrunMs);
            w.WriteStr(Division);
            w.Write(Banned);
            Avatar.Write(w);
        }

        public static PlayerProfile Read(BinaryReader r)
        {
            var p = new PlayerProfile();
            p.Id = r.ReadInt64();
            p.Username = r.ReadString();
            p.DisplayName = r.ReadString();
            p.Elo = r.ReadInt32();
            p.Wins = r.ReadInt32();
            p.Losses = r.ReadInt32();
            p.DuelsPlayed = r.ReadInt32();
            p.BestSpeedrunMs = r.ReadInt64();
            // v7 fields (additive at end).
            p.Division = r.ReadString();
            p.Banned = r.ReadBoolean();
            // v12 avatar (additive). Older servers omit these — tolerate EOF.
            if (r.BaseStream.Position < r.BaseStream.Length)
                p.Avatar = AvatarSpec.Read(r);
            else
                p.Avatar = AvatarSpec.Default;
            return p;
        }
    }
}
