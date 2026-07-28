using System.Reflection;
using HarmonyLib;

namespace NMSL.Mod
{
    /// <summary>
    /// Reads the game's ESC pause gate (<c>PlayerControl.menuPause</c>).
    /// Uses the locator's cached control only — never FindObjectsOfType (that
    /// scan was a major 1% low hitch every spectate/replay frame).
    /// </summary>
    internal static class GamePause
    {
        private static readonly FieldInfo MenuPauseField =
            AccessTools.Field(typeof(PlayerControl), "menuPause");

        public static bool IsMenuPaused(PlayerLocator locator)
        {
            try
            {
                if (MenuPauseField == null || locator == null)
                    return false;
                PlayerControl pc = locator.Control;
                if (pc == null)
                    return false;
                object v = MenuPauseField.GetValue(pc);
                return v is bool b && b;
            }
            catch
            {
                return false;
            }
        }
    }
}
