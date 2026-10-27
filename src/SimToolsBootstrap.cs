using System;
using System.Runtime.CompilerServices;
using StereoKit;

namespace FulcrumSimTools
{
    internal static class SimToolsBootstrap
    {
        public const string EnableVariable = "FLEET_SIM";

#pragma warning disable CA2255
        [ModuleInitializer]
#pragma warning restore CA2255
        internal static void Register()
        {
            if (Environment.GetEnvironmentVariable(EnableVariable) != "1")
            {
                Console.WriteLine($"[sim-tools] off ({EnableVariable} != 1)");
                return;
            }

            // Documented safe before SK.Initialize: Initialize/Step run later on the frame thread.
            SK.AddStepper(new SimToolsStepper());
            Console.WriteLine("[sim-tools] stepper registered, waiting for SK.Initialize");
        }

        public static void Log(string message)
        {
            Console.WriteLine("[sim-tools] " + message);
        }
    }
}
