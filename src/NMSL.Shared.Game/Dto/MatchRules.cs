using System.IO;

namespace NMSL.Shared.Dto
{
    public class MatchRules
    {
        public WinCondition WinCondition = WinCondition.BestTime;
        /// <summary>Session cap seconds (division-based for competitive; dual DNF uses altitude).</summary>
        public int TimeLimitSec = 1800;
        public bool GhostVisible = true;
        public int CountdownSec = 5;
        /// <summary>v4: live position-stream rate in Hz (20/60/120; the game's
        /// FixedUpdate runs at 120 Hz so samples exist at every tier). Senders
        /// clamp to [10, 120]; 0 from an old peer means the legacy 20.</summary>
        public byte PosRateHz = 20;
        /// <summary>v6: peer ghosts keep physical colliders (free-roam room shove).
        /// Replaces the short-lived v5 "WinCondition==1 in FreeRoam" convention.</summary>
        public bool CollisionEnabled;

        public void Write(BinaryWriter w)
        {
            w.Write((byte)WinCondition);
            w.Write(TimeLimitSec);
            w.Write(GhostVisible);
            w.Write(CountdownSec);
            w.Write(PosRateHz);
            w.Write(CollisionEnabled);
        }

        public static MatchRules Read(BinaryReader r)
        {
            var m = new MatchRules();
            m.WinCondition = (WinCondition)r.ReadByte();
            m.TimeLimitSec = r.ReadInt32();
            m.GhostVisible = r.ReadBoolean();
            m.CountdownSec = r.ReadInt32();
            m.PosRateHz = r.ReadByte();
            m.CollisionEnabled = r.ReadBoolean();
            return m;
        }
    }
}
