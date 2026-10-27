// Port of origin/Filter_Replacement_Demo_Gaze_Dwell:src/OperatorSK/Fleet/Simulator/FleetFlycam.cs
using System;
using StereoKit;
using SkInput = StereoKit.Input;

namespace FulcrumSimTools
{
    internal sealed class Flycam
    {
        public const float WalkSpeed = 1.6f;
        public const float SprintSpeed = 4.5f;
        public const float RiseSpeed = 1.2f;
        public const float LookSensitivity = 0.15f;
        public const float PitchMaxDegrees = 85f;
        public const float StartPitchDegrees = 21f;
        public const float DefaultFovDegrees = 90f;
        public const float MinFovDegrees = 15f;
        public const float MaxFovDegrees = 110f;
        public const float ZoomPerNotch = 0.9f;
        private const float DragThresholdPixels = 5f;

        private Vec3 _offset;
        private float _yaw;
        private float _pitch;
        private bool _levelled;
        private bool _leftHeld;
        private float _travel;
        private bool _isDrag;

        public float Fov { get; private set; } = DefaultFovDegrees;

        public string Describe() =>
            $"pos {_offset.x:0.00} {_offset.y:0.00} {_offset.z:0.00}  yaw {_yaw:0}  pitch {_pitch:0}  fov {Fov:0}";

        /// <summary>One frame, on release of a left press that never became a drag.</summary>
        public bool Clicked { get; private set; }

        /// <param name="wheel">False while the wheel belongs to something else (the menu's list, the fake hand).</param>
        /// <param name="leftButton">False while the left button belongs to something else (the fake hand's pinch).</param>
        public void Step(bool wheel = true, bool leftButton = true)
        {
            if (!_levelled)
            {
                _levelled = true;
                _pitch = StartPitchDegrees;
            }

            Look(leftButton);
            if (wheel) Zoom();
            Move();

            Renderer.CameraRoot = Matrix.TR(_offset, Quat.FromAngles(_pitch, _yaw, 0f));
        }

        public void ResetView()
        {
            _offset = Vec3.Zero;
            _yaw = 0f;
            _pitch = StartPitchDegrees;
            SetFov(DefaultFovDegrees);
        }

        public void Release()
        {
            Renderer.CameraRoot = Matrix.Identity;
            SetFov(DefaultFovDegrees);
        }

        private void Look(bool leftButton)
        {
            bool leftHeld  = leftButton && SkInput.Key(Key.MouseLeft).IsActive();
            bool rightHeld = SkInput.Key(Key.MouseRight).IsActive();
            Vec2 delta = SkInput.Mouse.available ? SkInput.Mouse.posChange : Vec2.Zero;

            if (leftHeld && !_leftHeld) { _travel = 0f; _isDrag = false; }
            if (leftHeld)
            {
                _travel += MathF.Abs(delta.x) + MathF.Abs(delta.y);
                if (_travel > DragThresholdPixels) _isDrag = true;
            }

            Clicked = !leftHeld && _leftHeld && !_isDrag;
            _leftHeld = leftHeld;

            if (!rightHeld && !(leftHeld && _isDrag)) return;

            _yaw   -= delta.x * LookSensitivity;
            _pitch -= delta.y * LookSensitivity;
            _pitch  = Math.Clamp(_pitch, -PitchMaxDegrees, PitchMaxDegrees);
        }

        private void Zoom()
        {
            float fov = Fov;
            if (SkInput.Key(Key.MouseCenter).IsJustActive()) fov = DefaultFovDegrees;
            else if (SkInput.Mouse.available && SkInput.Mouse.scrollChange != 0f)
                fov *= MathF.Pow(ZoomPerNotch, SkInput.Mouse.scrollChange / 120f);
            SetFov(Math.Clamp(fov, MinFovDegrees, MaxFovDegrees));
        }

        private void SetFov(float fov)
        {
            if (fov == Fov) return;
            Fov = fov;
            Renderer.SetFOV(Fov);
        }

        private void Move()
        {
            Vec3 fwd = SkInput.Head.Forward;
            fwd = new Vec3(fwd.x, 0f, fwd.z);
            fwd = fwd.LengthSq < 0.0001f ? new Vec3(0f, 0f, -1f) : fwd.Normalized;
            Vec3 right = Vec3.PerpendicularRight(fwd, Vec3.Up);

            Vec3 move = Vec3.Zero;
            if (Keys.Held(Key.W) || Keys.Held(Key.Up))    move += fwd;
            if (Keys.Held(Key.S) || Keys.Held(Key.Down))  move -= fwd;
            if (Keys.Held(Key.D) || Keys.Held(Key.Right)) move += right;
            if (Keys.Held(Key.A) || Keys.Held(Key.Left))  move -= right;

            float speed = Keys.Held(Key.Shift) ? SprintSpeed : WalkSpeed;
            if (move.LengthSq > 0.0001f)
                _offset += move.Normalized * speed * Time.Stepf;

            if (Keys.Held(Key.E)) _offset += Vec3.Up * RiseSpeed * Time.Stepf;
            if (Keys.Held(Key.Q)) _offset -= Vec3.Up * RiseSpeed * Time.Stepf;
        }
    }

    internal static class Keys
    {
        public static bool Held(Key k) => SkInput.Key(k).IsActive();
        public static bool Pressed(Key k) => SkInput.Key(k).IsJustActive();
    }
}
