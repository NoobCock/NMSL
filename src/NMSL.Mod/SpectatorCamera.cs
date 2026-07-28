using System;
using System.Globalization;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Detached spectator camera for View sessions. Disables CameraControl and
    /// drives the main rig: free-fly, smooth/hard follow, and scroll zoom.
    /// Zoom applies the same background FOV fix as SettingsManager.SetCameraDistance
    /// (ComputeScaledFOV on BGCamera/TreeCam) so parallax stays correct.
    /// </summary>
    internal sealed class SpectatorCamera
    {
        private const float MinZoom = 4f;
        private const float MaxZoom = 60f;
        /// <summary>Base orthographic size the game FOV tables are calibrated for.</summary>
        private const float BaseOrthoSize = 5f;
        /// <summary>BGCamera base FOV at BaseOrthoSize (SettingsManager.SetCameraDistance).</summary>
        private const float BgBaseFov = 20f;
        /// <summary>TreeCam base FOV at BaseOrthoSize.</summary>
        private const float TreeBaseFov = 12f;
        /// <summary>Scroll notch → target zoom (multiplicative).</summary>
        private const float ZoomStepFactor = 0.12f;
        /// <summary>Ease-out rate toward target zoom (higher = snappier).</summary>
        private const float ZoomEaseRate = 10f;
        private const float PanSpeedFactor = 1.6f;
        private const float ShiftPanMultiplier = 4f;
        private const float FollowLerpRate = 12f;
        private const float FollowLookAheadUp = 0.35f;

        private readonly ManualLogSource _log;
        private CameraControl _control;
        private bool _controlWasEnabled;
        private Camera _cam;
        private Camera _bgCam;
        private Camera _treeCam;
        private Transform _rig;
        private Vector3 _origPos;
        private bool _origIsOrtho;
        private float _origOrthoSize;
        private float _origBgFov;
        private float _origTreeFov;
        private CameraClearFlags _origBgClear;
        private bool _hasOrigBg;
        private bool _hasOrigTree;

        /// <summary>Desired orthographic size (scroll updates this).</summary>
        private float _zoomTarget = 10f;
        /// <summary>Smoothed orthographic size applied each tick.</summary>
        private float _zoomCurrent = 10f;

        public SpectatorCamera(ManualLogSource log)
        {
            _log = log;
        }

        public bool Active { get; private set; }

        public bool Lost
        {
            get { return Active && (_cam == null || _rig == null); }
        }

        internal Camera Cam
        {
            get { return Active ? _cam : null; }
        }

        public bool Take()
        {
            try
            {
                Camera cam = Camera.main;
                if (cam == null)
                {
                    _log.LogWarning("spectator camera: Camera.main not found; takeover skipped.");
                    return false;
                }
                CameraControl control = UnityEngine.Object.FindObjectOfType<CameraControl>();
                _cam = cam;
                _control = control;
                _rig = control != null ? control.transform : cam.transform;
                if (control != null)
                {
                    _controlWasEnabled = control.enabled;
                    control.enabled = false;
                }
                else
                {
                    _log.LogWarning("spectator camera: CameraControl behaviour not found; "
                        + "driving Camera.main directly.");
                }
                _origPos = _rig.position;
                _origIsOrtho = cam.orthographic;
                _origOrthoSize = cam.orthographicSize;
                _zoomCurrent = cam.orthographic
                    ? Mathf.Clamp(cam.orthographicSize, MinZoom, MaxZoom)
                    : Mathf.Clamp(Mathf.Abs(_rig.position.z), MinZoom, MaxZoom);
                _zoomTarget = _zoomCurrent;

                CacheParallaxCams();
                Active = true;
                ApplyZoomImmediate(_zoomCurrent);
                _log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "spectator camera taken: control={0}, ortho={1}, size={2:0.0}, bgCam={3}, treeCam={4}.",
                    control != null ? "disabled" : "missing", _origIsOrtho, _origOrthoSize,
                    _bgCam != null, _treeCam != null));
                return true;
            }
            catch (Exception ex)
            {
                _log.LogError("spectator camera takeover failed: " + ex);
                AbandonLost();
                return false;
            }
        }

        public void Release()
        {
            if (!Active)
                return;
            try
            {
                if (_rig != null)
                    _rig.position = _origPos;
                if (_cam != null && _origIsOrtho)
                    _cam.orthographicSize = _origOrthoSize;
                if (_hasOrigBg && _bgCam != null)
                {
                    _bgCam.fieldOfView = _origBgFov;
                    _bgCam.clearFlags = _origBgClear;
                }
                if (_hasOrigTree && _treeCam != null)
                    _treeCam.fieldOfView = _origTreeFov;
                if (_control != null)
                    _control.enabled = _controlWasEnabled;
                _log.LogInfo("spectator camera released.");
            }
            catch (Exception ex)
            {
                _log.LogError("spectator camera release failed: " + ex);
            }
            ClearRefs();
            Active = false;
        }

        public void AbandonLost()
        {
            ClearRefs();
            Active = false;
        }

        private void ClearRefs()
        {
            _control = null;
            _cam = null;
            _bgCam = null;
            _treeCam = null;
            _rig = null;
            _hasOrigBg = false;
            _hasOrigTree = false;
        }

        public void FreeTick(float dt)
        {
            if (!Active || _rig == null)
                return;
            try
            {
                TickZoom(dt);
                float x = (Input.GetKey(KeyCode.D) ? 1f : 0f) - (Input.GetKey(KeyCode.A) ? 1f : 0f);
                float y = (Input.GetKey(KeyCode.W) ? 1f : 0f) - (Input.GetKey(KeyCode.S) ? 1f : 0f);
                if (x == 0f && y == 0f)
                    return;
                float speed = PanSpeedFactor * CurrentZoom();
                if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
                    speed *= ShiftPanMultiplier;
                Vector3 p = _rig.position;
                p.x += x * speed * dt;
                p.y += y * speed * dt;
                _rig.position = p;
            }
            catch (Exception ex)
            {
                _log.LogError("spectator camera free-fly failed: " + ex);
            }
        }

        public void FollowTick(float dt, Vector2 target)
        {
            FollowTick(dt, target, hardLock: false);
        }

        public void FollowTick(float dt, Vector2 target, bool hardLock)
        {
            if (!Active || _rig == null)
                return;
            try
            {
                TickZoom(dt);
                Vector3 cur = _rig.position;
                var goal = new Vector3(target.x, target.y + FollowLookAheadUp, cur.z);
                if (hardLock)
                {
                    _rig.position = goal;
                    return;
                }
                float t = Mathf.Clamp(dt, 0f, 0.1f);
                float a = 1f - Mathf.Exp(-FollowLerpRate * t);
                float dx = goal.x - cur.x;
                float dy = goal.y - cur.y;
                if (dx * dx + dy * dy > 80f * 80f)
                    _rig.position = goal;
                else
                    _rig.position = Vector3.Lerp(cur, goal, a);
            }
            catch (Exception ex)
            {
                _log.LogError("spectator camera follow failed: " + ex);
            }
        }

        public void SnapTo(Vector2 target)
        {
            if (!Active || _rig == null)
                return;
            try
            {
                Vector3 cur = _rig.position;
                _rig.position = new Vector3(target.x, target.y + FollowLookAheadUp, cur.z);
            }
            catch (Exception ex)
            {
                _log.LogError("spectator camera snap failed: " + ex);
            }
        }

        public void EnsureAudioListener()
        {
            if (!Active || _cam == null)
                return;
            try
            {
                if (_cam.GetComponent<AudioListener>() == null
                    && UnityEngine.Object.FindObjectOfType<AudioListener>() == null)
                {
                    _cam.gameObject.AddComponent<AudioListener>();
                    _log.LogInfo("spectator camera: added AudioListener for replay audio.");
                }
            }
            catch (Exception ex)
            {
                _log.LogWarning("spectator camera AudioListener ensure failed: " + ex.Message);
            }
        }

        private float CurrentZoom()
        {
            return _zoomCurrent > 0.01f ? _zoomCurrent : 10f;
        }

        private void CacheParallaxCams()
        {
            _bgCam = null;
            _treeCam = null;
            _hasOrigBg = false;
            _hasOrigTree = false;
            try
            {
                // Prefer SettingsManager refs when present (modpack-patched build).
                SettingsManager sm = UnityEngine.Object.FindObjectOfType<SettingsManager>();
                if (sm != null && sm.bgCam != null)
                    _bgCam = sm.bgCam;
            }
            catch { /* ignore */ }

            try
            {
                if (_bgCam == null && _cam != null)
                {
                    Transform t = _cam.transform.Find("BGCamera");
                    if (t != null)
                        _bgCam = t.GetComponent<Camera>();
                }
                if (_bgCam == null)
                {
                    GameObject go = GameObject.Find("Main Camera/BGCamera");
                    if (go == null)
                        go = GameObject.Find("/Main Camera/BGCamera");
                    if (go != null)
                        _bgCam = go.GetComponent<Camera>();
                }
                if (_bgCam != null)
                {
                    _origBgFov = _bgCam.fieldOfView;
                    _origBgClear = _bgCam.clearFlags;
                    _hasOrigBg = true;
                }
            }
            catch { /* ignore */ }

            try
            {
                GameObject tree = GameObject.Find("TreeCam");
                if (tree != null)
                    _treeCam = tree.GetComponent<Camera>();
                if (_treeCam != null)
                {
                    _origTreeFov = _treeCam.fieldOfView;
                    _hasOrigTree = true;
                }
            }
            catch { /* ignore */ }
        }

        /// <summary>
        /// Read scroll into zoom target; ease-out current zoom toward target; apply
        /// main ortho size + SettingsManager-compatible background FOVs.
        /// </summary>
        private void TickZoom(float dt)
        {
            float scroll = Input.mouseScrollDelta.y;
            if (Mathf.Abs(scroll) >= 1e-3f)
            {
                float factor = 1f - scroll * ZoomStepFactor;
                if (factor < 0.2f)
                    factor = 0.2f;
                _zoomTarget = Mathf.Clamp(_zoomTarget * factor, MinZoom, MaxZoom);
            }

            // Exponential ease-out toward target (smooth, no overshoot).
            float t = Mathf.Clamp(dt, 0f, 0.1f);
            float a = 1f - Mathf.Exp(-ZoomEaseRate * t);
            _zoomCurrent = Mathf.Lerp(_zoomCurrent, _zoomTarget, a);
            // Snap when close enough to avoid endless micro-updates.
            if (Mathf.Abs(_zoomCurrent - _zoomTarget) < 0.002f)
                _zoomCurrent = _zoomTarget;

            ApplyZoomImmediate(_zoomCurrent);
        }

        private void ApplyZoomImmediate(float size)
        {
            size = Mathf.Clamp(size, MinZoom, MaxZoom);
            if (_cam != null && _cam.orthographic)
            {
                _cam.orthographicSize = size;
                ApplyBackgroundFov(size);
                return;
            }
            // Perspective fallback: move along Z (still update BG FOV from size proxy).
            if (_rig != null)
            {
                Vector3 p = _rig.position;
                float dist = size;
                p.z = p.z < 0f ? -dist : dist;
                _rig.position = p;
            }
            ApplyBackgroundFov(size);
        }

        /// <summary>
        /// Mirrors SettingsManager.SetCameraDistance FOV scaling for parallax cameras:
        /// ratio = orthoSize / 5, FOV = 2*atan(tan(base/2)*ratio).
        /// </summary>
        private void ApplyBackgroundFov(float orthoSize)
        {
            float ratio = orthoSize / BaseOrthoSize;
            if (_bgCam != null)
            {
                float fov = ComputeScaledFov(BgBaseFov, ratio);
                _bgCam.fieldOfView = fov;
                // Same skybox threshold as the patched SettingsManager.
                if (fov >= 50f)
                    _bgCam.clearFlags = CameraClearFlags.Skybox;
                else if (_hasOrigBg)
                    _bgCam.clearFlags = _origBgClear;
            }
            if (_treeCam != null)
                _treeCam.fieldOfView = ComputeScaledFov(TreeBaseFov, ratio);
        }

        /// <summary>SettingsManager.ComputeScaledFOV — keep vertical coverage matched to ortho scale.</summary>
        private static float ComputeScaledFov(float baseFovDeg, float ratio)
        {
            float rad = baseFovDeg * Mathf.Deg2Rad;
            return 2f * Mathf.Atan(Mathf.Tan(rad * 0.5f) * ratio) * Mathf.Rad2Deg;
        }
    }
}
