using BepInEx.Logging;

namespace NMSL.Mod
{
    /// <summary>
    /// Legacy entry point — community fastStart offset now lives in
    /// <see cref="GameClimbTimer"/>. Kept so older call sites compile.
    /// </summary>
    internal static class FastStartOffset
    {
        public static long CommunityOffsetMs(ManualLogSource log = null)
        {
            float sec = GameClimbTimer.CommunityElapsedSec(log) - GameClimbTimer.RawElapsedSec();
            if (sec < 0f)
                sec = 0f;
            return (long)(sec * 1000f + 0.5f);
        }
    }
}
