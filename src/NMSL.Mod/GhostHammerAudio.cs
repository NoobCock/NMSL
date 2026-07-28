using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Ghost tip hit/whoosh audio using the vanilla <see cref="HammerCollisions"/>
    /// <c>PlayHit</c>/<c>PlayWhoosh</c> path (same AudioSource + HitSoundProvider).
    /// Kinematic ghost colliders miss Terrain due to precision / contact generation;
    /// we detect hits with continuous CircleCast along the tip path instead.
    /// </summary>
    internal sealed class GhostHammerAudio
    {
        private const float CastRadius = 0.42f;
        private const float HitSpeedMin = 1.6f;
        private const float WhooshSpeedMin = 5.0f;
        private const float HitCooldown = 0.08f;
        private const float WhooshCooldown = 0.14f;
        private const float TeleportDist = 2.8f;

        private static readonly MethodInfo PlayHitMethod = AccessTools.Method(
            typeof(HammerCollisions), "PlayHit",
            new[] { typeof(bool), typeof(string), typeof(float), typeof(GroundCol.SoundMaterial) });

        private static readonly MethodInfo PlayHardHitMethod = AccessTools.Method(
            typeof(HammerCollisions), "PlayHardHit",
            new[] { typeof(bool), typeof(string), typeof(float), typeof(GroundCol.SoundMaterial) });

        private static readonly MethodInfo PlayWhooshMethod = AccessTools.Method(
            typeof(HammerCollisions), "PlayWhoosh", new[] { typeof(float) });

        private readonly ManualLogSource _log;
        private HammerCollisions _hc;
        private Transform _tip;
        private Vector2 _prevTip;
        private bool _havePrev;
        private float _hitCd;
        private float _whooshCd;
        private bool _loggedMissing;

        public GhostHammerAudio(ManualLogSource log)
        {
            _log = log;
        }

        public void Bind(HammerCollisions hc, Transform tip)
        {
            _hc = hc;
            _tip = tip;
            _havePrev = false;
            if (_hc != null)
            {
                _hc.enabled = true;
                // Disable physics-driven collision handlers doing double work; we drive Play*.
                // Keep the component for clip tables + audioSource.
            }
        }

        public void ResetMotion()
        {
            _havePrev = false;
            _hitCd = _whooshCd = 0f;
        }

        public void Tick(float dt)
        {
            if (_tip == null || _hc == null)
                return;
            if (dt <= 1e-5f || dt > 0.25f)
                dt = 1f / 30f;

            if (_hitCd > 0f) _hitCd -= dt;
            if (_whooshCd > 0f) _whooshCd -= dt;

            Vector2 tip = _tip.position;
            if (!_havePrev)
            {
                _prevTip = tip;
                _havePrev = true;
                return;
            }

            Vector2 delta = tip - _prevTip;
            float dist = delta.magnitude;

            // Resync / teleport: no sound, re-anchor.
            if (dist >= TeleportDist)
            {
                _prevTip = tip;
                _hitCd = HitCooldown;
                _whooshCd = WhooshCooldown;
                return;
            }

            float speed = dist / dt;
            Vector2 dir = dist > 1e-5f ? delta / dist : Vector2.zero;

            // Whoosh through air (vanilla LateUpdate style).
            if (speed >= WhooshSpeedMin && _whooshCd <= 0f)
            {
                float vol = Mathf.Clamp01((speed - WhooshSpeedMin) / 18f) * 0.55f + 0.2f;
                TryPlayWhoosh(vol);
                _whooshCd = WhooshCooldown;
            }

            // Continuous cast along tip motion into the mountain.
            if (speed >= HitSpeedMin && _hitCd <= 0f && dist > 1e-4f)
            {
                float castDist = dist + 0.08f;
                RaycastHit2D hit = Physics2D.CircleCast(_prevTip, CastRadius, dir, castDist);
                if (hit.collider != null && !IsOwnGhost(hit.collider))
                {
                    // Prefer any GroundCol on the collider or its parents.
                    GroundCol gcol = hit.collider.GetComponent<GroundCol>()
                        ?? hit.collider.GetComponentInParent<GroundCol>();
                    CustomGroundCol custom = hit.collider.GetComponent<CustomGroundCol>()
                        ?? hit.collider.GetComponentInParent<CustomGroundCol>();

                    float vol = Mathf.Clamp(speed / 18f, 0.25f, 2.8f);
                    bool hard = speed >= 12f;

                    if (custom != null)
                    {
                        TryPlayHit(true, custom.material ?? "", vol, GroundCol.SoundMaterial.rock, hard);
                        _hitCd = HitCooldown;
                    }
                    else if (gcol != null)
                    {
                        TryPlayHit(false, "", vol, gcol.material, hard);
                        _hitCd = HitCooldown;
                    }
                    else if (hit.collider.gameObject.layer == LayerMask.NameToLayer("Terrain")
                             || hit.collider.sharedMaterial != null)
                    {
                        // Terrain without GroundCol — still clack as rock.
                        TryPlayHit(false, "", vol, GroundCol.SoundMaterial.rock, hard);
                        _hitCd = HitCooldown;
                    }
                }
            }

            _prevTip = tip;
        }

        private void TryPlayWhoosh(float volume)
        {
            try
            {
                if (PlayWhooshMethod != null && _hc != null)
                    PlayWhooshMethod.Invoke(_hc, new object[] { volume });
            }
            catch (Exception ex)
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    if (_log != null)
                        _log.LogWarning("ghost whoosh invoke failed: " + ex.Message);
                }
            }
        }

        private void TryPlayHit(bool isCustom, string customMat, float volume,
            GroundCol.SoundMaterial mat, bool hard)
        {
            try
            {
                MethodInfo m = hard && PlayHardHitMethod != null ? PlayHardHitMethod : PlayHitMethod;
                if (m == null || _hc == null)
                    return;
                m.Invoke(_hc, new object[] { isCustom, customMat ?? "", volume, mat });
            }
            catch (Exception ex)
            {
                if (!_loggedMissing)
                {
                    _loggedMissing = true;
                    if (_log != null)
                        _log.LogWarning("ghost PlayHit invoke failed: " + ex.Message);
                }
            }
        }

        private static bool IsOwnGhost(Collider2D c)
        {
            Transform t = c.transform;
            while (t != null)
            {
                if (t.name != null && t.name.StartsWith("NMSL.Ghost", StringComparison.Ordinal))
                    return true;
                t = t.parent;
            }
            return false;
        }
    }
}
