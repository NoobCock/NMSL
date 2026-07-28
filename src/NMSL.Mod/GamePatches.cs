using System;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace NMSL.Mod
{
    /// <summary>
    /// Harmony patches into Assembly-CSharp. Kept in one class so a missing or
    /// renamed game type surfaces as a single caught exception in
    /// NmslPlugin.Awake instead of killing the plugin.
    /// </summary>
    internal static class GamePatches
    {
        /// <summary>Throws on failure; the caller wraps this in try/catch.</summary>
        public static void Apply(Harmony harmony)
        {
            // Scroller.Start is private -> resolve via AccessTools.
            var scrollerStart = AccessTools.Method(typeof(Scroller), "Start");
            if (scrollerStart == null)
                throw new InvalidOperationException("Scroller.Start not found.");
            harmony.Patch(scrollerStart,
                postfix: new HarmonyMethod(typeof(GamePatches), nameof(ScrollerStartPostfix)));

            // TAS-port: sample motors after PlayerControl.FixedUpdate writes them.
            var pcFixed = AccessTools.Method(typeof(PlayerControl), "FixedUpdate");
            if (pcFixed == null)
                throw new InvalidOperationException("PlayerControl.FixedUpdate not found.");
            harmony.Patch(pcFixed,
                postfix: new HarmonyMethod(typeof(GamePatches), nameof(PlayerControlFixedUpdatePostfix)));
        }

        /// <summary>
        /// Confirmation finish signal (GameRecon.md (b)): Scroller.Start runs in
        /// scene "Mian" exactly when the in-game ending credits begin. The scene
        /// guard is MANDATORY - the same component drives the menu credits in the
        /// "Credits" scene. The altitude line (y >= 470) is the primary detector;
        /// this is belt and braces for any route we missed, still exactly-once.
        /// </summary>
        private static void ScrollerStartPostfix(Scroller __instance)
        {
            try
            {
                if (SceneManager.GetActiveScene().name != SceneGate.GameSceneName)
                    return;
                // Scroller.Start assigns its public narrator field before we run;
                // timePlayedThisGame is the game's own run clock (plausibility log).
                float narratorTime = -1f;
                if (__instance != null && __instance.narrator != null)
                    narratorTime = __instance.narrator.timePlayedThisGame;
                NmslRuntime runtime = NmslRuntime.Instance;
                if (runtime != null)
                {
                    // During competitive post-finish spectate, kill credits immediately.
                    if (runtime.IsSuppressingVanillaEnding)
                    {
                        __instance.enabled = false;
                        return;
                    }
                    runtime.NotifyScrollerFinish(narratorTime);
                }
            }
            catch (Exception ex)
            {
                if (NmslPlugin.Log != null)
                    NmslPlugin.Log.LogError("Scroller.Start postfix failed: " + ex);
            }
        }

        /// <summary>
        /// After PlayerControl writes hinge/slider motor speeds, capture one
        /// NMSLRPL2 tape tick (INPUT or TELEPORT) while recording.
        /// Only the live Player root is sampled (ghosts disable PlayerControl).
        /// </summary>
        private static void PlayerControlFixedUpdatePostfix(PlayerControl __instance)
        {
            try
            {
                if (__instance == null || !__instance.enabled)
                    return;
                // Ghost clones keep PlayerControl disabled and are named NMSL.Ghost.
                if (__instance.gameObject != null
                    && __instance.gameObject.name.StartsWith("NMSL.", StringComparison.Ordinal))
                    return;
                NmslRuntime runtime = NmslRuntime.Instance;
                if (runtime != null)
                    runtime.NotifyPlayerControlFixedUpdate(__instance);
            }
            catch (Exception ex)
            {
                if (NmslPlugin.Log != null)
                    NmslPlugin.Log.LogError("PlayerControl.FixedUpdate postfix failed: " + ex);
            }
        }
    }
}
