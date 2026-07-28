using System;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Pure mono-injection entry. <see cref="Inject"/> runs off the Unity main
    /// thread; runtime start is marshalled to the main thread. Avoids permanent
    /// Harmony patches on hot paths (e.g. Time.frameCount) which destroy 1% lows.
    /// </summary>
    public static class NmslEntry
    {
        private static volatile bool _started;
        private static volatile bool _pending;
        private static Harmony _harmony;
        private static Harmony _bootstrapHarmony;
        private static ManualLogSource _log;
        private static int _bootstrapFrames;

        public static bool Inject()
        {
            if (_started)
                return true;

            try
            {
                _log = NmslPlugin.Log ?? BepInEx.Logging.Logger.CreateLogSource("NMSL");
                NmslPlugin.Log = _log;
            }
            catch
            {
                _log = null;
            }

            if (TryScheduleOnBepInExMainThread())
            {
                Log("NMSL inject scheduled via BepInEx.ThreadingHelper.");
                return true;
            }

            if (TryScheduleViaUpdatePump())
            {
                Log("NMSL inject scheduled via one-shot Update pump.");
                return true;
            }

            Log("WARN: scheduling fallback failed; direct start may hitch.");
            return StartRuntimeOnMainThread();
        }

        public static bool IsActive
        {
            get { return _started; }
        }

        private static bool TryScheduleOnBepInExMainThread()
        {
            try
            {
                Type thType = Type.GetType("BepInEx.ThreadingHelper, BepInEx");
                if (thType == null)
                    return false;
                PropertyInfo instProp = thType.GetProperty("Instance",
                    BindingFlags.Public | BindingFlags.Static);
                object inst = instProp?.GetValue(null);
                if (inst == null)
                    return false;
                MethodInfo start = thType.GetMethod("StartSyncInvoke",
                    new[] { typeof(Action) });
                if (start == null)
                    return false;
                start.Invoke(inst, new object[] { new Action(() => StartRuntimeOnMainThread()) });
                return true;
            }
            catch (Exception ex)
            {
                Log("ThreadingHelper schedule failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Lightweight one-shot: patch Application.isPlaying getter once (rarely
        /// hot vs frameCount). Unpatch immediately on first call.
        /// </summary>
        private static bool TryScheduleViaUpdatePump()
        {
            try
            {
                if (_pending)
                    return true;
                _pending = true;
                _bootstrapFrames = 0;
                if (_bootstrapHarmony == null)
                    _bootstrapHarmony = new Harmony(NmslPlugin.PluginGuid + ".bootstrap");

                // Prefer a rarely-called method that still runs on main thread each frame:
                // MonoBehaviour.Update on a tiny host we create after we get *any* main-thread
                // callback. First use isPlaying which is polled less than frameCount.
                MethodInfo target = AccessTools.PropertyGetter(typeof(Application), "isPlaying");
                if (target == null)
                    target = AccessTools.PropertyGetter(typeof(Time), "time");
                if (target == null)
                {
                    _pending = false;
                    return false;
                }
                _bootstrapHarmony.Patch(target,
                    postfix: new HarmonyMethod(typeof(NmslEntry), nameof(BootstrapPostfix)));
                return true;
            }
            catch (Exception ex)
            {
                _pending = false;
                Log("bootstrap patch failed: " + ex.Message);
                return false;
            }
        }

        private static void BootstrapPostfix()
        {
            if (_started)
            {
                UnpatchBootstrap();
                return;
            }
            // Wait 1 frame after first main-thread hit so Unity finishes current tick.
            _bootstrapFrames++;
            if (_bootstrapFrames < 2)
                return;
            UnpatchBootstrap();
            StartRuntimeOnMainThread();
        }

        private static void UnpatchBootstrap()
        {
            try
            {
                if (_bootstrapHarmony != null)
                {
                    _bootstrapHarmony.UnpatchSelf();
                    _bootstrapHarmony = null;
                }
            }
            catch
            {
                // ignore
            }
            _pending = false;
        }

        private static bool StartRuntimeOnMainThread()
        {
            if (_started)
                return true;
            try
            {
                if (_harmony == null)
                {
                    _harmony = new Harmony(NmslPlugin.PluginGuid);
                    GamePatches.Apply(_harmony);
                    Log("Harmony game patches applied.");
                }
            }
            catch (Exception ex)
            {
                Log("Harmony patch failed: " + ex.Message);
            }

            try
            {
                if (UnityEngine.Object.FindObjectOfType<NmslRuntime>() == null)
                {
                    var go = new GameObject("NMSL.Battlefield.Runtime");
                    UnityEngine.Object.DontDestroyOnLoad(go);
                    go.AddComponent<NmslRuntime>();
                }
                _started = true;
                _pending = false;
                Log(NmslPlugin.PluginName + " " + NmslPlugin.PluginVersion
                    + " pure-injected (main thread).");
                return true;
            }
            catch (Exception ex)
            {
                Log("Runtime start failed: " + ex);
                return false;
            }
        }

        private static void Log(string msg)
        {
            try
            {
                if (_log != null)
                    _log.LogInfo(msg);
                else
                    Debug.Log("[NMSL] " + msg);
            }
            catch
            {
                // ignore
            }
        }
    }
}
