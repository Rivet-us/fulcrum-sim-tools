using System;
using StereoKit;

namespace FulcrumSimTools
{
    // A white dot on the app's gaze ray: the head ray tilted down by
    // GazeFocusSettings.HeadGazeVerticalBiasDegrees, the ray the ring's gaze pick is scored along.
    internal sealed class GazeDot
    {
        private const float BiasDegrees = 3.0f;
        private const float DistanceMeters = 1.0f;
        private const float DiameterDegrees = 0.45f;

        private Material? _material;

        public bool Visible { get; private set; } = true;

        public void Step()
        {
            if (Keys.Pressed(Key.G)) Visible = !Visible;
            if (!Visible) return;

            Pose head = StereoKit.Input.Head;
            Vec3 forward = head.Forward;
            Vec3 up = Vec3.Up - forward * Vec3.Dot(forward, Vec3.Up);
            if (up.LengthSq > 1e-8f)
            {
                float r = BiasDegrees * MathF.PI / 180f;
                forward = forward * MathF.Cos(r) - up.Normalized * MathF.Sin(r);
            }

            if (_material == null)
            {
                _material = Default.MaterialUnlit.Copy();
                _material.DepthTest = DepthTest.Always;
                _material.DepthWrite = false;
                _material.QueueOffset = 99;
            }

            float size = 2f * DistanceMeters * MathF.Tan(DiameterDegrees * MathF.PI / 360f);
            Default.MeshSphere.Draw(_material,
                Matrix.TS(head.position + forward * DistanceMeters, size), Color.White);
        }
    }
}
