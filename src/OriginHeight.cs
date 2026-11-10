using System;
using System.Globalization;

namespace FulcrumSimTools
{
    /// <summary>
    /// The HEIGHT slider's value: metres the app should raise its head-locked content's origin above
    /// the head. Published as AppContext "Fulcrum.Simulator.OriginHeight" (a float) for an app that
    /// reads it; moving the camera instead would be undone by the content's follow solver.
    /// SIM_TOOLS_HEIGHT sets the first value.
    /// </summary>
    internal static class OriginHeight
    {
        public const string Key = "Fulcrum.Simulator.OriginHeight";
        public const float Min = -0.75f;
        public const float Max = 0.75f;

        private static float _value = Publish(
            float.TryParse(Environment.GetEnvironmentVariable("SIM_TOOLS_HEIGHT"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out float h) ? h : 0f);

        public static float Value
        {
            get => _value;
            set => _value = Publish(value);
        }

        private static float Publish(float v)
        {
            v = Math.Clamp(v, Min, Max);
            AppContext.SetData(Key, v);
            return v;
        }
    }
}
