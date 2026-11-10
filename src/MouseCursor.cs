// Port of origin/Filter_Replacement_Demo_Gaze_Dwell:src/OperatorSK/Fleet/Simulator/FleetMouseCursor.cs
using System;
using System.Runtime.InteropServices;

namespace FulcrumSimTools
{
    internal static class MouseCursor
    {
        [DllImport("user32.dll")]
        private static extern int ShowCursor(bool show);

        [DllImport("user32.dll")]
        private static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);

        [DllImport("user32.dll")]
        private static extern IntPtr SetCursor(IntPtr cursor);

        [DllImport("user32.dll", EntryPoint = "SetClassLongPtrW")]
        private static extern IntPtr SetClassLongPtr(IntPtr hWnd, int index, IntPtr value);

        private const int MaxWind = 16;
        private const int GCLP_HCURSOR = -12;
        private static readonly IntPtr IDC_HAND = new(32649);

        private static IntPtr _classCursor;
        private static IntPtr _handWindow;

        /// <summary>The pointing-hand arrow while <paramref name="on"/>, through the window class's
        /// cursor so a WM_SETCURSOR on the next move keeps it; the window's own arrow back otherwise.</summary>
        public static void SetHand(bool on)
        {
            if (!OperatingSystem.IsWindows() || on == (_handWindow != IntPtr.Zero)) return;
            if (on)
            {
                IntPtr hwnd = MainWindow.Find();
                if (hwnd == IntPtr.Zero) return;
                IntPtr hand = LoadCursor(IntPtr.Zero, IDC_HAND);
                _classCursor = SetClassLongPtr(hwnd, GCLP_HCURSOR, hand);
                _handWindow = hwnd;
                SetCursor(hand);
            }
            else
            {
                SetClassLongPtr(_handWindow, GCLP_HCURSOR, _classCursor);
                SetCursor(_classCursor);
                _handWindow = IntPtr.Zero;
            }
        }

        public static bool Visible { get; private set; } = true;

        public static void Toggle() => Visible = !Visible;

        /// <summary>ShowCursor is a counter: pin it at 0 (shown) or -1 (hidden) every frame.</summary>
        public static void Apply()
        {
            if (!OperatingSystem.IsWindows()) return;
            if (Visible)
            {
                int count = ShowCursor(true);
                for (int i = 0; i < MaxWind && count > 0; i++) count = ShowCursor(false);
            }
            else
            {
                int count = ShowCursor(false);
                for (int i = 0; i < MaxWind && count < -1; i++) count = ShowCursor(true);
            }
        }

        public static void Restore()
        {
            SetHand(false);
            Visible = true;
            if (!OperatingSystem.IsWindows()) return;
            for (int i = 0; i < MaxWind && ShowCursor(true) < 0; i++) { }
        }
    }
}
