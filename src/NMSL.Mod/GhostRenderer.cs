using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using NMSL.Shared.Replay;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Ghost clone of the live Player. Geometry (from Assembly-CSharp + MP recon):
    /// <list type="bullet">
    /// <item>Hub → Slider → Handle is the physics pole.</item>
    /// <item>Tip (<c>PlayerControl.tip</c> / <c>Handle/PoleMiddle/Tip</c>) is the hammer HEAD
    /// at the FAR end of the handle — that is what HammerX/Y records.</item>
    /// <item>Hands IK to <c>gripCenterLeft/Right</c> on the handle (NEAR end, toward the pot),
    /// NOT to the tip. PoseControl does this when ModNoHammer is off.</item>
    /// <item>Visible shaft is Mesh/Skinned under Handle (climbinghammer_remap) plus
    /// the dude-side "handle" skinned mesh driven by the Animator.</item>
    /// </list>
    /// No synthetic audio: ghost sound scripts are disabled so we never bypass
    /// the game's low-pass / ambience mixer.
    /// </summary>
    internal sealed class GhostRenderer
    {
        private const float SpriteGhostAlpha = 0.45f;
        /// <summary>GOI mesh shaders go invisible if _Color.a is low — keep meshes solid-ish.</summary>
        private const float MeshGhostAlpha = 0.95f;
        private const float AccentBlend = 0.30f;
        internal static readonly Color AccentHue = new Color(1f, 0.45f, 0.2f);

        private static readonly string[] StripComponents =
        {
            "MipmapBias", "Saviour", "Screener",
            // Silence grunts/pot rattle on ghosts. KEEP HammerCollisions so tip hits
            // use the vanilla AudioSource + HitSoundProvider (same mixer path).
            "PotSounds", "PlayerSounds",
            "StopSoundWhenFar", "RattlePot",
        };

        private static readonly FieldInfo PoseHipsField =
            AccessTools.Field(typeof(PoseControl), "hips");
        private static readonly FieldInfo PoseAnimatingField =
            AccessTools.Field(typeof(PoseControl), "animating");

        private static bool ShouldStrip(string typeName)
        {
            if (typeName.StartsWith("OnlyColliders", StringComparison.Ordinal))
                return true;
            return Array.IndexOf(StripComponents, typeName) >= 0;
        }

        private readonly ManualLogSource _log;
        private GameObject _ghost;
        private Transform _root;
        private Transform _hub;
        private Transform _slider;
        private Transform _handle;
        private Transform _tip;
        private Transform _gripL;
        private Transform _gripR;
        private Rigidbody2D[] _bodies;

        // Joint-driven calib (v3 tape): map recorded jointAngle/jointTranslation
        // onto Hub rotation + Handle local slide. Tip COM is a result of the chain.
        private bool _armOk;
        private bool _armFailLogged;
        private Vector3 _hubLocalPos;
        private Quaternion _handleLocalRot;
        private Vector3 _sliderLocalPos;
        private Quaternion _sliderLocalRot;
        /// <summary>Unit slide axis in Slider-local space (outward = tip farther from pot).</summary>
        private Vector3 _handleLocalDir;
        /// <summary>Full Handle.localPosition at calib (when translation = _sliderTrans0).</summary>
        private Vector3 _handleLocalPos0;
        /// <summary>sj.jointTranslation captured with _handleLocalPos0.</summary>
        private float _sliderTrans0;
        /// <summary>hj.referenceAngle at spawn.</summary>
        private float _hingeRefAngle;
        /// <summary>
        /// Constant bias so jointAngle formula matches live hierarchy at calib
        /// (attached.rot should equal connected + ref + jointAngle + bias).
        /// </summary>
        private float _hingeBiasDeg;
        private bool _tipErrLogged;

        private const float BufferKeepSec = 3f;
        private readonly System.Collections.Generic.List<float> _poseTimes =
            new System.Collections.Generic.List<float>(128);
        private readonly System.Collections.Generic.List<LivePose> _poseFrames =
            new System.Collections.Generic.List<LivePose>(128);

        private readonly Color _tint;
        private readonly float _blend;
        private readonly bool _physical;
        private readonly bool _motorTape;

        private LivePose _pendingPose;
        private bool _hasPendingPose;
        private GhostPoseDriver _lateDriver;
        private GhostArmStabilizer _armStabilizer;
        private PoseControl _poseControl;
        private HingeJoint2D _hinge;
        private SliderJoint2D _sliderJoint;
        private HammerCollisions _hammerCol;
        private AudioSource _hammerAudio;
        private GhostHammerAudio _hitAudio;

        // Rest forearm / grip locals — same constants PoseControl.Awake hardcodes.
        private Vector3 _leftHandReset = new Vector3(0f, 0.522f, 0f);
        private Vector3 _rightHandReset = new Vector3(0f, 0.522f, 0f);
        private Vector3 _leftGripCenterReset = new Vector3(0f, 0.182f, 0.09f);
        private Vector3 _rightGripCenterReset = new Vector3(0f, 0.171f, 0.063f);
        private bool _armRestCaptured;

        /// <param name="motorTape">
        /// When true, ghost is driven by NMSLRPL2 motor/teleport frames (non-kinematic
        /// joints + motors) instead of tip-IK LivePose samples.
        /// </param>
        public GhostRenderer(ManualLogSource log, Color? tint = null, bool physicalColliders = false,
            bool motorTape = false)
        {
            _log = log;
            _tint = tint ?? AccentHue;
            _blend = tint.HasValue ? 0.55f : AccentBlend;
            _physical = physicalColliders;
            _motorTape = motorTape;
        }

        public bool Active
        {
            get { return _ghost != null; }
        }

        internal Rigidbody2D[] Bodies
        {
            get { return _bodies; }
        }

        public float PotY
        {
            get { return _root != null ? _root.position.y : 0f; }
        }

        public bool Spawn(PlayerLocator locator)
        {
            try
            {
                if (locator == null || !locator.Located)
                {
                    _log.LogWarning("ghost spawn skipped: player not located.");
                    return false;
                }

                GameObject src = locator.PlayerRoot.gameObject;
                _ghost = UnityEngine.Object.Instantiate(src);
                _ghost.name = "NMSL.Ghost";
                _ghost.SetActive(false);
                _root = _ghost.transform;

                var pc = _ghost.GetComponent<PlayerControl>();
                if (pc != null)
                    pc.enabled = false;

                // Motor re-sim on a clone is experimental / unused for View; when on,
                // PoseControl must stay off so IK does not fight joint motors every LateUpdate.
                // Hierarchy first — tip needed before collider strip / hit audio setup.
                _hub = _root.Find("Hub");
                _slider = _hub != null ? _hub.Find("Slider") : null;
                _handle = _slider != null ? _slider.Find("Handle") : null;
                _tip = pc != null ? pc.tip : null;
                if (_tip == null && _handle != null)
                    _tip = _handle.Find("PoleMiddle/Tip");
                if (_tip == null && _handle != null)
                    _tip = FindNamedUnder(_handle, "Tip");

                if (pc != null)
                {
                    _hinge = pc.hj;
                    _sliderJoint = pc.sj;
                }

                // Ghost clone can lose / zero tip centerOfMass; copy from the live
                // climber so mass stays on the front face (not the sharp origin).
                CopyTipMassFromLive(locator);

                int stripped = 0;
                Component[] comps = _ghost.GetComponentsInChildren<Component>(true);
                for (int i = 0; i < comps.Length; i++)
                {
                    Component c = comps[i];
                    if (c == null)
                        continue;
                    // Keep HammerCollisions alive for vanilla tip hit/whoosh audio.
                    if (c is HammerCollisions)
                        continue;
                    if (ShouldStrip(c.GetType().Name))
                    {
                        if (c is Behaviour b)
                            b.enabled = false;
                        else
                            UnityEngine.Object.DestroyImmediate(c);
                        stripped++;
                    }
                }

                // Motor-tape ghosts need pot/body climb contacts (shadow physics).
                // Tip-IK ghosts only keep tip colliders for hit audio.
                bool keepClimbContacts = _physical || _motorTape;

                Transform sensor = _root.Find("PotCollider/Sensor");
                if (sensor != null)
                    UnityEngine.Object.DestroyImmediate(sensor.gameObject);
                if (!keepClimbContacts)
                {
                    Transform potCollider = _root.Find("PotCollider");
                    if (potCollider != null)
                        UnityEngine.Object.DestroyImmediate(potCollider.gameObject);
                }

                Camera[] cams = _ghost.GetComponentsInChildren<Camera>(true);
                for (int i = 0; i < cams.Length; i++)
                {
                    if (cams[i] != null)
                        UnityEngine.Object.DestroyImmediate(cams[i]);
                }

                // Keep tip (hammer head) colliders so HammerCollisions gets Terrain hits.
                // Motor-tape / physical: also keep pot/body colliders for climb contacts.
                // Pure tip-IK: strip non-tip so ghosts don't shove the player.
                Collider2D[] cols = _ghost.GetComponentsInChildren<Collider2D>(true);
                int colsRemoved = 0;
                int tipColsKept = 0;
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D col = cols[i];
                    if (col == null)
                        continue;
                    if (col.isTrigger)
                    {
                        UnityEngine.Object.DestroyImmediate(col);
                        colsRemoved++;
                        continue;
                    }
                    if (!keepClimbContacts && !IsTipRelatedCollider(col))
                    {
                        UnityEngine.Object.DestroyImmediate(col);
                        colsRemoved++;
                    }
                    else
                    {
                        tipColsKept++;
                    }
                }

                Rigidbody2D[] bodies = _ghost.GetComponentsInChildren<Rigidbody2D>(true);
                for (int i = 0; i < bodies.Length; i++)
                {
                    Rigidbody2D rb = bodies[i];
                    if (rb == null)
                        continue;
                    // Motor-tape ghosts simulate joints; tip-IK ghosts stay kinematic.
                    rb.isKinematic = !_motorTape;
                    rb.interpolation = RigidbodyInterpolation2D.None;
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    rb.simulated = true;
                    if (!_motorTape)
                    {
                        try { rb.useFullKinematicContacts = true; }
                        catch { /* older Unity */ }
                    }
                }
                _bodies = bodies;

                _poseControl = _ghost.GetComponentInChildren<PoseControl>(true);
                if (_poseControl != null)
                {
                    try
                    {
                        // Fast-forward only the dude animator (hand IK bind poses).
                        // Do NOT advance potAnim — that plays the get-out-of-pot
                        // sequence and leaves the character mesh sunk into the pot
                        // relative to the root we pose from the tape.
                        if (_poseControl.anim != null)
                        {
                            _poseControl.anim.Update(6f);
                            _poseControl.anim.Update(6f);
                        }
                        if (_poseControl.potAnim != null)
                        {
                            try { _poseControl.potAnim.enabled = false; }
                            catch { /* ignore */ }
                        }
                    }
                    catch (Exception ex)
                    {
                        _log.LogWarning("ghost wake-up fast-forward failed: " + ex.Message);
                    }

                    if (PoseHipsField != null)
                        PoseHipsField.SetValue(_poseControl, _poseControl.transform);
                    if (PoseAnimatingField != null)
                        PoseAnimatingField.SetValue(_poseControl, false);
                    _poseControl.handBlend = 1f;
                    _poseControl.blendAmt = 0f;

                    if (pc != null)
                    {
                        _poseControl.pc = pc;
                        if (pc.hj != null) { _poseControl.hinge = pc.hj; _hinge = pc.hj; }
                        if (pc.sj != null) { _poseControl.slider = pc.sj; _sliderJoint = pc.sj; }
                    }
                    if (_hinge == null)
                        _hinge = _poseControl.hinge;
                    if (_sliderJoint == null)
                        _sliderJoint = _poseControl.slider;

                    _gripL = _poseControl.gripCenterLeft;
                    _gripR = _poseControl.gripCenterRight;
                    if (_handle != null)
                    {
                        if (_gripL == null || !IsUnder(_gripL, _handle))
                        {
                            Transform found = FindNamedUnder(_handle, "gripCenterLeft");
                            if (found != null)
                            {
                                _gripL = found;
                                _poseControl.gripCenterLeft = found;
                            }
                        }
                        if (_gripR == null || !IsUnder(_gripR, _handle))
                        {
                            Transform found = FindNamedUnder(_handle, "gripCenterRight");
                            if (found != null)
                            {
                                _gripR = found;
                                _poseControl.gripCenterRight = found;
                            }
                        }
                    }

                    if (_poseControl.center != null && _tip != null
                        && _poseControl.center == _tip && _hub != null)
                        _poseControl.center = _hub;

                    // Display-track ghosts need PoseControl grip IK.
                    // Motor-tape clones must NOT run it — it overwrites joint-driven transforms.
                    _poseControl.enabled = !_motorTape;
                }

                SetupVanillaHammerAudio();

                int meshN = EnsureFullHammerVisible();
                TintRenderers();
                EnsureFullHammerVisible();

                MuteNonHammerAudio();

                // Ensure motor joints can actually drive (vanilla setPlayerStrength uses 10000×).
                if (_motorTape)
                    EnsureMotorTorque(pc);

                _ghost.SetActive(true);

                // Motor-tape ghosts keep climb colliders for shadow physics but must
                // never shove the live climber (challenge / side-by-side spectate).
                // physicalColliders only means "keep pot contacts with terrain", not
                // "collide with the live player".
                if (_motorTape)
                    IgnoreLivePlayerCollisions();

                if (_poseControl != null && PoseHipsField != null && !_motorTape)
                {
                    try { PoseHipsField.SetValue(_poseControl, _poseControl.transform); }
                    catch { /* ignore */ }
                }
                SetupVanillaHammerAudio();
                MuteNonHammerAudio();

                CalibrateArm();

                // Tip-IK LateUpdate drivers only — motor mode leaves physics alone.
                if (!_motorTape)
                {
                    _lateDriver = _ghost.GetComponent<GhostPoseDriver>()
                        ?? _ghost.AddComponent<GhostPoseDriver>();
                    _lateDriver.Owner = this;

                    _armStabilizer = _ghost.GetComponent<GhostArmStabilizer>()
                        ?? _ghost.AddComponent<GhostArmStabilizer>();
                    _armStabilizer.Owner = this;
                }

                CaptureArmRestPose();

                _hitAudio = new GhostHammerAudio(_log);
                _hitAudio.Bind(_hammerCol, _tip);

                _poseTimes.Clear();
                _poseFrames.Clear();

                _log.LogInfo("ghost spawned: stripped/disabled " + stripped
                    + ", colsRemoved=" + colsRemoved + ", tipColsKept=" + tipColsKept
                    + ", PoseControl=" + (_poseControl != null ? "ON" : "no")
                    + ", HammerCol=" + (_hammerCol != null)
                    + ", jointDrive=ON"
                    + ", arm=" + (_armOk ? "ok" : "FAIL")
                    + ", tip=" + (_tip != null ? _tip.name : "null")
                    + ", t0=" + _sliderTrans0.ToString("0.00")
                    + ", hingeBias=" + _hingeBiasDeg.ToString("0.00")
                    + ", hammerMeshes=" + meshN + ".");
                return true;
            }
            catch (Exception ex)
            {
                _log.LogError("ghost spawn failed: " + ex);
                Destroy();
                return false;
            }
        }

        public void ClearPoses()
        {
            _poseTimes.Clear();
            _poseFrames.Clear();
            if (_hitAudio != null)
                _hitAudio.ResetMotion();
        }

        public void PushPose(float t, LivePose pose)
        {
            if (_motorTape)
                return; // motor-tape ghosts ignore tip IK samples
            int n = _poseTimes.Count;
            if (n > 0 && t <= _poseTimes[n - 1] + 1e-5f)
                return;
            _poseTimes.Add(t);
            _poseFrames.Add(pose);
            float cutoff = t - BufferKeepSec;
            int drop = 0;
            while (drop < _poseTimes.Count - 2 && _poseTimes[drop] < cutoff)
                drop++;
            if (drop > 0)
            {
                _poseTimes.RemoveRange(0, drop);
                _poseFrames.RemoveRange(0, drop);
            }
        }

        /// <summary>
        /// When true (default), pot/hammer pose lerps between buffered samples.
        /// When false, snaps to the latest sample at or before the clock (stepped).
        /// Motor-tape mode always steps (no tip lerp).
        /// </summary>
        public bool Interpolate { get; set; } = true;

        public void Tick(float t)
        {
            if (_motorTape)
            {
                TickMotorVisual();
                return;
            }
            try
            {
                int n = _poseTimes.Count;
                if (_ghost == null || n == 0)
                    return;
                LivePose pose;
                if (t <= _poseTimes[0])
                    pose = _poseFrames[0];
                else if (t >= _poseTimes[n - 1])
                    pose = _poseFrames[n - 1];
                else
                {
                    int hi = n - 1;
                    while (hi > 0 && _poseTimes[hi - 1] > t)
                        hi--;
                    int lo = hi - 1;
                    if (!Interpolate)
                    {
                        pose = _poseFrames[lo];
                    }
                    else
                    {
                        float span = _poseTimes[hi] - _poseTimes[lo];
                        float a = span <= 1e-5f ? 1f : Mathf.Clamp01((t - _poseTimes[lo]) / span);
                        LivePose p0 = _poseFrames[lo];
                        LivePose p1 = _poseFrames[hi];
                        pose = new LivePose
                        {
                            PotX = Mathf.Lerp(p0.PotX, p1.PotX, a),
                            PotY = Mathf.Lerp(p0.PotY, p1.PotY, a),
                            PotRotDeg = Mathf.LerpAngle(p0.PotRotDeg, p1.PotRotDeg, a),
                            HammerX = Mathf.Lerp(p0.HammerX, p1.HammerX, a),
                            HammerY = Mathf.Lerp(p0.HammerY, p1.HammerY, a),
                            HingePos = Mathf.LerpAngle(p0.HingePos, p1.HingePos, a),
                            SliderPos = Mathf.Lerp(p0.SliderPos, p1.SliderPos, a),
                            HasJoints = p0.HasJoints || p1.HasJoints,
                        };
                    }
                }
                SetPose(pose);
                float adt = Time.unscaledDeltaTime;
                if (adt < 1e-4f || adt > 0.15f)
                    adt = 1f / 30f;
                if (_hitAudio != null)
                    _hitAudio.Tick(adt);
            }
            catch (Exception ex)
            {
                _log.LogError("ghost tick failed: " + ex);
                Destroy();
            }
        }

        /// <summary>Animator / hit-audio tick while motors drive the physics pose.</summary>
        public void TickMotorVisual()
        {
            if (_ghost == null || !_motorTape)
                return;
            try
            {
                DriveAnimatorAndFold();
                float adt = Time.unscaledDeltaTime;
                if (adt < 1e-4f || adt > 0.15f)
                    adt = 1f / 120f;
                if (_hitAudio != null)
                    _hitAudio.Tick(adt);
            }
            catch (Exception ex)
            {
                _log.LogError("ghost motor visual tick failed: " + ex);
            }
        }

        /// <summary>
        /// Apply hinge/slider motor speeds like TAS DoPlayback → PlayerControl motor write.
        /// Clamped to vanilla ±800 / ±50. View playback does not use this path (display track).
        /// </summary>
        public void ApplyMotors(float hingeSpeed, float sliderSpeed)
        {
            if (_ghost == null)
                return;
            try
            {
                hingeSpeed = Mathf.Clamp(hingeSpeed, -800f, 800f);
                sliderSpeed = Mathf.Clamp(sliderSpeed, -50f, 50f);
                if (_hinge != null)
                {
                    JointMotor2D m = _hinge.motor;
                    m.motorSpeed = hingeSpeed;
                    if (m.maxMotorTorque < 100f)
                        m.maxMotorTorque = 10000f;
                    _hinge.motor = m;
                    _hinge.useMotor = true;
                }
                if (_sliderJoint != null)
                {
                    JointMotor2D m = _sliderJoint.motor;
                    m.motorSpeed = sliderSpeed;
                    if (m.maxMotorTorque < 100f)
                        m.maxMotorTorque = 10000f;
                    _sliderJoint.motor = m;
                    _sliderJoint.useMotor = true;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("ghost ApplyMotors failed: " + ex.Message);
            }
        }

        private void EnsureMotorTorque(PlayerControl pc)
        {
            try
            {
                // Copy maxMotorTorque from live joints when possible (strength settings).
                float hingeT = 10000f;
                float sliderT = 10000f;
                if (pc != null)
                {
                    if (pc.hj != null && pc.hj.motor.maxMotorTorque > 1f)
                        hingeT = pc.hj.motor.maxMotorTorque;
                    if (pc.sj != null && pc.sj.motor.maxMotorTorque > 1f)
                        sliderT = pc.sj.motor.maxMotorTorque;
                }
                if (_hinge != null)
                {
                    JointMotor2D m = _hinge.motor;
                    m.maxMotorTorque = hingeT;
                    m.motorSpeed = 0f;
                    _hinge.motor = m;
                    _hinge.useMotor = true;
                }
                if (_sliderJoint != null)
                {
                    JointMotor2D m = _sliderJoint.motor;
                    m.maxMotorTorque = sliderT;
                    m.motorSpeed = 0f;
                    _sliderJoint.motor = m;
                    _sliderJoint.useMotor = true;
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("ghost EnsureMotorTorque failed: " + ex.Message);
            }
        }

        /// <summary>
        /// TELEPORT: SleepAll, assign player + 6-RB poses/vels, restore recorded
        /// HingePos/HingeVel/SliderPos/SliderVel joint configuration, zero motors,
        /// optional Camera Teleport message, WakeAll (TAS DoStatePlayback goto path).
        /// </summary>
        public void ApplyTeleport(ReplayFrame f)
        {
            if (_ghost == null || _root == null)
                return;
            try
            {
                SleepAll(stopVelocity: false);

                _root.position = new Vector3(f.PlayerPosX, f.PlayerPosY, f.PlayerPosZ);
                _root.rotation = new Quaternion(f.PlayerRotX, f.PlayerRotY, f.PlayerRotZ, f.PlayerRotW);

                Rigidbody2D[] rbs = _bodies;
                if (rbs == null || rbs.Length == 0)
                    rbs = _root.GetComponentsInChildren<Rigidbody2D>(true);
                int n = Mathf.Min(ReplayFrame.RbCount, rbs != null ? rbs.Length : 0);
                for (int i = 0; i < n; i++)
                {
                    Rigidbody2D rb = rbs[i];
                    if (rb == null)
                        continue;
                    RbSnapshot snap = f.GetRb(i);
                    rb.position = new Vector2(snap.PosX, snap.PosY);
                    rb.rotation = snap.Angle;
                    rb.velocity = new Vector2(snap.VelX, snap.VelY);
                    rb.angularVelocity = snap.AngVel;
                }
                _bodies = rbs;

                // Joint snapshot is authoritative for hinge/slider configuration after
                // a soft-reset / pin TELEPORT (body-only assign can desync jointAngle).
                ApplyJointSnapshot(f);

                // Zero motors on TELEPORT (design).
                ApplyMotors(0f, 0f);

                // Never snap Camera.main here — challenge / multi-ghost / free-cam
                // spectate would yank the live view to the ghost. SpectatorCamera
                // and the live player follow their own targets.

                WakeAll(stopVelocity: false);
                try { Physics2D.SyncTransforms(); }
                catch { /* ignore */ }
            }
            catch (Exception ex)
            {
                _log.LogError("ghost ApplyTeleport failed: " + ex);
            }
        }

        /// <summary>
        /// Restore recorded hinge/slider pose after RB assign. jointAngle /
        /// jointTranslation are read-only, so we force the attached bodies to the
        /// relative configuration implied by HingePos/SliderPos and write relative
        /// speeds from HingeVel/SliderVel.
        /// </summary>
        private void ApplyJointSnapshot(ReplayFrame f)
        {
            try
            {
                if (_hinge != null)
                {
                    Rigidbody2D attached = _hinge.attachedRigidbody;
                    Rigidbody2D connected = _hinge.connectedBody;
                    if (attached != null)
                    {
                        float connectedRot = connected != null ? connected.rotation : 0f;
                        // jointAngle ≈ (attached.rot - connected.rot) - referenceAngle
                        // → attached.rot = connected.rot + referenceAngle + HingePos
                        float wantAttached = connectedRot + _hinge.referenceAngle + f.HingePos;
                        attached.rotation = wantAttached;
                        float connectedAng = connected != null ? connected.angularVelocity : 0f;
                        attached.angularVelocity = connectedAng + f.HingeVel;
                    }
                }

                if (_sliderJoint != null)
                {
                    Rigidbody2D attached = _sliderJoint.attachedRigidbody;
                    if (attached != null)
                    {
                        // Nudge along the joint axis so jointTranslation matches SliderPos.
                        float cur = 0f;
                        try { cur = _sliderJoint.jointTranslation; }
                        catch { cur = 0f; }
                        float delta = f.SliderPos - cur;
                        if (Mathf.Abs(delta) > 1e-6f)
                        {
                            // Slider axis in world space (joint transform right ≈ translation axis).
                            Vector2 axis = _sliderJoint.transform.right;
                            if (axis.sqrMagnitude > 1e-8f)
                            {
                                axis.Normalize();
                                attached.position = attached.position + axis * delta;
                            }
                        }
                        // Relative translation speed along axis ≈ projection of vel delta.
                        Rigidbody2D connected = _sliderJoint.connectedBody;
                        Vector2 connectedVel = connected != null ? connected.velocity : Vector2.zero;
                        Vector2 axisN = _sliderJoint.transform.right;
                        if (axisN.sqrMagnitude > 1e-8f)
                        {
                            axisN.Normalize();
                            // Set attached velocity so relative along-axis speed = SliderVel.
                            float connectedAlong = Vector2.Dot(connectedVel, axisN);
                            float wantAlong = connectedAlong + f.SliderVel;
                            Vector2 attVel = attached.velocity;
                            float attAlong = Vector2.Dot(attVel, axisN);
                            attached.velocity = attVel + axisN * (wantAlong - attAlong);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("ghost ApplyJointSnapshot failed: " + ex.Message);
            }
        }

        /// <summary>
        /// Motor-tape ghosts keep pot/body colliders for terrain climb but must not
        /// push the live climber (challenge / side-by-side).
        /// </summary>
        private void IgnoreLivePlayerCollisions()
        {
            if (_ghost == null)
                return;
            try
            {
                Collider2D[] ghostCols = _ghost.GetComponentsInChildren<Collider2D>(true);
                PlayerControl[] all = UnityEngine.Object.FindObjectsOfType<PlayerControl>();
                for (int i = 0; i < all.Length; i++)
                {
                    PlayerControl pc = all[i];
                    if (pc == null || pc.gameObject == null)
                        continue;
                    if (pc.gameObject == _ghost)
                        continue;
                    string n = pc.gameObject.name ?? "";
                    if (n.StartsWith("NMSL.", StringComparison.Ordinal))
                        continue;
                    Collider2D[] playerCols = pc.GetComponentsInChildren<Collider2D>(true);
                    for (int g = 0; g < ghostCols.Length; g++)
                    {
                        Collider2D gc = ghostCols[g];
                        if (gc == null)
                            continue;
                        for (int p = 0; p < playerCols.Length; p++)
                        {
                            Collider2D pcCol = playerCols[p];
                            if (pcCol == null)
                                continue;
                            Physics2D.IgnoreCollision(gc, pcCol, true);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("ghost IgnoreLivePlayerCollisions failed: " + ex.Message);
            }
        }

        private void SleepAll(bool stopVelocity)
        {
            if (_bodies == null)
                return;
            for (int i = 0; i < _bodies.Length; i++)
            {
                Rigidbody2D rb = _bodies[i];
                if (rb == null)
                    continue;
                rb.Sleep();
                if (stopVelocity)
                {
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                }
            }
        }

        private void WakeAll(bool stopVelocity)
        {
            if (_bodies == null)
                return;
            for (int i = 0; i < _bodies.Length; i++)
            {
                Rigidbody2D rb = _bodies[i];
                if (rb == null)
                    continue;
                rb.WakeUp();
                if (stopVelocity)
                {
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                }
            }
        }

        public void Destroy()
        {
            try
            {
                if (_lateDriver != null)
                {
                    _lateDriver.Owner = null;
                    _lateDriver = null;
                }
                if (_armStabilizer != null)
                {
                    _armStabilizer.Owner = null;
                    _armStabilizer = null;
                }
                if (_ghost != null)
                    UnityEngine.Object.Destroy(_ghost);
            }
            catch (Exception ex)
            {
                _log.LogError("ghost destroy failed: " + ex);
            }
            _ghost = null;
            _root = _hub = _slider = _handle = _tip = _gripL = _gripR = null;
            _bodies = null;
            _armOk = false;
            _hasPendingPose = false;
            _poseControl = null;
            _hinge = null;
            _sliderJoint = null;
            _hammerCol = null;
            _hammerAudio = null;
            _hitAudio = null;
            _armRestCaptured = false;
            _poseTimes.Clear();
            _poseFrames.Clear();
        }

        private void SetPose(LivePose p)
        {
            _pendingPose = p;
            _hasPendingPose = true;
            ApplyPoseNow(p);
        }

        internal void ApplyPendingPoseEarly()
        {
            if (!_hasPendingPose || _root == null)
                return;
            ApplyPoseNow(_pendingPose);
            try { Physics2D.SyncTransforms(); }
            catch { /* ignore */ }
            DriveAnimatorAndFold();
            if (_poseControl != null && PoseHipsField != null)
            {
                try
                {
                    if (PoseHipsField.GetValue(_poseControl) as Transform == null)
                        PoseHipsField.SetValue(_poseControl, _poseControl.transform);
                }
                catch { /* ignore */ }
            }
        }

        internal void ApplyPendingPoseLate()
        {
            if (!_hasPendingPose || _root == null)
                return;
            // Re-assert chain just before PoseControl (driver order -100; PoseControl = 0).
            ApplyPoseNow(_pendingPose);
            try { Physics2D.SyncTransforms(); }
            catch { /* ignore */ }
            DriveAnimatorAndFold();
        }

        /// <summary>
        /// Seed Angle/Extension before PoseControl so the first anim sample is close.
        /// The authoritative pass is <see cref="StabilizeArmsAfterIk"/> after PoseControl.
        /// </summary>
        private void DriveAnimatorAndFold()
        {
            if (_poseControl == null || _root == null || _tip == null)
                return;

            _poseControl.handBlend = 1f;
            ApplyHammerAnimatorParams(updateAnimator: false);
        }

        /// <summary>
        /// Drive the dude animator's Angle/Extension the same way PoseControl does for
        /// the live player. Angle is what flips the hands inverted when the hammer
        /// swings from above the pot to below — wrong Angle = stretched arms.
        /// </summary>
        private void ApplyHammerAnimatorParams(bool updateAnimator)
        {
            if (_poseControl == null || _poseControl.anim == null || _root == null || _tip == null)
                return;

            Vector2 pot = _root.position;
            Vector2 tip = _tip.position;
            Vector2 toTip = tip - pot;
            float dist = toTip.magnitude;
            if (dist < 1e-4f)
                return;

            try
            {
                // Ensure off-screen ghosts still re-evaluate the blend tree (hand flip).
                _poseControl.anim.cullingMode = AnimatorCullingMode.AlwaysAnimate;

                float jointAngle = ResolveJointAngleForAnimator(toTip);
                float refA = _hinge != null ? _hinge.referenceAngle : 0f;
                float meshZ = 0f;
                if (_poseControl.hammerMeshHub != null)
                    meshZ = _poseControl.hammerMeshHub.localEulerAngles.z;

                // Exact PoseControl formula (see docs/recon/game-src/PoseControl.cs).
                float angleParam = Mathf.Repeat(
                    0f - jointAngle + 90f - refA - meshZ, 360f) / 180f - 1f;

                float extParam = ResolveExtensionForAnimator(dist);
                _poseControl.anim.SetFloat("Angle", angleParam);
                _poseControl.anim.SetFloat("Extension", extParam);

                if (updateAnimator)
                {
                    // PoseControl resets these BEFORE anim.Update so the blend tree
                    // can flip hand orientation cleanly (top↔bottom of pot).
                    ResetHandLocalsForAnimator();
                    float dt = Time.deltaTime;
                    if (dt < 1e-5f || dt > 0.1f)
                        dt = 1f / 60f;
                    _poseControl.anim.Update(dt);
                }
            }
            catch
            {
                // ignore anim failures
            }
        }

        /// <summary>
        /// Value for PoseControl's <c>0 - jointAngle + 90 - referenceAngle - meshZ</c>
        /// formula. Must track the hammer all the way around the pot so the Angle
        /// blend tree can invert the hands on top↔bottom swings.
        /// </summary>
        private float ResolveJointAngleForAnimator(Vector2 potToTip)
        {
            // Rebuild HingeJoint2D.jointAngle from the bodies we just posed.
            // Unity defines jointAngle ≈ (attached.rot - connected.rot) - referenceAngle.
            // Reading hinge.jointAngle alone is sometimes stale on kinematic clones.
            if (_hinge != null)
            {
                try
                {
                    Rigidbody2D attached = _hinge.attachedRigidbody;
                    Rigidbody2D connected = _hinge.connectedBody;
                    float attachedRot = attached != null
                        ? attached.rotation
                        : (_hub != null ? _hub.eulerAngles.z : 0f);
                    float connectedRot = connected != null
                        ? connected.rotation
                        : (_root != null ? _root.eulerAngles.z : 0f);
                    float relative = Mathf.DeltaAngle(connectedRot, attachedRot);
                    float rebuilt = relative - _hinge.referenceAngle;

                    // Prefer the live hinge readout when it agrees with the posed hub
                    // (same half-turn) — keeps parity with the local player path.
                    float live = _hinge.jointAngle;
                    if (Mathf.Abs(Mathf.DeltaAngle(live, rebuilt)) < 45f
                        && (Mathf.Abs(live) > 0.05f || Mathf.Abs(rebuilt) < 1f))
                        return live;

                    return rebuilt;
                }
                catch
                {
                    // fall through
                }
            }

            if (_hub != null && _root != null)
            {
                float relative = Mathf.DeltaAngle(_root.eulerAngles.z, _hub.eulerAngles.z);
                float refA = _hinge != null ? _hinge.referenceAngle : 0f;
                return relative - refA;
            }

            if (potToTip.sqrMagnitude > 1e-8f && _root != null)
            {
                float bearing = Mathf.Atan2(potToTip.y, potToTip.x) * Mathf.Rad2Deg;
                float relative = Mathf.DeltaAngle(_root.eulerAngles.z, bearing);
                float refA = _hinge != null ? _hinge.referenceAngle : 0f;
                return relative - refA;
            }

            return 0f;
        }

        /// <summary>
        /// Extension float matching PoseControl's slider-based formula when possible,
        /// else tip-distance delta (kinematic slider often reports 0).
        /// </summary>
        private float ResolveExtensionForAnimator(float tipDist)
        {
            if (_sliderJoint != null)
            {
                try
                {
                    float jt = _sliderJoint.jointTranslation;
                    float min = _sliderJoint.limits.min;
                    float max = _sliderJoint.limits.max;
                    // Vanilla: num6 = jt>=0 ? -jt/max : jt/min; Extension = -num6*0.25
                    if (Mathf.Abs(jt) > 1e-5f
                        && ((jt >= 0f && Mathf.Abs(max) > 1e-5f)
                            || (jt < 0f && Mathf.Abs(min) > 1e-5f)))
                    {
                        float num6 = jt >= 0f ? (-jt / max) : (jt / min);
                        return (0f - num6) * 0.25f;
                    }
                }
                catch { /* fall through */ }
            }

            // Fallback when joint limits unavailable: mild normalize around ~3u reach.
            float extNorm = Mathf.Clamp((tipDist - 3f) / 3f, -1f, 1f);
            return -extNorm * 0.25f;
        }

        private void ResetHandLocalsForAnimator()
        {
            PoseControl pc = _poseControl;
            if (pc == null)
                return;
            if (pc.leftHand != null)
                pc.leftHand.localPosition = _leftHandReset;
            if (pc.rightHand != null)
                pc.rightHand.localPosition = _rightHandReset;
            if (pc.leftHandGripCenter != null)
                pc.leftHandGripCenter.localPosition = _leftGripCenterReset;
            if (pc.rightHandGripCenter != null)
                pc.rightHandGripCenter.localPosition = _rightGripCenterReset;
        }

        private void CaptureArmRestPose()
        {
            if (_poseControl == null || _armRestCaptured)
                return;
            // PoseControl hardcodes these in Awake — keep the same so the inverted
            // hand flip lands on the same rest forearm length as the live player.
            _leftHandReset = new Vector3(0f, 0.522f, 0f);
            _rightHandReset = new Vector3(0f, 0.522f, 0f);
            _leftGripCenterReset = new Vector3(0f, 0.182f, 0.09f);
            _rightGripCenterReset = new Vector3(0f, 0.171f, 0.063f);
            _armRestCaptured = true;
        }

        /// <summary>
        /// After PoseControl.LateUpdate: re-drive Angle (hand flip) from the posed
        /// hammer, refresh the animator, then run the same uncapped grip IK loop
        /// PoseControl uses. Caps/singularity nudges are intentionally NOT applied
        /// — the live game flips hands inverted on top↔bottom swings via Angle, and
        /// blocking those large elbow deltas is what left the arms stretched.
        /// </summary>
        internal void StabilizeArmsAfterIk()
        {
            if (!_hasPendingPose || _poseControl == null || _root == null)
                return;

            CaptureArmRestPose();
            ApplyHammerAnimatorParams(updateAnimator: true);
            RunVanillaGripIk();
        }

        /// <summary>
        /// Faithful copy of PoseControl's grip IK (ModNoHammer off path), handBlend=1.
        /// </summary>
        private void RunVanillaGripIk()
        {
            PoseControl pc = _poseControl;
            if (pc == null
                || pc.leftElbow == null || pc.rightElbow == null
                || pc.leftHand == null || pc.rightHand == null)
                return;

            if (pc.hammerMeshHub != null && pc.rightHandGripCenter != null)
            {
                Vector3 hm = pc.hammerMeshHub.position;
                pc.hammerMeshHub.position = new Vector3(hm.x, hm.y, pc.rightHandGripCenter.position.z);
            }

            // Hand rotations come from the animator AFTER Angle flip — preserve them
            // through the elbow fold exactly like PoseControl.
            Quaternion leftHandRot = pc.leftHand.rotation;
            Quaternion rightHandRot = pc.rightHand.rotation;

            for (int k = 0; k < 3; k++)
            {
                if (pc.gripCenterLeft != null && pc.leftHandGripCenter != null)
                    pc.leftHand.position -= pc.leftHandGripCenter.position - pc.gripCenterLeft.position;
                if (pc.gripCenterRight != null && pc.rightHandGripCenter != null)
                    pc.rightHand.position -= pc.rightHandGripCenter.position - pc.gripCenterRight.position;

                // Uncapped FromToRotation — required for the inverted hand flip when
                // the hammer crosses under the pot (large elbow delta in one frame).
                pc.leftElbow.rotation *= Quaternion.FromToRotation(
                    Vector3.up, pc.leftElbow.InverseTransformPoint(pc.leftHand.position));
                pc.rightElbow.rotation *= Quaternion.FromToRotation(
                    Vector3.up, pc.rightElbow.InverseTransformPoint(pc.rightHand.position));

                pc.leftHand.rotation = leftHandRot;
                pc.rightHand.rotation = rightHandRot;
            }

            // handBlend is forced to 1 on ghosts — full IK result, no slerp-back.
        }

        /// <summary>
        /// Drive ghost from recorded pot + hinge/slider joint state (NMSLRPL2 v3).
        /// Joints set the chain; recorded tip mass is the authority for final aim/reach
        /// (inspect blue diamond) via shaft-constrained residual — never free-2D.
        /// </summary>
        private void ApplyPoseNow(LivePose p)
        {
            if (_root == null || _motorTape)
                return;

            // Pot first — joint connected body is the pot; use tape pot rot as truth.
            // Force Z=0 so pot/character stay on the play plane (Z drift sinks the mesh).
            SetBodyPose(_root, p.PotX, p.PotY, p.PotRotDeg);
            try
            {
                Vector3 rp = _root.position;
                if (Mathf.Abs(rp.z) > 1e-4f)
                    _root.position = new Vector3(rp.x, rp.y, 0f);
            }
            catch { /* ignore */ }

            if (!_armOk || _hub == null || _slider == null || _handle == null || _tip == null)
            {
                if (!_armFailLogged)
                {
                    _armFailLogged = true;
                    _log.LogWarning("ghost arm chain incomplete — root only.");
                }
                return;
            }

            _hub.localPosition = _hubLocalPos;
            _slider.localPosition = _sliderLocalPos;
            _slider.localRotation = _sliderLocalRot;
            _handle.localRotation = _handleLocalRot;

            if (p.HasJoints)
                ApplyJointState(p.HingePos, p.SliderPos, p.PotRotDeg);
            else
                ApplyTipDistanceFallback(p);

            SyncBodyComFromTransform(_slider);
            SyncBodyComFromTransform(_handle);
            SyncBodyComFromTransform(_tip);

            // Tip mass (blue diamond) is the visual/physics authority for where the
            // front face sits. Joints alone leave a constant angle+reach bias
            // (see bugfix 5af45147…): correct with hub angle + slider-axis slide only.
            if (p.HasJoints)
                AlignTipMassToRecorded(new Vector2(p.HammerX, p.HammerY));

            // Re-assert pot root after chain sync — SyncBody on children can jitter
            // the parent hierarchy slightly; keep the pot where the tape says.
            SetBodyPose(_root, p.PotX, p.PotY, p.PotRotDeg);
            try { Physics2D.SyncTransforms(); }
            catch { /* ignore */ }

            EnsureHandleRenderersOn();
        }

        /// <summary>
        /// Apply HingeJoint2D.jointAngle + SliderJoint2D.jointTranslation.
        /// Unity: jointAngle = attached.rot − connected.rot − referenceAngle
        /// → attached.rot = connected.rot + referenceAngle + jointAngle + bias
        /// </summary>
        private void ApplyJointState(float hingeJointAngle, float sliderTranslation, float potRotDeg)
        {
            // Connected body is the pot — use tape pot rotation (not a possibly
            // stale connectedBody.rotation before SyncTransforms).
            float connectedRot = potRotDeg;
            float hubRot = connectedRot + _hingeRefAngle + hingeJointAngle + _hingeBiasDeg;
            SetBodyRot(_hub, hubRot);

            // Slider: full local pose at calib + delta along axis * Δtranslation.
            // (Not pure dir*scalar — preserves any rest offset perpendicular to axis.)
            float dt = sliderTranslation - _sliderTrans0;
            _handle.localPosition = _handleLocalPos0 + _handleLocalDir * dt;
        }

        /// <summary>
        /// Rotate hub + slide handle so tip COM lands on the recorded mass point.
        /// Only shaft operations (no free-2D handle.world moves).
        /// </summary>
        private void AlignTipMassToRecorded(Vector2 tipMassTarget)
        {
            // 2–3 iterations: angle then distance. Large corrections allowed —
            // the previous 0.35u residual cap left the constant bias unfixed.
            for (int i = 0; i < 3; i++)
            {
                Vector2 pivot = HubPivotWorld();
                Vector2 com = TipMassWorld(_tip);
                Vector2 want = tipMassTarget - pivot;
                Vector2 have = com - pivot;
                float wantMag = want.magnitude;
                float haveMag = have.magnitude;
                if (wantMag < 1e-5f)
                    break;

                float wantAng = Mathf.Atan2(want.y, want.x) * Mathf.Rad2Deg;
                float haveAng = haveMag > 1e-5f
                    ? Mathf.Atan2(have.y, have.x) * Mathf.Rad2Deg
                    : wantAng;
                float angErr = Mathf.DeltaAngle(haveAng, wantAng);
                if (Mathf.Abs(angErr) > 1e-3f)
                {
                    // Full correction (bias is constant; chasing 180° would invert —
                    // only apply if under 90° from joint seed, else re-aim from target).
                    if (Mathf.Abs(angErr) > 90f)
                        SetBodyRot(_hub, wantAng);
                    else
                        SetBodyRot(_hub, _hub.eulerAngles.z + angErr);
                }

                com = TipMassWorld(_tip);
                pivot = HubPivotWorld();
                float distErr = wantMag - (com - pivot).magnitude;
                if (Mathf.Abs(distErr) > 1e-5f)
                {
                    // Move along calibrated outward axis in parent space.
                    _handle.localPosition = _handle.localPosition + _handleLocalDir * distErr;
                }

                SyncBodyComFromTransform(_handle);
                SyncBodyComFromTransform(_tip);
            }

            if (!_tipErrLogged)
            {
                float err = (TipMassWorld(_tip) - tipMassTarget).magnitude;
                if (err > 0.08f)
                {
                    _tipErrLogged = true;
                    _log.LogWarning("ghost tip COM residual err=" + err.ToString("0.000")
                        + " after align (recorded mass vs hierarchy).");
                }
            }
        }

        /// <summary>Legacy tip-only samples (v2 tapes).</summary>
        private void ApplyTipDistanceFallback(LivePose p)
        {
            Vector2 tipTarget = new Vector2(p.HammerX, p.HammerY);
            Vector2 pivot = HubPivotWorld();
            Vector2 toTip = tipTarget - pivot;
            float dist = toTip.magnitude;
            if (dist < 1e-3f)
                return;
            float bearing = Mathf.Atan2(toTip.y, toTip.x) * Mathf.Rad2Deg;
            SetBodyRot(_hub, bearing);
            // Seed a plausible slide then align tip mass exactly.
            float slide = Mathf.Max(0.05f, dist - 0.5f);
            _handle.localPosition = _handleLocalPos0.sqrMagnitude > 1e-6f
                ? _handleLocalPos0 + _handleLocalDir * (slide - Vector3.Dot(_handleLocalPos0, _handleLocalDir))
                : _handleLocalDir * slide;
            SyncBodyComFromTransform(_handle);
            SyncBodyComFromTransform(_tip);
            AlignTipMassToRecorded(tipTarget);
        }

        private Vector2 HubPivotWorld()
        {
            if (_hub == null)
                return Vector2.zero;
            return new Vector2(_hub.position.x, _hub.position.y);
        }

        /// <summary>
        /// Tip rigidbody centre of mass in world space. On GOI the tip mass sits on
        /// the front face of the head; transform origin is the sharp/back point.
        /// </summary>
        internal static Vector2 TipMassWorld(Transform tip)
        {
            if (tip == null)
                return Vector2.zero;
            try
            {
                Rigidbody2D rb = tip.GetComponent<Rigidbody2D>();
                if (rb != null)
                    return tip.TransformPoint(rb.centerOfMass);
            }
            catch
            {
                // fall through
            }
            return tip.position;
        }

        /// <summary>
        /// Copy tip <see cref="Rigidbody2D.centerOfMass"/> from the live player onto
        /// the ghost tip. Instantiated clones sometimes report COM = 0 (sharp origin),
        /// which makes TipMassWorld == tip.position and puts the pick point on the
        /// recorded front-face mass trail (clips into ground — see bugfix shots).
        /// </summary>
        private void CopyTipMassFromLive(PlayerLocator locator)
        {
            if (_tip == null || locator == null || !locator.Located)
                return;
            try
            {
                PlayerControl live = locator.Control;
                if (live == null || live.tip == null)
                    return;
                Rigidbody2D liveRb = live.tip.GetComponent<Rigidbody2D>();
                Rigidbody2D ghostRb = _tip.GetComponent<Rigidbody2D>();
                if (liveRb == null || ghostRb == null)
                    return;
                Vector2 com = liveRb.centerOfMass;
                ghostRb.centerOfMass = com;
                // If live COM was also ~0, estimate from collider vs transform:
                // mass sits on the front face — offset from tip.position toward the
                // far side of the tip collider along the handle axis.
                if (com.sqrMagnitude < 1e-8f)
                {
                    Vector2 estimated = EstimateTipMassLocal(_tip, live.tip);
                    if (estimated.sqrMagnitude > 1e-8f)
                    {
                        ghostRb.centerOfMass = estimated;
                        _log.LogInfo("ghost tip COM estimated local="
                            + estimated.x.ToString("0.000") + ","
                            + estimated.y.ToString("0.000"));
                    }
                }
                else
                {
                    _log.LogInfo("ghost tip COM copied from live local="
                        + com.x.ToString("0.000") + "," + com.y.ToString("0.000"));
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("ghost CopyTipMassFromLive failed: " + ex.Message);
            }
        }

        /// <summary>
        /// When centerOfMass is zero, approximate front-face mass as the tip collider
        /// support point farthest from the handle origin, in tip-local space.
        /// </summary>
        private static Vector2 EstimateTipMassLocal(Transform ghostTip, Transform liveTip)
        {
            Transform tip = liveTip != null ? liveTip : ghostTip;
            if (tip == null)
                return Vector2.zero;
            Collider2D col = tip.GetComponent<Collider2D>();
            if (col == null)
                return Vector2.zero;
            // Direction from parent (handle) toward tip — shaft axis.
            Vector2 away = Vector2.right;
            if (tip.parent != null)
            {
                Vector2 fromParent = (Vector2)tip.position - (Vector2)tip.parent.position;
                if (fromParent.sqrMagnitude > 1e-8f)
                    away = fromParent.normalized;
            }
            Bounds b = col.bounds;
            Vector3 c = b.center;
            Vector3 e = b.extents;
            Vector2 best = tip.position;
            float bestAlong = float.NegativeInfinity;
            for (int ix = -1; ix <= 1; ix += 2)
            for (int iy = -1; iy <= 1; iy += 2)
            {
                Vector2 p = new Vector2(c.x + ix * e.x, c.y + iy * e.y);
                float along = Vector2.Dot(p - (Vector2)tip.position, away);
                // Prefer the far face from tip origin along the shaft (front mass).
                // Also consider opposite: mass may sit opposite the sharp beak.
                if (along > bestAlong)
                {
                    bestAlong = along;
                    best = p;
                }
            }
            // If everything is behind tip.position, try the opposite direction (mass
            // on the face opposite the sharp tip.position).
            if (bestAlong < 1e-4f)
            {
                bestAlong = float.NegativeInfinity;
                Vector2 toward = -away;
                for (int ix = -1; ix <= 1; ix += 2)
                for (int iy = -1; iy <= 1; iy += 2)
                {
                    Vector2 p = new Vector2(c.x + ix * e.x, c.y + iy * e.y);
                    float along = Vector2.Dot(p - (Vector2)tip.position, toward);
                    if (along > bestAlong)
                    {
                        bestAlong = along;
                        best = p;
                    }
                }
            }
            return tip.InverseTransformPoint(best);
        }

        private static Vector2 BodyPos(Transform t)
        {
            if (t == null)
                return Vector2.zero;
            Rigidbody2D rb = t.GetComponent<Rigidbody2D>();
            if (rb != null)
                return rb.position;
            return t.position;
        }

        private static void SetBodyPose(Transform t, float x, float y, float rotDeg)
        {
            if (t == null)
                return;
            // Always Z=0 for pot/player plane — non-zero Z clips the dude into the pot mesh.
            t.position = new Vector3(x, y, 0f);
            t.rotation = Quaternion.Euler(0f, 0f, rotDeg);
            Rigidbody2D rb = t.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.position = new Vector2(x, y);
                rb.rotation = rotDeg;
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
        }

        private static void SetBodyRot(Transform t, float rotDeg)
        {
            if (t == null)
                return;
            t.rotation = Quaternion.Euler(0f, 0f, rotDeg);
            Rigidbody2D rb = t.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.rotation = rotDeg;
                rb.angularVelocity = 0f;
            }
        }

        private static void SyncBodyFromTransform(Transform t)
        {
            SyncBodyComFromTransform(t);
        }

        /// <summary>
        /// Sync Rigidbody2D to the current transform while preserving centre-of-mass
        /// offset (rb.position = world COM, not transform origin). Writing
        /// rb.position = transform.position collapses COM onto the sharp tip and
        /// breaks front-face mass alignment on the next residual step.
        /// </summary>
        private static void SyncBodyComFromTransform(Transform t)
        {
            if (t == null)
                return;
            Rigidbody2D rb = t.GetComponent<Rigidbody2D>();
            if (rb == null)
                return;
            try
            {
                Vector2 com = t.TransformPoint(rb.centerOfMass);
                rb.position = com;
            }
            catch
            {
                rb.position = t.position;
            }
            rb.rotation = t.eulerAngles.z;
            rb.velocity = Vector2.zero;
            rb.angularVelocity = 0f;
        }

        /// <summary>
        /// Soft safety only: reject degenerate / absurd tip distances.
        /// Must NOT clamp to slider-derived [_minReach,_maxReach] — that was computed
        /// from a mid-climb pose and pinned every frame to one radius (static hammer).
        /// </summary>
        private LivePose ClampFrameReach(LivePose p)
        {
            // Kept for any residual call sites; identity for normal recorded poses.
            return p;
        }

        public Vector2 TipPos
        {
            get { return _tip != null ? (Vector2)_tip.position : Vector2.zero; }
        }

        public Vector2 RootPos
        {
            get { return _root != null ? (Vector2)_root.position : Vector2.zero; }
        }

        private void CalibrateArm()
        {
            _armOk = false;
            _tipErrLogged = false;
            _hingeBiasDeg = 0f;
            if (_hub == null || _slider == null || _handle == null || _tip == null)
            {
                _log.LogWarning("ghost calib failed: missing Hub/Slider/Handle/Tip.");
                return;
            }

            _hubLocalPos = _hub.localPosition;
            _sliderLocalPos = _slider.localPosition;
            _sliderLocalRot = _slider.localRotation;
            _handleLocalRot = _handle.localRotation;
            _handleLocalPos0 = _handle.localPosition;

            // Outward slide axis in Slider-local space (parent of Handle).
            if (_handleLocalPos0.sqrMagnitude > 1e-6f)
                _handleLocalDir = _handleLocalPos0.normalized;
            else
                _handleLocalDir = Vector3.right;

            // Ensure +dir increases hub→tip distance.
            {
                Vector2 hub = _hub.position;
                Vector3 saved = _handle.localPosition;
                float d0 = Vector2.Distance(hub, TipMassWorld(_tip));
                _handle.localPosition = saved + _handleLocalDir * 0.15f;
                float dPlus = Vector2.Distance(
                    new Vector2(_hub.position.x, _hub.position.y), TipMassWorld(_tip));
                _handle.localPosition = saved;
                if (dPlus < d0 - 1e-4f)
                {
                    _handleLocalDir = -_handleLocalDir;
                    _log.LogInfo("ghost calib: flipped slide axis outward");
                }
            }

            _sliderTrans0 = 0f;
            try
            {
                if (_sliderJoint != null)
                    _sliderTrans0 = _sliderJoint.jointTranslation;
            }
            catch { _sliderTrans0 = 0f; }

            _hingeRefAngle = 0f;
            try
            {
                if (_hinge != null)
                    _hingeRefAngle = _hinge.referenceAngle;
            }
            catch { _hingeRefAngle = 0f; }

            // Measure hinge formula bias so re-applying current jointAngle preserves
            // live hub rotation (constant offset in the Unity identity).
            float curHinge = 0f;
            float potRot = 0f;
            float hubRotLive = _hub.eulerAngles.z;
            try
            {
                if (_hinge != null)
                    curHinge = _hinge.jointAngle;
            }
            catch { /* ignore */ }
            try
            {
                Rigidbody2D potRb = _root.GetComponent<Rigidbody2D>();
                potRot = potRb != null ? potRb.rotation : _root.eulerAngles.z;
            }
            catch { potRot = _root.eulerAngles.z; }

            // Predicted hub rot without bias; bias makes it match live hub.
            float predicted = potRot + _hingeRefAngle + curHinge;
            _hingeBiasDeg = Mathf.DeltaAngle(predicted, hubRotLive);

            Vector2 tipMass = TipMassWorld(_tip);

            // Identity check: re-apply joints with bias, tip should barely move.
            ApplyJointState(curHinge, _sliderTrans0, potRot);
            SyncBodyComFromTransform(_handle);
            SyncBodyComFromTransform(_tip);
            float tipErr = (TipMassWorld(_tip) - tipMass).magnitude;
            float hubErr = Mathf.Abs(Mathf.DeltaAngle(_hub.eulerAngles.z, hubRotLive));

            // Restore live pose after probe (clone was already at live pose).
            _handle.localPosition = _handleLocalPos0;
            SetBodyRot(_hub, hubRotLive);

            _log.LogInfo("ghost joint calib: t0=" + _sliderTrans0.ToString("0.000")
                + " hingeRef=" + _hingeRefAngle.ToString("0.00")
                + " hingeBias=" + _hingeBiasDeg.ToString("0.00")
                + " reapplyTipErr=" + tipErr.ToString("0.000")
                + " reapplyHubErr=" + hubErr.ToString("0.000")
                + (_gripL != null
                    ? " gripL→tip=" + Vector3.Distance(_gripL.position, _tip.position).ToString("0.00")
                    : ""));

            _armOk = true;
        }

        /// <summary>
        /// Wire vanilla HammerCollisions on the tip — same AudioSource / HitSoundProvider
        /// the live player uses (low-pass + ambience stay on that source).
        /// </summary>
        private void SetupVanillaHammerAudio()
        {
            _hammerCol = null;
            _hammerAudio = null;
            if (_tip != null)
                _hammerCol = _tip.GetComponent<HammerCollisions>();
            if (_hammerCol == null && _ghost != null)
                _hammerCol = _ghost.GetComponentInChildren<HammerCollisions>(true);
            if (_hammerCol == null)
            {
                _log.LogWarning("ghost: no HammerCollisions on tip — hit sounds unavailable.");
                return;
            }

            _hammerCol.enabled = true;
            // Point "player" at the ghost root so deltaPos/whoosh math stays local.
            if (_root != null)
                _hammerCol.player = _root.gameObject;

            _hammerAudio = _hammerCol.GetComponent<AudioSource>();
            if (_hammerAudio == null)
                _hammerAudio = _tip != null ? _tip.GetComponent<AudioSource>() : null;
            if (_hammerAudio != null)
            {
                _hammerAudio.mute = false;
                _hammerAudio.enabled = true;
                _hammerAudio.playOnAwake = false;
            }

            // Tip must simulate for collision callbacks.
            if (_tip != null)
            {
                Rigidbody2D tipRb = _tip.GetComponent<Rigidbody2D>();
                if (tipRb != null)
                {
                    tipRb.simulated = true;
                    tipRb.isKinematic = true;
                    try { tipRb.useFullKinematicContacts = true; }
                    catch { /* ignore */ }
                }
                Collider2D tipCol = _tip.GetComponent<Collider2D>();
                if (tipCol != null)
                {
                    tipCol.enabled = true;
                    tipCol.isTrigger = false;
                }
            }
        }

        private void MuteNonHammerAudio()
        {
            if (_ghost == null)
                return;
            AudioSource[] sources = _ghost.GetComponentsInChildren<AudioSource>(true);
            for (int i = 0; i < sources.Length; i++)
            {
                AudioSource s = sources[i];
                if (s == null)
                    continue;
                if (_hammerAudio != null && ReferenceEquals(s, _hammerAudio))
                {
                    s.mute = false;
                    s.enabled = true;
                    continue;
                }
                s.Stop();
                s.mute = true;
                s.enabled = false;
                s.playOnAwake = false;
            }
        }

        private bool IsTipRelatedCollider(Collider2D col)
        {
            if (col == null || _tip == null)
                return false;
            Transform t = col.transform;
            // Collider on tip, or tip is under this transform, or this is under tip.
            if (t == _tip)
                return true;
            if (IsUnder(t, _tip))
                return true;
            if (col.GetComponent<HammerCollisions>() != null)
                return true;
            // PoleMiddle sometimes hosts shared colliders next to Tip.
            if (_handle != null && t.name != null
                && (t.name.IndexOf("Tip", StringComparison.OrdinalIgnoreCase) >= 0
                    || t.name.IndexOf("Pole", StringComparison.OrdinalIgnoreCase) >= 0)
                && IsUnder(t, _handle))
                return true;
            return false;
        }

        /// <summary>
        /// Force the full hammer shaft visible. ModNoHammer.Load disables Hub
        /// MeshRenderers and dude "handle" skins — we reverse that on the clone.
        /// </summary>
        private int EnsureFullHammerVisible()
        {
            int n = 0;
            if (_handle != null)
            {
                // Activate intermediate nodes.
                Transform pole = _handle.Find("PoleMiddle");
                if (pole != null)
                    pole.gameObject.SetActive(true);
                Transform remap = _handle.Find("PoleMiddle/climbinghammer_remap");
                if (remap != null)
                    remap.gameObject.SetActive(true);

                Renderer[] under = _handle.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < under.Length; i++)
                {
                    if (under[i] == null)
                        continue;
                    under[i].gameObject.SetActive(true);
                    under[i].enabled = true;
                    RaiseMeshAlpha(under[i]);
                    n++;
                }
            }

            // Dude-side skinned hammer named "handle" (ModNoHammer Find("handle")).
            if (_root != null)
            {
                Transform[] all = _root.GetComponentsInChildren<Transform>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    Transform t = all[i];
                    if (t == null || t.name == null)
                        continue;
                    string name = t.name;
                    bool hit = name.Equals("handle", StringComparison.OrdinalIgnoreCase)
                        || name.IndexOf("climbinghammer", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("RetopoGroup", StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf("hammer", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!hit)
                        continue;
                    t.gameObject.SetActive(true);
                    Renderer[] rs = t.GetComponentsInChildren<Renderer>(true);
                    for (int j = 0; j < rs.Length; j++)
                    {
                        if (rs[j] == null)
                            continue;
                        rs[j].enabled = true;
                        RaiseMeshAlpha(rs[j]);
                        n++;
                    }
                }
            }
            return n;
        }

        private void EnsureHandleRenderersOn()
        {
            if (_handle == null)
                return;
            Renderer[] under = _handle.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < under.Length; i++)
            {
                if (under[i] != null && !under[i].enabled)
                    under[i].enabled = true;
            }
        }

        private static void RaiseMeshAlpha(Renderer r)
        {
            if (r == null || r is SpriteRenderer)
                return;
            try
            {
                Material[] mats = r.sharedMaterials;
                if (mats == null)
                    return;
                bool needInstance = false;
                for (int m = 0; m < mats.Length; m++)
                {
                    if (mats[m] != null && mats[m].HasProperty("_Color") && mats[m].color.a < 0.6f)
                    {
                        needInstance = true;
                        break;
                    }
                }
                if (!needInstance)
                    return;
                mats = r.materials;
                for (int m = 0; m < mats.Length; m++)
                {
                    if (mats[m] == null || !mats[m].HasProperty("_Color"))
                        continue;
                    Color c = mats[m].color;
                    if (c.a < 0.6f)
                    {
                        c.a = MeshGhostAlpha;
                        mats[m].color = c;
                    }
                }
            }
            catch { /* ignore */ }
        }

        private void TintRenderers()
        {
            if (_ghost == null)
                return;
            Renderer[] renderers = _ghost.GetComponentsInChildren<Renderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null)
                    continue;
                var sprite = r as SpriteRenderer;
                if (sprite != null)
                {
                    sprite.sortingOrder = sprite.sortingOrder - 1;
                    sprite.color = Ghostify(sprite.color, SpriteGhostAlpha);
                    continue;
                }
                Material[] mats = r.materials;
                if (mats == null)
                    continue;
                for (int m = 0; m < mats.Length; m++)
                {
                    if (mats[m] == null)
                        continue;
                    if (mats[m].HasProperty("_Color"))
                        mats[m].color = Ghostify(mats[m].color, MeshGhostAlpha);
                    if (mats[m].HasProperty("_TintColor"))
                        mats[m].SetColor("_TintColor",
                            Ghostify(mats[m].GetColor("_TintColor"), MeshGhostAlpha));
                }
            }
        }

        private Color Ghostify(Color c, float alpha)
        {
            return new Color(
                Mathf.Lerp(c.r, _tint.r, _blend),
                Mathf.Lerp(c.g, _tint.g, _blend),
                Mathf.Lerp(c.b, _tint.b, _blend),
                alpha);
        }

        private static Transform FindNamedUnder(Transform root, string name)
        {
            if (root == null)
                return null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == name)
                    return all[i];
            }
            return null;
        }

        private static bool IsUnder(Transform t, Transform ancestor)
        {
            while (t != null)
            {
                if (t == ancestor)
                    return true;
                t = t.parent;
            }
            return false;
        }
    }
}
