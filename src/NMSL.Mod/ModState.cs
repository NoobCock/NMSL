namespace NMSL.Mod
{
    /// <summary>
    /// Session state machine.
    /// Idle -> SessionSeen -> Connecting -> AwaitingScene (mountain + player refs)
    ///      -> Warmup (free practice, Ctrl+R starts) -> Running -> Finished/Error.
    /// No 3-2-1 countdown freeze. Offline practice replays skip the connection:
    /// SessionSeen -> AwaitingScene -> Replaying -> Finished/Idle.
    /// </summary>
    public enum ModState
    {
        Idle,
        SessionSeen,
        Connecting,
        /// <summary>Hello acked (or offline replay pending); waiting for scene "Mian" and the located player.</summary>
        AwaitingScene,
        /// <summary>
        /// Competitive free practice after GameReady. No scoring, no recording, no win.
        /// Ctrl+R starts the real attempt; after 60s without start, ESC-style pause until Ctrl+R.
        /// </summary>
        Warmup,
        /// <summary>Legacy alias kept out of use; prefer <see cref="Warmup"/>.</summary>
        AwaitingReady = Warmup,
        /// <summary>Legacy countdown state — treated like Warmup (no freeze).</summary>
        Countdown,
        Running,
        /// <summary>Offline practice replay ghost playback (no server connection).</summary>
        Replaying,
        /// <summary>Offline multi-replay spectator viewer (no server connection).</summary>
        Spectating,
        /// <summary>v5 free-roam room session: unscored climbing with live peer
        /// ghosts (no countdown/freeze/timer/recorder/finish detection).</summary>
        Roaming,
        Finished,
        Error,
    }
}
