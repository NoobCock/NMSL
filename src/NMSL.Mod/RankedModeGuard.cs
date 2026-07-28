using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace NMSL.Mod
{
    /// <summary>
    /// Pre-race integrity gate for competitive sessions (Duel and Speedrun,
    /// including challenge ghost-races), evaluated once at GameReady time.
    /// Practice and offline replay sessions are never guarded.
    ///
    /// What is checked (recon: docs\recon\detail-SettingsManager.txt plus the
    /// decompiled modpack sources; every name verified against the live
    /// Assembly-CSharp.dll):
    ///  - SettingsManager.sideWay (public static bool) -> "sideways_mode".
    ///    Sideways mode rotates gravity and the whole coordinate space; the
    ///    finish line and zone table are invalid there.
    ///  - SettingsManager.teleportEnabled (private static bool, AccessTools)
    ///    -> "teleport_hotkeys". Arms the savestate hotkeys (Ctrl+Mouse0
    ///    loads a state = instant teleport; Ctrl+Mouse1/2 save) and the
    ///    teleport preset menu. The modpack DEFAULTS this to ON (a missing
    ///    PlayerPrefs "TeleportEnabled" key counts as enabled) and the
    ///    hotkeys work even with the modpack master toggle off.
    ///  - Timer.map (private field, reached via public SettingsManager.timer)
    ///    -> "custom_map:&lt;TypeName&gt;". The loaded Map implementation:
    ///    anything but MapDefault (MapBigTree/MapHard/MapXmas/... presets,
    ///    MapLevelSplits = imported custom level via Base.isDefault=false) is
    ///    not the ranked mountain. Null timer or map passes (modpack idle).
    ///  - SettingsManager.modObjects (private static Mod[], AccessTools)
    ///    -> "mod:&lt;TypeName&gt;". Any mod with enabled AND enableSplits
    ///    blocks. 'enabled' is only ever set by the user toggling the mod on
    ///    (Mod.Load()); 'enableSplits' is the modpack's own "this mod changes
    ///    the run category" flag - true for gameplay changers (ModStrength,
    ///    ModReach, ModSideways, golf modes, map-altering mods...), false for
    ///    cosmetics (ModPotColor, ModTrails, backgrounds), which therefore
    ///    stay allowed in ranked.
    ///  - ModForMapMakers.isEnabled (public static bool) -> "map_maker_fly".
    ///    The map-maker tool grants middle-click FLIGHT and a sticky hammer
    ///    but ships enableSplits=false (tool, not a run category), so the
    ///    generic mod check above cannot see it - special-cased.
    ///
    /// Deliberately NOT checked:
    ///  - SettingsManager.fastStart — allowed. Community timer adds
    ///    (6 − fastStartTime) when active; NMSL applies the same offset on finish
    ///    (see <see cref="FastStartOffset"/>) so PBs stay comparable.
    ///  - ModAutoWins (spoofs the Reward Loader win, which NMSL never trusts -
    ///    our finish detection is the altitude line plus replay evidence);
    ///  - numeric physics tweakables (gravity, friction, body/hammer multipliers,
    ///    cursorRange, Strength) whose factory defaults cannot be verified offline
    ///    - false-blocking legit players is worse, and the server-side replay
    ///    plausibility pass is the backstop there.
    ///
    /// Failure policy: every check runs in its own try/catch; a missing
    /// field/type (future game or modpack update) logs ONCE and passes -
    /// reflection failure must never block a ranked run. On vanilla GOI
    /// (modpack removed) all modpack members are missing, so everything
    /// passes.
    /// </summary>
    internal sealed class RankedModeGuard
    {
        private const string DefaultMapTypeName = "MapDefault";

        private readonly ManualLogSource _log;
        private readonly HashSet<string> _warnedOnce = new HashSet<string>();

        public RankedModeGuard(ManualLogSource log)
        {
            _log = log;
        }

        /// <summary>
        /// Null when the game state is ranked-legal, otherwise a compact
        /// "+"-joined reason list (e.g. "sideways_mode+teleport_hotkeys").
        /// Never throws.
        /// </summary>
        public string GetBlockReason()
        {
            var reasons = new List<string>();
            Evaluate(reasons, "SettingsManager.sideWay", CheckSideways);
            Evaluate(reasons, "Timer.map", CheckCustomMap);
            Evaluate(reasons, "SettingsManager.modObjects", CheckNonDefaultMods);
            Evaluate(reasons, "ModForMapMakers.isEnabled", CheckMapMakerFly);
            return reasons.Count == 0 ? null : string.Join("+", reasons);
        }

        /// <summary>
        /// Non-blocking integrity warnings, shown on the HUD while the run
        /// proceeds. Teleport AVAILABILITY only warns: the modpack defaults it
        /// on (blocking would brick ranked play on stock installs) and the
        /// savestate hotkeys bypass the master toggle anyway — actual teleport
        /// USE / fly is what the server-side ReplayValidator flags.
        /// </summary>
        public string GetWarnReason()
        {
            var reasons = new List<string>();
            Evaluate(reasons, "SettingsManager.teleportEnabled", CheckTeleportHotkeys);
            return reasons.Count == 0 ? null : string.Join("+", reasons);
        }

        /// <summary>
        /// One check, isolated: any failure - including the MissingFieldException /
        /// TypeLoadException thrown while JIT-compiling a direct-ref check whose
        /// game member no longer exists - logs once and passes.
        /// </summary>
        private void Evaluate(List<string> reasons, string checkName, Func<string> check)
        {
            try
            {
                string reason = check();
                if (!string.IsNullOrEmpty(reason))
                    reasons.Add(reason);
            }
            catch (Exception ex)
            {
                WarnOnce(checkName, "ranked guard check " + checkName + " unavailable ("
                    + ex.GetType().Name + ": " + ex.Message + "); check passes.");
            }
        }

        // Direct refs: public static fields on public game types. Each sits in
        // its own method so a future update removing one member surfaces as a
        // catchable exception when Evaluate invokes the delegate, without
        // dragging the other checks down with it.

        private static string CheckSideways()
        {
            return SettingsManager.sideWay ? "sideways_mode" : null;
        }

        private static string CheckMapMakerFly()
        {
            return ModForMapMakers.isEnabled ? "map_maker_fly" : null;
        }

        // AccessTools checks: private modpack statics. Resolution happens per
        // evaluation (once per session, not per frame), so no caching is
        // needed; a null lookup warns once and passes.

        private string CheckTeleportHotkeys()
        {
            FieldInfo field = AccessTools.Field(typeof(SettingsManager), "teleportEnabled");
            if (field == null)
            {
                WarnOnce("SettingsManager.teleportEnabled",
                    "SettingsManager.teleportEnabled not found (modpack/game update?); check passes.");
                return null;
            }
            return (bool)field.GetValue(null) ? "teleport_hotkeys" : null;
        }

        private string CheckCustomMap()
        {
            Timer timer = SettingsManager.timer;
            if (timer == null)
                return null; // modpack timer never came up; nothing to judge
            FieldInfo field = AccessTools.Field(typeof(Timer), "map");
            if (field == null)
            {
                WarnOnce("Timer.map", "Timer.map not found (modpack/game update?); check passes.");
                return null;
            }
            object map = field.GetValue(timer);
            if (map == null)
                return null;
            string typeName = map.GetType().Name;
            return typeName == DefaultMapTypeName ? null : "custom_map:" + typeName;
        }

        private string CheckNonDefaultMods()
        {
            // Mod is an INTERNAL interface, so the array is walked as a plain
            // Array and the two per-mod properties are read via reflection
            // (the concrete mod classes and their properties are public).
            FieldInfo field = AccessTools.Field(typeof(SettingsManager), "modObjects");
            if (field == null)
            {
                WarnOnce("SettingsManager.modObjects",
                    "SettingsManager.modObjects not found (modpack/game update?); check passes.");
                return null;
            }
            var mods = field.GetValue(null) as Array;
            if (mods == null)
                return null;
            for (int i = 0; i < mods.Length; i++)
            {
                object mod = mods.GetValue(i);
                if (mod == null)
                    continue;
                if (ReadBoolProperty(mod, "enabled") && ReadBoolProperty(mod, "enableSplits"))
                    return "mod:" + mod.GetType().Name;
            }
            return null;
        }

        /// <summary>False when the property is missing (missing must never block).</summary>
        private bool ReadBoolProperty(object instance, string propertyName)
        {
            PropertyInfo prop = AccessTools.Property(instance.GetType(), propertyName);
            if (prop == null)
            {
                WarnOnce(instance.GetType().Name + "." + propertyName,
                    instance.GetType().Name + "." + propertyName + " not found; treated as off.");
                return false;
            }
            return (bool)prop.GetValue(instance, null);
        }

        private void WarnOnce(string key, string message)
        {
            if (_warnedOnce.Add(key))
                _log.LogWarning(message);
        }
    }
}
