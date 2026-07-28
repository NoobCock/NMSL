namespace NMSL.Shared
{
    /// <summary>
    /// Shared wire constants and enums. This assembly ships to clients and the game mod —
    /// it is NOT a security boundary. Anyone can decompile message layouts.
    /// Secrets (password salts, one-time game tokens, Elo writes, anticheat decisions)
    /// live only on the server; competitive outcomes are re-validated server-side.
    /// </summary>
    public static class ProtocolInfo
    {
        /// <summary>Bumped whenever the wire protocol changes incompatibly.</summary>
        public const int Version = 14;

        public const int DefaultServerPort = 24555;

        public const int SteamAppId = 240720;
    }

    public enum GameMode : byte
    {
        Duel = 0,
        Speedrun = 1,
        Practice = 2,
        /// <summary>v5: persistent multiplayer room — no timer, no winner, live peers.</summary>
        FreeRoam = 3,
    }

    /// <summary>Personalized match outcome, from the perspective of the receiver.</summary>
    public enum MatchOutcome : byte
    {
        None = 0,
        YouWin = 1,
        YouLose = 2,
        Draw = 3,
        Aborted = 4,
    }

    public enum WinCondition : byte
    {
        /// <summary>Legacy: first finisher wins immediately.</summary>
        FirstToFinish = 0,
        /// <summary>
        /// Best finish time wins (duel v8): first finisher spectates until peer
        /// finishes or the session cap; DNFs lose to any finish; dual DNF → altitude.
        /// </summary>
        BestTime = 1,
    }

    public enum ChallengeState : byte
    {
        Pending = 0,
        Accepted = 1,
        CompletedBeaten = 2,
        CompletedFailed = 3,
        Declined = 4,
        Expired = 5,
    }

    public enum NoticeLevel : byte
    {
        Info = 0,
        Warning = 1,
        Alert = 2,
    }

    /// <summary>Bot opponent difficulty tiers (v3), mapped to finish-time bands of the bot replay library.</summary>
    public enum BotDifficulty : byte
    {
        Casual = 0,
        Skilled = 1,
        Expert = 2,
        Elite = 3,
    }
}
