using System;
using System.Globalization;

namespace FulcrumSimTools
{
    /// <summary>
    /// The HEIGHT slider's value: how far the rendered image slides up (positive) or down, as a
    /// fraction of the window's height. The perspective does not change (ImageShiftView renders
    /// off-axis). SIM_TOOLS_HEIGHT sets the first value.
    /// </summary>
    internal static class ImageShift
    {
        public const float Min = -0.4f;
        public const float Max = 0.4f;

        private static float _value = Math.Clamp(
            float.TryParse(Environment.GetEnvironmentVariable("SIM_TOOLS_HEIGHT"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out float h) ? h : 0f, Min, Max);

        /// <summary>The slider's value; it takes effect at the next frame's <see cref="Latch"/>.</summary>
        public static float Value
        {
            get => _value;
            set => _value = Math.Clamp(value, Min, Max);
        }

        /// <summary>The shift this frame is drawn with, taken once at its start, so a drag partway
        /// through the frame cannot place the menu for one shift and render it with another.</summary>
        public static float Applied { get; private set; } = _value;

        public static void Latch() => Applied = _value;
    }
}
