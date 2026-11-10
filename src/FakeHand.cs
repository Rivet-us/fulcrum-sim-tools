// Shift-held simulated hand, after MRTK3's input simulation: the hand follows the mouse, the wheel
// moves it toward / away from the camera, and a left press pinches, or pokes forward when the app
// asks for that (AppContext "Fulcrum.Simulator.HandPress" = "poke"). An app that sets that key at all
// gets this as its only hand: with Shift up it is parked out of reach, so StereoKit's own mouse hand
// (which the plain wheel would push in and out) never stands in for it.
using System;
using StereoKit;
using SkInput = StereoKit.Input;

namespace FulcrumSimTools
{
    internal sealed class FakeHand
    {
        public const Handed Side = Handed.Right;
        public const float StartDepth = 0.45f;
        public const float MinDepth = 0.15f;
        public const float MaxDepth = 1.5f;
        public const float DepthPerNotch = 0.03f;
        private const float PinchPerSecond = 12f;

        /// <summary>AppContext key an app sets to "poke" to have a press push the index tip forward
        /// instead of pinching.</summary>
        public const string PressStyleKey = "Fulcrum.Simulator.HandPress";

        /// <summary>How far a poke press pushes the index tip along the mouse ray.</summary>
        public const float PokeMeters = 0.05f;


        // Palm space: +Y along the fingers, +Z out of the back of the hand (toward the viewer), -X toward
        // the thumb. That is a right hand held up with its palm facing away, as MRTK shows it.
        private static readonly Vec3[] Roots =
        {
            new(-0.022f, -0.042f, -0.008f), // thumb CMC, repeated for root and knuckle major
            new(-0.010f, -0.040f, 0f),
            new( 0.000f, -0.040f, 0f),
            new( 0.010f, -0.040f, 0f),
            new( 0.018f, -0.038f, 0f),
        };
        private static readonly Vec3[] Knuckles =
        {
            new(-0.042f, -0.010f, -0.018f), // thumb MCP
            new(-0.024f,  0.040f, 0f),
            new(-0.004f,  0.042f, 0f),
            new( 0.014f,  0.039f, 0f),
            new( 0.030f,  0.032f, 0f),
        };
        // Bones out from the knuckle: three per finger, two for the thumb.
        private static readonly float[][] Bones =
        {
            new[] { 0.032f, 0.026f },
            new[] { 0.039f, 0.024f, 0.020f },
            new[] { 0.044f, 0.028f, 0.022f },
            new[] { 0.041f, 0.027f, 0.021f },
            new[] { 0.032f, 0.020f, 0.018f },
        };
        private static readonly float[] Radii = { 0.011f, 0.010f, 0.009f, 0.008f, 0.007f };
        private static readonly Vec3 ThumbDir = new Vec3(-0.35f, 1f, -0.6f).Normalized;

        private readonly HandJoint[] _joints = new HandJoint[25];
        private float _depth = StartDepth;
        private float _pinch;
        private float _push;

        public bool Active { get; private set; }

        public string Describe() => Active ? $"hand {_depth:0.00} m{(_pinch > 0.5f ? " pinched" : "")}{(_push > 0.5f ? " poked" : "")}{(PokeStyle ? " (poke)" : "")}" : "hand off";

        private static bool PokeStyle => AppContext.GetData(PressStyleKey) as string == "poke";

        /// <summary>The app asked how the hand should press, so it reads hands: give it only this one.</summary>
        private static bool OwnsHand => AppContext.GetData(PressStyleKey) is string;

        private static readonly Vec3 ParkedAt = new(0f, -1000f, 0f);
        private bool _parked;

        /// <summary>Drives the hand while <paramref name="held"/>; clears the override on release.</summary>
        /// <param name="wheel">False while the wheel belongs to something else (the menu's list).</param>
        public void Step(bool held, bool wheel, float fovDegrees)
        {
            if (!held || !SkInput.Mouse.available)
            {
                if (OwnsHand) Park(held ? "mouse left the window" : "Shift up");
                else if (Active) Release(held ? "mouse left the window" : "Shift up");
                return;
            }
            _parked = false;
            if (!Active)
            {
                Active = true;
                SimToolsBootstrap.Log($"hand: on, {_depth:0.00} m");
            }

            if (wheel && SkInput.Mouse.scrollChange != 0f)
                _depth = Math.Clamp(_depth + SkInput.Mouse.scrollChange / 120f * DepthPerNotch, MinDepth, MaxDepth);

            bool poke = PokeStyle;
            float target = SkInput.Key(Key.MouseLeft).IsActive() ? 1f : 0f;
            if (SkInput.Key(Key.MouseLeft).IsJustActive() || SkInput.Key(Key.MouseLeft).IsJustInactive())
            {
                Hand h = SkInput.Hand(Side);
                SimToolsBootstrap.Log($"hand: {(target > 0f ? (poke ? "poke" : "pinch") : "release")} (pinch was {h.IsPinched}, tracked {h.IsTracked})");
            }
            float stepMax = PinchPerSecond * Time.Stepf;
            _pinch += Math.Clamp((poke ? 0f : target) - _pinch, -stepMax, stepMax);
            _push  += Math.Clamp((poke ? target : 0f) - _push, -stepMax, stepMax);

            BuildPalmSpace(_pinch);

            // Square to the view. A pinching hand keeps the point between thumb and index tips on the
            // mouse ray; a poking hand keeps the index tip there, pushed along the ray on a press.
            Quat facing = ImageShiftView.Head.orientation;
            Ray ray = ImageShiftView.MouseRay(fovDegrees);
            Vec3 cursor = ray.position + ray.direction.Normalized * (_depth + PokeMeters * _push);
            Vec3 anchor = poke ? _joints[9].position : (_joints[4].position + _joints[9].position) * 0.5f;
            Vec3 origin = cursor - facing * anchor;

            for (int i = 0; i < _joints.Length; i++)
            {
                _joints[i].position = origin + facing * _joints[i].position;
                _joints[i].orientation = _joints[i].orientation * facing;
            }
            SkInput.HandOverride(Side, _joints);
        }

        /// <summary>Holds the hand far out of reach, open, so nothing reads StereoKit's mouse hand instead.</summary>
        private void Park(string why)
        {
            if (_parked) return;
            _parked = true;
            Active = false;
            _pinch = _push = 0f;
            BuildPalmSpace(0f);
            for (int i = 0; i < _joints.Length; i++) _joints[i].position += ParkedAt;
            SkInput.HandOverride(Side, _joints);
            SimToolsBootstrap.Log($"hand: parked ({why})");
        }

        /// <summary>Back to the starting depth.</summary>
        public void ResetDepth() => _depth = StartDepth;

        public void Release(string why = "shutdown")
        {
            if (!Active && !_parked) return;
            SkInput.HandClearOverride(Side);
            Active = false;
            _parked = false;
            SimToolsBootstrap.Log($"hand: off ({why})");
        }

        /// <summary>Lays the joints out in palm space: an open hand at 0, thumb tip on index tip at 1.</summary>
        private void BuildPalmSpace(float pinch)
        {
            // The index curls in to meet the thumb; the other fingers follow loosely.
            Chain(1, Vec3.UnitY, 22f + 26f * pinch);
            for (int f = 2; f < 5; f++) Chain(f, Vec3.UnitY, 14f + 20f * pinch);
            Chain(0, ThumbDir, 8f);

            if (pinch > 0f)
            {
                Vec3 tip = Vec3.Lerp(_joints[4].position, _joints[9].position + new Vec3(-0.003f, 0f, -0.002f), pinch);
                Vec3 bend = (Knuckles[0] + tip) * 0.5f + new Vec3(-0.012f, 0f, -0.006f);
                _joints[3].position = Vec3.Lerp(_joints[3].position, bend, pinch);
                _joints[4].position = tip;
            }

            for (int i = 0; i < 25; i++)
            {
                // Each joint looks down its bone toward the next distinct joint; tips keep the last bone's heading.
                int next = i % 5 == 4 ? i : (i == 0 ? 2 : i + 1);
                int from = i % 5 == 4 ? i - 1 : i;
                _joints[i].orientation = Quat.LookAt(_joints[from].position, _joints[next].position, Vec3.UnitZ);
                _joints[i].radius = Radii[i % 5];
            }
        }

        private void Chain(int f, Vec3 dir, float curlDegrees)
        {
            int start = f * 5;
            _joints[start].position = Roots[f];
            int k;
            if (f == 0) { _joints[1].position = Roots[0]; _joints[2].position = Knuckles[0]; k = 3; }
            else { _joints[start + 1].position = Knuckles[f]; k = start + 2; }

            Quat bend = Quat.FromAngles(-curlDegrees, 0f, 0f);
            Vec3 p = Knuckles[f];
            Vec3 d = dir;
            foreach (float len in Bones[f])
            {
                d = bend * d;
                p += d * len;
                _joints[k++].position = p;
            }
        }
    }
}
