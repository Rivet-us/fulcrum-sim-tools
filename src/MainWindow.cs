using System;
using System.Runtime.InteropServices;

namespace FulcrumSimTools
{
    /// <summary>Moves this process's main window onto the primary monitor's work area.</summary>
    internal static class MainWindow
    {
        private const int Margin = 24;

        [StructLayout(LayoutKind.Sequential)]
        private struct Rect { public int Left, Top, Right, Bottom; }

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder s, int max);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint cmd);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out Rect r);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, out Rect r, uint winIni);

        private const uint SPI_GETWORKAREA = 0x0030;
        private const uint GW_OWNER = 4;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_SHOWWINDOW = 0x0040;
        private const int SW_RESTORE = 9;

        /// <summary>Answers a log line, or null if the window does not exist yet.</summary>
        public static string? PlaceOnPrimary()
        {
            if (!OperatingSystem.IsWindows()) return "window: not Windows, left alone";

            IntPtr hwnd = Find();
            if (hwnd == IntPtr.Zero) return null;

            if (!SystemParametersInfo(SPI_GETWORKAREA, 0, out Rect work, 0)) return "window: no work area";
            GetWindowRect(hwnd, out Rect cur);

            int maxW = work.Right - work.Left - Margin * 2;
            int maxH = work.Bottom - work.Top - Margin * 2;
            int w = Math.Min(Math.Max(cur.Right - cur.Left, 640), maxW);
            int h = Math.Min(Math.Max(cur.Bottom - cur.Top, 480), maxH);
            int x = work.Left + Margin;
            int y = work.Top + Margin;

            ShowWindow(hwnd, SW_RESTORE);
            SetWindowPos(hwnd, IntPtr.Zero, x, y, w, h, SWP_NOZORDER | SWP_SHOWWINDOW);
            BringWindowToTop(hwnd);
            bool fg = SetForegroundWindow(hwnd);
            return $"window: moved to primary work area at {x},{y} size {w}x{h} (was {cur.Left},{cur.Top} {cur.Right - cur.Left}x{cur.Bottom - cur.Top}), foreground={fg}";
        }

        /// <summary>This process's main window, or zero before it exists.</summary>
        public static IntPtr Find()
        {
            uint self = (uint)Environment.ProcessId;
            IntPtr found = IntPtr.Zero;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out uint pid);
                if (pid != self || !IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
                var cls = new System.Text.StringBuilder(128);
                GetClassName(h, cls, cls.Capacity);
                if (cls.ToString().Contains("Console", StringComparison.OrdinalIgnoreCase)) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }
    }
}
