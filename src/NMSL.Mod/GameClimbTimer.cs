using System;
using System.Globalization;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Read/write the same climb clock the modpack uses:
    /// <c>Time.timeSinceLevelLoad - SettingsManager.timeReset</c>, with the
    /// RewardLogic / Timer.Update fastStart offset <c>(6 − fastStartTime)</c>
    /// when <c>SettingsManager.fastStart</c> is on.
    /// </summary>
    internal static class GameClimbTimer
    {
        public const float FullIntroSec = 6f;

        private static FieldInfo _timeResetField;
        private static FieldInfo _fastStartField;
        private static FieldInfo _fastStartTimeField;
        private static bool _resolved;
        private static bool _loggedMissing;
        private static bool _loggedArm;

        private static void Resolve()
        {
            if (_resolved)
                return;
            _resolved = true;
            try
            {
                Type sm = AccessTools.TypeByName("SettingsManager") ?? typeof(SettingsManager);
                _timeResetField = AccessTools.Field(sm, "timeReset");
                _fastStartField = AccessTools.Field(sm, "fastStart");
                _fastStartTimeField = AccessTools.Field(sm, "fastStartTime");
            }
            catch
            {
                _timeResetField = null;
            }
        }

        /// <summary>Raw level elapsed since last timeReset (no fastStart offset).</summary>
        public static float RawElapsedSec()
        {
            Resolve();
            float reset = 0f;
            try
            {
                if (_timeResetField != null)
                    reset = (float)_timeResetField.GetValue(null);
            }
            catch { reset = 0f; }
            float t = Time.timeSinceLevelLoad - reset;
            return t < 0f ? 0f : t;
        }

        /// <summary>
        /// Community / RewardLogic display elapsed (seconds), including fastStart
        /// intro credit when active.
        /// </summary>
        public static float CommunityElapsedSec(ManualLogSource log = null)
        {
            float t = RawElapsedSec();
            float offset = FastStartOffsetSec(log);
            t += offset;
            return t < 0f ? 0f : t;
        }

        public static long CommunityElapsedMs(ManualLogSource log = null)
        {
            return (long)(CommunityElapsedSec(log) * 1000.0 + 0.5);
        }

        /// <summary>
        /// Zero the climb clock the same way modpack soft-resets do: set
        /// <c>timeReset = Time.timeSinceLevelLoad</c>, clear Narrator time, arm timer.
        /// </summary>
        public static void ArmAttemptZero(ManualLogSource log = null)
        {
            Resolve();
            try
            {
                if (_timeResetField != null)
                    _timeResetField.SetValue(null, Time.timeSinceLevelLoad);
            }
            catch (Exception ex)
            {
                log?.LogWarning("GameClimbTimer: set timeReset failed: " + ex.Message);
            }

            try
            {
                Narrator n = UnityEngine.Object.FindObjectOfType<Narrator>();
                if (n != null)
                    n.timePlayedThisGame = 0f;
            }
            catch (Exception ex)
            {
                log?.LogDebug("GameClimbTimer: Narrator zero failed: " + ex.Message);
            }

            try
            {
                Timer timer = SettingsManager.timer;
                if (timer != null)
                {
                    timer.started = true;
                    timer.stopTimer = false;
                }
            }
            catch (Exception ex)
            {
                log?.LogDebug("GameClimbTimer: timer arm failed: " + ex.Message);
            }

            if (!_loggedArm && log != null)
            {
                _loggedArm = true;
                log.LogInfo(string.Format(CultureInfo.InvariantCulture,
                    "GameClimbTimer armed: raw={0:0.000}s community={1:0.000}s fastStartOffset={2:0.000}s",
                    RawElapsedSec(), CommunityElapsedSec(null), FastStartOffsetSec(null)));
            }
        }

        private static float FastStartOffsetSec(ManualLogSource log)
        {
            Resolve();
            try
            {
                if (_fastStartField == null || _fastStartTimeField == null)
                {
                    LogMissingOnce(log);
                    return 0f;
                }
                bool on = (bool)_fastStartField.GetValue(null);
                if (!on)
                    return 0f;
                float fst = (float)_fastStartTimeField.GetValue(null);
                if (float.IsNaN(fst) || float.IsInfinity(fst))
                    fst = FullIntroSec;
                fst = Mathf.Clamp(fst, 0f, FullIntroSec);
                return FullIntroSec - fst;
            }
            catch
            {
                LogMissingOnce(log);
                return 0f;
            }
        }

        private static void LogMissingOnce(ManualLogSource log)
        {
            if (_loggedMissing || log == null)
                return;
            _loggedMissing = true;
            log.LogDebug("GameClimbTimer: SettingsManager timer fields missing (vanilla); no fastStart offset.");
        }
    }
}
