using System.Runtime.InteropServices;
using System.Text;

namespace NMSL.Client.Services;

/// <summary>
/// Detects the real Unity game window (title screen ready) for inject timing.
/// Ignores console / debug host windows.
/// </summary>
internal static class GameWindowProbe
{
    public static bool HasGameWindow(int processId)
    {
        bool found = false;
        EnumWindows((hWnd, lParam) =>
        {
            GetWindowThreadProcessId(hWnd, out uint pid);
            if (pid != (uint)processId)
                return true;
            if (!IsWindowVisible(hWnd))
                return true;

            var cls = new StringBuilder(256);
            GetClassName(hWnd, cls, cls.Capacity);
            string className = cls.ToString();
            if (!string.Equals(className, "UnityWndClass", StringComparison.OrdinalIgnoreCase))
                return true;

            var title = new StringBuilder(512);
            GetWindowText(hWnd, title, title.Capacity);
            string t = title.ToString();
            // Title is empty briefly; UnityWndClass alone after mono is enough.
            // Prefer Getting Over It when titled.
            if (string.IsNullOrEmpty(t)
                || t.IndexOf("Getting Over It", StringComparison.OrdinalIgnoreCase) >= 0
                || t.IndexOf("Unity", StringComparison.OrdinalIgnoreCase) < 0)
            {
                // Reject pure "Unity" debug titles without UnityWndClass (already filtered).
                if (string.Equals(t, "Unity", StringComparison.OrdinalIgnoreCase))
                    return true;
                found = true;
                return false; // stop enum
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
}
