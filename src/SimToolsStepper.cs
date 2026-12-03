using System;
using StereoKit;
using StereoKit.Framework;

namespace FulcrumSimTools
{
    internal sealed record Binding(string Caps, string Label, Key[] Keys, string? ActionId = null);

    /// <summary>
    /// Desk controls for the flatscreen simulator. Keys avoid the app's own reader,
    /// StereoKitCalipersKeySource.cs:10-24 (digits, Period/Decimal, Minus/Subtract, Space, Return, Backspace).
    /// </summary>
    internal sealed class SimToolsStepper : IStepper
    {
        public static readonly Binding[] Camera =
        {
            new("W A S D / arrows", "Move camera", Array.Empty<Key>()),
            new("E / Q", "Rise / descend", Array.Empty<Key>()),
            new("Shift + move", "Sprint", Array.Empty<Key>()),
            new("R-drag / L-drag", "Look", Array.Empty<Key>()),
            new("Wheel", "Zoom", Array.Empty<Key>()),
            new("Hold Shift", "Fake hand on the mouse", Array.Empty<Key>()),
            new("Shift + wheel", "Hand depth", Array.Empty<Key>()),
            new("Shift + L-press", "Pinch (hold to grab)", Array.Empty<Key>()),
            new("M-click / Home", "Reset view, zoom and hand", new[] { Key.MouseCenter, Key.Home }),
            new("Drag HEIGHT (menu)", "Slide the image up / down", Array.Empty<Key>()),
        };

        public static readonly Binding[] Actions =
        {
            new("L-click / X", "Select gazed tile", new[] { Key.X }, "SelectResource"),
            new("N / PgDn", "Next step", new[] { Key.N, Key.PageDown }, "NextStep"),
            new("B / PgUp", "Previous step", new[] { Key.B, Key.PageUp }, "PrevStep"),
            new("C", "Mark step complete", new[] { Key.C }, "MarkStepComplete"),
            new("V", "Cycle resource", new[] { Key.V }, "CycleResource"),
            new("T", "Show / hide HUD", new[] { Key.T }, "ToggleHud"),
            new("P", "Play / pause video", new[] { Key.P }, "PlayPauseVideo"),
        };

        public static readonly Binding[] Chrome =
        {
            new("M", "Mouse cursor", new[] { Key.M }),
            new("H", "Hide this menu", new[] { Key.H }),
            new("G", "Gaze dot", new[] { Key.G }),
            new("L / mic button", "Microphone on / off", new[] { Key.L }),
            new("K / VOICE button", "Voice command buttons", new[] { Key.K }),
            new("Z / PILOT button", "Pilot mode on / off", new[] { Key.Z }),
        };

        /// <summary>The in-process Workbench (FakeWorkbench.cs) and the headset; U and I are the
        /// puck page's own Mute and End Call routes.</summary>
        public static readonly Binding[] Workbench =
        {
            new("J", "Headset on / off", new[] { Key.J }),
            new("O", "Link: up > no ack > offline", new[] { Key.O }),
            new("R", "Workbench starts / ends call", new[] { Key.R }),
            new("Y", "Supervisor mute", new[] { Key.Y }),
            new("U", "Operator mic mute (/api/call/mute)", new[] { Key.U }),
            new("I", "Operator ends call (/api/call/end)", new[] { Key.I }),
            new("F", "Workbench drops link once", new[] { Key.F }),
        };

        private readonly Flycam _flycam = new();
        private readonly GazeDot _gazeDot = new();
        private readonly FakeHand _hand = new();
        private readonly ImageShiftView _shift = new();
        private HelpOverlay? _overlay;
        private int _windowTries;
        private bool _steppedOnce;
        private bool _wasMoving;

        public bool Enabled => true;

        public bool Initialize()
        {
            if (SK.ActiveDisplayMode != DisplayMode.Flatscreen)
            {
                SimToolsBootstrap.Log($"not attaching: display mode is {SK.ActiveDisplayMode}, not the flatscreen simulator");
                return false;
            }

            _overlay = new HelpOverlay(() => _flycam.Fov, () => _flycam.Describe() + "  " + _hand.Describe(),
                                       () => ImageShift.Value, h => ImageShift.Value = h, ImageShift.Min, ImageShift.Max);
            SimVoice.FollowLog();
            SimToolsBootstrap.Log("attached (FLEET_SIM=1): flycam, mouse toggle (M), shortcut menu (H), action keys -> "
                                  + OperatorApi.BaseUrl + "/api/action, thread " + Environment.CurrentManagedThreadId);
            return true;
        }

        public void Step()
        {
            if (!_steppedOnce)
            {
                _steppedOnce = true;
                SimToolsBootstrap.Log($"first step on thread {Environment.CurrentManagedThreadId}, SK.IsInitialized={SK.IsInitialized}");
            }

            if (_windowTries < 120)
            {
                string? placed = MainWindow.PlaceOnPrimary();
                if (placed != null) { SimToolsBootstrap.Log(placed); _windowTries = int.MaxValue; }
                else if (++_windowTries == 120) SimToolsBootstrap.Log("window: main window not found");
            }

            if (Keys.Pressed(Key.M)) MouseCursor.Toggle();
            MouseCursor.Apply();

            if (Keys.Pressed(Key.Home) || Keys.Pressed(Key.MouseCenter))
            {
                // Everything back to the start: position, look, zoom and the hand's depth.
                _flycam.ResetView();
                _hand.ResetDepth();
                SimToolsBootstrap.Log("reset: camera " + _flycam.Describe() + ", hand depth " + FakeHand.StartDepth.ToString("0.00") + " m");
            }
            bool moving = Keys.Held(Key.W) || Keys.Held(Key.A) || Keys.Held(Key.S) || Keys.Held(Key.D) || Keys.Held(Key.E) || Keys.Held(Key.Q)
                       || Keys.Held(Key.Up) || Keys.Held(Key.Down) || Keys.Held(Key.Left) || Keys.Held(Key.Right)
                       || Keys.Held(Key.MouseRight);
            // The wheel scrolls the menu while the mouse is over it, moves the hand while Shift is held, and zooms elsewhere.
            // While Shift is held the left button pinches instead of looking or selecting.
            bool overMenu = _overlay != null && StereoKit.Input.Mouse.available && _overlay.Covers(StereoKit.Input.Mouse.pos);
            bool handHeld = Keys.Held(Key.Shift);
            ImageShift.Latch();
            _shift.Capture();
            // A press on the HEIGHT slider drags it, not the look.
            bool onSlider = _overlay != null && StereoKit.Input.Mouse.available && _overlay.GrabsLeftButton(StereoKit.Input.Mouse.pos);
            _flycam.Step(wheel: !overMenu && !handHeld, leftButton: !handHeld && !onSlider);
            _shift.Resolve();   // this frame's head, for everything placed below
            _hand.Step(handHeld, wheel: !overMenu, _flycam.Fov);
            MouseCursor.SetHand(_hand.Active && FakeHand.PokeStyle);
            if (_wasMoving && !moving) SimToolsBootstrap.Log("camera " + _flycam.Describe());
            _wasMoving = moving;

            if (_flycam.Clicked)
            {
                // A click on one of the panel's buttons is the button's, not a select.
                bool taken = _overlay != null && StereoKit.Input.Mouse.available && _overlay.TryClick(StereoKit.Input.Mouse.pos);
                if (!taken) OperatorApi.Send("SelectResource");
            }
            if (Keys.Pressed(Key.L)) SimVoice.Toggle();
            if (Keys.Pressed(Key.Z)) SimPilot.Toggle();
            if (Keys.Pressed(Key.K)) _overlay?.ToggleVoicePage();
#if !SIM_NO_WORKBENCH
            if (FakeWorkbench.Instance is { } workbench)
            {
                if (Keys.Pressed(Key.J)) SimHeadset.Instance?.Toggle();
                if (Keys.Pressed(Key.O)) workbench.CycleLink();
                if (Keys.Pressed(Key.R)) workbench.ToggleCall();
                if (Keys.Pressed(Key.Y)) workbench.ToggleSupervisorMute();
                if (Keys.Pressed(Key.F)) workbench.DropOnce();
            }
#endif
            if (Keys.Pressed(Key.U)) OperatorApi.Post("/api/call/mute");
            if (Keys.Pressed(Key.I)) OperatorApi.Post("/api/call/end");
            foreach (Binding b in Actions)
                if (b.ActionId != null && Array.Exists(b.Keys, Keys.Pressed))
                    OperatorApi.Send(b.ActionId);

            _gazeDot.Step();
            _overlay?.Step();
            _shift.Draw(_flycam.Fov);
        }

        public void Shutdown()
        {
            _flycam.Release();
            _hand.Release();
            MouseCursor.Restore();
        }
    }
}
