using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using NMSL.Shared;
using NMSL.Shared.Dto;
using NMSL.Shared.Protocol;
using NMSL.Shared.Replay;
using NMSL.Shared.Session;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Main-thread hub hosted on a DontDestroyOnLoad GameObject. Pumps the
    /// background action queue and drives the state machine:
    /// Idle -> SessionSeen -> Connecting -> AwaitingScene -> AwaitingReady
    ///      -> Countdown -> Running -> Finished/Error.
    /// Offline practice replays ("replay:&lt;file&gt;" ContextId) skip the server:
    /// SessionSeen -> AwaitingScene -> Replaying -> Idle.
    /// Spectate sessions ("spectate:&lt;file1&gt;[;&lt;file2&gt;...]" Practice ContextId)
    /// are the multi-ghost viewer variant of the same offline path:
    /// SessionSeen -> AwaitingScene -> Spectating -> Idle (SpectateSession owns
    /// the ghosts, master clock, viewer keys and the spectator camera; the live
    /// player stays input-frozen for the whole session).
    /// Inspector sessions ("inspect:&lt;fileName&gt;" Practice ContextId) reuse the
    /// same Spectating flow with a single replay plus the InspectorOverlay data
    /// layers, exact frame stepping and the HUD inspector card.
    /// Challenge ghost-races ("challenge:&lt;id&gt;|&lt;file&gt;" ContextId, Speedrun mode)
    /// run the normal competitive speedrun flow plus a replay ghost slaved to
    /// the run clock and the server's ChallengeResultMsg verdict.
    /// Free-roam rooms (v5, Mode=FreeRoam, ContextId=roomId) connect and hello
    /// like a duel but then skip the whole competitive machinery: NO GameReady,
    /// countdown, freeze, spawn pin, run timer, recorder or finish detection.
    /// SessionSeen -> Connecting -> AwaitingScene (menu auto-start) -> Roaming:
    /// PosUpdate streams pot/tip display poses at Rules.PosRateHz whenever the
    /// player is on the mountain (surviving restarts/scene reloads) and every
    /// room peer is rendered as a live tinted ghost by PeerGhosts (tip-IK from
    /// the live physics result — network is a display feed, not NMSLRPL2 motors).
    /// Offline motor-tape ghosts use FixedTick + shadow physics instead.
    /// Exit on server disconnect or session-file deletion, back to Idle.
    /// All game access (scene gating, player refs, input freeze, finish
    /// detection, replay record/playback, telemetry) happens here on the main
    /// thread.
    /// </summary>
    public class NmslRuntime : MonoBehaviour
    {
        /// <summary>Live position-stream period; derived from Rules.PosRateHz at
        /// session start (v4). 0/old peers fall back to the legacy 20 Hz.</summary>
        private float _posSendInterval = 0.05f;
        private const float ProgressSendInterval = 1f;  // 1 Hz
        private const float DiagIntervalSec = 5f;
        private const float LeftGameAbortSec = 30f;
        private const float FinishMinX = 0f;            // modpack "Space" split rect x-range
        private const float FinishMaxX = 200f;
        private const int MaxUploadBytes = 32 * 1024 * 1024;
        private const float UploadAckWaitSec = 5f;
        private const float ReplayEndLingerSec = 3f;
        /// <summary>Practice ContextId "view:&lt;file1&gt;[;&lt;file2&gt;...]" = unified offline viewer.</summary>
        private const string ViewContextPrefix = "view:";
        /// <summary>Legacy: offline ghost playback → View (Watch).</summary>
        private const string ReplayContextPrefix = "replay:";
        /// <summary>Legacy multi-replay viewer → View (Spectate).</summary>
        private const string SpectateContextPrefix = "spectate:";
        /// <summary>Legacy inspector → View (Inspect).</summary>
        private const string InspectContextPrefix = "inspect:";
        /// <summary>View session exit-on-file-deletion poll cadence.</summary>
        private const float SpectateFileCheckSec = 2f;
        /// <summary>Speedrun ContextId "challenge:&lt;id&gt;|&lt;fileName&gt;" = challenge ghost-race.</summary>
        private const string ChallengeContextPrefix = "challenge:";
        /// <summary>How long the teardown waits for whichever of SpeedrunResultAck /
        /// ChallengeResultMsg has not arrived yet (same spirit as UploadAckWaitSec).</summary>
        private const float ChallengeEndGraceSec = 5f;

        /// <summary>Set while the runtime lives; read by the Scroller Harmony postfix.</summary>
        internal static NmslRuntime Instance { get; private set; }

        private MainThreadQueue _mainThread;
        private SessionWatcher _watcher;
        private HudOverlay _hud;
        private PlayerLocator _locator;
        private SceneGate _sceneGate;
        private MenuAutoStarter _menuStarter;
        private RankedModeGuard _rankedGuard;
        private readonly RunTracker _tracker = new RunTracker();
        private readonly PlayerReset _spawnPin = new PlayerReset();

        // Diagnostics.GhostMirrorTest: a ghost shadowing the live player 1:1 so
        // pose-application error is directly visible and measurable.
        private GhostRenderer _mirrorGhost;
        private float _nextMirrorLogTime;

        private NetClient _net;
        private SessionInfo _session;
        private ModState _state = ModState.Idle;
        private GameMode _mode = GameMode.Practice;
        private MatchRules _rules = new MatchRules();
        private string _opponentName = "Opponent";
        private string _playerName = "";
        private string _contextId = "";

        // replay system (phase 7)
        private ReplayRecorder _recorder;
        private ReplayData _pendingDuelReplay; // held until MatchEnd (server accepts after Done)
        private ReplayPlayback _playback;      // offline practice ghost playback
        private float _replayEndAt = -1f;      // "REPLAY END" linger deadline
        /// <summary>Detached camera for simple offline "replay:" mode (tracks the ghost).</summary>
        private SpectatorCamera _replayCamera;

        // spectator viewer: multi-replay ghosts + master clock + detached camera
        private SpectateSession _spectate;
        private float _nextSpectateFileCheck;
        private bool _spectateEndFlashed;

        // free-roam room session (v5): peers rendered as live tinted ghosts on
        // the duel-ghost delayed-clock scheme; nothing is scored. _runTimer
        // doubles as the stream clock (T = seconds since roaming started).
        private PeerGhosts _peerGhosts;
        private bool _roomCollision;
        private string _roomLabel = "";

        private float _nextRoamFileCheck;
        /// <summary>Free-roam HUD legend refresh cadence (~1 Hz).</summary>
        private const float RoamLegendIntervalSec = 1f;

        // challenge ghost-race (phase 9): a Speedrun session whose ContextId is
        // "challenge:<id>|<fileName>" runs the normal speedrun flow PLUS the
        // challenger's replay ghost slaved to the run clock. The ghost gets its
        // own ReplayPlayback (and thus its own GhostRenderer instance) instead
        // of reusing _oppGhost: the duel slot is packet-fed and torn down by
        // duel state rules, while this one is replay-clocked - and since
        // challenge runs are Speedrun mode the duel path is inert anyway, so
        // the two can never fight over one clone.
        private bool _challengeSession;
        private long _challengeId = -1;
        private ReplayPlayback _challengeGhost;  // null = racing without a ghost
        private bool _challengeGhostStarted;     // Start() succeeded at GO
        private string _challengeTargetName = "Challenger";
        private long _challengeTargetTimeMs = -1;
        private bool _awaitSpeedrunAck;          // challenge finish: SpeedrunResultAck still expected
        private bool _awaitChallengeResult;      // challenge finish: ChallengeResultMsg still expected
        private float _challengeEndGrace = -1f;  // deadline for whichever of the two is still missing
        private string _speedrunResultText = "";
        private string _challengeResultText = "";

        // live duel opponent ghost (phase 8): fed by relayed OpponentPos samples,
        // rendered on a smoothed clock ~150 ms behind the newest sample (~3
        // packets at 20 Hz) so interpolation always has a segment to work with.
        /// <summary>Interpolation buffer for the live opponent ghost: ~2.5 packet
        /// periods behind the newest sample, floored at 50 ms (tight at 120 Hz,
        /// the proven 150 ms at the legacy 20 Hz).</summary>
        private float _oppGhostDelaySec = 0.15f;
        private GhostRenderer _oppGhost;
        private float _oppNewestT = -1f;
        private float _oppClock = -1f;
        private bool _uploadAckPending;
        private float _uploadAckDeadline;
        private bool _endPending;              // EndSession deferred until upload ack / timeout
        private ModState _endPendingState;
        private string _endPendingResult;
        private string _endPendingError;

        /// <summary>Stream clock for ghosts / free-roam T (not the scored climb clock).</summary>
        private readonly Stopwatch _runTimer = new Stopwatch();
        /// <summary>Session wall clock from OfficialStart (does not reset on Ctrl+R soft-reset).</summary>
        private readonly Stopwatch _sessionTimer = new Stopwatch();
        /// <summary>Duel BestTime: local player finished and is spectating the opponent.</summary>
        private bool _spectatingAfterFinish;
        private SpectatorCamera _finishSpectateCam;
        private float _sessionLimitSec;
        /// <summary>Realtime when competitive free-warmup started; deadline = this + WarmupMaxSec.</summary>
        private float _warmupStartedAt = -1f;
        private bool _warmupDeadlinePaused;
        private const float WarmupMaxSec = 60f;
        private bool _gameReadySent;
        /// <summary>Realtime when competitive pre-ready conditions first held; -1 = not yet.</summary>
        private float _readyEligibleSince = -1f;
        /// <summary>Seconds the mountain+player+pin must stay stable before GameReady.</summary>
        private const float CompetitiveReadySettleSec = 1.5f;
        private bool _oppConnected;
        private bool _youReady;
        private bool _oppReady;
        private int _readyTimeoutSecRemain;
        private bool _inputFrozen;
        private bool _finishSent;
        private bool _abortSent;
        private float _posSendAccum;
        private float _nextProgressTime;
        private float _nextDiagTime;
        private float _leftGameSince = -1f;
        private float _centerTextClearAt = -1f;
        private bool _wasLocated;

        private void Awake()
        {
            Instance = this;
            // Stock GOI freezes the whole Update loop when unfocused. Do NOT force
            // runInBackground on — that keeps physics/timer running in the background
            // and was wrong for normal play. Handshake/session I/O uses the game-local
            // session.ini + window-to-front; the player focuses the game to proceed.
            Application.runInBackground = false;
            NmslPlugin.Log.LogInfo("Application.runInBackground left off (freeze when unfocused).");
            _mainThread = new MainThreadQueue(NmslPlugin.Log);
            _watcher = new SessionWatcher(NmslPlugin.Log);
            _watcher.NewSession += OnNewSession;
            _locator = new PlayerLocator(NmslPlugin.Log);
            _sceneGate = new SceneGate(NmslPlugin.Log);
            _sceneGate.GameSceneReady += OnGameSceneReady;
            _sceneGate.GameSceneUnloaded += OnGameSceneUnloaded;
            _sceneGate.Attach();
            _menuStarter = new MenuAutoStarter(NmslPlugin.Log);
            _rankedGuard = new RankedModeGuard(NmslPlugin.Log);
            _recorder = new ReplayRecorder(NmslPlugin.Log);
            _peerGhosts = new PeerGhosts(NmslPlugin.Log);
            _hud = new HudOverlay(transform);
            _hud.Title = NmslPlugin.PluginName + " v" + NmslPlugin.PluginVersion;
            _chat = new InGameChat();
            _tablist = new SessionTablist();
            SetState(ModState.Idle);
            // Pull the game window above the WPF client / Steam after launch.
            GameWindowFocus.ScheduleBringToFront(NmslPlugin.Log, this);
            NmslPlugin.Log.LogInfo("Runtime awake; watching for session files.");
        }

        private InGameChat _chat;
        private SessionTablist _tablist;
        private int _yourElo;
        private string _yourDivision = "";
        private int _oppElo;
        private string _oppDivision = "";
        private int _rttMs = -1;
        private readonly List<TabPlayer> _roomTabPlayers = new List<TabPlayer>(8);

        private void Update()
        {
            try
            {
                _mainThread.Pump();
                float now = Time.realtimeSinceStartup;
                _watcher.Poll(now);
                _sceneGate.Tick();

                // Title-screen / idle: skip heavy systems (major FPS win after inject).
                bool inMountain = _sceneGate.IsInGame;
                bool sessionIdle = _state == ModState.Idle || _state == ModState.Error;
                if (sessionIdle && !inMountain && _net == null
                    && _spectate == null && _playback == null)
                {
                    if (_state == ModState.AwaitingScene)
                        _menuStarter.Tick(now, true, false);
                    UpdateStateMachine(now);
                    UpdateCenterText(now);
                    if (_hud != null)
                        _hud.Tick(now);
                    return;
                }

                // Locate the player whenever the mountain is open - session or not -
                // so diagnostics work standalone and GameReady gating is instant.
                bool locatedNow = _locator.Located;
                if (_wasLocated && !locatedNow)
                    NmslPlugin.Log.LogWarning("player object lost (scene="
                        + (_sceneGate.IsInGame ? "Mian" : "other") + ", state=" + _state
                        + "); re-locating."); // rebuilt without a scene unload — diagnose upstream cause
                _wasLocated = locatedNow;
                if (_sceneGate.IsInGame && !locatedNow && _locator.Poll(now))
                {
                    _wasLocated = true;
                    OnPlayerAcquired();
                }

                // Auto-click through the title menu while any session (Duel,
                // Speedrun, or Practice incl. offline replays - the player still
                // needs Mian loaded) waits for the mountain; never acts while
                // scene == Mian.
                _menuStarter.Tick(now,
                    _state == ModState.AwaitingScene,
                    _sceneGate.IsInGame);

                UpdateStateMachine(now);

                // Deferred teardown: after MatchEnd/SpeedrunResultAck/ChallengeResult
                // the session end waits up to 5 s for a pending ReplayUploadAck and,
                // on challenge runs, for whichever of SpeedrunResultAck /
                // ChallengeResultMsg has not arrived yet. Elapsed-time checks on
                // the main thread - never a sleep.
                if (_endPending)
                {
                    bool uploadDone = !_uploadAckPending || now >= _uploadAckDeadline;
                    bool challengeDone = (!_awaitSpeedrunAck && !_awaitChallengeResult)
                        || (_challengeEndGrace >= 0f && now >= _challengeEndGrace);
                    if (uploadDone && challengeDone)
                    {
                        if (_uploadAckPending)
                        {
                            _uploadAckPending = false;
                            NmslPlugin.Log.LogWarning("replay upload ack not received within "
                                + (int)UploadAckWaitSec + " s; continuing teardown.");
                        }
                        if (_awaitSpeedrunAck || _awaitChallengeResult)
                        {
                            NmslPlugin.Log.LogWarning("challenge end grace elapsed without "
                                + (_awaitChallengeResult ? "the challenge verdict" : "the speedrun ack")
                                + "; continuing teardown.");
                            _awaitSpeedrunAck = false;
                            _awaitChallengeResult = false;
                        }
                        _endPending = false;
                        EndSession(_endPendingState, _endPendingResult, _endPendingError);
                    }
                }

                // Keep the freeze alive: the ESC menu Pause()/UnPause() and the
                // game's opening PauseInput(6f) write the same pauseInputTimer and
                // can clobber a one-shot PauseInput(-1). Re-assert ONLY when the
                // gate actually left the indefinite-pause state — PauseInput logs
                // to the Unity console on every call, so a per-frame call spams.
                if (_inputFrozen && _locator.Located && !_locator.IsInputPausedIndefinitely())
                    _locator.TryPauseInput(-1f);

                // Same philosophy for the fair-start position: pin the whole rig
                // to spawn every frame until GO (also from FixedUpdate) so the
                // game's late save-restore can never win the fight.
                _spawnPin.PinTick();

                UpdateMirrorTest(now);

                UpdateOpponentGhost();
                UpdateChallengeGhost();
                UpdateAltitudeHud();
                UpdateDiagnostics(now);
                UpdateCenterText(now);
                _hud.Tick(now);

                // Hold-Tab roster data refresh (draw is OnGUI). Skip while typing chat.
                if (_tablist != null
                    && (_chat == null || !_chat.IsComposing)
                    && _state != ModState.Idle
                    && Input.GetKey(KeyCode.Tab))
                {
                    RefreshTablist();
                }

                // Chat: Y to open, never steals Rewired / modpack keys when closed.
                // Skip while chatting blocks Ctrl+R below via IsComposing only.
                if (_chat != null)
                    _chat.Tick(ChatAvailable, SendChatLine);
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("Runtime update failed: " + ex);
            }
        }

        private float _tabHeldSec;

        private void OnGUI()
        {
            try
            {
                // Skip entire IMGUI path when nothing will draw (title idle).
                bool mayChat = _chat != null && ChatAvailable;
                bool mayTab = _tablist != null && _state != ModState.Idle && _state != ModState.Error;
                if (!mayChat && !mayTab)
                    return;

                // Hard reset IMGUI control state so a prior scroll/view never
                // permanently steals keyboard from Rewired / modpack binds.
                GUIUtility.hotControl = 0;
                GUIUtility.keyboardControl = 0;

                bool tabDown = Input.GetKey(KeyCode.Tab);
                if (tabDown)
                    _tabHeldSec += Time.unscaledDeltaTime;
                else
                    _tabHeldSec = 0f;

                bool holdTab = mayTab
                    && (_chat == null || !_chat.IsComposing)
                    && tabDown
                    && (_state != ModState.Spectating || _tabHeldSec >= 0.2f);
                if (_tablist != null)
                    _tablist.OnGUI(holdTab);

                if (_chat != null)
                    _chat.OnGUI();
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("OnGUI failed: " + ex);
            }
            finally
            {
                GUI.color = Color.white;
            }
        }

        private void RefreshTablist()
        {
            if (_tablist == null)
                return;
            var list = new List<TabPlayer>(8);
            string label = _mode.ToString();
            if (_mode == GameMode.FreeRoam)
            {
                label = string.IsNullOrEmpty(_roomLabel) ? "FREE ROAM" : _roomLabel;
                list.Add(LocalTabPlayer("YOU"));
                for (int i = 0; i < _roomTabPlayers.Count; i++)
                    list.Add(_roomTabPlayers[i]);
            }
            else if (_mode == GameMode.Duel)
            {
                label = "DUEL";
                list.Add(LocalTabPlayer(StatusForSelf()));
                string opp = string.IsNullOrEmpty(_opponentName) ? "Opponent" : _opponentName;
                list.Add(new TabPlayer
                {
                    Name = opp,
                    Division = _oppDivision,
                    Elo = _oppElo,
                    DelayMs = -1,
                    Status = StatusForOpponent(),
                    IsLocal = false,
                    IsReady = _oppReady,
                    Avatar = TabAvatarFor(opp),
                });
            }
            else if (_mode == GameMode.Speedrun)
            {
                label = _challengeSession ? "CHALLENGE" : "SPEEDRUN";
                list.Add(LocalTabPlayer(_challengeSession ? "RACING" : StatusForSelf()));
            }
            else if (_mode == GameMode.Practice)
            {
                // Offline replay / spectate / inspect
                if (_playback != null)
                {
                    label = "REPLAY";
                    string rn = string.IsNullOrEmpty(_playback.PlayerName) ? "Runner" : _playback.PlayerName;
                    list.Add(new TabPlayer
                    {
                        Name = rn,
                        Division = "—",
                        Elo = 0,
                        DelayMs = -1,
                        Status = "REPLAY",
                        IsLocal = false,
                        IsReady = true,
                        Avatar = TabAvatarFor(rn),
                    });
                }
                else if (_spectate != null)
                {
                    label = "VIEW";
                    // One card per ghost so Tab shows every runner with an avatar.
                    for (int gi = 0; gi < _spectate.Count; gi++)
                    {
                        string gn = "Ghost " + (gi + 1);
                        list.Add(new TabPlayer
                        {
                            Name = gn,
                            Division = "—",
                            Elo = 0,
                            DelayMs = -1,
                            Status = _spectate.Mode.ToString().ToUpperInvariant(),
                            IsLocal = false,
                            IsReady = true,
                            Avatar = TabAvatarFor(gn),
                        });
                    }
                }
                else
                {
                    label = "PRACTICE";
                    list.Add(LocalTabPlayer("LOCAL"));
                }
            }

            // Free roam: show the real room name only (no "ROOM 1" / mode noise).
            string title = _mode == GameMode.FreeRoam
                ? (string.IsNullOrEmpty(_roomLabel) ? "Free Roam" : _roomLabel)
                : (label + "  ·  hold TAB");
            _tablist.SetSessionLabel(title);
            _tablist.SetPlayers(list);
        }

        private TabPlayer LocalTabPlayer(string status)
        {
            string name = string.IsNullOrEmpty(_playerName) ? "You" : _playerName;
            // Ensure staged PNG is bound to this name (client writes local_avatar.png on launch).
            AvatarArt.LoadLocalCustomAvatar(name);
            Texture2D custom;
            AvatarArt.TryGetCustom(name, out custom);
            return new TabPlayer
            {
                Name = name,
                Division = _yourDivision,
                Elo = _yourElo,
                DelayMs = _rttMs,
                Status = status,
                IsLocal = true,
                IsReady = _youReady || _state == ModState.Running || _state == ModState.Countdown,
                Avatar = TabAvatarFor(name),
                CustomAvatar = custom,
            };
        }

        /// <summary>Procedural avatar for tablist (seed from name when server seed unknown).</summary>
        private static AvatarSpec TabAvatarFor(string name)
        {
            return new AvatarSpec
            {
                Seed = AvatarSpec.HashName(name),
                Style = (byte)((AvatarSpec.HashName(name) >> 3) & AvatarSpec.MaxStyle),
            };
        }

        private string StatusForSelf()
        {
            if (_state == ModState.Running) return "LIVE";
            if (_state == ModState.Countdown) return "COUNT";
            if (_state == ModState.Warmup) return _youReady ? "WARMUP" : "LOAD";
            if (_youReady) return "READY";
            if (_state == ModState.AwaitingScene || _state == ModState.Connecting) return "LOAD";
            return ShortStateLabel();
        }

        private string StatusForOpponent()
        {
            if (!_oppConnected) return "CONNECTING";
            if (_state == ModState.Running) return "LIVE";
            if (_oppReady) return "READY";
            return "LOADING";
        }

        private string ShortStateLabel()
        {
            switch (_state)
            {
                case ModState.Finished: return "DONE";
                case ModState.Error: return "ERROR";
                default: return _state.ToString().ToUpperInvariant();
            }
        }

        /// <summary>Chat is live whenever the game session is connected to the server.</summary>
        private bool ChatAvailable
        {
            get { return _net != null && _net.IsConnected; }
        }

        private bool SendChatLine(string text)
        {
            if (_net == null || !_net.IsConnected || string.IsNullOrEmpty(text))
                return false;
            return _net.Send(new ChatSend { Text = text });
        }

        private void FixedUpdate()
        {
            // Physics can step multiple times per rendered frame; pin at every
            // simulation step too so no FixedUpdate sees an unpinned rig.
            // Replay ghosts drain display-track poses one FixedUpdate at a time
            // (120 Hz samples kept in step with wall clock; no motor re-sim on clones).
            try
            {
                _spawnPin.PinTick();
                if (_playback != null && _playback.Started)
                    _playback.FixedTick();
                if (_challengeGhost != null && _challengeGhost.Started)
                    _challengeGhost.FixedTick();
                if (_spectate != null)
                    _spectate.FixedTick();
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("Runtime fixed update failed: " + ex);
            }
        }

        private void OnDestroy()
        {
            _spawnPin.StopPinning("runtime destroyed");
            if (_mirrorGhost != null)
            {
                _mirrorGhost.Destroy();
                _mirrorGhost = null;
            }
            ReleaseInput("runtime destroyed");
            DestroyOpponentGhost();
            if (_peerGhosts != null)
                _peerGhosts.DestroyAll();
            if (_playback != null)
            {
                _playback.Destroy();
                _playback = null;
            }
            if (_spectate != null)
            {
                _spectate.End();
                _spectate = null;
            }
            if (_challengeGhost != null)
            {
                _challengeGhost.Destroy();
                _challengeGhost = null;
            }
            if (_hud != null)
                _hud.Destroy();
            _watcher.NewSession -= OnNewSession;
            _sceneGate.GameSceneReady -= OnGameSceneReady;
            _sceneGate.GameSceneUnloaded -= OnGameSceneUnloaded;
            _sceneGate.Detach();
            StopNet();
            if (Instance == this)
                Instance = null;
        }

        // ---------- per-frame state machine ----------

        private void UpdateStateMachine(float now)
        {
            switch (_state)
            {
                case ModState.AwaitingScene:
                    // Spectate viewer: like offline replay, but multi-ghost with
                    // the viewer's own camera + input freeze (the spectator must
                    // not fall off the mountain while watching).
                    if (_spectate != null)
                    {
                        if (_sceneGate.IsInGame && _locator.Located)
                        {
                            if (_spectate.Begin(_locator))
                            {
                                FreezeInput();
                                Cursor.lockState = CursorLockMode.None;
                                Cursor.visible = true;
                                _hud.ClockText = "00:00.000";
                                // Transport UI lives in ViewControlsUi; keep strip off.
                                _hud.SetSpectateVisible(false);
                                _hud.SetInspectorVisible(_spectate.InspectorMode);
                                if (_spectate.InspectorMode)
                                    _hud.SetInspectorText(_spectate.InspectorPanelText);
                                _nextSpectateFileCheck = now + SpectateFileCheckSec;
                                _spectateEndFlashed = false;
                                SetState(ModState.Spectating);
                                _hud.StateText = "VIEW";
                                ShowCenterText("VIEW", 2f);
                                NmslPlugin.Log.LogInfo("view ghosts spawned (" + _spectate.Count
                                    + "); mode=" + _spectate.Mode + ".");
                            }
                            else
                            {
                                _spectate.End();
                                _spectate = null;
                                EndSession(ModState.Error, "", "View ghost spawn failed.");
                            }
                        }
                        break;
                    }
                    // Offline practice replay: no server — wait for Mian + player,
                    // spawn the ghost (with playback audio), take the camera onto
                    // the ghost, destroy the live local player.
                    if (_playback != null)
                    {
                        if (_sceneGate.IsInGame && _locator.Located)
                        {
                            if (_playback.Start(_locator))
                            {
                                if (_replayCamera == null)
                                    _replayCamera = new SpectatorCamera(NmslPlugin.Log);
                                if (_replayCamera.Take())
                                {
                                    _replayCamera.SnapTo(_playback.GhostPosition);
                                    _replayCamera.EnsureAudioListener();
                                }
                                LocalPlayerSuppressor.SuppressLivePlayers(NmslPlugin.Log);
                                FreezeInput();
                                _hud.OpponentText = _playback.PlayerName + " - "
                                    + HudOverlay.FormatMs(_playback.FinishTimeMs);
                                _hud.ClockText = "00:00.000";
                                _replayEndAt = -1f;
                                SetState(ModState.Replaying);
                                NmslPlugin.Log.LogInfo("replay ghost spawned; camera tracking; local player soft-hidden ("
                                    + _playback.FrameCount + " frames).");
                            }
                            else
                            {
                                EndSession(ModState.Error, "", "Replay ghost spawn failed.");
                            }
                        }
                        break;
                    }
                    // v5 free-roam: NO GameReady/countdown/freeze/pin/timer/
                    // recorder/finish detection. Menu auto-start already runs
                    // for AwaitingScene; the moment the mountain is open and
                    // the player located, start roaming.
                    if (_mode == GameMode.FreeRoam)
                    {
                        if (_sceneGate.IsInGame && _locator.Located
                            && _net != null && _net.IsConnected)
                            BeginRoaming(now);
                        break;
                    }
                    // Competitive load gate: mountain + player + net → enter WARMUP
                    // free-roam (not frozen). Recording starts only after GO.
                    if (!_gameReadySent && _sceneGate.IsInGame && _locator.Located
                        && _net != null && _net.IsConnected)
                    {
                        if (IsCompetitiveMode())
                        {
                            string blockReason = _rankedGuard.GetBlockReason();
                            if (blockReason != null)
                            {
                                BlockRankedSession(blockReason);
                                break;
                            }
                            string warnReason = _rankedGuard.GetWarnReason();
                            if (warnReason != null)
                            {
                                _hud.BannerText = "Integrity notice: " + warnReason + " (using it flags the run)";
                                NmslPlugin.Log.LogWarning("ranked integrity notice: " + warnReason);
                            }
                            // Brief locate settle only (no pin/freeze) so async
                            // load glitches don't arm GameReady mid-teleport.
                            if (_readyEligibleSince < 0f)
                            {
                                _readyEligibleSince = now;
                                _hud.BannerText = "Entering warmup…";
                            }
                            if (now - _readyEligibleSince < CompetitiveReadySettleSec)
                            {
                                _hud.BannerText = string.Format(CultureInfo.InvariantCulture,
                                    "Entering warmup… {0:0.0}s",
                                    CompetitiveReadySettleSec - (now - _readyEligibleSince));
                                break;
                            }
                        }
                        if (_net.Send(new GameReadyMsg()))
                        {
                            _gameReadySent = true;
                            _youReady = true;
                            BeginWarmup(now);
                            NmslPlugin.Log.LogInfo("Warmup free-roam: GameReady sent (no freeze/pin/recording).");
                        }
                    }
                    else if (!_gameReadySent && IsCompetitiveMode())
                    {
                        if (_readyEligibleSince >= 0f)
                        {
                            _readyEligibleSince = -1f;
                            _hud.BannerText = "Waiting for mountain…";
                        }
                        else if (_net != null && _net.IsConnected)
                            _hud.BannerText = _sceneGate.IsInGame
                                ? "Waiting for player…"
                                : "Waiting for mountain (auto New Game)…";
                    }
                    break;

                case ModState.Warmup:
                case ModState.Countdown: // legacy: no freeze; same free-practice rules
                    UpdateWarmup(now);
                    break;

                case ModState.Running:
                    UpdateRunning(now);
                    break;

                case ModState.Replaying:
                    UpdateReplaying(now);
                    break;

                case ModState.Spectating:
                    UpdateSpectating(now);
                    break;

                case ModState.Roaming:
                    UpdateRoaming(now);
                    break;
            }
        }

        /// <summary>
        /// Competitive free practice after GameReady: climb freely, no scoring / recording / win.
        /// Ctrl+R starts the real attempt. After <see cref="WarmupMaxSec"/> without start,
        /// ESC-style pause until Ctrl+R (no PauseInput freeze).
        /// </summary>
        private void BeginWarmup(float now)
        {
            if (_inputFrozen)
                ReleaseInput("enter warmup");
            if (GameEscPause.IsPaused)
                GameEscPause.Unpause(NmslPlugin.Log);
            _spawnPin.StopPinning("enter warmup");
            _recorder.Discard(); // never record warmup
            _runTimer.Reset();
            _runTimer.Start(); // stream clock only (not scored)
            _posSendAccum = 0f;
            _warmupStartedAt = now;
            _warmupDeadlinePaused = false;
            _hud.ClockText = "";
            SetState(ModState.Warmup);
            UpdateLoadSyncHud();
            _hud.BannerText = "Press Ctrl+R to start · free practice · "
                + ((int)WarmupMaxSec) + "s";
            ShowCenterText("Ctrl+R TO START", 3f);
            NmslPlugin.Log.LogInfo("Warmup free practice active (max "
                + WarmupMaxSec + "s); Ctrl+R starts scored run.");
        }

        private void UpdateWarmup(float now)
        {
            UpdateLoadSyncHud();

            // Ctrl+R starts the scored attempt (also works after deadline pause).
            if ((_chat == null || !_chat.IsComposing)
                && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                && Input.GetKeyDown(KeyCode.R))
            {
                OfficialStart("warmup Ctrl+R");
                return;
            }

            // Warmup deadline → ESC-style pause (no PauseInput / no forced start).
            if (_warmupStartedAt > 0f && !_warmupDeadlinePaused
                && now - _warmupStartedAt >= WarmupMaxSec)
            {
                _warmupDeadlinePaused = true;
                GameEscPause.Pause(NmslPlugin.Log);
                _hud.BannerText = "Time's up — press Ctrl+R to start";
                ShowCenterText("PRESS Ctrl+R", 0f);
                _centerTextClearAt = -1f;
                NmslPlugin.Log.LogInfo("Warmup deadline: paused until Ctrl+R start.");
            }
            else if (!_warmupDeadlinePaused && _warmupStartedAt > 0f)
            {
                float left = Mathf.Max(0f, WarmupMaxSec - (now - _warmupStartedAt));
                _hud.BannerText = "Press Ctrl+R to start · free practice · "
                    + Mathf.CeilToInt(left) + "s left";
            }

            if (GameEscPause.IsPaused)
                return; // frozen; no stream / no finish

            // Summit during warmup: teleport home, no win.
            if (_sceneGate.IsInGame && _locator.Located)
            {
                Vector2 pot = _locator.PotPos;
                if (pot.y >= RunTracker.FinishDetectAltitude
                    && pot.x >= FinishMinX && pot.x <= FinishMaxX)
                {
                    WarmupFakeFinishReset();
                    return;
                }
            }

            // Free play: stream pose for opponent ghost; no recorder.
            if (_sceneGate.IsInGame && _locator.Located
                && _net != null && _net.IsConnected
                && _mode == GameMode.Duel)
            {
                _posSendAccum += Time.unscaledDeltaTime;
                if (_posSendAccum >= _posSendInterval)
                {
                    _posSendAccum -= _posSendInterval;
                    if (_posSendAccum > _posSendInterval)
                        _posSendAccum = 0f;
                    Vector2 pot = _locator.PotPos;
                    Vector2 hammer = _locator.HammerPos;
                    _net.Send(new PosUpdate
                    {
                        T = (float)_runTimer.Elapsed.TotalSeconds,
                        PotX = pot.x,
                        PotY = pot.y,
                        PotRotDeg = _locator.PotRotDeg,
                        HammerX = hammer.x,
                        HammerY = hammer.y,
                    });
                }
            }
        }

        /// <summary>Warmup summit: no win — pin to spawn and keep practicing.</summary>
        private void WarmupFakeFinishReset()
        {
            NmslPlugin.Log.LogInfo("Warmup summit ignored — teleport to spawn.");
            _hud.BannerText = "Warmup only — press Ctrl+R to start for real";
            ShowCenterText("WARMUP — Ctrl+R", 2f);
            if (_locator.Located)
            {
                _spawnPin.StartPinning(NmslPlugin.Log, _locator, _tracker);
                for (int i = 0; i < 8; i++)
                    _spawnPin.PinTick();
                _spawnPin.StopPinning("warmup fake finish");
            }
            if (GameEscPause.IsPaused)
                GameEscPause.Unpause(NmslPlugin.Log);
            Time.timeScale = 1f;
            _tracker.Reset();
        }

        /// <summary>
        /// Ctrl+R from warmup/pause or mid-run soft-reset entry to scored Running.
        /// Uses the game climb timer (not a custom stopwatch). No 3-2-1 freeze.
        /// </summary>
        private void OfficialStart(string reason)
        {
            try
            {
                if (GameEscPause.IsPaused)
                    GameEscPause.Unpause(NmslPlugin.Log);
                if (_inputFrozen)
                    ReleaseInput("official start");

                // Intentional start reset (spawn pin), not a mid-air input freeze.
                if (_locator.Located)
                {
                    _spawnPin.StartPinning(NmslPlugin.Log, _locator, _tracker);
                    for (int i = 0; i < 5; i++)
                        _spawnPin.PinTick();
                    _spawnPin.StopPinning("official start");
                }

                GameClimbTimer.ArmAttemptZero(NmslPlugin.Log);
                _tracker.Reset();
                _finishSent = false;
                _abortSent = false;
                _spectatingAfterFinish = false;
                _leftGameSince = -1f;
                _warmupDeadlinePaused = false;
                _posSendAccum = 0f;
                _nextProgressTime = 0f;

                if (_net != null && _net.IsConnected)
                    _net.Send(new RunAttemptReset());

                _sessionLimitSec = _rules != null && _rules.TimeLimitSec > 0 ? _rules.TimeLimitSec : 0f;
                // Session cap starts at first official start only.
                if (!_sessionTimer.IsRunning)
                {
                    _sessionTimer.Reset();
                    _sessionTimer.Start();
                }
                _runTimer.Reset();
                _runTimer.Start(); // stream T

                _pendingDuelReplay = null;
                if (IsCompetitiveMode())
                {
                    if (_mode == GameMode.Duel && _recorder.Recording)
                    {
                        // Continuous duel tape if somehow already recording — match-start pin TELEPORT.
                        _recorder.NotifyTeleport();
                    }
                    else
                    {
                        if (_recorder.Recording)
                            _recorder.Discard();
                        _recorder.Begin(_mode, _playerName, ReplayRecorder.TapeTickHz);
                        // Begin already queues a first-tick TELEPORT (match-start pin).
                    }
                }
                else
                    _recorder.Discard();

                if (_challengeGhost != null && !_challengeGhostStarted)
                {
                    if (_challengeGhost.Start(_locator))
                    {
                        _challengeGhostStarted = true;
                        NmslPlugin.Log.LogInfo("challenge ghost playback started ("
                            + _challengeTargetName + ").");
                    }
                    else
                    {
                        _challengeGhost.Destroy();
                        _challengeGhost = null;
                    }
                }

                SetState(ModState.Running);
                _hud.BannerText = "GO · Ctrl+R reset attempt";
                _hud.ClockText = HudOverlay.FormatMs(0);
                ShowCenterText("GO", 1.2f);
                NmslPlugin.Log.LogInfo("OfficialStart (" + reason + ") — game climb timer armed.");
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("OfficialStart failed: " + ex);
            }
        }

        /// <summary>
        /// Enter the free-roam session (v5): the ranked guard runs WARN-ONLY
        /// (rooms are casual and unscored, so a modded state is surfaced on
        /// the HUD but never blocks), the stream clock starts (T = seconds
        /// since joining) and the roam HUD strip comes up. No input freeze,
        /// no spawn pin, no recorder.
        /// </summary>
        private void BeginRoaming(float now)
        {
            string block = _rankedGuard.GetBlockReason();
            string warn = _rankedGuard.GetWarnReason();
            string notice = block != null && warn != null ? block + "+" + warn : (block ?? warn);
            if (notice != null)
            {
                _hud.BannerText = "Integrity notice: " + notice + " (free roam is unscored)";
                NmslPlugin.Log.LogWarning("free roam integrity notice (warn-only): " + notice);
            }
            _runTimer.Reset();
            _runTimer.Start(); // stream clock: T = seconds since joining
            _posSendAccum = 0f;

            _nextRoamFileCheck = now + SpectateFileCheckSec;
            _hud.ClockText = ""; // free roam has no timer — also hides blank top rectangle
            _hud.SetTimerClusterVisible(false);
            _hud.SetRoamVisible(false);
            _hud.SetAltitudeBarVisible(true);
            SetState(ModState.Roaming);
            NmslPlugin.Log.LogInfo("free roam active: " + _roomLabel
                + ", collision " + (_roomCollision ? "ON" : "off")
                + ", stream " + (1f / _posSendInterval).ToString("0", CultureInfo.InvariantCulture)
                + " Hz.");
        }

        /// <summary>
        /// Roaming drive: exit on session-file deletion (platform leave; the
        /// server-disconnect exit lives in OnNetClosed), stream the local pose
        /// whenever the player is on the mountain (a restart or scene reload
        /// just pauses the stream until re-located - the clock keeps running),
        /// advance every peer ghost, refresh the legend at ~1 Hz.
        /// </summary>
        private void UpdateRoaming(float now)
        {
            if (now >= _nextRoamFileCheck)
            {
                _nextRoamFileCheck = now + SpectateFileCheckSec;
                if (!_watcher.AnySessionFilePresent())
                {
                    EndSession(ModState.Idle, "Left the room (session file removed).", "");
                    return;
                }
            }

            if (_sceneGate.IsInGame && _locator.Located
                && _net != null && _net.IsConnected)
            {
                _posSendAccum += Time.unscaledDeltaTime;
                if (_posSendAccum >= _posSendInterval)
                {
                    _posSendAccum -= _posSendInterval;
                    if (_posSendAccum > _posSendInterval)
                        _posSendAccum = 0f; // never burst after a frame hitch
                    Vector2 pot = _locator.PotPos;
                    Vector2 hammer = _locator.HammerPos;
                    _net.Send(new PosUpdate
                    {
                        T = (float)_runTimer.Elapsed.TotalSeconds,
                        PotX = pot.x,
                        PotY = pot.y,
                        PotRotDeg = _locator.PotRotDeg,
                        HammerX = hammer.x,
                        HammerY = hammer.y,
                    });
                }
            }

            _peerGhosts.Tick(Time.unscaledDeltaTime);
            // Multiplayer height bar: update every frame (smooth markers on HUD).
            UpdateMultiplayerHeightBar();
        }

        /// <summary>Right-edge altitude bar for free-roam peers (and duel opponent).</summary>
        private void UpdateMultiplayerHeightBar()
        {
            if (_hud == null)
                return;
            if (_mode == GameMode.FreeRoam)
            {
                _hud.SetAltitudeBarVisible(true);
                _hud.SetTimerClusterVisible(false);
                if (_sceneGate.IsInGame && _locator.Located)
                    _hud.SetLocalAltitude(_locator.PotPos.y, true);
                else
                    _hud.SetLocalAltitude(0f, false);
                float[] ys = new float[8];
                Color[] cols = new Color[8];
                int n = _peerGhosts.FillHeightMarkers(ys, cols);
                if (n < 8)
                {
                    // Trim arrays for SetPeerAltitudes by zeroing unused via count:
                    // SetPeerAltitudes uses array length — pass sized copies.
                    if (n == 0)
                    {
                        _hud.SetPeerAltitudes(null, null);
                    }
                    else
                    {
                        var yTrim = new float[n];
                        var cTrim = new Color[n];
                        for (int i = 0; i < n; i++)
                        {
                            yTrim[i] = ys[i];
                            cTrim[i] = cols[i];
                        }
                        _hud.SetPeerAltitudes(yTrim, cTrim);
                    }
                }
                else
                    _hud.SetPeerAltitudes(ys, cols);
                return;
            }
            if (_mode == GameMode.Duel && (_state == ModState.Running || _state == ModState.Warmup
                || _state == ModState.Countdown))
            {
                _hud.SetAltitudeBarVisible(true);
            }
        }

        /// <summary>Legacy roam strip updater (strip is off; kept for diagnostics).</summary>
        private void UpdateRoamHud()
        {
            // no-op UI strip — room name lives on hold-Tab
        }

        /// <summary>
        /// Spectating drive: ESC / session-file deletion exit, then delegate the
        /// frame to SpectateSession (keys, master clock, ghosts, camera) and
        /// mirror its state onto the HUD. "END" flashes once when every ghost
        /// has finished (the session auto-pauses there; R restarts).
        /// </summary>
        private void UpdateSpectating(float now)
        {
            if (_spectate == null)
            {
                SetState(ModState.Idle);
                return;
            }
            const string sessionName = "View";
            // ESC must open the game's pause menu — do NOT tear down view.
            // Exit only when the platform deletes the session file (or user leaves).
            if (now >= _nextSpectateFileCheck)
            {
                _nextSpectateFileCheck = now + SpectateFileCheckSec;
                if (!_watcher.AnySessionFilePresent())
                {
                    EndSession(ModState.Idle, sessionName + " ended (session file removed).", "");
                    return;
                }
            }
            bool canRespawn = _sceneGate.IsInGame && _locator.Located;
            float dt = GamePause.IsMenuPaused(_locator) ? 0f : Time.unscaledDeltaTime;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            _spectate.Tick(dt, canRespawn, _locator);
            _hud.ClockText = HudOverlay.FormatClock(TimeSpan.FromSeconds(_spectate.Clock));
            _hud.StateText = "VIEW";
            _hud.SetSpectateVisible(false);
            if (_spectate.InspectorMode)
            {
                _hud.SetInspectorVisible(true);
                _hud.SetInspectorText(_spectate.InspectorPanelText);
            }
            else
                _hud.SetInspectorVisible(false);
            if (_spectate.Ended)
            {
                if (!_spectateEndFlashed)
                {
                    _spectateEndFlashed = true;
                    ShowCenterText("END", 4f);
                }
            }
            else
            {
                _spectateEndFlashed = false;
            }
        }

        private void UpdateReplaying(float now)
        {
            if (_playback == null)
            {
                SetState(ModState.Idle);
                return;
            }
            if (!_playback.GhostAlive)
            {
                // Never tear down during ESC pause — menu can briefly desync refs.
                if (GamePause.IsMenuPaused(_locator))
                    return;
                // Scene reload killed the ghost — if a live player came back, re-clone.
                if (_sceneGate.IsInGame && _locator.Located && _playback.RespawnGhost(_locator))
                {
                    LocalPlayerSuppressor.DestroyLivePlayers(NmslPlugin.Log);
                    if (_replayCamera != null)
                    {
                        if (_replayCamera.Lost)
                            _replayCamera.AbandonLost();
                        if (!_replayCamera.Active)
                            _replayCamera.Take();
                        _replayCamera.SnapTo(_playback.GhostPosition);
                    }
                    NmslPlugin.Log.LogInfo("replay ghost respawned after scene reload.");
                }
                else
                {
                    EndSession(ModState.Idle, "Replay ended (ghost destroyed).", "");
                    return;
                }
            }
            // ESC pause menu: hold the replay clock; never destroy the session.
            float dt = GamePause.IsMenuPaused(_locator) ? 0f : Time.unscaledDeltaTime;
            _playback.Tick(dt);
            if (_replayCamera != null)
            {
                if (_replayCamera.Lost)
                {
                    // Pause menu can briefly orphan camera refs — re-acquire, don't end replay.
                    _replayCamera.AbandonLost();
                    _replayCamera.Take();
                }
                if (_replayCamera.Active)
                    _replayCamera.FollowTick(dt, _playback.GhostPosition);
            }
            _hud.ClockText = HudOverlay.FormatClock(TimeSpan.FromSeconds(_playback.Clock));
            _hud.SetOpponent(_playback.PlayerName, _playback.GhostAltitude, true);
            if (!_playback.Finished)
                return;
            if (_replayEndAt < 0f)
            {
                _replayEndAt = now + ReplayEndLingerSec;
                ShowCenterText("REPLAY END", ReplayEndLingerSec);
                NmslPlugin.Log.LogInfo("replay playback finished (" + _playback.FrameCount
                    + " frames); ghost despawns in " + (int)ReplayEndLingerSec + " s.");
                return;
            }
            if (now >= _replayEndAt)
            {
                string text = "Replay done: " + _playback.PlayerName + " "
                    + HudOverlay.FormatMs(_playback.FinishTimeMs);
                EndSession(ModState.Idle, text, ""); // destroys the ghost, consumes the session
            }
        }

        private void UpdateRunning(float now)
        {
            // Post-finish duel spectate: follow opponent ghost; no local finish again.
            if (_spectatingAfterFinish)
            {
                UpdatePostFinishSpectate(now);
                return;
            }

            // Ctrl+R: free competitive reset. Works whenever racing (chat closed).
            if ((_chat == null || !_chat.IsComposing)
                && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                && Input.GetKeyDown(KeyCode.R)
                && !_finishSent && !_abortSent
                && !_spectatingAfterFinish)
            {
                CompetitiveSoftReset();
            }

            // Climb clock = game/modpack timer (timeSinceLevelLoad − timeReset + fastStart).
            _hud.ClockText = HudOverlay.FormatMs(GameClimbTimer.CommunityElapsedMs(NmslPlugin.Log));
            if (_sessionLimitSec > 0f && _sessionTimer.IsRunning)
            {
                double remain = _sessionLimitSec - _sessionTimer.Elapsed.TotalSeconds;
                if (remain <= 0 && !_finishSent)
                {
                    AbortRun("time_limit");
                    return;
                }
                // Live "session cap left" while still racing (post-finish uses its own banner).
                if (!_finishSent && !_spectatingAfterFinish)
                {
                    _hud.BannerText = "Session "
                        + HudOverlay.FormatClock(TimeSpan.FromSeconds(Math.Max(0, remain)))
                        + " left · Ctrl+R reset attempt";
                }
            }

            // Leaving the mountain for >30 s aborts the run. A quick restart does
            // not: Mian -> Mian reloads re-acquire refs while the timer keeps
            // running and MaxAltitude is kept (restart = legit reset-to-bottom).
            if (!_sceneGate.IsInGame)
            {
                if (_leftGameSince < 0f)
                {
                    _leftGameSince = now;
                    NmslPlugin.Log.LogInfo("Left the mountain mid-run; aborting in "
                        + (int)LeftGameAbortSec + " s unless the scene returns.");
                }
                else if (now - _leftGameSince >= LeftGameAbortSec)
                {
                    AbortRun("left_game");
                }
                return;
            }
            if (_leftGameSince >= 0f)
            {
                _leftGameSince = -1f;
                NmslPlugin.Log.LogInfo("Back on the mountain; run continues.");
            }

            if (!_locator.Located)
                return;

            Vector2 pot = _locator.PotPos;
            Vector2 hammer = _locator.HammerPos;
            _tracker.Sample(pot.y);

            // Replay recording samples on PlayerControl.FixedUpdate (motors), not here.

            // PRIMARY finish signal: the community finish line - the modpack's
            // "Space" split rect (x 0..200), detected at y >= 468 because the
            // ending cutscene was observed grabbing the pot at 469.7 - just under
            // the 470 split (see RunTracker.FinishDetectAltitude).
            if (pot.y >= RunTracker.FinishDetectAltitude && pot.x >= FinishMinX && pot.x <= FinishMaxX)
            {
                FinishRun("altitude line (y>=468)");
                return;
            }

            bool connected = _net != null && _net.IsConnected;
            if (!connected)
                return;

            if (_mode == GameMode.Duel)
            {
                _posSendAccum += Time.unscaledDeltaTime;
                if (_posSendAccum >= _posSendInterval)
                {
                    _posSendAccum -= _posSendInterval;
                    if (_posSendAccum > _posSendInterval)
                        _posSendAccum = 0f; // never burst after a frame hitch
                    _net.Send(new PosUpdate
                    {
                        T = (float)_runTimer.Elapsed.TotalSeconds,
                        PotX = pot.x,
                        PotY = pot.y,
                        PotRotDeg = _locator.PotRotDeg,
                        HammerX = hammer.x,
                        HammerY = hammer.y,
                    });
                }
            }

            if ((_mode == GameMode.Duel || _mode == GameMode.Speedrun) && now >= _nextProgressTime)
            {
                _nextProgressTime = now + ProgressSendInterval;
                _net.Send(new ProgressUpdate
                {
                    MaxAltitude = _tracker.MaxAltitude,
                    ZoneIndex = (byte)_tracker.MaxZoneIndex,
                });
            }
        }

        private void UpdateAltitudeHud()
        {
            if (_mode == GameMode.FreeRoam)
            {
                // Free roam uses UpdateMultiplayerHeightBar every roam frame.
                return;
            }
            if (!_sceneGate.IsInGame || !_locator.Located)
            {
                _hud.AltitudeText = "";
                _hud.SetLocalAltitude(0f, false);
                return;
            }
            float y = _locator.PotPos.y;
            _hud.SetLocalAltitude(y, true);
            _hud.SetAltitudeBarVisible(true);
            string text = string.Format(CultureInfo.InvariantCulture, "Alt: {0:0.0} ({1})",
                y, RunTracker.ZoneNameFor(RunTracker.ZoneIndexFor(y)));
            if (_tracker.HasSample)
                text += string.Format(CultureInfo.InvariantCulture, " | max {0:0.0}", _tracker.MaxAltitude);
            _hud.AltitudeText = text;
        }

        private void UpdateDiagnostics(float now)
        {
            if (NmslPlugin.AltitudeLog == null || !NmslPlugin.AltitudeLog.Value)
                return;
            if (!_sceneGate.IsInGame || !_locator.Located || now < _nextDiagTime)
                return;
            _nextDiagTime = now + DiagIntervalSec;
            Vector2 pot = _locator.PotPos;
            Vector2 hammer = _locator.HammerPos;
            NmslPlugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "diag: scene=Mian located=True pot=({0:0.0}, {1:0.0}) rot={2:0.0} hammer=({3:0.0}, {4:0.0}) zone={5}",
                pot.x, pot.y, _locator.PotRotDeg, hammer.x, hammer.y,
                RunTracker.ZoneNameFor(RunTracker.ZoneIndexFor(pot.y))));
        }

        private void UpdateCenterText(float now)
        {
            if (_centerTextClearAt >= 0f && now >= _centerTextClearAt)
            {
                _centerTextClearAt = -1f;
                _hud.CenterText = "";
            }
        }

        /// <summary>
        /// Diagnostics.GhostMirrorTest: while idle in the mountain, a ghost
        /// shadows the live player 1:1 (same pot/hammer sample the recorder
        /// would write). Any visible offset between ghost and player IS the
        /// pose-application error; the residual is also logged once per second.
        /// </summary>
        private void UpdateMirrorTest(float now)
        {
            bool wanted = NmslPlugin.GhostMirrorTest != null && NmslPlugin.GhostMirrorTest.Value
                && _state == ModState.Idle && _sceneGate.IsInGame && _locator.Located;
            if (!wanted)
            {
                if (_mirrorGhost != null && _mirrorGhost.Active)
                {
                    _mirrorGhost.Destroy();
                    NmslPlugin.Log.LogInfo("mirror test ghost destroyed.");
                }
                return;
            }
            if (_mirrorGhost == null)
                _mirrorGhost = new GhostRenderer(NmslPlugin.Log);
            if (!_mirrorGhost.Active)
            {
                if (!_mirrorGhost.Spawn(_locator))
                    return;
                NmslPlugin.Log.LogInfo("mirror test ghost spawned; it should overlap the player exactly.");
            }
            Vector2 pot = _locator.PotPos;
            Vector2 hammer = _locator.HammerPos;
            _mirrorGhost.PushPose(now, new LivePose
            {
                PotX = pot.x,
                PotY = pot.y,
                PotRotDeg = _locator.PotRotDeg,
                HammerX = hammer.x,
                HammerY = hammer.y,
            });
            _mirrorGhost.Tick(now);
            if (now >= _nextMirrorLogTime)
            {
                _nextMirrorLogTime = now + 1f;
                Vector2 rootDelta = _mirrorGhost.RootPos - pot;
                Vector2 tipDelta = _mirrorGhost.TipPos - hammer;
                NmslPlugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "mirror: rootDelta=({0:0.000}, {1:0.000}) tipDelta=({2:0.000}, {3:0.000})",
                    rootDelta.x, rootDelta.y, tipDelta.x, tipDelta.y));
            }
        }

        // ---------- scene / player events ----------

        private void OnGameSceneReady()
        {
            // 2 frames after Mian loads (the MP mod's proven object-availability delay).
            if (_locator.TryLocate())
                OnPlayerAcquired();
        }

        private void OnGameSceneUnloaded()
        {
            _locator.Clear();
            NmslPlugin.Log.LogInfo("Mountain scene unloaded; player refs cleared.");
        }

        private void OnPlayerAcquired()
        {
            // A freshly loaded PlayerControl is never frozen; if the scene
            // reloaded while a freeze was pending (AwaitingReady/Countdown), the
            // per-frame re-assert in Update restores it - just log the fact here.
            if (_inputFrozen)
                NmslPlugin.Log.LogInfo("Player re-acquired while frozen; freeze re-asserts every frame.");
            _spawnPin.OnRelocated(_locator); // re-capture bodies if pinning across a reload
        }

        // ---------- session lifecycle ----------

        private void OnNewSession(SessionInfo info)
        {
            StopNet(); // a newer session always replaces the current one
            ReleaseInput("new session");
            _menuStarter.Reset();
            _hud.SetOpponent("", 0f, false);
            _session = info;
            _mode = info.Mode;
            _rules = new MatchRules();
            _opponentName = "Opponent";
            _playerName = info.PlayerName ?? "";
            AvatarArt.LoadLocalCustomAvatar(_playerName);
            _contextId = info.ContextId ?? "";
            _yourElo = 0;
            _yourDivision = "";
            _oppElo = 0;
            _oppDivision = "";
            _rttMs = -1;
            _roomTabPlayers.Clear();
            if (_tablist != null)
                _tablist.Clear();
            _runTimer.Reset();
            _tracker.Reset();
            _recorder.Discard();
            _pendingDuelReplay = null;
            DestroyOpponentGhost();
            if (_playback != null)
            {
                _playback.Destroy();
                _playback = null;
            }
            _replayEndAt = -1f;
            if (_spectate != null)
            {
                _spectate.End();
                _spectate = null;
            }
            _spectateEndFlashed = false;
            _hud.SetSpectateVisible(false);
            _hud.SetSpectateStatus("");
            _hud.SetInspectorVisible(false);
            _hud.SetInspectorText("");
            _peerGhosts.DestroyAll();
            _roomCollision = false;
            _roomLabel = "";
            _hud.SetRoamVisible(false);
            _hud.SetRoamStatus("");
            _hud.SetRoamLegend(null, null);
            _challengeSession = false;
            _challengeId = -1;
            if (_challengeGhost != null)
            {
                _challengeGhost.Destroy();
                _challengeGhost = null;
            }
            _challengeGhostStarted = false;
            _challengeTargetName = "Challenger";
            _challengeTargetTimeMs = -1;
            _awaitSpeedrunAck = false;
            _awaitChallengeResult = false;
            _challengeEndGrace = -1f;
            _speedrunResultText = "";
            _challengeResultText = "";
            _uploadAckPending = false;
            _endPending = false;
            _gameReadySent = false;
            _readyEligibleSince = -1f;
            _oppConnected = false;
            _youReady = false;
            _oppReady = false;
            _readyTimeoutSecRemain = 0;
            _finishSent = false;
            _abortSent = false;
            _leftGameSince = -1f;
            _posSendAccum = 0f;
            _nextProgressTime = 0f;
            _centerTextClearAt = -1f;
            _hud.OpponentText = "";
            _hud.ClockText = "";
            _hud.AltitudeText = "";
            _hud.BannerText = "";
            _hud.ResultText = "";
            _hud.ErrorText = "";
            _hud.CenterText = "";
            SetState(ModState.SessionSeen);

            // Speedrun session bound to a challenge: ContextId "challenge:<id>|<fileName>".
            // The run itself is a NORMAL competitive speedrun (server drives
            // countdown/GO; recording, finish detection and upload unchanged -
            // ReplayUpload still targets the HelloAck ContextId, never this raw
            // one). The challenge extras: the challenger's ghost, the TARGET
            // HUD line and the ChallengeResultMsg verdict.
            if (info.Mode == GameMode.Speedrun && IsChallengeContext(_contextId))
            {
                string payload = _contextId.Substring(ChallengeContextPrefix.Length);
                int sep = payload.IndexOf('|');
                string idPart = (sep >= 0 ? payload.Substring(0, sep) : payload).Trim();
                string filePart = sep >= 0 ? payload.Substring(sep + 1).Trim() : "";
                if (!long.TryParse(idPart, NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out _challengeId))
                    _challengeId = -1;
                _challengeSession = true;
                if (filePart.Length > 0)
                {
                    try
                    {
                        _challengeGhost = ReplayPlayback.TryLoad(NmslPlugin.Log, ReplaysDir,
                            Path.GetFileName(filePart));
                    }
                    catch (Exception ex)
                    {
                        NmslPlugin.Log.LogWarning("challenge ghost load failed ("
                            + filePart + "): " + ex.Message);
                        _challengeGhost = null;
                    }
                }
                if (_challengeGhost != null)
                {
                    string ghostName = _challengeGhost.PlayerName;
                    if (!string.IsNullOrEmpty(ghostName) && ghostName != "Replay")
                        _challengeTargetName = ghostName;
                    _challengeTargetTimeMs = _challengeGhost.FinishTimeMs;
                }
                else
                {
                    // A missing/corrupt ghost file must never block the run.
                    NmslPlugin.Log.LogWarning("challenge ghost replay unavailable ("
                        + filePart + "); racing without a ghost.");
                }
                _hud.OpponentText = ChallengeTargetLine();
                NmslPlugin.Log.LogInfo("challenge session: id=" + _challengeId
                    + " ghost=" + (_challengeGhost != null ? filePart : "none")
                    + " target=" + _challengeTargetName + " "
                    + HudOverlay.FormatMs(_challengeTargetTimeMs) + ".");
            }

            // Unified View: view: / legacy inspect: / spectate: / replay:
            if (info.Mode == GameMode.Practice
                && TryParseViewContext(info.ContextId, out string[] viewFiles, out SpectateSession.ViewMode viewMode))
            {
                var view = new SpectateSession(NmslPlugin.Log, viewMode);
                int loaded = view.LoadReplays(ReplaysDir, viewFiles);
                if (loaded == 0)
                {
                    view.End();
                    EndSession(ModState.Error, "", "View load failed: no loadable replays.");
                    return;
                }
                _spectate = view;
                _hud.ConnectionText = "View: " + loaded + (loaded == 1 ? " replay" : " replays");
                SetState(ModState.AwaitingScene);
                NmslPlugin.Log.LogInfo("view session: mode=" + viewMode + ", "
                    + loaded + "/" + viewFiles.Length + " replay(s); waiting for scene Mian.");
                return;
            }

            SetState(ModState.Connecting);
            _hud.ConnectionText = "Connecting to " + info.ServerHost + ":" + info.ServerPort + "...";
            _net = new NetClient(NmslPlugin.Log, _mainThread, info);
            _net.Opened += OnNetOpened;
            _net.MessageReceived += OnNetMessage;
            _net.Closed += OnNetClosed;
            _net.Start();
        }

        private void OnNetOpened()
        {
            _hud.ConnectionText = "Connected (authenticating...)";
        }

        private void OnNetClosed(string reason)
        {
            _runTimer.Stop();
            ReleaseInput("connection lost"); // never leave the player frozen

            // v5 free-roam: any lost link is an instant leave (rooms have no
            // reconnect grace; the server removes the member on disconnect) -
            // despawn peers and go back to Idle, never Error.
            if (_mode == GameMode.FreeRoam)
            {
                NmslPlugin.Log.LogInfo("room link closed: " + reason);
                EndSession(ModState.Idle, "Left the room (" + reason + ").", "");
                return;
            }

            // The match already ended and we were only holding the teardown for
            // the replay upload ack - the server dropping the link now is the
            // expected end of the exchange, not an error.
            if (_endPending)
            {
                _endPending = false;
                _uploadAckPending = false;
                NmslPlugin.Log.LogInfo("link closed while awaiting replay upload ack; finishing session.");
                EndSession(_endPendingState, _endPendingResult, _endPendingError);
                return;
            }

            // A dropped link ends the run: finalize + save the recording (upload
            // is impossible without a connection).
            FinalizeReplayOnRunEnd(-1);
            StopNet();
            _hud.ConnectionText = "Offline";
            _hud.ErrorText = reason;
            SetState(ModState.Error);
            NmslPlugin.Log.LogWarning("Session link closed: " + reason);
        }

        private void OnNetMessage(IMessage msg)
        {
            switch (msg.Type)
            {
                case MsgType.GameHelloAck: HandleHelloAck((GameHelloAck)msg); break;
                case MsgType.MatchLoadStatus: HandleMatchLoadStatus((MatchLoadStatus)msg); break;
                case MsgType.CountdownStart: HandleCountdown((CountdownStart)msg); break;
                case MsgType.Go: HandleGo(); break;
                case MsgType.MatchEnd: HandleMatchEnd((MatchEnd)msg); break;
                case MsgType.SpeedrunResultAck: HandleSpeedrunResult((SpeedrunResultAck)msg); break;
                case MsgType.ChallengeResult: HandleChallengeResult((ChallengeResultMsg)msg); break;
                case MsgType.ServerNotice: HandleServerNotice((ServerNotice)msg); break;
                case MsgType.ChatMessage: HandleChatMessage((ChatMessage)msg); break;
                case MsgType.Error: HandleError((ErrorMsg)msg); break;

                case MsgType.OpponentProgress: HandleOpponentProgress((OpponentProgress)msg); break;
                case MsgType.OpponentFinished: HandleOpponentFinished((OpponentFinished)msg); break;
                case MsgType.RunFinishedAck: HandleRunFinishedAck((RunFinishedAck)msg); break;

                case MsgType.ReplayUploadAck: HandleReplayUploadAck((ReplayUploadAck)msg); break;

                case MsgType.RoomRoster: HandleRoomRoster((RoomRoster)msg); break;
                case MsgType.RoomPeerPos: HandleRoomPeerPos((RoomPeerPos)msg); break;
                case MsgType.RoomPeerLeft: HandleRoomPeerLeft((RoomPeerLeft)msg); break;

                case MsgType.Pong:
                    HandlePong((Pong)msg);
                    break;
                case MsgType.OpponentPos:
                    HandleOpponentPos((OpponentPos)msg);
                    break;

                default:
                    NmslPlugin.Log.LogDebug("Unhandled message: " + msg.Type);
                    break;
            }
        }

        // ---------- message handlers ----------

        private void HandleHelloAck(GameHelloAck ack)
        {
            if (!ack.Ok)
            {
                // Free roam has no reconnect grace server-side: a rejected
                // (re-)hello just means the room membership is gone - a clean
                // exit to Idle, not an error.
                if (_mode == GameMode.FreeRoam)
                {
                    EndSession(ModState.Idle, "Left the room (" + ack.Error + ").", "");
                    return;
                }
                EndSession(ModState.Error, "", "Server rejected hello: " + ack.Error);
                return;
            }
            _mode = ack.Mode;
            _rules = ack.Rules ?? new MatchRules();
            // Speedrun (and challenge) always stream at 120 Hz for tight ghost fidelity.
            if (_mode == GameMode.Speedrun)
                _rules.PosRateHz = 120;
            // v4 stream rate: clamp to [10, 120] Hz; 0 (old server) = legacy 20.
            // Replay recording uses the same rate (see EffectivePosRateHz / ReplayRecorder.Begin).
            float rate = EffectivePosRateHz();
            _posSendInterval = 1f / rate;
            _oppGhostDelaySec = Mathf.Max(0.05f, 2.5f / rate);
            _opponentName = string.IsNullOrEmpty(ack.OpponentName) ? "Opponent" : ack.OpponentName;
            if (!string.IsNullOrEmpty(ack.YourName))
                _playerName = ack.YourName;
            // Bind staged custom PNG (client copies local_avatar.png on launch).
            AvatarArt.LoadLocalCustomAvatar(_playerName);
            if (!string.IsNullOrEmpty(ack.ContextId))
                _contextId = ack.ContextId; // ReplayUpload targets this context
            _yourElo = ack.YourElo;
            _yourDivision = ack.YourDivision ?? "";
            _oppElo = ack.OpponentElo;
            _oppDivision = ack.OpponentDivision ?? "";
            string status = "Connected: " + ack.Mode
                + (string.IsNullOrEmpty(ack.OpponentName) ? "" : " vs " + ack.OpponentName);
            _hud.ConnectionText = status;
            _hud.OpponentText = string.IsNullOrEmpty(ack.OpponentName) ? "" : ack.OpponentName;
            if (_challengeSession)
                _hud.OpponentText = ChallengeTargetLine(); // ghost-race: the target is the "opponent"
            NmslPlugin.Log.LogInfo(status + " (context " + ack.ContextId + ", countdown "
                + _rules.CountdownSec + " s, limit " + _rules.TimeLimitSec + " s).");

            // v5 free-roam room session: ContextId is the room id. None of the
            // competitive machinery runs - UpdateStateMachine starts Roaming as
            // soon as the mountain is open and the player is located.
            if (_mode == GameMode.FreeRoam)
            {
                _roomCollision = _rules.CollisionEnabled; // v6 proper field
                // The frozen HelloAck has no room-name field (OpponentName is
                // specified empty in FreeRoam), so a non-empty OpponentName is
                // treated as an optional room label with the room id from
                // ContextId as the fallback.
                // Server puts the live room display name in OpponentName for FreeRoam.
                _roomLabel = string.IsNullOrEmpty(ack.OpponentName)
                    ? ("Room " + _contextId)
                    : ack.OpponentName;
                _peerGhosts.Configure(_roomCollision, _oppGhostDelaySec);
                _hud.OpponentText = "";
                if (_state == ModState.Roaming)
                {
                    // The net client reconnected and the server re-acked while the
                    // roam is live: keep peers and the stream clock untouched.
                    NmslPlugin.Log.LogInfo("reconnected while roaming; stream resumes.");
                    return;
                }
                _gameReadySent = true; // free roam never sends GameReady
                _hud.ClockText = "";
                SetState(ModState.AwaitingScene);
                NmslPlugin.Log.LogInfo("free roam session: " + _roomLabel + ", collision "
                    + (_roomCollision ? "ON" : "off") + "; waiting for scene Mian.");
                return;
            }

            if (_state == ModState.Running || (_state == ModState.Finished && (_finishSent || _abortSent)))
            {
                // The net client reconnected mid-run and the server re-acked our
                // hello. Keep the live run (timer, finish detection) instead of
                // resetting to AwaitingScene; full reconnect grace is phase 13.
                // No freeze and no spawn teleport on this path - yanking a live
                // run back to the plateau would destroy legitimate progress.
                NmslPlugin.Log.LogInfo("Reconnected mid-run; keeping state " + _state
                    + " (spawn reset skipped: mid-run reconnect).");
                return;
            }

            // GameReady is gated on scene "Mian" + located player (UpdateStateMachine),
            // where Duel/Speedrun sessions also freeze input and reset to spawn first.
            // If the game is already sitting on the mountain, this fires next frame.
            _gameReadySent = false;
            _readyEligibleSince = -1f;
            _youReady = false;
            _oppReady = false;
            _oppConnected = false;
            _readyTimeoutSecRemain = 0;
            _hud.ClockText = "";
            _hud.BannerText = IsCompetitiveMode()
                ? "Connected — waiting for mountain…"
                : "";
            SetState(ModState.AwaitingScene);
        }

        private void HandleMatchLoadStatus(MatchLoadStatus msg)
        {
            _oppConnected = msg.OpponentConnected;
            _youReady = msg.YouReady;
            _oppReady = msg.OpponentReady;
            _readyTimeoutSecRemain = msg.ReadyTimeoutSecRemaining;
            if (_state == ModState.Warmup || _state == ModState.AwaitingScene)
                UpdateLoadSyncHud();
            NmslPlugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "MatchLoadStatus: youReady={0} oppConnected={1} oppReady={2} timeout={3}s",
                msg.YouReady, msg.OpponentConnected, msg.OpponentReady, msg.ReadyTimeoutSecRemaining));
        }

        private void HandlePong(Pong pong)
        {
            // Server echoes the client Ping stamp (UnixMs) so RTT = now - stamp.
            if (pong == null || pong.UnixMs <= 0)
                return;
            long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            long rtt = now - pong.UnixMs;
            if (rtt >= 0 && rtt < 60_000)
                _rttMs = (int)rtt;
        }

        /// <summary>
        /// HUD during competitive warmup (free-roam while peers load).
        /// </summary>
        private void UpdateLoadSyncHud()
        {
            if (_mode == GameMode.Speedrun)
            {
                _hud.BannerText = _youReady
                    ? "Warmup — free roam until start"
                    : "Loading…";
                return;
            }
            if (_mode != GameMode.Duel)
                return;

            if (!_youReady)
            {
                _hud.BannerText = "Warmup loading…";
                return;
            }
            if (!_oppConnected)
            {
                string t = _readyTimeoutSecRemain > 0 ? " (" + _readyTimeoutSecRemain + "s)" : "";
                _hud.BannerText = "Warmup free-roam — waiting for opponent to connect" + t;
                _hud.OpponentText = _opponentName + " — connecting…";
                return;
            }
            if (!_oppReady)
            {
                string t = _readyTimeoutSecRemain > 0 ? " (" + _readyTimeoutSecRemain + "s)" : "";
                _hud.BannerText = "Warmup free-roam — waiting for opponent to load" + t;
                _hud.OpponentText = _opponentName + " — loading…";
                return;
            }
            _hud.BannerText = "Everyone loaded — force reset starting…";
            _hud.OpponentText = _opponentName + " — ready";
        }

        private void HandleCountdown(CountdownStart msg)
        {
            // Legacy server message: ignore freeze/countdown. Stay in free warmup.
            NmslPlugin.Log.LogInfo("CountdownStart ignored (client-driven Ctrl+R start).");
            if (_state != ModState.Running && _state != ModState.Warmup)
                BeginWarmup(Time.realtimeSinceStartup);
            if (_mode == GameMode.Duel && !string.IsNullOrEmpty(_opponentName))
                _hud.OpponentText = _opponentName + " — ready";
        }

        private void HandleGo()
        {
            // Legacy forced GO: if we are still in warmup, do NOT auto-start (user
            // must Ctrl+R). Only release any leftover pin/freeze.
            _spawnPin.StopPinning("legacy Go");
            if (_inputFrozen)
                ReleaseInput("legacy Go");
            if (GameEscPause.IsPaused)
                GameEscPause.Unpause(NmslPlugin.Log);
            if (_state == ModState.Warmup || _state == ModState.Countdown)
            {
                NmslPlugin.Log.LogInfo("GoMsg ignored while warmup — press Ctrl+R to start.");
                _hud.BannerText = "Press Ctrl+R to start · free practice";
                return;
            }
            NmslPlugin.Log.LogInfo("GoMsg (already running or idle).");
        }

        private void HandleOpponentPos(OpponentPos msg)
        {
            // Ghost during warmup free-roam, countdown, and the live race.
            if (_mode != GameMode.Duel || !_rules.GhostVisible)
                return;
            if (_state != ModState.Running && _state != ModState.Warmup && _state != ModState.Countdown)
                return;
            if (!_sceneGate.IsInGame || !_locator.Located)
                return;
            if (_oppGhost == null)
                _oppGhost = new GhostRenderer(NmslPlugin.Log, tint: null, physicalColliders: false);
            if (!_oppGhost.Active)
            {
                // First sample (or the scene reload destroyed the clone): spawn.
                if (!_oppGhost.Spawn(_locator))
                    return;
                _oppClock = msg.T - _oppGhostDelaySec;
                _oppNewestT = -1f;
                NmslPlugin.Log.LogInfo("live opponent ghost spawned (" + _opponentName + ").");
            }
            // Stream restart (opponent Ctrl+R soft-reset rewinds run-timer T): drop the
            // stale buffer and snap the playback clock behind the new stream.
            // Mirrors PeerGhosts.OnPeerPos so PushPose does not drop rewound samples.
            if (_oppNewestT >= 0f && msg.T + 1f < _oppNewestT)
            {
                _oppGhost.ClearPoses();
                _oppClock = msg.T - _oppGhostDelaySec;
                _oppNewestT = -1f;
                NmslPlugin.Log.LogInfo("opponent stream reset; playback clock re-anchored.");
            }
            if (msg.T > _oppNewestT)
                _oppNewestT = msg.T;
            _oppGhost.PushPose(msg.T, new LivePose
            {
                PotX = msg.PotX,
                PotY = msg.PotY,
                PotRotDeg = msg.PotRotDeg,
                HammerX = msg.HammerX,
                HammerY = msg.HammerY,
            });
        }

        /// <summary>Advance the live opponent ghost on its smoothed delayed clock.</summary>
        private void UpdateOpponentGhost()
        {
            if (_oppGhost == null || !_oppGhost.Active || _oppNewestT < 0f)
                return;
            if (_state != ModState.Running && _state != ModState.Finished
                && _state != ModState.Warmup && _state != ModState.Countdown)
            {
                DestroyOpponentGhost();
                return;
            }
            _oppClock += Time.unscaledDeltaTime;
            float target = _oppNewestT - _oppGhostDelaySec;
            float drift = target - _oppClock;
            // hard snap on gross drift (reconnect, long hitch), gentle pull otherwise
            if (Mathf.Abs(drift) > 0.5f)
                _oppClock = target;
            else
                _oppClock += drift * 0.1f;
            _oppGhost.Tick(_oppClock);
        }

        private void DestroyOpponentGhost()
        {
            if (_oppGhost != null)
                _oppGhost.Destroy();
            _oppNewestT = -1f;
            _oppClock = -1f;
        }

        /// <summary>
        /// Advance the challenge ghost on the run clock (absolute slaving to the
        /// run timer, so restarts and hitches can never desync it) and feed the
        /// HUD opponent altitude marker. Runs its own ReplayPlayback instance -
        /// never the _oppGhost duel slot (see the field block for the rationale).
        /// </summary>
        private void UpdateChallengeGhost()
        {
            if (_challengeGhost == null || !_challengeGhostStarted)
                return;
            if (_state != ModState.Running && _state != ModState.Finished)
                return; // EndSession destroys the ghost on every other transition
            if (!_challengeGhost.GhostAlive)
            {
                // A scene reload (mid-run restart is a legit reset-to-bottom)
                // killed the clone while the run timer kept going; respawn the
                // ghost and let the run-clock slaving snap it back into place.
                if (!_sceneGate.IsInGame || !_locator.Located
                    || !_challengeGhost.RespawnGhost(_locator))
                    return;
                NmslPlugin.Log.LogInfo("challenge ghost respawned after scene reload.");
            }
            _challengeGhost.TickTo(GameClimbTimer.RawElapsedSec());
            _hud.SetOpponent(_challengeTargetName, _challengeGhost.GhostAltitude, true);
        }

        private void HandleOpponentProgress(OpponentProgress msg)
        {
            _hud.OpponentText = string.Format(CultureInfo.InvariantCulture,
                "{0} - {1} (max {2:0.0})",
                _opponentName, RunTracker.ZoneNameFor(msg.ZoneIndex), msg.MaxAltitude);
            _hud.SetOpponent(_opponentName, msg.MaxAltitude, true);
        }

        private void HandleOpponentFinished(OpponentFinished msg)
        {
            _hud.BannerText = "Opponent FINISHED in " + HudOverlay.FormatMs(msg.TimeMs);
            ShowCenterText("Opponent finished!", 4f);
            NmslPlugin.Log.LogInfo("Opponent finished in " + msg.TimeMs + " ms.");
        }

        private void HandleRunFinishedAck(RunFinishedAck msg)
        {
            if (msg.SpectateRemaining && _mode == GameMode.Duel)
            {
                EnterPostFinishSpectate(msg.YourTimeMs);
                return;
            }
            // Solo speedrun / immediate match end: stay in Finished until MatchEnd / SpeedrunResultAck.
            NmslPlugin.Log.LogInfo("RunFinishedAck: spectateRemaining=false time=" + msg.YourTimeMs);
        }

        /// <summary>
        /// After a BestTime duel finish: suppress vanilla credits, freeze local
        /// input, and follow the live opponent ghost until MatchEnd.
        /// </summary>
        private void EnterPostFinishSpectate(long yourTimeMs)
        {
            _spectatingAfterFinish = true;
            FreezeInput();
            SuppressVanillaEnding();
            if (_finishSpectateCam == null)
                _finishSpectateCam = new SpectatorCamera(NmslPlugin.Log);
            if (_finishSpectateCam.Take() && _oppGhost != null && _oppGhost.Active)
                _finishSpectateCam.SnapTo(new Vector2(_oppGhost.RootPos.x, _oppGhost.RootPos.y));
            _hud.BannerText = "YOU FINISHED " + HudOverlay.FormatMs(yourTimeMs) + " — spectating opponent…";
            _hud.ResultText = "Finished — watching opponent";
            ShowCenterText("SPECTATING", 3f);
            SetState(ModState.Running); // keep net/pos path for peer; UpdateRunning early-outs to spectate
            NmslPlugin.Log.LogInfo("Post-finish spectate engaged (BestTime duel).");
        }

        private void UpdatePostFinishSpectate(float now)
        {
            _hud.ClockText = HudOverlay.FormatMs(GameClimbTimer.CommunityElapsedMs(null));
            if (_finishSpectateCam != null)
            {
                if (_finishSpectateCam.Lost)
                {
                    _finishSpectateCam.AbandonLost();
                    _finishSpectateCam.Take();
                }
                if (_finishSpectateCam.Active && _oppGhost != null && _oppGhost.Active)
                    _finishSpectateCam.FollowTick(Time.unscaledDeltaTime, _oppGhost.RootPos);
            }
            // Still sample opponent positions via existing HandleOpponentPos path.
        }

        /// <summary>Block vanilla win cutscene / credits while NMSL owns the finish.</summary>
        private void SuppressVanillaEnding()
        {
            try
            {
                // Disable Scroller in Mian if it already spawned (credits).
                var scrollers = UnityEngine.Object.FindObjectsOfType<Scroller>();
                for (int i = 0; i < scrollers.Length; i++)
                {
                    if (scrollers[i] != null)
                        scrollers[i].enabled = false;
                }
                // Hide reward / fade if present.
                var rewards = UnityEngine.Object.FindObjectsOfType<RewardLogic>();
                for (int i = 0; i < rewards.Length; i++)
                {
                    if (rewards[i] != null)
                        rewards[i].enabled = false;
                }
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogWarning("suppress vanilla ending: " + ex.Message);
            }
        }

        /// <summary>
        /// Ctrl+R: snap pot to plateau and restart the attempt clock.
        /// The session wall-clock / division time cap is NOT reset — only this attempt.
        /// </summary>
        private void CompetitiveSoftReset()
        {
            try
            {
                if (!_locator.Located || _finishSent || _abortSent || _spectatingAfterFinish)
                    return;
                if (GameEscPause.IsPaused)
                    GameEscPause.Unpause(NmslPlugin.Log);

                // Stream clock (ghost T) restarts; session cap does not.
                _runTimer.Reset();
                _runTimer.Start();
                _tracker.Reset();

                // Game climb timer zero (same as OfficialStart).
                GameClimbTimer.ArmAttemptZero(NmslPlugin.Log);

                // Replay policy:
                //  - Duel: keep the whole-match tape; spawn pin is a visible teleport.
                //  - Speedrun/challenge: only the last successful attempt is kept —
                //    discard prior frames and start a fresh recording.
                if (_recorder.Recording)
                {
                    if (_mode == GameMode.Duel)
                    {
                        // Continuous duel tape: TELEPORT at pin completion stays on tape.
                        NmslPlugin.Log.LogInfo("duel soft-reset: replay continues (teleport kept on tape).");
                    }
                    else
                    {
                        // Speedrun/challenge: discard so resets never appear on uploaded tape.
                        _recorder.Discard();
                        _recorder.Begin(_mode, _playerName, ReplayRecorder.TapeTickHz);
                        NmslPlugin.Log.LogInfo("speedrun soft-reset: discarded prior frames; new recording.");
                    }
                }

                if (_net != null && _net.IsConnected)
                    _net.Send(new RunAttemptReset());

                _spawnPin.StartPinning(NmslPlugin.Log, _locator, _tracker);
                for (int i = 0; i < 5; i++)
                    _spawnPin.PinTick();
                _spawnPin.StopPinning("ctrl+r soft reset");
                // Soft-reset spawn pin completion → TELEPORT keyframe on continuous tapes.
                if (_recorder.Recording)
                    _recorder.NotifyTeleport();
                _hud.BannerText = "Reset — fresh attempt (Ctrl+R)";
                ShowCenterText("RESET", 1.2f);
                NmslPlugin.Log.LogInfo("Competitive soft reset (Ctrl+R); session cap unchanged.");
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("soft reset failed: " + ex);
            }
        }

        private void HandleMatchEnd(MatchEnd msg)
        {
            // Leave post-finish spectate camera.
            if (_finishSpectateCam != null)
            {
                try
                {
                    if (_finishSpectateCam.Lost)
                        _finishSpectateCam.AbandonLost();
                    else
                        _finishSpectateCam.Release();
                }
                catch { /* ignore */ }
                _finishSpectateCam = null;
            }
            _spectatingAfterFinish = false;

            string center;
            string text;
            switch (msg.Outcome)
            {
                case MatchOutcome.YouWin: text = "Victory!"; center = "VICTORY"; break;
                case MatchOutcome.YouLose: text = "Defeat"; center = "DEFEAT"; break;
                case MatchOutcome.Draw: text = "Draw"; center = "DRAW"; break;
                case MatchOutcome.Aborted: text = "Match aborted"; center = "Match aborted"; break;
                default: text = "Match over"; center = "Match over"; break;
            }
            if (!string.IsNullOrEmpty(msg.WinnerName))
                text += " - winner: " + msg.WinnerName;
            if (msg.YourTimeMs >= 0)
                text += " | you " + HudOverlay.FormatMs(msg.YourTimeMs);
            if (msg.OppTimeMs >= 0)
                text += " | opp " + HudOverlay.FormatMs(msg.OppTimeMs);
            // v2: rating change (NewElo == 0 = server predates the fields / no rating applied)
            if (msg.NewElo != 0)
                text += " | elo " + (msg.EloDelta >= 0 ? "+" : "")
                    + msg.EloDelta.ToString(CultureInfo.InvariantCulture)
                    + " (" + msg.NewElo.ToString(CultureInfo.InvariantCulture) + ")";
            if (!string.IsNullOrEmpty(msg.Message))
                text += " | " + msg.Message;
            ShowCenterText(center, 6f);

            // If the local run is still live (opponent finished first, draw,
            // forfeit), the recorder was never finalized - do it now so the losing
            // side's replay is uploaded too (TimeMs stays -1 for unfinished runs).
            if (_mode == GameMode.Duel && _pendingDuelReplay == null && _recorder.Recording)
            {
                _runTimer.Stop();
                FinalizeReplayOnRunEnd(msg.YourTimeMs);
            }

            // The server accepts the duel replay only once the match reached
            // Done - i.e. exactly now. Upload before dropping the connection and
            // hold the teardown (up to 5 s, Update-driven) for the ack.
            bool waitForAck = false;
            if (_mode == GameMode.Duel && _pendingDuelReplay != null)
            {
                waitForAck = TryUploadReplay(_pendingDuelReplay);
                _pendingDuelReplay = null;
            }
            if (waitForAck)
                DeferEndSession(ModState.Finished, text, "");
            else
                EndSession(ModState.Finished, text, "");
        }

        private void HandleSpeedrunResult(SpeedrunResultAck msg)
        {
            _awaitSpeedrunAck = false;
            string text = msg.Ok
                ? "Speedrun: " + HudOverlay.FormatMs(msg.TimeMs)
                    + (msg.IsPersonalBest ? " (PB!)" : "")
                    + (msg.Rank > 0 ? " rank #" + msg.Rank : "")
                : "Speedrun result rejected"
                    + (string.IsNullOrEmpty(msg.Error) ? "" : " (" + msg.Error + ")"); // v2 code
            _speedrunResultText = text;
            string finalText = ComposeSessionResult();
            // The speedrun replay was uploaded at RunFinished; if its ack is
            // still in flight - or this is a challenge run whose verdict has
            // not arrived yet - hold the teardown (up to 5 s, Update-driven).
            if (_uploadAckPending || _awaitChallengeResult)
                DeferEndSession(ModState.Finished, finalText, "");
            else
                EndSession(ModState.Finished, finalText, "");
        }

        /// <summary>
        /// Server verdict for a challenge run. May arrive together with or
        /// instead of SpeedrunResultAck, in either order - whichever lands last
        /// (within the ChallengeEndGraceSec grace) ends the session.
        /// </summary>
        private void HandleChallengeResult(ChallengeResultMsg msg)
        {
            _awaitChallengeResult = false;
            if (msg.TargetTimeMs >= 0)
                _challengeTargetTimeMs = msg.TargetTimeMs;
            _challengeResultText = (msg.Beaten ? "Challenge beaten: " : "Challenge failed: ")
                + "you " + HudOverlay.FormatMs(msg.YourTimeMs)
                + " vs target " + HudOverlay.FormatMs(msg.TargetTimeMs);
            ShowCenterText(msg.Beaten ? "CHALLENGE BEATEN!" : "CHALLENGE FAILED", 6f);
            NmslPlugin.Log.LogInfo("challenge result: id=" + msg.ChallengeId
                + " beaten=" + msg.Beaten + " you=" + msg.YourTimeMs
                + " ms target=" + msg.TargetTimeMs + " ms.");
            string finalText = ComposeSessionResult();
            if (_endPending)
            {
                // SpeedrunResultAck already deferred the teardown (upload ack /
                // this verdict); fold the verdict into the stored result text -
                // Update fires EndSession once the remaining waits clear.
                _endPendingResult = finalText;
                return;
            }
            if (!_finishSent)
            {
                // Push outside a finished run (unexpected): display only, never
                // disturb a live run.
                _hud.ResultText = finalText;
                return;
            }
            // The verdict arrived first: hold for the speedrun/upload acks.
            if (_awaitSpeedrunAck || _uploadAckPending)
                DeferEndSession(ModState.Finished, finalText, "");
            else
                EndSession(ModState.Finished, finalText, "");
        }

        // ---------- free-roam room messages (v5) ----------

        /// <summary>Membership snapshot (receiver excluded): peers register/rename
        /// here; ghosts still spawn lazily on their first RoomPeerPos.</summary>
        private void HandleRoomRoster(RoomRoster msg)
        {
            if (_mode != GameMode.FreeRoam)
                return;
            _peerGhosts.ApplyRoster(msg);
            _roomTabPlayers.Clear();
            if (msg != null && msg.Peers != null)
            {
                for (int i = 0; i < msg.Peers.Count; i++)
                {
                    var p = msg.Peers[i];
                    if (p == null) continue;
                    string peerName = p.Username ?? ("Peer" + p.PeerId);
                    _roomTabPlayers.Add(new TabPlayer
                    {
                        Name = peerName,
                        Division = p.Division ?? "",
                        Elo = p.Elo,
                        DelayMs = -1,
                        Status = "PEER",
                        IsLocal = false,
                        IsReady = true,
                        Avatar = TabAvatarFor(peerName),
                    });
                }
            }
            if (_state == ModState.Roaming)
                UpdateRoamHud();
        }

        private void HandleRoomPeerPos(RoomPeerPos msg)
        {
            if (_mode != GameMode.FreeRoam || _state != ModState.Roaming)
                return;
            bool canSpawn = _sceneGate.IsInGame && _locator.Located;
            _peerGhosts.OnPeerPos(msg, _locator, canSpawn);
        }

        private void HandleRoomPeerLeft(RoomPeerLeft msg)
        {
            if (_mode != GameMode.FreeRoam)
                return;
            _peerGhosts.OnPeerLeft(msg.PeerId);
            if (_state == ModState.Roaming)
                UpdateRoamHud();
        }

        /// <summary>v2 broadcast/notice -> HUD banner line, prefixed by level.</summary>
        private void HandleServerNotice(ServerNotice msg)
        {
            string prefix;
            switch (msg.Level)
            {
                case NoticeLevel.Alert: prefix = "[!!] "; break;
                case NoticeLevel.Warning: prefix = "[!] "; break;
                default: prefix = "[i] "; break;
            }
            _hud.BannerText = prefix + msg.Text;
            NmslPlugin.Log.LogInfo("server notice (" + msg.Level + "): " + msg.Text);
        }

        /// <summary>v10 live chat: append to the in-game chat log (bottom-left overlay).</summary>
        private void HandleChatMessage(ChatMessage msg)
        {
            if (_chat != null)
                _chat.Push(msg.From, msg.Text ?? "", msg.IsServer);
            string who = msg.IsServer || string.IsNullOrEmpty(msg.From) ? "SERVER" : msg.From;
            NmslPlugin.Log.LogInfo("chat " + who + ": " + (msg.Text ?? ""));
        }

        /// <summary>Challenge sessions end with two result lines; join them.</summary>
        private string ComposeSessionResult()
        {
            if (string.IsNullOrEmpty(_challengeResultText))
                return _speedrunResultText;
            if (string.IsNullOrEmpty(_speedrunResultText))
                return _challengeResultText;
            return _challengeResultText + " | " + _speedrunResultText;
        }

        private void HandleReplayUploadAck(ReplayUploadAck msg)
        {
            _uploadAckPending = false;
            string text = msg.Ok
                ? "replay uploaded #" + msg.ReplayId
                : "replay upload failed: " + msg.Error;
            _hud.BannerText = text;
            if (msg.Ok)
                NmslPlugin.Log.LogInfo(text);
            else
                NmslPlugin.Log.LogWarning(text);
            // If EndSession was deferred for this ack, the Update loop runs it
            // on the next frame.
        }

        private void HandleError(ErrorMsg msg)
        {
            EndSession(ModState.Error, "Server error", msg.Code + ": " + msg.Message);
        }

        // ---------- finish / abort ----------

        /// <summary>True while NMSL owns the finish (suppress vanilla credits/reward).</summary>
        internal bool IsSuppressingVanillaEnding
        {
            get { return _finishSent || _spectatingAfterFinish; }
        }

        /// <summary>Called from the Scroller.Start Harmony postfix (main thread, scene already guarded).</summary>
        internal void NotifyScrollerFinish(float narratorTime)
        {
            try
            {
                NmslPlugin.Log.LogInfo("Scroller.Start fired in Mian (narrator time "
                    + narratorTime.ToString("0.0", CultureInfo.InvariantCulture) + " s).");
                if (_state == ModState.Running)
                    FinishRun("Scroller.Start confirmation");
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("Scroller finish handling failed: " + ex);
            }
        }

        /// <summary>Exactly-once run finish: send, show, stop the clock, await the server verdict.</summary>
        private void FinishRun(string source)
        {
            // Warmup / not yet started: never credit a win.
            if (_state != ModState.Running)
            {
                if (_state == ModState.Warmup || _state == ModState.Countdown)
                    WarmupFakeFinishReset();
                return;
            }
            if (_finishSent || _abortSent || _spectatingAfterFinish)
                return;
            _finishSent = true;
            _runTimer.Stop();
            // Same clock RewardLogic / Timer use (incl. fastStart community offset).
            long timeMs = GameClimbTimer.CommunityElapsedMs(NmslPlugin.Log);
            // A challenge run is answered with BOTH SpeedrunResultAck and
            // ChallengeResultMsg (order unspecified); hold the session for both.
            if (_challengeSession)
            {
                _awaitSpeedrunAck = true;
                _awaitChallengeResult = true;
            }
            if (_net != null)
                _net.Send(new RunFinished { TimeMs = timeMs, FinalAltitude = _tracker.MaxAltitude });
            // Stop recording, save locally, and upload (speedrun now; duel holds
            // the replay until MatchEnd arrives).
            FinalizeReplayOnRunEnd(timeMs);
            string clock = HudOverlay.FormatMs(timeMs);
            _hud.ClockText = clock;
            _hud.ResultText = "FINISHED in " + clock;
            ShowCenterText("FINISH " + clock, 6f);
            // Suppress vanilla win cutscene/credits immediately (BestTime duel may
            // still wait for RunFinishedAck to enter spectate).
            SuppressVanillaEnding();
            // Stay in Running until RunFinishedAck / MatchEnd so we can enter spectate.
            // Solo speedrun still ends session on SpeedrunResultAck via Finished path.
            if (_mode != GameMode.Duel)
                SetState(ModState.Finished);
            NmslPlugin.Log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                "Run finished via {0}: gameTime={1} ms (raw={2:0.000}s), maxAlt={3:0.0}.",
                source, timeMs, GameClimbTimer.RawElapsedSec(), _tracker.MaxAltitude));
        }

        /// <summary>
        /// Ranked guard failure at GameReady time: never send GameReady; send
        /// RunAborted so the server logs the abort (and a challenge reverts to
        /// Pending server-side), surface the fix on the HUD, and end the
        /// session cleanly to Error (EndSession releases input and the spawn
        /// pin and consumes the session file).
        /// </summary>
        private void BlockRankedSession(string reason)
        {
            NmslPlugin.Log.LogWarning("ranked session blocked: " + reason);
            if (_net != null)
                _net.Send(new RunAborted { Reason = "non_default_mode:" + reason });
            EndSession(ModState.Error, "",
                "RANKED BLOCKED: " + reason + " — fix settings and restart the game");
        }

        private void AbortRun(string reason)
        {
            if (_finishSent || _abortSent)
                return;
            _abortSent = true;
            _runTimer.Stop();
            if (_net != null)
                _net.Send(new RunAborted { Reason = reason });
            // Aborted runs are still saved locally (TimeMs = -1); duel replays
            // additionally upload once MatchEnd arrives.
            FinalizeReplayOnRunEnd(-1);
            _hud.ResultText = "Run aborted (" + reason + ")";
            // Net stays open: the server answers with its MatchEnd verdict.
            SetState(ModState.Finished);
            NmslPlugin.Log.LogWarning("Run aborted: " + reason);
        }

        // ---------- replay record / save / upload ----------

        /// <summary>
        /// Called from Harmony postfix on PlayerControl.FixedUpdate after motors
        /// are written. Emits one NMSLRPL2 INPUT/TELEPORT tick while recording.
        /// </summary>
        internal void NotifyPlayerControlFixedUpdate(PlayerControl pc)
        {
            if (pc == null || _recorder == null || !_recorder.Recording)
                return;
            // Only the live climber — skip ghost clones (disabled PC) and non-local.
            if (!pc.enabled)
                return;
            if (_locator != null && _locator.Located && _locator.Control != null
                && !ReferenceEquals(pc, _locator.Control))
                return;
            if (_state != ModState.Running)
                return;
            try
            {
                _recorder.SampleFixed(pc);
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("replay SampleFixed failed: " + ex);
            }
        }

        /// <summary>
        /// Pure-inject layout: <c>&lt;Game&gt;\NMSLBattlefield\replays</c>
        /// (same folder the WPF client writes downloads to). Not BepInEx plugins.
        /// </summary>
        private static string ReplaysDir
        {
            get { return GamePaths.ReplaysDir; }
        }

        private static bool IsChallengeContext(string contextId)
        {
            return contextId != null
                && contextId.StartsWith(ChallengeContextPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Parse unified view: files and initial mode. Accepts view:/spectate:/inspect:/replay:.
        /// </summary>
        private static bool TryParseViewContext(string contextId, out string[] files,
            out SpectateSession.ViewMode mode)
        {
            files = Array.Empty<string>();
            mode = SpectateSession.ViewMode.Watch;
            if (string.IsNullOrEmpty(contextId))
                return false;

            string payload = null;
            if (contextId.StartsWith(ViewContextPrefix, StringComparison.OrdinalIgnoreCase))
            {
                payload = contextId.Substring(ViewContextPrefix.Length);
                mode = SpectateSession.ViewMode.Watch;
            }
            else if (contextId.StartsWith(SpectateContextPrefix, StringComparison.OrdinalIgnoreCase))
            {
                payload = contextId.Substring(SpectateContextPrefix.Length);
                mode = SpectateSession.ViewMode.Spectate;
            }
            else if (contextId.StartsWith(InspectContextPrefix, StringComparison.OrdinalIgnoreCase))
            {
                payload = contextId.Substring(InspectContextPrefix.Length);
                mode = SpectateSession.ViewMode.Inspect;
            }
            else if (contextId.StartsWith(ReplayContextPrefix, StringComparison.OrdinalIgnoreCase))
            {
                payload = contextId.Substring(ReplayContextPrefix.Length);
                mode = SpectateSession.ViewMode.Watch;
            }
            else
                return false;

            string[] raw = payload.Split(';');
            var list = new List<string>(raw.Length);
            for (int i = 0; i < raw.Length; i++)
            {
                string f = Path.GetFileName((raw[i] ?? "").Trim());
                if (f.Length > 0)
                    list.Add(f);
            }
            if (list.Count == 0)
                return false;
            files = list.ToArray();
            return true;
        }

        /// <summary>HUD opponent line for a ghost-race: "TARGET &lt;name&gt; mm:ss.fff".</summary>
        private string ChallengeTargetLine()
        {
            return "TARGET " + _challengeTargetName + " " + HudOverlay.FormatMs(_challengeTargetTimeMs);
        }

        /// <summary>
        /// Every-run-end replay handling: stop the recorder, always save locally
        /// (config-gated), then route the upload - speedruns upload right away
        /// (only finished runs make leaderboard evidence), duels park the replay
        /// until the server reaches Done (MatchEnd).
        /// </summary>
        private void FinalizeReplayOnRunEnd(long timeMs)
        {
            try
            {
                if (!_recorder.Recording)
                    return;
                ReplayData data = _recorder.Finish(timeMs);
                if (data == null)
                    return;
                SaveReplayLocal(data);
                if (_mode == GameMode.Duel)
                    _pendingDuelReplay = data;
                else if (_mode == GameMode.Speedrun && timeMs >= 0)
                    TryUploadReplay(data);
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("replay finalize failed: " + ex);
            }
        }

        /// <summary>Diagnostics.SaveLocalReplay: write the run to the mod-local replays folder.</summary>
        private void SaveReplayLocal(ReplayData data)
        {
            try
            {
                if (NmslPlugin.SaveLocalReplay != null && !NmslPlugin.SaveLocalReplay.Value)
                    return;
                string dir = ReplaysDir;
                Directory.CreateDirectory(dir);
                string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                string path = Path.Combine(dir, "local-" + stamp + ".nmslrpl");
                for (int i = 2; File.Exists(path); i++)
                    path = Path.Combine(dir, "local-" + stamp + "-" + i + ".nmslrpl");
                data.SaveFile(path);
                NmslPlugin.Log.LogInfo("local replay saved: " + path + " (" + data.Frames.Count
                    + " frames, duration " + data.Header.DurationMs + " ms, time "
                    + data.Header.TimeMs + " ms)");
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("local replay save failed: " + ex);
            }
        }

        /// <summary>
        /// Gzip + send the replay over the live session link. Returns true when
        /// the message went out (an ack is then pending, deadline 5 s).
        /// </summary>
        private bool TryUploadReplay(ReplayData data)
        {
            try
            {
                if (data == null)
                    return false;
                if (_net == null || !_net.IsConnected)
                {
                    NmslPlugin.Log.LogWarning("replay upload skipped: not connected.");
                    return false;
                }
                byte[] gz = data.ToGzipBytes();
                if (gz.Length > MaxUploadBytes)
                {
                    NmslPlugin.Log.LogWarning("replay upload skipped: " + gz.Length
                        + " bytes gzipped exceeds the " + (MaxUploadBytes / (1024 * 1024)) + " MB limit.");
                    return false;
                }
                bool sent = _net.Send(new ReplayUpload
                {
                    ContextId = _contextId,
                    Mode = _mode,
                    DurationMs = data.Header.DurationMs,
                    TimeMs = data.Header.TimeMs,
                    GzData = gz,
                });
                if (sent)
                {
                    _uploadAckPending = true;
                    _uploadAckDeadline = Time.realtimeSinceStartup + UploadAckWaitSec;
                    _hud.BannerText = "Uploading replay (" + (gz.Length / 1024) + " KB)...";
                    NmslPlugin.Log.LogInfo("replay upload sent: context=" + _contextId
                        + " mode=" + _mode + " " + data.Frames.Count + " frames, "
                        + gz.Length + " bytes gzipped.");
                }
                else
                {
                    NmslPlugin.Log.LogWarning("replay upload send failed (link down?).");
                }
                return sent;
            }
            catch (Exception ex)
            {
                NmslPlugin.Log.LogError("replay upload failed: " + ex);
                return false;
            }
        }

        /// <summary>Run EndSession from Update once every pending wait clears (or its grace passes):
        /// the replay upload ack and, on challenge runs, the missing result message.</summary>
        private void DeferEndSession(ModState finalState, string resultText, string errorText)
        {
            _endPending = true;
            _endPendingState = finalState;
            _endPendingResult = resultText;
            _endPendingError = errorText;
            // Challenge runs: whichever of SpeedrunResultAck/ChallengeResultMsg
            // is still missing gets the same short grace the upload ack does.
            if ((_awaitSpeedrunAck || _awaitChallengeResult) && _challengeEndGrace < 0f)
                _challengeEndGrace = Time.realtimeSinceStartup + ChallengeEndGraceSec;
        }

        // ---------- input freeze ----------

        private bool IsCompetitiveMode()
        {
            return _mode == GameMode.Duel || _mode == GameMode.Speedrun;
        }

        /// <summary>
        /// Session position / replay sample rate in Hz. Matches server tick mode
        /// (<see cref="MatchRules.PosRateHz"/>): free-roam/duel from room rules,
        /// speedrun forced to 120. Legacy 0 → 20 Hz.
        /// </summary>
        private float EffectivePosRateHz()
        {
            if (_mode == GameMode.Speedrun)
                return 120f;
            byte raw = _rules != null ? _rules.PosRateHz : (byte)0;
            if (raw <= 0)
                return 20f;
            return Mathf.Clamp(raw, 10f, 120f);
        }

        /// <summary>
        /// Idempotent freeze via the game's own gate. While _inputFrozen is set,
        /// Update re-asserts PauseInput(-1) every frame (the ESC menu and the
        /// opening animation write the same timer); release is a single
        /// PauseInput(0) in ReleaseInput/HandleGo.
        /// </summary>
        private void FreezeInput()
        {
            bool firstTime = !_inputFrozen;
            if (_locator.TryPauseInput(-1f))
            {
                _inputFrozen = true;
                if (firstTime)
                    NmslPlugin.Log.LogInfo("Input frozen (PauseInput(-1), re-asserted every frame).");
            }
            else if (firstTime)
            {
                // Not located yet: keep the intent; the per-frame re-assert
                // applies it the moment the player is acquired.
                _inputFrozen = true;
                NmslPlugin.Log.LogWarning("Freeze requested before player located; applying on acquire.");
            }
        }

        private void ReleaseInput(string why)
        {
            // The pin and the freeze always end together; StopPinning is
            // idempotent and must run even when the input was never frozen.
            _spawnPin.StopPinning(why);
            if (!_inputFrozen)
                return;
            _inputFrozen = false;
            if (_locator.TryPauseInput(0f))
                NmslPlugin.Log.LogInfo("Input released (PauseInput(0)) - " + why + ".");
            else
                NmslPlugin.Log.LogWarning("Could not release input freeze (" + why
                    + "): player not located. A scene reload clears the freeze anyway.");
        }

        // ---------- helpers ----------

        /// <summary>Show the result, drop the connection, consume the session file.</summary>
        private void EndSession(ModState finalState, string resultText, string errorText)
        {
            _runTimer.Stop();
            ReleaseInput("session end"); // never leave the player frozen
            _recorder.Discard();
            _pendingDuelReplay = null;
            _uploadAckPending = false;
            _endPending = false;
            _awaitSpeedrunAck = false;
            _awaitChallengeResult = false;
            _challengeEndGrace = -1f;
            _challengeGhostStarted = false;
            if (_playback != null)
            {
                _playback.Destroy();
                _playback = null;
                _hud.SetOpponent("", 0f, false);
            }
            if (_replayCamera != null)
            {
                try
                {
                    if (_replayCamera.Lost)
                        _replayCamera.AbandonLost();
                    else
                        _replayCamera.Release();
                }
                catch (Exception ex)
                {
                    NmslPlugin.Log.LogError("replay camera release failed: " + ex);
                }
                _replayCamera = null;
            }
            if (_challengeGhost != null)
            {
                _challengeGhost.Destroy();
                _challengeGhost = null;
                _hud.SetOpponent("", 0f, false);
            }
            if (_spectate != null)
            {
                _spectate.End(); // restores the camera, destroys ghosts + overlay
                _spectate = null;
            }
            _hud.SetSpectateVisible(false);
            _hud.SetSpectateStatus("");
            _hud.SetInspectorVisible(false);
            _hud.SetInspectorText("");
            _peerGhosts.DestroyAll(); // free-roam peers despawn with the session
            _hud.SetRoamVisible(false);
            _hud.SetRoamStatus("");
            _hud.SetRoamLegend(null, null);
            _replayEndAt = -1f;
            if (!string.IsNullOrEmpty(resultText))
                _hud.ResultText = resultText;
            if (!string.IsNullOrEmpty(errorText))
                _hud.ErrorText = errorText;
            if (_session != null)
            {
                // MarkConsumed alone only blocks re-raise in memory; View/roam exit
                // polls AnySessionFilePresent(), so the on-disk session.ini copies
                // must also go (same effect as platform DeleteSessionFiles). Only
                // remove files still carrying this session's WrittenUnixMs so a
                // newer handshake is not deleted mid-handoff.
                long writtenMs = _session.WrittenUnixMs;
                _watcher.MarkConsumed(_session);
                _watcher.DeleteSessionFiles(writtenMs);
                _session = null;
            }
            StopNet();
            _hud.ConnectionText = "Offline";
            SetState(finalState);
            NmslPlugin.Log.LogInfo("Session ended (" + finalState + "): "
                + (string.IsNullOrEmpty(resultText) ? errorText : resultText));
        }

        private void StopNet()
        {
            if (_net == null)
                return;
            _net.Opened -= OnNetOpened;
            _net.MessageReceived -= OnNetMessage;
            _net.Closed -= OnNetClosed;
            _net.Stop();
            _net = null;
        }

        private void ShowCenterText(string text, float seconds)
        {
            _hud.CenterText = text;
            _centerTextClearAt = Time.realtimeSinceStartup + seconds;
        }

        private void SetState(ModState state)
        {
            if (_state != state)
                NmslPlugin.Log.LogInfo("state: " + _state + " -> " + state);
            _state = state;
            // Reconnect budget: while a run is live the NetClient widens its
            // retry budget to 6 x 3 s (fits the server's 30 s reconnect
            // grace); 3 x 5 s everywhere else.
            if (_net != null)
                _net.RunningGrace = state == ModState.Running;
            _hud.StateText = state == ModState.Replaying ? "REPLAY"
                : state == ModState.Spectating ? "SPECTATE"
                : state == ModState.Roaming ? "FREE ROAM"
                : state == ModState.Warmup ? "WARMUP"
                : state.ToString();
            // A center text without a clear deadline (countdown digits) is only
            // valid while counting down; drop it on any other transition so an
            // aborted countdown never leaves "3" burned onto the screen.
            if (state != ModState.Countdown && state != ModState.Running && _centerTextClearAt < 0f)
                _hud.CenterText = "";
        }
    }
}
