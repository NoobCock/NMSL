using System;
using System.Diagnostics;
using BepInEx.Logging;
using NMSL.Shared;
using NMSL.Shared.Replay;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Records the local run as NMSLRPL2 FixedUpdate tape (TAS-port).
    /// Policy (enforced by <c>NmslRuntime.CompetitiveSoftReset</c>):
    /// <list type="bullet">
    /// <item>Duel: one continuous tape — soft-reset TELEPORTs stay on the recording.</item>
    /// <item>Speedrun/challenge: discard + re-begin on soft-reset so resets never appear
    /// on the uploaded tape.</item>
    /// </list>
    /// Each physics tick emits either INPUT (hinge/slider motor speeds) or TELEPORT
    /// (full 6-RB + player + joint snapshot). Tip world coords are NOT the drive signal.
    /// </summary>
    internal sealed class ReplayRecorder
    {
        public const float TapeTickHz = ReplayData.DefaultTickHz; // 120
        private const int MaxFrames = 540000; // ~75 min @ 120 Hz
        /// <summary>Pot displacement larger than this (and not explained by climb) forces TELEPORT.</summary>
        private const float TeleportPosThreshold = 8f;

        private readonly ManualLogSource _log;
        private readonly Stopwatch _wall = new Stopwatch();
        private ReplayData _data;
        private bool _capWarned;
        private bool _pendingTeleport;
        private bool _hasLastPot;
        private Vector2 _lastPot;
        private float _savedFixedDt = -1f;

        public ReplayRecorder(ManualLogSource log)
        {
            _log = log;
        }

        public bool Recording { get; private set; }

        public int FrameCount
        {
            get { return _data != null ? _data.Frames.Count : 0; }
        }

        public float TickHz
        {
            get { return TapeTickHz; }
        }

        /// <summary>
        /// Start recording at Go. Forces <c>Time.fixedDeltaTime = 1/120</c> for the
        /// duration of the tape (restored on Finish/Discard).
        /// </summary>
        public void Begin(GameMode mode, string player, float tickHz = TapeTickHz)
        {
            // tickHz arg kept for call-site compat; TAS-port tape is always 120 Hz.
            _data = new ReplayData();
            _data.Header.Version = ReplayData.CurrentVersion;
            _data.Header.Mode = mode;
            _data.Header.Player = player ?? "";
            _data.Header.StartedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            _data.Header.TickHz = TapeTickHz;
            _data.Header.GameVersion = "1.6";
            _data.Header.MapId = "default";
            int prealloc = (int)(TapeTickHz * 60f * 20f);
            if (prealloc > MaxFrames)
                prealloc = MaxFrames;
            if (_data.Frames.Capacity < prealloc)
                _data.Frames.Capacity = prealloc;
            _capWarned = false;
            _pendingTeleport = true; // first tick = match-start / pin snapshot
            _hasLastPot = false;
            Recording = true;
            _wall.Reset();
            _wall.Start();
            EnsureFixedDt();
            _log.LogInfo("replay recording started (NMSLRPL2 mode " + mode + ", player '"
                + (player ?? "") + "', " + TapeTickHz.ToString("0.#") + " Hz FixedUpdate).");
        }

        /// <summary>
        /// Mark the next FixedUpdate sample as TELEPORT (soft-reset pin completion,
        /// match-start pin, or explicit mod teleport). Duel keeps it on the continuous
        /// tape; speedrun callers discard+rebegin before this.
        /// </summary>
        public void NotifyTeleport()
        {
            if (!Recording)
                return;
            _pendingTeleport = true;
        }

        /// <summary>
        /// Sample once per FixedUpdate after PlayerControl has written motors.
        /// Captures hinge/slider motorSpeed; emits TELEPORT on request or pot discontinuity.
        /// </summary>
        public void SampleFixed(PlayerControl pc)
        {
            if (!Recording || _data == null || pc == null)
                return;
            if (_data.Frames.Count >= MaxFrames)
            {
                if (!_capWarned)
                {
                    _capWarned = true;
                    _log.LogWarning("replay frame cap reached (" + MaxFrames
                        + " frames); recording truncated.");
                }
                return;
            }

            EnsureFixedDt();

            float hingeSpeed = 0f;
            float sliderSpeed = 0f;
            float hingePos = 0f;
            float sliderPos = 0f;
            try
            {
                if (pc.hj != null)
                {
                    hingeSpeed = pc.hj.motor.motorSpeed;
                    hingePos = pc.hj.jointAngle;
                }
                if (pc.sj != null)
                {
                    sliderSpeed = pc.sj.motor.motorSpeed;
                    sliderPos = pc.sj.jointTranslation;
                }
            }
            catch
            {
                // joints may be briefly unavailable during scene churn
            }

            // Display track = pot body + tip MASS (Rigidbody2D COM). On GOI the tip
            // COM sits on the front face of the head; tip.position is the sharp/back
            // face. Playback must match COM (see GhostRenderer.TipMassWorld), not
            // tip.position, or the sharp point lands on the recorded front.
            Vector2 pot = _hasLastPot ? _lastPot : Vector2.zero;
            float potRot = 0f;
            Vector2 hammer = pot;
            bool potOk = false;
            try
            {
                Rigidbody2D potRb = pc.GetComponent<Rigidbody2D>();
                if (potRb != null)
                {
                    pot = potRb.position;
                    potRot = potRb.rotation;
                    potOk = true;
                }
                else if (pc.transform != null)
                {
                    Vector3 tp = pc.transform.position;
                    pot = new Vector2(tp.x, tp.y);
                    potRot = pc.transform.eulerAngles.z;
                    potOk = true;
                }
            }
            catch
            {
                potOk = false;
            }
            try
            {
                // Prefer live Rigidbody2D.position (physics mass / front face) during
                // FixedUpdate — this is what the sim uses. Fall back to TransformPoint.
                hammer = TipMassWorld(pc != null ? pc.tip : null);
            }
            catch
            {
                hammer = pot;
            }

            bool teleport = _pendingTeleport;
            if (!teleport && potOk && _hasLastPot)
            {
                float d = Vector2.Distance(pot, _lastPot);
                // One FixedUpdate of climb cannot jump many units; large snaps are
                // soft-reset / save-restore / mod teleport. Ignore failed pot reads.
                if (d > TeleportPosThreshold)
                    teleport = true;
            }

            ReplayFrame frame;
            if (teleport)
            {
                frame = CaptureTeleport(pc, hingeSpeed, sliderSpeed);
                _pendingTeleport = false;
            }
            else
            {
                frame = ReplayFrame.MakeInput(hingeSpeed, sliderSpeed);
                // Joint state is the View drive signal (not tip-distance IK).
                frame.HingePos = hingePos;
                frame.SliderPos = sliderPos;
                // Display track for BotPlayer / spectate trails / tip validation.
                frame.PotX = pot.x;
                frame.PotY = pot.y;
                frame.PotRotDeg = potRot;
                frame.HammerX = hammer.x;
                frame.HammerY = hammer.y;
            }

            _data.Frames.Add(frame);
            if (potOk || teleport)
            {
                _lastPot = pot;
                _hasLastPot = true;
            }
        }

        /// <summary>
        /// Stop at finish/abort. DurationMs = wall time; timeMs = finish or -1.
        /// Restores fixedDeltaTime. Returns the finished replay or null.
        /// </summary>
        public ReplayData Finish(long timeMs)
        {
            if (!Recording || _data == null)
                return null;
            Recording = false;
            _wall.Stop();
            RestoreFixedDt();
            _data.Header.DurationMs = _wall.ElapsedMilliseconds;
            _data.Header.TimeMs = timeMs;
            _data.Header.TickHz = TapeTickHz;
            _data.Header.Version = ReplayData.CurrentVersion;
            ReplayData done = _data;
            _data = null;
            _log.LogInfo("replay recording stopped: " + done.Frames.Count + " frames @ "
                + TapeTickHz.ToString("0.#") + " Hz, duration "
                + done.Header.DurationMs + " ms, time " + timeMs + " ms.");
            return done;
        }

        public void Discard()
        {
            Recording = false;
            _data = null;
            _wall.Reset();
            _pendingTeleport = false;
            _hasLastPot = false;
            RestoreFixedDt();
        }

        private static ReplayFrame CaptureTeleport(PlayerControl pc, float hingeSpeed, float sliderSpeed)
        {
            var f = new ReplayFrame
            {
                Cmd = ReplayCmdType.Teleport,
                HingeMotorSpeed = 0f, // design: zero motors on TELEPORT
                SliderMotorSpeed = 0f,
            };

            Transform root = pc.transform;
            Vector3 p = root.position;
            Quaternion q = root.rotation;
            f.PlayerPosX = p.x; f.PlayerPosY = p.y; f.PlayerPosZ = p.z;
            f.PlayerRotX = q.x; f.PlayerRotY = q.y; f.PlayerRotZ = q.z; f.PlayerRotW = q.w;

            // Match ghost body cache (includeInactive) so TELEPORT RB order/count
            // stays stable if any child is briefly inactive.
            Rigidbody2D[] rbs = root.GetComponentsInChildren<Rigidbody2D>(true);
            int n = Mathf.Min(ReplayFrame.RbCount, rbs != null ? rbs.Length : 0);
            for (int i = 0; i < n; i++)
            {
                Rigidbody2D rb = rbs[i];
                if (rb == null)
                    continue;
                f.SetRb(i, new RbSnapshot
                {
                    PosX = rb.position.x,
                    PosY = rb.position.y,
                    VelX = rb.velocity.x,
                    VelY = rb.velocity.y,
                    AngVel = rb.angularVelocity,
                    Angle = rb.rotation,
                });
            }

            try
            {
                if (pc.hj != null)
                {
                    f.HingePos = pc.hj.jointAngle;
                    f.HingeVel = pc.hj.jointSpeed;
                }
                if (pc.sj != null)
                {
                    f.SliderPos = pc.sj.jointTranslation;
                    f.SliderVel = pc.sj.jointSpeed;
                }
            }
            catch
            {
                // joint read can fail mid-teardown
            }

            // Display HammerX/Y = tip mass/COM (front face). Rb5 body snapshot above
            // already wrote COM via rb.position; re-assert tip mass in case hierarchy
            // order differed from tip transform.
            try
            {
                Vector2 mass = TipMassWorld(pc != null ? pc.tip : null);
                if (mass.sqrMagnitude > 1e-12f || (pc != null && pc.tip != null))
                {
                    f.HammerX = mass.x;
                    f.HammerY = mass.y;
                }
            }
            catch
            {
                // leave Rb5 from body loop
            }

            // Ignore live motors arg for TELEPORT (already zeroed); keep signature for clarity.
            _ = hingeSpeed;
            _ = sliderSpeed;
            return f;
        }

        /// <summary>
        /// Tip rigidbody centre of mass in world space. GOI places tip mass on the
        /// front face of the head; transform origin is the sharp/back side.
        /// During FixedUpdate <see cref="Rigidbody2D.position"/> is the sim mass.
        /// </summary>
        internal static Vector2 TipMassWorld(Transform tip)
        {
            if (tip == null)
                return Vector2.zero;
            try
            {
                Rigidbody2D rb = tip.GetComponent<Rigidbody2D>();
                if (rb != null)
                {
                    // Live physics COM (authoritative while simulating).
                    if (!rb.isKinematic || rb.simulated)
                        return rb.position;
                    return tip.TransformPoint(rb.centerOfMass);
                }
            }
            catch
            {
                // fall through
            }
            return tip.position;
        }

        private void EnsureFixedDt()
        {
            try
            {
                float want = 1f / TapeTickHz;
                if (Mathf.Abs(Time.fixedDeltaTime - want) > 1e-6f)
                {
                    if (_savedFixedDt < 0f)
                        _savedFixedDt = Time.fixedDeltaTime;
                    Time.fixedDeltaTime = want;
                }
            }
            catch
            {
                // ignore
            }
        }

        private void RestoreFixedDt()
        {
            try
            {
                if (_savedFixedDt > 0f)
                {
                    Time.fixedDeltaTime = _savedFixedDt;
                    _savedFixedDt = -1f;
                }
            }
            catch
            {
                // ignore
            }
        }
    }
}
