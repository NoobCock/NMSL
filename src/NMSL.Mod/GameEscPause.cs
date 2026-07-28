using System;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Pause/unpause like the ESC menu (<c>Time.timeScale</c> + Pause/UnPause
    /// messages) without calling <c>PlayerControl.PauseInput</c>, which can shift
    /// the cursor/hammer and spoil a start.
    /// </summary>
    internal static class GameEscPause
    {
        public static bool IsPaused { get; private set; }

        public static void Pause(ManualLogSource log = null)
        {
            try
            {
                Time.timeScale = 0f;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;
                TrySend("Player", "Pause", log);
                TrySend("Narrator", "Pause", log);
                IsPaused = true;
                log?.LogInfo("GameEscPause: paused (timeScale=0, no PauseInput).");
            }
            catch (Exception ex)
            {
                log?.LogWarning("GameEscPause.Pause failed: " + ex.Message);
            }
        }

        public static void Unpause(ManualLogSource log = null)
        {
            try
            {
                Time.timeScale = 1f;
                TrySend("Player", "UnPause", log);
                TrySend("Narrator", "UnPause", log);
                // Climb expects locked cursor once racing; OfficialStart may re-assert.
                Cursor.lockState = CursorLockMode.Locked;
                Cursor.visible = false;
                IsPaused = false;
                log?.LogInfo("GameEscPause: unpaused (timeScale=1).");
            }
            catch (Exception ex)
            {
                log?.LogWarning("GameEscPause.Unpause failed: " + ex.Message);
            }
        }

        private static void TrySend(string objectName, string message, ManualLogSource log)
        {
            try
            {
                GameObject go = GameObject.Find(objectName);
                if (go != null)
                    go.SendMessage(message, SendMessageOptions.DontRequireReceiver);
            }
            catch (Exception ex)
            {
                log?.LogDebug("GameEscPause SendMessage " + objectName + "." + message + ": " + ex.Message);
            }
        }
    }
}
