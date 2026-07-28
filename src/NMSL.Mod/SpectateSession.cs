using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx.Logging;
using NMSL.Shared.Replay;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Unified offline View session: multi-ghost playback with clickable transport
    /// UI + Watch / Spectate / Inspect modes. Keyboard shortcuts remain as fallbacks.
    /// </summary>
    internal sealed class SpectateSession
    {
        public enum ViewMode : byte { Watch = 0, Spectate = 1, Inspect = 2 }
        public enum WatchCameraMode : byte { Smooth = 0, Lock = 1 }

        public const int MaxReplays = 4;
        /// <summary>Trail polylines are decimated to at most this many segments.</summary>
        private const int MaxTrailSegments = 2000;
        private static readonly float[] SpeedSteps = { 0.25f, 0.5f, 1f, 2f, 4f };
        private const float MinSpeed = 0.1f;
        private const float MaxSpeed = 10f;
        private const float SeekStepSec = 5f;
        private const float CameraRetrySec = 2f;

        /// <summary>Ghost tints, by slot: accent orange, danger red, success green, blue.</summary>
        internal static readonly Color[] Tints =
        {
            new Color(1f, 0.45f, 0.2f),
            new Color(0.898f, 0.282f, 0.302f),
            new Color(0.247f, 0.749f, 0.435f),
            new Color(0.231f, 0.510f, 0.965f),
        };

        private readonly ManualLogSource _log;
        private readonly List<ReplayPlayback> _plays = new List<ReplayPlayback>();
        private readonly SpectatorCamera _camera;
        private readonly ViewControlsUi _ui = new ViewControlsUi();
        private ViewMode _mode;
        private WatchCameraMode _watchCam = WatchCameraMode.Smooth;
        private float _clock;
        private float _speed = 1f;
        private bool _paused;
        private bool _interpolate = true;
        private int _pov = 0; // Watch: always >=0; Spectate/Inspect: -1 = free
        private bool _started;
        private float _cameraRetryIn;

        // inspector layers (active when Mode == Inspect)
        private bool _layerMarkers;
        private bool _layerBodies;
        private bool _layerTrails;
        private bool _layerVelocity;
        private InspectorOverlay _overlay;
        private string _bodyLegend = "";

        public SpectateSession(ManualLogSource log, ViewMode initialMode = ViewMode.Watch)
        {
            _log = log;
            _camera = new SpectatorCamera(log);
            _mode = initialMode;
        }

        /// <summary>Legacy ctor used by older call sites.</summary>
        public SpectateSession(ManualLogSource log, bool inspectorMode)
            : this(log, inspectorMode ? ViewMode.Inspect : ViewMode.Spectate)
        {
        }

        public ViewMode Mode { get { return _mode; } }
        public WatchCameraMode WatchCamera { get { return _watchCam; } }
        public float Speed { get { return _speed; } }
        public bool Paused { get { return _paused; } }
        /// <summary>Ghost position interpolation between recorded samples.</summary>
        public bool Interpolate { get { return _interpolate; } }

        /// <summary>True while in Inspect view mode.</summary>
        public bool InspectorMode
        {
            get { return _mode == ViewMode.Inspect; }
        }

        public int Count
        {
            get { return _plays.Count; }
        }

        /// <summary>Master playback clock in seconds.</summary>
        public float Clock
        {
            get { return _clock; }
        }

        /// <summary>Longest replay length - the master clock's end.</summary>
        public float Duration
        {
            get
            {
                float max = 0f;
                for (int i = 0; i < _plays.Count; i++)
                {
                    if (_plays[i].DurationSec > max)
                        max = _plays[i].DurationSec;
                }
                return max;
            }
        }

        /// <summary>Every ghost finished (master clock reached the end).</summary>
        public bool Ended
        {
            get { return _started && _clock >= Duration - 1e-4f; }
        }

        /// <summary>
        /// Load up to MaxReplays replay files (silently capping longer lists).
        /// Unloadable files are skipped with a logged warning; the return value
        /// is the number actually loaded (zero = the session cannot start).
        /// </summary>
        public int LoadReplays(string replaysDir, string[] fileNames)
        {
            for (int i = 0; i < fileNames.Length && _plays.Count < MaxReplays; i++)
            {
                string raw = fileNames[i] == null ? "" : fileNames[i].Trim();
                if (raw.Length == 0)
                    continue;
                string fileName = Path.GetFileName(raw);
                ReplayPlayback play = ReplayPlayback.TryLoad(_log, replaysDir, fileName);
                if (play == null)
                {
                    _log.LogWarning("spectate: skipping unloadable replay: " + fileName);
                    continue;
                }
                play.GhostTint = Tints[_plays.Count];

                _plays.Add(play);
            }
            return _plays.Count;
        }

        /// <summary>
        /// Spawn every ghost off the located player and take the camera. Replays
        /// whose ghost fails to spawn are dropped (logged); false when none
        /// survive. A failed camera takeover is retried from Tick.
        /// </summary>
        public bool Begin(PlayerLocator locator)
        {
            for (int i = _plays.Count - 1; i >= 0; i--)
            {
                if (_plays[i].Start(locator))
                    continue;
                _log.LogWarning("spectate: ghost spawn failed for " + _plays[i].FileName + "; dropped.");
                _plays[i].Destroy();
                _plays.RemoveAt(i);
            }
            if (_plays.Count == 0)
                return false;
            ApplyInterpolateToGhosts();
            if (!_camera.Take())
                _cameraRetryIn = CameraRetrySec; // Tick keeps retrying
            _clock = 0f;
            _speed = 1f;
            _paused = false;
            // Watch always tracks a target; Spectate starts free; Inspect free with overlay.
            // Watch follows target; Spectate/Inspect start free-fly (user locks with 1-4 / L).
            _pov = _mode == ViewMode.Watch ? 0 : -1;
            if (_plays[0].GhostAlive)
                _camera.SnapTo(_plays[0].GhostPosition);
            LocalPlayerSuppressor.SuppressLivePlayers(_log);
            _layerMarkers = true;
            _layerTrails = true;
            _layerBodies = false;
            _layerVelocity = false;
            _bodyLegend = "";
            _started = true;
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
            try { _ui.Bind(this); }
            catch (Exception ex) { _log.LogWarning("view UI bind failed: " + ex.Message); }
            _log.LogInfo("view started: mode=" + _mode + ", " + _plays.Count
                + " ghost(s), duration "
                + Duration.ToString("0.0", CultureInfo.InvariantCulture) + " s.");
            return true;
        }

        // ---------- public UI API ----------

        public void TogglePause()
        {
            _paused = !_paused;
        }

        public void SeekDelta(float seconds)
        {
            SeekAll(_clock + seconds);
        }

        public void SeekTo(float seconds)
        {
            SeekAll(seconds);
        }

        public void SetSpeed(float speed)
        {
            if (speed < MinSpeed) speed = MinSpeed;
            if (speed > MaxSpeed) speed = MaxSpeed;
            _speed = speed;
        }

        public void SetViewMode(ViewMode mode)
        {
            if (_mode == mode)
                return;
            ViewMode prev = _mode;
            _mode = mode;
            if (mode == ViewMode.Watch)
            {
                if (_plays.Count > 0)
                    _pov = Mathf.Clamp(_pov, 0, _plays.Count - 1);
                if (_pov < 0)
                    _pov = 0;
                DetachOverlay();
            }
            else if (mode == ViewMode.Spectate)
            {
                // Free camera by default when entering Spectate.
                _pov = -1;
                DetachOverlay();
            }
            else // Inspect
            {
                _layerMarkers = true;
                _layerTrails = true;
                // Free camera by default; user can lock with 1-4 / L.
                _pov = -1;
            }
            _log.LogInfo("view mode " + prev + " → " + mode + " pov=" + _pov);
        }

        public void ToggleWatchCameraMode()
        {
            _watchCam = _watchCam == WatchCameraMode.Smooth
                ? WatchCameraMode.Lock
                : WatchCameraMode.Smooth;
        }

        public void SetInterpolate(bool on)
        {
            _interpolate = on;
            ApplyInterpolateToGhosts();
        }

        public void ToggleInterpolate()
        {
            SetInterpolate(!_interpolate);
        }

        private void ApplyInterpolateToGhosts()
        {
            for (int i = 0; i < _plays.Count; i++)
                _plays[i].Interpolate = _interpolate;
        }

        public void SetPov(int index)
        {
            if (index < -1)
                index = -1;
            if (index >= _plays.Count)
                index = _plays.Count - 1;
            if (_mode == ViewMode.Watch && index < 0 && _plays.Count > 0)
                index = 0;
            _pov = index;
        }

        /// <summary>
        /// Per-frame drive: viewer keys, master clock, ghost clock slaves + visuals
        /// (respawning clones a scene reload killed when possible), camera. Motor
        /// application happens in <see cref="FixedTick"/>. Never throws.
        /// </summary>
        public void Tick(float dt, bool canRespawn, PlayerLocator locator)
        {
            if (!_started)
                return;
            try
            {
                HandleKeys();
                try { _ui.Tick(); }
                catch { /* UI must never kill the session */ }
                if (!_paused)
                {
                    _clock += dt * _speed;
                    float duration = Duration;
                    if (_clock >= duration)
                    {
                        // All ghosts finished: hold at the end (R restarts).
                        _clock = duration;
                        _paused = true;
                    }
                }
                for (int i = 0; i < _plays.Count; i++)
                {
                    ReplayPlayback play = _plays[i];
                    if (!play.GhostAlive)
                    {
                        if (!canRespawn || !play.RespawnGhost(locator))
                            continue;
                        _log.LogInfo("spectate ghost respawned after scene reload ("
                            + play.PlayerName + ").");
                        play.Seek(_clock); // snap the fresh clone onto the master clock
                        // Scene reload re-created the live Player; remove it again.
                        LocalPlayerSuppressor.DestroyLivePlayers(_log);
                    }
                    // Clock slave + pose visual; FixedTick drains display-track samples.
                    play.TickTo(_clock);
                }
                CameraTick(dt);
                UpdateOverlay();
            }
            catch (Exception ex)
            {
                _log.LogError("spectate tick failed: " + ex);
            }
        }

        /// <summary>
        /// FixedUpdate pump for every spectate ghost — one display-track sample per
        /// physics step (or multi-step catch-up with Physics2D.Simulate).
        /// </summary>
        public void FixedTick()
        {
            if (!_started)
                return;
            for (int i = 0; i < _plays.Count; i++)
            {
                ReplayPlayback play = _plays[i];
                if (play != null && play.GhostAlive)
                    play.FixedTick();
            }
        }

        /// <summary>Restore the camera and destroy every ghost. Idempotent.</summary>
        public void End()
        {
            try { _ui.Unbind(); _ui.Destroy(); }
            catch (Exception ex) { _log.LogError("view UI teardown failed: " + ex); }
            DetachOverlay();
            try
            {
                if (_camera.Lost)
                    _camera.AbandonLost();
                else
                    _camera.Release();
            }
            catch (Exception ex)
            {
                _log.LogError("spectate camera teardown failed: " + ex);
            }
            for (int i = 0; i < _plays.Count; i++)
                _plays[i].Destroy();
            _plays.Clear();
            _started = false;
        }

        private void DetachOverlay()
        {
            try
            {
                if (_overlay != null)
                {
                    UnityEngine.Object.Destroy(_overlay);
                    _overlay = null;
                }
            }
            catch (Exception ex)
            {
                _log.LogError("inspector overlay teardown failed: " + ex);
            }
        }

        /// <summary>HUD strip main line: clock / total, speed, POV, pause flag.</summary>
        public string StatusLine
        {
            get
            {
                string pov = _pov >= 0 && _pov < _plays.Count
                    ? "T" + (_pov + 1) + " " + _plays[_pov].PlayerName
                    : "FREE";
                return HudOverlay.FormatClock(TimeSpan.FromSeconds(_clock))
                    + " / " + HudOverlay.FormatClock(TimeSpan.FromSeconds(Duration))
                    + "  |  " + _speed.ToString("0.##", CultureInfo.InvariantCulture) + "x"
                    + "  |  " + _mode
                    + "  |  " + pov
                    + (_paused ? "  |  PAUSED" : "");
            }
        }

        /// <summary>Legend labels, one per ghost: "N name mm:ss.fff".</summary>
        public string[] LegendLabels()
        {
            var labels = new string[_plays.Count];
            for (int i = 0; i < _plays.Count; i++)
                labels[i] = (i + 1) + " " + _plays[i].PlayerName + " "
                    + HudOverlay.FormatMs(_plays[i].FinishTimeMs);
            return labels;
        }

        /// <summary>Legend colors matching LegendLabels (the ghosts' tints).</summary>
        public Color[] LegendColors()
        {
            var colors = new Color[_plays.Count];
            for (int i = 0; i < _plays.Count; i++)
                colors[i] = _plays[i].GhostTint ?? GhostRenderer.AccentHue;
            return colors;
        }

        // ---------- internals ----------

        private void HandleKeys()
        {
            // Don't steal keys while typing speed.
            if (UnityEngine.EventSystems.EventSystem.current != null
                && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject != null
                && UnityEngine.EventSystems.EventSystem.current.currentSelectedGameObject.GetComponent<UnityEngine.UI.InputField>() != null)
                return;

            if (Input.GetKeyDown(KeyCode.Space))
                _paused = !_paused;
            if (Input.GetKeyDown(KeyCode.LeftArrow))
                SeekAll(_clock - SeekStepSec);
            if (Input.GetKeyDown(KeyCode.RightArrow))
                SeekAll(_clock + SeekStepSec);
            if (Input.GetKeyDown(KeyCode.UpArrow))
                SetSpeed(NextSpeedStep(true));
            if (Input.GetKeyDown(KeyCode.DownArrow))
                SetSpeed(NextSpeedStep(false));
            if (Input.GetKeyDown(KeyCode.R))
            {
                SeekAll(0f);
                _paused = false;
            }
            if (Input.GetKeyDown(KeyCode.Tab) && _plays.Count > 0)
            {
                if (_mode == ViewMode.Watch)
                    _pov = (_pov + 1) % _plays.Count;
                else
                    _pov = _pov < 0 ? 0 : (_pov + 1) % _plays.Count;
            }
            if (_mode != ViewMode.Watch
                && (Input.GetKeyDown(KeyCode.Alpha0) || Input.GetKeyDown(KeyCode.F)))
                _pov = -1;
            for (int i = 0; i < MaxReplays && i < _plays.Count; i++)
            {
                if (Input.GetKeyDown((KeyCode)((int)KeyCode.Alpha1 + i)))
                    _pov = i;
            }
            if (_mode == ViewMode.Inspect)
                HandleInspectorKeys();
        }

        private float NextSpeedStep(bool up)
        {
            int best = 0;
            float bestDist = float.MaxValue;
            for (int i = 0; i < SpeedSteps.Length; i++)
            {
                float d = Mathf.Abs(SpeedSteps[i] - _speed);
                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
            if (up && best < SpeedSteps.Length - 1)
                return SpeedSteps[best + 1];
            if (!up && best > 0)
                return SpeedSteps[best - 1];
            return _speed;
        }

        /// <summary>Inspect-only keys: frame stepping, camera lock/snap, layer toggles.</summary>
        private void HandleInspectorKeys()
        {
            if (Input.GetKeyDown(KeyCode.Comma))
                StepFrame(-1);
            if (Input.GetKeyDown(KeyCode.Period))
                StepFrame(1);
            if (Input.GetKeyDown(KeyCode.Home))
                JumpToFrame(0);
            if (Input.GetKeyDown(KeyCode.End))
                JumpToFrame(int.MaxValue);
            if (Input.GetKeyDown(KeyCode.L))
            {
                if (_pov >= 0)
                    _pov = -1;
                else if (_plays.Count > 0)
                    _pov = 0;
            }
            if (Input.GetKeyDown(KeyCode.G) && _plays.Count > 0)
            {
                int target = _pov >= 0 ? _pov : 0;
                if (target < _plays.Count && _plays[target].GhostAlive)
                    _camera.SnapTo(_plays[target].GhostPosition);
            }
            if (Input.GetKeyDown(KeyCode.M))
                _layerMarkers = !_layerMarkers;
            if (Input.GetKeyDown(KeyCode.B))
                _layerBodies = !_layerBodies;
            if (Input.GetKeyDown(KeyCode.T))
                _layerTrails = !_layerTrails;
            if (Input.GetKeyDown(KeyCode.V))
                _layerVelocity = !_layerVelocity;
        }

        /// <summary>Single-frame step relative to the current frame (auto-pauses).</summary>
        private void StepFrame(int delta)
        {
            if (_plays.Count == 0)
                return;
            long target = (long)_plays[0].CurrentFrameIndex + delta;
            if (target < 0)
                target = 0;
            if (target > int.MaxValue)
                target = int.MaxValue;
            JumpToFrame((int)target);
        }

        /// <summary>
        /// Exact-frame jump (auto-pauses): the primary playback lands exactly on
        /// the frame time and the master clock follows it, so the rendered pose,
        /// the overlay markers and the HUD numbers all agree on one frame.
        /// Secondary ghosts seek by the mapped master time (TickTo cannot rewind).
        /// </summary>
        private void JumpToFrame(int index)
        {
            if (_plays.Count == 0)
                return;
            ReplayPlayback play = _plays[0];
            int last = play.FrameCount - 1;
            if (last < 0)
                return;
            int idx = index;
            if (idx < 0)
                idx = 0;
            if (idx > last)
                idx = last;
            _paused = true;
            play.SeekFrame(idx);
            _clock = play.FrameTime(idx);
            // TickTo only advances; secondary ghosts must Seek on rewinds.
            for (int i = 1; i < _plays.Count; i++)
                _plays[i].Seek(_clock);
        }

        /// <summary>Clamp + jump the master clock and re-seek every playback.</summary>
        private void SeekAll(float seconds)
        {
            float t = seconds;
            if (t < 0f)
                t = 0f;
            float duration = Duration;
            if (t > duration)
                t = duration;
            _clock = t;
            for (int i = 0; i < _plays.Count; i++)
                _plays[i].Seek(t);
        }

        private void CameraTick(float dt)
        {
            if (_camera.Lost)
            {
                // Scene reload destroyed the rig; the fresh scene has a fresh one.
                _camera.AbandonLost();
                _cameraRetryIn = 0f;
            }
            if (!_camera.Active)
            {
                _cameraRetryIn -= dt;
                if (_cameraRetryIn > 0f)
                    return;
                _cameraRetryIn = CameraRetrySec;
                if (!_camera.Take())
                    return;
            }
            if (_mode == ViewMode.Inspect && _overlay == null && _camera.Cam != null)
            {
                _overlay = _camera.Cam.gameObject.AddComponent<InspectorOverlay>();
                BuildTrails();
                _log.LogInfo("inspector overlay attached to the spectator camera.");
            }
            if (_mode != ViewMode.Inspect && _overlay != null)
                DetachOverlay();

            // Watch: always follow selected target (lock or smooth).
            // Spectate / Inspect: free-fly unless user locked POV (>= 0).
            if (_mode == ViewMode.Watch)
            {
                if (_pov < 0 && _plays.Count > 0)
                    _pov = 0;
                if (_pov >= 0 && _pov < _plays.Count && _plays[_pov].GhostAlive)
                    _camera.FollowTick(dt, _plays[_pov].GhostPosition,
                        hardLock: _watchCam == WatchCameraMode.Lock);
            }
            else if (_pov >= 0 && _pov < _plays.Count && _plays[_pov].GhostAlive)
            {
                _camera.FollowTick(dt, _plays[_pov].GhostPosition, hardLock: false);
            }
            else
            {
                _camera.FreeTick(dt);
            }
        }

        // ---------- inspector internals ----------

        /// <summary>
        /// Precompute the whole-replay pot and hammer trail polylines, decimated
        /// to at most MaxTrailSegments segments (the last frame is always kept).
        /// </summary>
        private void BuildTrails()
        {
            if (_overlay == null || _plays.Count == 0)
                return;
            ReplayPlayback play = _plays[0];
            int n = play.FrameCount;
            if (n < 2)
                return;
            int step = (n - 1 + MaxTrailSegments - 1) / MaxTrailSegments;
            if (step < 1)
                step = 1;
            int points = (n - 1) / step + 1;
            var pot = new List<Vector2>(points + 1);
            var hammer = new List<Vector2>(points + 1);
            int last = -1;
            for (int i = 0; i < n; i += step)
            {
                ReplayFrame f = play.FrameAt(i);
                pot.Add(new Vector2(f.PotX, f.PotY));
                hammer.Add(new Vector2(f.HammerX, f.HammerY));
                last = i;
            }
            if (last != n - 1)
            {
                ReplayFrame f = play.FrameAt(n - 1);
                pot.Add(new Vector2(f.PotX, f.PotY));
                hammer.Add(new Vector2(f.HammerX, f.HammerY));
            }
            _overlay.PotTrail = pot.ToArray();
            _overlay.HammerTrail = hammer.ToArray();
            _log.LogInfo("inspector trails built: " + (pot.Count - 1) + " segments (decimation step "
                + step + " over " + n + " frames).");
        }

        /// <summary>Push the current frame's data and layer flags into the overlay.</summary>
        private void UpdateOverlay()
        {
            if (_mode != ViewMode.Inspect || _overlay == null || _plays.Count == 0)
                return;
            ReplayPlayback play = _plays[0];
            _overlay.ShowMarkers = _layerMarkers;
            _overlay.ShowBodies = _layerBodies;
            _overlay.ShowTrails = _layerTrails;
            _overlay.ShowVelocity = _layerVelocity;
            int idx = play.CurrentFrameIndex;
            ReplayFrame f = play.FrameAt(idx);
            _overlay.HasFrame = true;
            _overlay.Pot = new Vector2(f.PotX, f.PotY);
            _overlay.PotRotDeg = f.PotRotDeg;
            _overlay.Hammer = new Vector2(f.HammerX, f.HammerY);
            _overlay.Velocity = PotVelocityAt(idx);
            _overlay.BodyPoints.Clear();
            if (!_layerBodies)
                return;
            Rigidbody2D[] bodies = play.GhostBodies;
            if (bodies == null)
                return;
            StringBuilder names = _bodyLegend.Length == 0 ? new StringBuilder(64) : null;
            for (int i = 0; i < bodies.Length; i++)
            {
                Rigidbody2D rb = bodies[i];
                if (rb == null)
                    continue;
                _overlay.BodyPoints.Add(rb.position);
                if (names != null)
                {
                    if (names.Length > 0)
                        names.Append(", ");
                    names.Append(rb.name);
                }
            }
            if (names != null && names.Length > 0)
                _bodyLegend = names.ToString();
        }

        /// <summary>
        /// Pot velocity at a frame in u/s: central difference over the two
        /// neighbouring recorded frames (one-sided at the replay's ends).
        /// </summary>
        private Vector2 PotVelocityAt(int idx)
        {
            if (_plays.Count == 0)
                return Vector2.zero;
            ReplayPlayback play = _plays[0];
            int n = play.FrameCount;
            if (n < 2)
                return Vector2.zero;
            int i0 = idx > 0 ? idx - 1 : idx;
            int i1 = idx < n - 1 ? idx + 1 : idx;
            float dt = play.FrameTime(i1) - play.FrameTime(i0);
            if (dt <= 1e-6f)
                return Vector2.zero;
            ReplayFrame a = play.FrameAt(i0);
            ReplayFrame b = play.FrameAt(i1);
            return new Vector2((b.PotX - a.PotX) / dt, (b.PotY - a.PotY) / dt);
        }

        /// <summary>
        /// HUD inspector card: frame index/total, exact frame time, recorded pot
        /// and hammer values, pot speed, active layer letters (plus the body
        /// legend while B is on).
        /// </summary>
        public string InspectorPanelText
        {
            get
            {
                if (_mode != ViewMode.Inspect || _plays.Count == 0)
                    return "";
                ReplayPlayback play = _plays[0];
                int idx = play.CurrentFrameIndex;
                ReplayFrame f = play.FrameAt(idx);
                float speed = PotVelocityAt(idx).magnitude;
                string layers = (_layerMarkers ? "M " : "") + (_layerBodies ? "B " : "")
                    + (_layerTrails ? "T " : "") + (_layerVelocity ? "V " : "");
                layers = layers.Length > 0 ? layers.TrimEnd() : "none";
                var sb = new StringBuilder(256);
                sb.Append("FRAME  ").Append((idx + 1).ToString(CultureInfo.InvariantCulture))
                    .Append(" / ").Append(play.FrameCount.ToString(CultureInfo.InvariantCulture)).Append('\n');
                sb.Append("TIME   ")
                    .Append(HudOverlay.FormatClock(TimeSpan.FromSeconds(play.FrameTime(idx)))).Append('\n');
                sb.Append("CMD    ").Append(f.Cmd == ReplayCmdType.Teleport ? "TELEPORT" : "INPUT")
                    .AppendFormat(CultureInfo.InvariantCulture,
                        "  hj {0:0.#}  sj {1:0.#}\n", f.HingeMotorSpeed, f.SliderMotorSpeed);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "POT    x {0:0.000}  y {1:0.000}  rot {2:0.0}\n", f.PotX, f.PotY, f.PotRotDeg);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "HAMMER x {0:0.000}  y {1:0.000}\n", f.HammerX, f.HammerY);
                sb.AppendFormat(CultureInfo.InvariantCulture, "SPEED  {0:0.00} u/s\n", speed);
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "RATE   {0:0.#} Hz  (recorded)  interp {1}\n",
                    play.TickHz, _interpolate ? "ON" : "OFF");
                sb.Append("CAM    ").Append(_pov >= 0 ? "LOCK (L free, G snap)" : "FREE (L lock, G snap)").Append('\n');
                sb.Append("LAYERS ").Append(layers).Append("  [M/B/T/V]  ,/. step  Home/End");
                if (_layerBodies && _bodyLegend.Length > 0)
                    sb.Append('\n').Append("BODIES ").Append(_bodyLegend);
                return sb.ToString();
            }
        }
    }
}
