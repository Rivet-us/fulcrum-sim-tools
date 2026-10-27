// Port of origin/Filter_Replacement_Demo_Gaze_Dwell:src/OperatorSK/Fleet/Simulator/FleetMouseCursor.cs
using System;
using System.Runtime.InteropServices;

namespace FulcrumSimTools
{
    internal static class MouseCursor
    {
        [DllImport("user32.dll")]
        private static extern int ShowCursor(bool show);

        private const int MaxWind = 16;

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
            Visible = true;
            if (!OperatingSystem.IsWindows()) return;
            for (int i = 0; i < MaxWind && ShowCursor(true) < 0; i++) { }
        }
    }
}
