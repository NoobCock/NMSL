using System;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Hides the live local climber during offline spectate / inspect / replay so
    /// only ghost(s) remain visible. Prefer <see cref="SuppressLivePlayers"/> over
    /// hard Destroy: many game scripts (StopSoundWhenFar, PoseControl Find paths,
    /// CameraControl.player) cache the Player and NRE every frame after destroy.
    /// Never throws into Unity.
    /// </summary>
    internal static class LocalPlayerSuppressor
    {
        /// <summary>
        /// Soft-hide every live <see cref="PlayerControl"/> that is not an NMSL ghost.
        /// Disables control, rendering, colliders, audio; parks the body off-world;
        /// leaves the GameObject alive so scene references stay non-null.
        /// Also disables every <see cref="StopSoundWhenFar"/> in the scene (they
        /// spam NRE when their target transform was destroyed).
        /// </summary>
        public static void SuppressLivePlayers(ManualLogSource log)
        {
            try
            {
                DisableAllStopSoundWhenFar(log);

                PlayerControl[] all = UnityEngine.Object.FindObjectsOfType<PlayerControl>();
                int suppressed = 0;
                for (int i = 0; i < all.Length; i++)
                {
                    PlayerControl pc = all[i];
                    if (pc == null)
                        continue;
                    GameObject go = pc.gameObject;
                    if (go == null)
                        continue;
                    if (go.name != null && go.name.StartsWith("NMSL.Ghost", StringComparison.Ordinal))
                        continue;

                    DetachCameras(go.transform, log);
                    SoftHide(go, pc);
                    suppressed++;
                }
                if (suppressed > 0 && log != null)
                    log.LogInfo("local player suppressed (soft-hide): " + suppressed
                        + " live Player object(s) for spectate/inspect/replay.");
            }
            catch (Exception ex)
            {
                if (log != null)
                    log.LogError("local player suppress failed: " + ex);
            }
        }

        /// <summary>Legacy name used by call sites — soft suppress, never hard-destroy.</summary>
        public static void DestroyLivePlayers(ManualLogSource log)
        {
            SuppressLivePlayers(log);
        }

        /// <summary>Disable every StopSoundWhenFar in the loaded scenes (FPS NRE fix).</summary>
        public static void DisableAllStopSoundWhenFar(ManualLogSource log)
        {
            try
            {
                StopSoundWhenFar[] all = UnityEngine.Object.FindObjectsOfType<StopSoundWhenFar>();
                int n = 0;
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] == null)
                        continue;
                    all[i].enabled = false;
                    n++;
                }
                if (n > 0 && log != null)
                    log.LogInfo("disabled " + n + " StopSoundWhenFar component(s) (prevent NRE spam).");
            }
            catch (Exception ex)
            {
                // Type missing on exotic builds — ignore.
                if (log != null)
                    log.LogDebug("StopSoundWhenFar disable skipped: " + ex.Message);
            }
        }

        private static void SoftHide(GameObject go, PlayerControl pc)
        {
            try
            {
                if (pc != null)
                    pc.enabled = false;

                // Mute + disable sound/control BEFORE teleporting. Parking the body
                // first while PlayerSounds is still live fires grunts/impacts on the
                // huge displacement (the "ghost grunt spam" users hear on spectate).
                AudioSource[] audio = go.GetComponentsInChildren<AudioSource>(true);
                for (int i = 0; i < audio.Length; i++)
                {
                    if (audio[i] != null)
                    {
                        audio[i].Stop();
                        audio[i].mute = true;
                        audio[i].enabled = false;
                    }
                }

                Behaviour[] behaviours = go.GetComponentsInChildren<Behaviour>(true);
                for (int i = 0; i < behaviours.Length; i++)
                {
                    Behaviour b = behaviours[i];
                    if (b == null)
                        continue;
                    // Keep Transform/no-op; disable MonoBehaviours that touch the world.
                    string n = b.GetType().Name;
                    if (n == "PoseControl" || n == "PlayerControl" || n == "Saviour"
                        || n == "PlayerSounds" || n == "PotSounds" || n == "HammerCollisions"
                        || n == "StopSoundWhenFar" || n == "RattlePot" || n == "Screener"
                        || n == "MipmapBias")
                        b.enabled = false;
                }

                Collider2D[] cols = go.GetComponentsInChildren<Collider2D>(true);
                for (int i = 0; i < cols.Length; i++)
                {
                    if (cols[i] != null)
                        cols[i].enabled = false;
                }

                Rigidbody2D[] bodies = go.GetComponentsInChildren<Rigidbody2D>(true);
                for (int i = 0; i < bodies.Length; i++)
                {
                    Rigidbody2D rb = bodies[i];
                    if (rb == null)
                        continue;
                    rb.isKinematic = true;
                    rb.velocity = Vector2.zero;
                    rb.angularVelocity = 0f;
                    rb.simulated = false;
                }

                Renderer[] renderers = go.GetComponentsInChildren<Renderer>(true);
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] != null)
                        renderers[i].enabled = false;
                }

                // Park far below the mountain so leftover physics can't interact.
                // Done last: audio/behaviours already silent so no grunt on jump.
                go.transform.position = new Vector3(-9999f, -9999f, go.transform.position.z);
            }
            catch
            {
                // best effort
            }
        }

        private static void DetachCameras(Transform root, ManualLogSource log)
        {
            Camera[] cams = root.GetComponentsInChildren<Camera>(true);
            for (int i = 0; i < cams.Length; i++)
            {
                Camera cam = cams[i];
                if (cam == null)
                    continue;
                cam.transform.SetParent(null, true);
                if (log != null)
                    log.LogInfo("detached camera '" + cam.name + "' from player before suppress.");
            }
        }
    }
}
