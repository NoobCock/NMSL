using System;
using System.Globalization;
using System.IO;
using BepInEx.Logging;
using NMSL.Shared.Replay;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Offline practice / challenge / spectate playback of an NMSLRPL2 v3 tape.
    ///
    /// Drive model: kinematic <b>hinge jointAngle + slider jointTranslation</b>
    /// (plus pot pose) — the same state GOI joints hold after each FixedUpdate.
    /// Tip mass is a result of that chain (validated against recorded HammerX/Y).
    /// Samples drain in <see cref="Tick"/> with look-ahead so interpolation works.
    /// </summary>
    internal sealed class ReplayPlayback
    {
        private readonly ManualLogSource _log;
        private readonly ReplayData _data;
        private readonly float _tickDt;
        private readonly bool _hasJointTrack;
        private GhostRenderer _ghost;
        private float _clock;
        private int _frameIndex; // next frame to apply
        private bool _interpolate = true;

        private ReplayPlayback(ManualLogSource log, ReplayData data, string fileName)
        {
            _log = log;
            _data = data;
            FileName = fileName;
            float hz = data.Header.TickHz > 0.01f ? data.Header.TickHz : ReplayData.DefaultTickHz;
            _tickDt = 1f / hz;
            // v3+ INPUT carries hj.jointAngle / sj.jointTranslation. v2 is tip-only.
            _hasJointTrack = data.Header.Version >= 3;
        }

        public string FileName { get; private set; }

        public Color? GhostTint { get; set; }

        public string PlayerName
        {
            get { return string.IsNullOrEmpty(_data.Header.Player) ? "Replay" : _data.Header.Player; }
        }

        public long FinishTimeMs
        {
            get { return _data.Header.TimeMs; }
        }

        public int FrameCount
        {
            get { return _data.Frames.Count; }
        }

        public float TickDt
        {
            get { return _tickDt; }
        }

        public float TickHz
        {
            get
            {
                float hz = _data.Header.TickHz;
                return hz > 0.01f ? hz : ReplayData.DefaultTickHz;
            }
        }

        /// <summary>
        /// When true, pot/hammer pose lerps between buffered samples.
        /// When false, hard-steps each tape frame (inspect / frame step).
        /// </summary>
        public bool Interpolate
        {
            get { return _interpolate; }
            set
            {
                _interpolate = value;
                if (_ghost != null)
                    _ghost.Interpolate = value;
            }
        }

        public int CurrentFrameIndex
        {
            get
            {
                int last = _data.Frames.Count - 1;
                if (last < 0)
                    return 0;
                int idx = _frameIndex - 1;
                if (idx < 0)
                    idx = 0;
                if (idx > last)
                    idx = last;
                return idx;
            }
        }

        public ReplayFrame FrameAt(int index)
        {
            int last = _data.Frames.Count - 1;
            if (index < 0)
                index = 0;
            if (index > last)
                index = last;
            return _data.Frames[index];
        }

        public float FrameTime(int index)
        {
            return index * _tickDt;
        }

        public float Clock
        {
            get { return _clock; }
        }

        public bool Started
        {
            get { return _ghost != null; }
        }

        public bool GhostAlive
        {
            get { return _ghost != null && _ghost.Active; }
        }

        public float GhostAltitude
        {
            get { return _ghost != null && _ghost.Active ? _ghost.PotY : 0f; }
        }

        public Vector2 GhostPosition
        {
            get { return _ghost != null && _ghost.Active ? _ghost.RootPos : Vector2.zero; }
        }

        public float DurationSec
        {
            get { return _data.Frames.Count > 1 ? (_data.Frames.Count - 1) * _tickDt : 0f; }
        }

        public bool Finished
        {
            get
            {
                return Started && _frameIndex >= _data.Frames.Count
                    && _clock >= (_data.Frames.Count - 1) * _tickDt;
            }
        }

        public static ReplayPlayback TryLoad(ManualLogSource log, string replaysDir, string fileName)
        {
            try
            {
                string path = Path.Combine(replaysDir, fileName);
                if (!File.Exists(path))
                {
                    log.LogError("replay file not found: " + path);
                    return null;
                }
                ReplayData data = ReplayData.LoadFile(path);
                if (data.Frames == null || data.Frames.Count == 0)
                {
                    log.LogError("replay has no frames: " + path);
                    return null;
                }
                log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "replay loaded: {0} ({1} frames @ {2:0.#} Hz NMSLRPL2 v{3}{4}, player '{5}', time {6} ms, duration {7} ms)",
                    fileName, data.Frames.Count, data.Header.TickHz, data.Header.Version,
                    data.Header.Version >= 3 ? " joint-track" : " display-only",
                    data.Header.Player, data.Header.TimeMs, data.Header.DurationMs));
                return new ReplayPlayback(log, data, fileName);
            }
            catch (InvalidDataException ex)
            {
                log.LogError("replay load failed (" + fileName + "): " + ex.Message
                    + " — skip this file or re-record with the current mod.");
                return null;
            }
            catch (Exception ex)
            {
                log.LogError("replay load failed (" + fileName + "): " + ex);
                return null;
            }
        }

        public bool Start(PlayerLocator locator)
        {
            var ghost = new GhostRenderer(_log, GhostTint, physicalColliders: false, motorTape: false);
            if (!ghost.Spawn(locator))
                return false;
            ghost.Interpolate = _interpolate;
            _ghost = ghost;
            _clock = 0f;
            _frameIndex = 0;
            // Seed first sample + one ahead so the first Tick can lerp.
            EnsureSamplesThrough(_tickDt, hardSnapFirst: true);
            _ghost.Tick(0f);
            return true;
        }

        /// <summary>
        /// Wall-clock advance: drain tape samples through the current clock (plus one
        /// step of look-ahead for lerp), then sample the ghost pose buffer.
        /// </summary>
        public void Tick(float unscaledDt)
        {
            if (_ghost == null || !_ghost.Active)
                return;
            if (unscaledDt < 0f)
                unscaledDt = 0f;
            _clock += unscaledDt;
            // Look-ahead one tape tick so Interpolate always has a hi sample when
            // the clock sits between frames (FixedUpdate-only drain was always late).
            EnsureSamplesThrough(_clock + _tickDt, hardSnapFirst: false);
            _ghost.Tick(_clock);
        }

        /// <summary>Absolute clock slave (challenge/spectate). Never rewinds.</summary>
        public void TickTo(float clockSeconds)
        {
            if (_ghost == null || !_ghost.Active)
                return;
            if (clockSeconds > _clock)
                _clock = clockSeconds;
            EnsureSamplesThrough(_clock + _tickDt, hardSnapFirst: false);
            _ghost.Tick(_clock);
        }

        /// <summary>
        /// FixedUpdate: also drain samples (in case Update is sparse). Safe no-op when
        /// Tick already filled the buffer for this clock.
        /// </summary>
        public void FixedTick()
        {
            if (_ghost == null || !_ghost.Active)
                return;
            EnsureSamplesThrough(_clock + _tickDt, hardSnapFirst: false);
        }

        public bool RespawnGhost(PlayerLocator locator)
        {
            var ghost = new GhostRenderer(_log, GhostTint, physicalColliders: false, motorTape: false);
            if (!ghost.Spawn(locator))
                return false;
            ghost.Interpolate = _interpolate;
            if (_ghost != null)
                _ghost.Destroy();
            _ghost = ghost;
            Seek(_clock);
            return true;
        }

        public void Seek(float seconds)
        {
            float t = seconds;
            if (t < 0f)
                t = 0f;
            float max = DurationSec;
            if (t > max)
                t = max;
            _clock = t;
            int target = (int)(t / _tickDt + 1e-4f);
            if (target < 0)
                target = 0;
            if (target > _data.Frames.Count - 1)
                target = Math.Max(0, _data.Frames.Count - 1);
            SeekFrame(target);
        }

        public void SeekFrame(int index)
        {
            int last = _data.Frames.Count - 1;
            if (last < 0)
                return;
            if (index < 0)
                index = 0;
            if (index > last)
                index = last;
            _clock = index * _tickDt;

            if (_ghost == null || !_ghost.Active)
            {
                _frameIndex = index;
                return;
            }

            int key = _data.FindPriorTeleport(index);
            if (key < 0)
                key = 0;

            _ghost.ClearPoses();
            _frameIndex = key;
            // Snap keyframe, then walk display poses. Keep a short window ending at
            // the seek target so Interpolate still has neighbors without pushing
            // the entire tape into the buffer.
            ApplyDisplayFrame(_data.Frames[_frameIndex], hardSnap: true);
            _frameIndex++;
            // Seed a small look-back window for smooth interp after seek (~0.25s).
            int window = (int)(0.25f / _tickDt);
            if (window < 2)
                window = 2;
            int startFill = index - window;
            if (startFill < key + 1)
                startFill = key + 1;
            // If we skipped frames before startFill, jump frame index and snap once.
            if (startFill > _frameIndex)
            {
                _frameIndex = startFill;
            }
            while (_frameIndex <= index)
            {
                ApplyDisplayFrame(_data.Frames[_frameIndex], hardSnap: false);
                _frameIndex++;
            }
            // One look-ahead sample past the seek point when available.
            if (_frameIndex < _data.Frames.Count)
            {
                ApplyDisplayFrame(_data.Frames[_frameIndex], hardSnap: false);
                _frameIndex++;
            }
            _ghost.Tick(_clock);
        }

        public Rigidbody2D[] GhostBodies
        {
            get { return _ghost != null && _ghost.Active ? _ghost.Bodies : null; }
        }

        public void Destroy()
        {
            if (_ghost != null)
            {
                _ghost.Destroy();
                _ghost = null;
            }
        }

        /// <summary>
        /// Push tape frames until the pose buffer covers time <paramref name="throughTime"/>.
        /// </summary>
        private void EnsureSamplesThrough(float throughTime, bool hardSnapFirst)
        {
            if (_ghost == null || _data.Frames == null || _data.Frames.Count == 0)
                return;
            int target = (int)(throughTime / _tickDt + 1e-4f);
            if (target < 0)
                target = 0;
            // Need sample index `target` present → push while _frameIndex <= target
            if (target > _data.Frames.Count - 1)
                target = _data.Frames.Count - 1;

            bool first = hardSnapFirst && _frameIndex == 0;
            // Cap burst so a huge seek-via-clock can't hitch for seconds.
            int budget = 64;
            while (_frameIndex <= target && _frameIndex < _data.Frames.Count && budget-- > 0)
            {
                ApplyDisplayFrame(_data.Frames[_frameIndex], hardSnap: first);
                first = false;
                _frameIndex++;
            }
        }

        private void ApplyDisplayFrame(ReplayFrame f, bool hardSnap)
        {
            if (_ghost == null)
                return;
            bool snap = hardSnap || f.Cmd == ReplayCmdType.Teleport;
            LivePose pose = ToLivePose(f);
            float t = Math.Max(0, _frameIndex) * _tickDt;
            if (snap)
            {
                _ghost.ClearPoses();
                _ghost.PushPose(t, pose);
            }
            else
            {
                _ghost.PushPose(t, pose);
            }
        }

        /// <summary>
        /// Tape sample → ghost pose. v3+ uses joint state as drive; v2 uses pot/tip only.
        /// TELEPORT always carries joint fields.
        /// </summary>
        private LivePose ToLivePose(ReplayFrame f)
        {
            bool joints = _hasJointTrack || f.Cmd == ReplayCmdType.Teleport;
            return new LivePose
            {
                PotX = f.PotX,
                PotY = f.PotY,
                PotRotDeg = f.PotRotDeg,
                HammerX = f.HammerX,
                HammerY = f.HammerY,
                HingePos = f.HingePos,
                SliderPos = f.SliderPos,
                HasJoints = joints,
            };
        }
    }
}
