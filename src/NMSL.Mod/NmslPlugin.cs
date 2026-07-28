using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// BepInEx entry. Only activates when the platform asked for this process
    /// (env NMSL_LAUNCH or fresh platform.launch marker). Steam launches with
    /// Doorstop disabled stay fully vanilla; platform enables Doorstop then
    /// launches / injects.
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class NmslPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.nmsl.battlefield";
        public const string PluginName = "NMSL Battlefield";
        public const string PluginVersion = "0.9.2";

        internal static ManualLogSource Log;
        internal static ConfigEntry<bool> HudEnabled;
        internal static ConfigEntry<HudCorner> HudCornerSetting;
        internal static ConfigEntry<int> HudOffsetX;
        internal static ConfigEntry<int> HudOffsetY;
        internal static ConfigEntry<float> HudScale;
        internal static ConfigEntry<bool> AltitudeLog;
        internal static ConfigEntry<bool> SaveLocalReplay;
        internal static ConfigEntry<bool> GhostMirrorTest;

        private void Awake()
        {
            Log = Logger;

            if (!PlatformLaunch.ShouldActivate(Log))
            {
                Log.LogInfo(PluginName + " " + PluginVersion
                    + " loaded by Doorstop but not activated (Steam/vanilla play). "
                    + "Launch via NMSL client to inject.");
                return;
            }

            BindConfig();
            NmslEntry.Inject();
            Log.LogInfo(PluginName + " " + PluginVersion + " active."
                + " (hold TAB = tablist, Y = chat, Ctrl+R = soft reset)");
        }

        internal void BindConfig()
        {
            HudEnabled = Config.Bind("HUD", "HudEnabled", true,
                "Show the NMSL Battlefield overlay in game.");
            HudCornerSetting = Config.Bind("HUD", "HudCorner", HudCorner.TopLeft,
                "Screen corner for the Tab status panel.");
            HudOffsetX = Config.Bind("HUD", "HudOffsetX", 20,
                new ConfigDescription("Horizontal margin (reference pixels at 1080p).",
                    new AcceptableValueRange<int>(0, 800)));
            HudOffsetY = Config.Bind("HUD", "HudOffsetY", 20,
                new ConfigDescription("Vertical margin (reference pixels at 1080p).",
                    new AcceptableValueRange<int>(0, 800)));
            HudScale = Config.Bind("HUD", "HudScale", 1.0f,
                new ConfigDescription("Overall HUD size multiplier.",
                    new AcceptableValueRange<float>(0.4f, 2.5f)));
            AltitudeLog = Config.Bind("Diagnostics", "AltitudeLog", true,
                "Log pot/hammer position every 5 s while located.");
            SaveLocalReplay = Config.Bind("Diagnostics", "SaveLocalReplay", true,
                "Write local replay files under <Game>\\NMSLBattlefield\\replays.");
            GhostMirrorTest = Config.Bind("Diagnostics", "GhostMirrorTest", false,
                "Idle mountain: ghost that mirrors the live player 1:1.");
        }
    }
}
