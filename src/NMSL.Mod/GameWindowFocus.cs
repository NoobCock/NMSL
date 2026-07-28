using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using BepInEx.Logging;
using UnityEngine;

namespace NMSL.Mod
{
    /// <summary>
    /// Brings the real Unity game window to the foreground after launch.
    /// Must NOT use Process.MainWindowHandle alone: with the Unity player debug
    /// console enabled, that handle is often the console (which appears first),
    /// and focusing it then treating the attempt as "done" leaves the game buried.
    /// We EnumWindows for UnityWndClass owned by this process and ignore consoles.
    /// </summary>
    internal static class GameWindowFocus
    {
        private const int SwRestore = 9;
        private const int GwlExstyle = -20;
        private const int WsExToolwindow = 0x00000080;
        private const int WsExAppwindow = 0x00040000;

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool BringWindowToTop(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
            public int Width { get { return Right - Left; } }
            public int Height { get { return Bottom - Top; } }
            public int Area
            {
                get
                {
                    int w = Width;
                    int h = Height;
                    if (w <= 0 || h <= 0)
                        return 0;
                    return w * h;
                }
            }
        }

        /// <summary>
        /// Try immediately, then delayed retries (debug console / Steam can appear
        /// before the real game HWND exists).
        /// </summary>
        public static void ScheduleBringToFront(ManualLogSource log, MonoBehaviour host)
        {
            if (host == null)
                return;
            try
            {
                host.StartCoroutine(BringToFrontRoutine(log));
            }
            catch (Exception ex)
            {
                if (log != null)
                    log.LogWarning("GameWindowFocus schedule failed: " + ex.Message);
            }
        }

        private static System.Collections.IEnumerator BringToFrontRoutine(ManualLogSource log)
        {
            // Few short retries — EnumWindows every few seconds was a hitch source.
            float[] delays = { 0.1f, 0.5f, 1.2f };
            for (int i = 0; i < delays.Length; i++)
            {
                if (delays[i] > 0f)
                    yield return new WaitForSecondsRealtime(delays[i]);
                if (TryBringGameWindowToFront(log, i == 0))
                    yield break;
            }
        }

        private static bool TryBringGameWindowToFront(ManualLogSource log, bool logAttempt)
        {
            try
            {
                IntPtr hwnd = FindGameWindow();
                if (hwnd == IntPtr.Zero)
                {
                    if (logAttempt && log != null)
                        log.LogInfo("GameWindowFocus: Unity game window not ready yet (debug console ignored).");
                    return false;
                }

                if (IsIconic(hwnd))
                    ShowWindow(hwnd, SwRestore);
                BringWindowToTop(hwnd);
                bool ok = SetForegroundWindow(hwnd);
                if (log != null && logAttempt)
                {
                    string title = GetWindowTitle(hwnd);
                    string cls = GetWindowClass(hwnd);
                    log.LogInfo(ok
                        ? "Game window brought to foreground: class=" + cls + " title=\"" + title + "\"."
                        : "Game window focus request returned false (OS may block focus steals); class="
                          + cls + " title=\"" + title + "\".");
                }
                return ok;
            }
            catch (Exception ex)
            {
                if (log != null)
                    log.LogWarning("GameWindowFocus failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// Prefer UnityWndClass owned by this process with a real client area.
        /// Never return console / debug log windows even if they are MainWindowHandle.
        /// </summary>
        private static IntPtr FindGameWindow()
        {
            uint pid;
            try
            {
                pid = (uint)Process.GetCurrentProcess().Id;
            }
            catch
            {
                return IntPtr.Zero;
            }

            var candidates = new List<WindowCandidate>(8);
            EnumWindows((hWnd, lParam) =>
            {
                try
                {
                    GetWindowThreadProcessId(hWnd, out uint windowPid);
                    if (windowPid != pid)
                        return true;
                    if (!IsWindowVisible(hWnd))
                        return true;

                    string cls = GetWindowClass(hWnd);
                    string title = GetWindowTitle(hWnd);
                    if (IsConsoleOrDebugWindow(cls, title))
                        return true;

                    GetClientRect(hWnd, out RECT rect);
                    int area = rect.Area;
                    // Real game view is never a tiny tool strip.
                    if (area < 160 * 120)
                        return true;

                    int score = 0;
                    if (string.Equals(cls, "UnityWndClass", StringComparison.OrdinalIgnoreCase))
                        score += 1000;
                    if (title.IndexOf("Getting Over It", StringComparison.OrdinalIgnoreCase) >= 0)
                        score += 200;
                    if (title.IndexOf("Bennett", StringComparison.OrdinalIgnoreCase) >= 0)
                        score += 50;
                    // Tool windows / non-app shells are unlikely the play surface.
                    int ex = GetWindowLong(hWnd, GwlExstyle);
                    if ((ex & WsExToolwindow) != 0 && (ex & WsExAppwindow) == 0)
                        score -= 500;

                    score += Math.Min(area / 10000, 80);
                    candidates.Add(new WindowCandidate { Hwnd = hWnd, Score = score, Area = area });
                }
                catch
                {
                    // skip bad hwnd
                }
                return true;
            }, IntPtr.Zero);

            if (candidates.Count == 0)
                return IntPtr.Zero;

            candidates.Sort((a, b) =>
            {
                int c = b.Score.CompareTo(a.Score);
                if (c != 0)
                    return c;
                return b.Area.CompareTo(a.Area);
            });

            // Require a Unity game class (or a titled GOI window) so we never
            // promote an unknown sibling as "success".
            WindowCandidate best = candidates[0];
            if (best.Score < 200)
                return IntPtr.Zero;
            return best.Hwnd;
        }

        private static bool IsConsoleOrDebugWindow(string cls, string title)
        {
            if (string.IsNullOrEmpty(cls) && string.IsNullOrEmpty(title))
                return true;

            if (!string.IsNullOrEmpty(cls))
            {
                // Classic Windows console host.
                if (cls.IndexOf("Console", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                // Unity player log / development console variants.
                if (cls.IndexOf("UnityContainer", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }

            if (!string.IsNullOrEmpty(title))
            {
                // Exact-ish debug/console titles — not the full game title.
                if (string.Equals(title, "Unity", StringComparison.OrdinalIgnoreCase))
                    return true;
                if (title.IndexOf("Debug Console", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (title.IndexOf("Player.log", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                if (title.IndexOf("Output", StringComparison.OrdinalIgnoreCase) >= 0
                    && title.IndexOf("Getting Over It", StringComparison.OrdinalIgnoreCase) < 0)
                    return true;
                // Bare "Console" window
                if (string.Equals(title, "Console", StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static string GetWindowClass(IntPtr hWnd)
        {
            var sb = new StringBuilder(256);
            return GetClassName(hWnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        private static string GetWindowTitle(IntPtr hWnd)
        {
            var sb = new StringBuilder(512);
            return GetWindowText(hWnd, sb, sb.Capacity) > 0 ? sb.ToString() : "";
        }

        private struct WindowCandidate
        {
            public IntPtr Hwnd;
            public int Score;
            public int Area;
        }
    }
}
