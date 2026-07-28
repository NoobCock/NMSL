using System;
using System.Globalization;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Finds and caches the live player's pot (PlayerControl.transform) and hammer
    /// head (PlayerControl.tip - a public field, so direct compile-time access).
    /// Primary lookup scans FindObjectsOfType&lt;PlayerControl&gt;() for an enabled,
    /// loadFinished component (MP ghost clones carry a disabled PlayerControl),
    /// tiebreaking on the GameObject literally named "Player" (GameRecon.md (a)).
    /// Fallbacks: GameObject.Find("Player"), then Saviour.playerTransform.
    /// </summary>
    internal sealed class PlayerLocator
    {
        private const float RetryIntervalSec = 0.5f;
        private const int FailuresPerLog = 10;

        private readonly ManualLogSource _log;
        private PlayerControl _pc;
        private Transform _pot;
        private Transform _hammer;
        private Rigidbody2D _potBody;
        private Rigidbody2D _hammerBody;
        private float _nextAttemptTime;
        private int _failures;

        public PlayerLocator(ManualLogSource log)
        {
            _log = log;
        }

        /// <summary>True while the cached transforms are alive (Unity lifetime check).</summary>
        public bool Located
        {
            get { return _pot != null && _hammer != null; }
        }

        /// <summary>
        /// Physics position of the pot (Rigidbody2D when present). Prefer this over
        /// transform.position — with interpolation, transform lags and climbs read
        /// slightly low-Y / high-X, which makes replays float on air.
        /// </summary>
        public Vector2 PotPos
        {
            get
            {
                if (_potBody != null)
                    return _potBody.position;
                return _pot.position;
            }
        }

        /// <summary>
        /// The Player root transform (PlayerControl sits on the root, so this is
        /// the pot transform). Only valid while Located.
        /// </summary>
        public Transform PlayerRoot
        {
            get { return _pot; }
        }

        /// <summary>
        /// Pot rotation in degrees. Uses Rigidbody2D.rotation when available
        /// (same reason as <see cref="PotPos"/>).
        /// </summary>
        public float PotRotDeg
        {
            get
            {
                if (_potBody != null)
                    return _potBody.rotation;
                return _pot.eulerAngles.z;
            }
        }

        /// <summary>
        /// Hammer tip MASS (Rigidbody2D COM / front face of the head). On GOI the
        /// COM sits on the front face; <c>tip.position</c> is the sharp/back point —
        /// using that for PosUpdate/replay puts the wrong face on the mass.
        /// </summary>
        public Vector2 HammerPos
        {
            get
            {
                if (_hammer == null)
                    return Vector2.zero;
                if (_hammerBody != null)
                {
                    try
                    {
                        return _hammer.TransformPoint(_hammerBody.centerOfMass);
                    }
                    catch
                    {
                        return _hammerBody.position;
                    }
                }
                return _hammer.position;
            }
        }

        /// <summary>Cached live PlayerControl (may be null). Never scans the scene.</summary>
        public PlayerControl Control
        {
            get { return _pc; }
        }

        /// <summary>Drop all cached refs (scene unloaded).</summary>
        public void Clear()
        {
            _pc = null;
            _pot = null;
            _hammer = null;
            _potBody = null;
            _hammerBody = null;
            _failures = 0;
            _nextAttemptTime = 0f;
        }

        /// <summary>
        /// Rate-limited locate retry (every 0.5 s); call each Update while in the
        /// mountain scene and not Located. Logs a warning once per 10 failures.
        /// </summary>
        public bool Poll(float now)
        {
            if (now < _nextAttemptTime)
                return false;
            _nextAttemptTime = now + RetryIntervalSec;
            if (TryLocate())
                return true;
            _failures++;
            if (_failures % FailuresPerLog == 0)
                _log.LogWarning("Player not located after " + _failures + " attempts (scene=Mian).");
            return false;
        }

        /// <summary>One locate attempt; logs details on success. Never throws.</summary>
        public bool TryLocate()
        {
            try
            {
                string method = "FindObjectsOfType<PlayerControl>";
                PlayerControl pc = PickFromComponentScan();
                if (pc == null)
                {
                    // Fallback 1 (GameRecon.md (a)): the live root is literally
                    // named "Player"; clones are renamed. Also catches the early
                    // frames where loadFinished is still false.
                    method = "GameObject.Find(\"Player\")";
                    GameObject go = GameObject.Find("Player");
                    if (go != null)
                        pc = go.GetComponent<PlayerControl>();
                }

                Transform pot = null;
                Transform hammer = null;
                if (pc != null)
                {
                    pot = pc.transform;
                    hammer = pc.tip; // public field: the hammer HEAD transform
                    if (hammer == null)
                        hammer = pot.Find("Hub/Slider/Handle"); // handle as a last resort
                }
                else
                {
                    // Fallback 2: the save system holds public refs to the player.
                    method = "Saviour.playerTransform";
                    Saviour saviour = UnityEngine.Object.FindObjectOfType<Saviour>();
                    if (saviour != null && saviour.playerTransform != null)
                    {
                        pot = saviour.playerTransform;
                        pc = saviour.pc != null ? saviour.pc : pot.GetComponent<PlayerControl>();
                        if (pc != null && pc.tip != null)
                            hammer = pc.tip;
                        else
                            hammer = pot.Find("Hub/Slider/Handle");
                    }
                }

                if (pot == null || hammer == null)
                    return false;

                _pc = pc;
                _pot = pot;
                _hammer = hammer;
                // Cache bodies for physics-true pose sampling (not interpolated visuals).
                _potBody = pot.GetComponent<Rigidbody2D>();
                _hammerBody = hammer.GetComponent<Rigidbody2D>();
                if (_hammerBody == null)
                    _hammerBody = hammer.GetComponentInParent<Rigidbody2D>();
                _failures = 0;
                Vector2 potP = _potBody != null ? _potBody.position : (Vector2)pot.position;
                Vector2 tipP = _hammerBody != null ? _hammerBody.position : (Vector2)hammer.position;
                _log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "player located: via {0}, pot=({1:0.00}, {2:0.00}), tip=({3:0.00}, {4:0.00}), "
                    + "rbPot={5}, rbTip={6}, loadFinished={7}",
                    method, potP.x, potP.y, tipP.x, tipP.y,
                    _potBody != null, _hammerBody != null,
                    pc != null && pc.loadFinished));
                return true;
            }
            catch (Exception ex)
            {
                _log.LogError("Player locate failed: " + ex);
                return false;
            }
        }

        private static readonly System.Reflection.FieldInfo PauseTimerField =
            HarmonyLib.AccessTools.Field(typeof(PlayerControl), "pauseInputTimer");

        /// <summary>
        /// True while the game's input gate is already in the indefinite-pause
        /// state (private pauseInputTimer &lt; 0, i.e. our PauseInput(-1) is still in
        /// effect). Used to re-assert the freeze ONLY when something (ESC menu,
        /// opening animation) actually clobbered it — PauseInput logs
        /// "disabling input" on every call, so calling it every frame spams the
        /// Unity console.
        /// </summary>
        public bool IsInputPausedIndefinitely()
        {
            try
            {
                PlayerControl pc = _pc;
                if (pc == null || PauseTimerField == null)
                    return false;
                return (float)PauseTimerField.GetValue(pc) < 0f;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Freezes (t = -1) / releases (t = 0) input via the game's own gate,
        /// PlayerControl.PauseInput (public method, GameRecon.md (e)).
        /// </summary>
        public bool TryPauseInput(float timeToPause)
        {
            try
            {
                PlayerControl pc = _pc;
                if (pc == null)
                    return false;
                pc.PauseInput(timeToPause);
                return true;
            }
            catch (Exception ex)
            {
                _log.LogError("PauseInput(" + timeToPause + ") failed: " + ex);
                return false;
            }
        }

        private static PlayerControl PickFromComponentScan()
        {
            PlayerControl[] all = UnityEngine.Object.FindObjectsOfType<PlayerControl>();
            PlayerControl best = null;
            for (int i = 0; i < all.Length; i++)
            {
                PlayerControl c = all[i];
                if (c == null || !c.enabled)
                    continue; // ghost clones ship a disabled PlayerControl
                if (!c.loadFinished)
                    continue; // not initialized yet; the 0.5 s retry loop catches it
                if (best == null)
                {
                    best = c;
                    continue;
                }
                // Tiebreak (GameRecon.md open question 3): prefer the root named "Player".
                if (c.gameObject.name == "Player" && best.gameObject.name != "Player")
                    best = c;
            }
            return best;
        }
    }
}
