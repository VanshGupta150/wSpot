using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace wSpot.Services
{
    public sealed record OpenWindowInfo(IntPtr Handle, string Title, string ProcessName);

    /// <summary>
    /// Lists visible top-level desktop windows and switches focus to the chosen one.
    /// Pure Win32 + DWM (skips hidden, cloaked, tool, and wSpot's own windows).
    /// </summary>
    public static class WindowSwitcherService
    {
        private const int GwlExStyle = -20;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExAppWindow = 0x00040000;
        private const uint GwOwner = 4;
        private const int DwmwaCloaked = 14;
        private const int SwRestore = 9;

        public static List<OpenWindowInfo> GetOpenWindows(IntPtr? excludeHandle = null)
        {
            var results = new List<OpenWindowInfo>();
            int selfPid = Environment.ProcessId;
            var processCache = new Dictionary<uint, string>();

            EnumWindows((hwnd, _) =>
            {
                if (excludeHandle.HasValue && hwnd == excludeHandle.Value)
                    return true;

                if (!IsWindowVisible(hwnd))
                    return true;

                int exStyle = GetWindowLongW(hwnd, GwlExStyle);
                if ((exStyle & WsExToolWindow) != 0 && (exStyle & WsExAppWindow) == 0)
                    return true;

                if (GetWindow(hwnd, GwOwner) != IntPtr.Zero && (exStyle & WsExAppWindow) == 0)
                    return true;

                if (IsCloaked(hwnd))
                    return true;

                int length = GetWindowTextLengthW(hwnd);
                if (length <= 0)
                    return true;

                var sb = new StringBuilder(length + 1);
                GetWindowTextW(hwnd, sb, sb.Capacity);
                string title = sb.ToString().Trim();
                if (title.Length == 0 || string.Equals(title, "Program Manager", StringComparison.Ordinal))
                    return true;

                GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == (uint)selfPid)
                    return true;

                if (!processCache.TryGetValue(pid, out string? processName))
                {
                    try
                    {
                        using var proc = Process.GetProcessById((int)pid);
                        processName = proc.ProcessName;
                    }
                    catch
                    {
                        processName = string.Empty;
                    }

                    processCache[pid] = processName;
                }

                results.Add(new OpenWindowInfo(hwnd, title, processName));
                return true;
            }, IntPtr.Zero);

            return results;
        }

        public static bool SwitchTo(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;

            if (IsIconic(hwnd))
                ShowWindow(hwnd, SwRestore);

            return SetForegroundWindow(hwnd);
        }

        private static bool IsCloaked(IntPtr hwnd)
        {
            try
            {
                int hr = DwmGetWindowAttribute(hwnd, DwmwaCloaked, out int cloaked, sizeof(int));
                return hr == 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowTextLengthW(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern int GetWindowLongW(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);
    }
}
