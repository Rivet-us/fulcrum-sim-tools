// The console's Pilot Mode from the sim menu: the same ToolbarViewModel.TogglePilotMode the puck's
// held Z calls (OperatorApplicationGraph's TakPuckBindings). The app keeps its graph private
// (Program.app), so it is reached by reflection; on a branch without Pilot Mode it is simply absent.
using System;
using System.Reflection;

namespace FulcrumSimTools
{
    internal static class SimPilot
    {
        private static object? Toolbar()
        {
            Type? program = typeof(SimPilot).Assembly.GetType("Workbench.Operator.Program");
            object? app = program?.GetField("app", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            object? fleet = app?.GetType().GetProperty("Fleet")?.GetValue(app);
            return fleet?.GetType().GetProperty("Toolbar")?.GetValue(fleet);
        }

        /// <summary>The app has a Pilot Mode to toggle.</summary>
        public static bool Available => Toolbar()?.GetType().GetMethod("TogglePilotMode") != null;

        public static bool On => Toolbar() is { } t && t.GetType().GetProperty("PilotMode")?.GetValue(t) is true;

        /// <summary>Frame thread only.</summary>
        public static void Toggle()
        {
            object? t = Toolbar();
            if (t?.GetType().GetMethod("TogglePilotMode") is not MethodInfo m)
            {
                SimToolsBootstrap.Log("pilot mode: not in this build");
                return;
            }
            m.Invoke(t, null);
            SimToolsBootstrap.Log("pilot mode " + (On ? "on" : "off") + " (sim menu)");
        }
    }
}
