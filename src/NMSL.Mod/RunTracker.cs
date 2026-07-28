namespace NMSL.Mod
{
    /// <summary>
    /// Tracks the best (max) pot altitude of the active run and maps altitudes to
    /// the community progress zones. Thresholds are the modpack speedrun splits
    /// from MapDefault.Load() in vanilla Mian world coordinates (GameRecon.md (c)).
    /// The tracker deliberately survives scene reloads: a mid-run restart is a
    /// legitimate reset-to-bottom in GOI, so MaxAltitude is kept.
    /// </summary>
    internal sealed class RunTracker
    {
        /// <summary>The community finish line: the "Space" split rect starts at y = 470.</summary>
        public const float FinishAltitude = 470f;

        /// <summary>
        /// Primary finish-detection line. Observed live: the ending cutscene grabs
        /// the pot at y ~= 469.7, just UNDER the 470 split, so a 470 detector never
        /// fires and only the Scroller.Start confirmation catches the finish.
        /// Detecting at 468 lets the altitude line win the race while staying above
        /// any legit non-finish geometry (The Tower tops out around y = 445).
        /// </summary>
        public const float FinishDetectAltitude = 468f;

        /// <summary>Zone entry thresholds; y &gt;= Thresholds[i] means ZoneIndex i+1.</summary>
        private static readonly float[] Thresholds =
        {
            7f, 82f, 123f, 162f, 216f, 249f, 281f, 317f, 359f, 470f,
        };

        // Community convention: the label names the segment you are CLIMBING, not
        // the checkpoint you last crossed — at the start you are on "Tutorial
        // Tree"; crossing the tree hitbox (y>=7) puts you on "Devil's Chimney";
        // crossing the last split (y>=470) means the run is finished.
        private static readonly string[] Names =
        {
            "Tutorial Tree", "Devil's Chimney", "Paperboy Slide", "Furniture Land",
            "Orange Hell", "Anvil Jump", "Bucket Jump", "Ice Mountain", "The Tower",
            "Space", "Finished",
        };

        private bool _hasSample;

        /// <summary>Highest pot.y seen since Reset(). 0 until the first Sample().</summary>
        public float MaxAltitude { get; private set; }

        /// <summary>True after the first Sample() of the run.</summary>
        public bool HasSample
        {
            get { return _hasSample; }
        }

        /// <summary>Zone index (0..10) of the max altitude; what ProgressUpdate reports.</summary>
        public int MaxZoneIndex
        {
            get { return _hasSample ? ZoneIndexFor(MaxAltitude) : 0; }
        }

        public void Reset()
        {
            _hasSample = false;
            MaxAltitude = 0f;
        }

        public void Sample(float potY)
        {
            if (!_hasSample || potY > MaxAltitude)
            {
                MaxAltitude = potY;
                _hasSample = true;
            }
        }

        /// <summary>0 below y=7, then 1..10 per the zone table.</summary>
        public static int ZoneIndexFor(float y)
        {
            int zone = 0;
            for (int i = 0; i < Thresholds.Length; i++)
            {
                if (y >= Thresholds[i])
                    zone = i + 1;
                else
                    break;
            }
            return zone;
        }

        public static string ZoneNameFor(int zoneIndex)
        {
            if (zoneIndex < 0)
                zoneIndex = 0;
            if (zoneIndex >= Names.Length)
                zoneIndex = Names.Length - 1;
            return Names[zoneIndex];
        }
    }
}
