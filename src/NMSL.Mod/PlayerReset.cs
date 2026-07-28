using System;
using System.Globalization;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Fair-start spawn pin. A one-shot teleport is not enough: the game's own
    /// load sequence (Saviour save-restore among others) repositions bodies
    /// AFTER a single teleport, which was observed to leave the hammer at the
    /// old save spot while the pot moved — stretching the joints ~300 units and
    /// catapulting the rig. Instead the rig's internal layout (per-body offset
    /// from the pot) is captured once while intact, and every body is pinned to
    /// spawn+offset with zeroed velocities EVERY Update AND FixedUpdate frame
    /// until GO, so nothing the game does can win the fight or build up energy.
    /// </summary>
    internal sealed class PlayerReset
    {
        // Observed fresh-spawn pot position in scene "Mian" (live diag log of an
        // untouched new game). It sits inside the modpack timer's own run-start
        // rect Rect(-44.35, -2.5, 0.15, 0.1) from the Timer.Update IL dump
        // (GameRecon.md (c)), which is the community definition of "at the start".
        private const float SpawnX = -44.28f;
        private const float SpawnY = -2.42f;

        private ManualLogSource _log;
        private Rigidbody2D[] _bodies;
        private Vector2[] _offsets; // body position relative to the pot, captured with the rig intact
        private Transform _root;

        public bool Pinning { get; private set; }

        /// <summary>Captures the rig layout and starts pinning it to spawn. Never throws.</summary>
        public void StartPinning(ManualLogSource log, PlayerLocator locator, RunTracker tracker)
        {
            _log = log;
            try
            {
                if (locator == null || !locator.Located)
                {
                    log.LogWarning("spawn pin skipped: player not located.");
                    return;
                }
                if (!Capture(locator))
                    return;
                Pinning = true;
                if (tracker != null)
                    tracker.Reset(); // MaxAltitude/zone restart from the plateau
                PinTick();
                log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "spawn pin engaged: {0} bodies held at ({1:0.00}, {2:0.00}) until GO.",
                    _bodies.Length, SpawnX, SpawnY));
            }
            catch (Exception ex)
            {
                log.LogError("spawn pin failed to engage: " + ex);
            }
        }

        /// <summary>Re-captures bodies after a mid-pin player re-acquisition (scene churn).</summary>
        public void OnRelocated(PlayerLocator locator)
        {
            if (!Pinning || locator == null || !locator.Located)
                return;
            try
            {
                if (Capture(locator))
                    _log.LogInfo("spawn pin: rig re-captured after player re-acquisition.");
            }
            catch (Exception ex)
            {
                _log.LogError("spawn pin re-capture failed: " + ex);
            }
        }

        /// <summary>Call every Update AND FixedUpdate while Pinning.</summary>
        public void PinTick()
        {
            if (!Pinning || _bodies == null)
                return;
            try
            {
                var spawn = new Vector2(SpawnX, SpawnY);
                for (int i = 0; i < _bodies.Length; i++)
                {
                    Rigidbody2D rb = _bodies[i];
                    if (rb == null)
                        continue;
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    rb.position = spawn + _offsets[i];
                }
            }
            catch (Exception ex)
            {
                Pinning = false;
                _log.LogError("spawn pin tick failed; pin disengaged: " + ex);
            }
        }

        /// <summary>Stops pinning (GO, or any teardown path). Idempotent.</summary>
        public void StopPinning(string why)
        {
            if (!Pinning)
                return;
            Pinning = false;
            _bodies = null;
            _offsets = null;
            _root = null;
            if (_log != null)
                _log.LogInfo("spawn pin released (" + why + ").");
        }

        private bool Capture(PlayerLocator locator)
        {
            _root = locator.PlayerRoot;
            if (_root == null)
            {
                _log.LogWarning("spawn pin: no player root.");
                return false;
            }
            _bodies = _root.GetComponentsInChildren<Rigidbody2D>(true);
            if (_bodies.Length == 0)
            {
                _log.LogWarning("spawn pin: no rigidbodies under player root.");
                _bodies = null;
                return false;
            }
            Vector2 pot = locator.PotPos;
            _offsets = new Vector2[_bodies.Length];
            for (int i = 0; i < _bodies.Length; i++)
                _offsets[i] = _bodies[i].position - pot;
            return true;
        }
    }
}
