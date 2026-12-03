// Shortcut menu, after origin/Filter_Replacement_Demo_Gaze_Dwell:src/OperatorSK/Fleet/Simulator/FleetSimulatorOverlayView.cs
// (docked left edge, vertically centred, dark panel, gold title), drawn with plain StereoKit text.
// Two pages: the key list, and VOICE, the command catalogue as a scrolling list of buttons, under
// group and category headings, that send each phrase as if heard. Both end with the mic row.
// Buttons are clicked with the mouse (the flycam's click, no drag); the wheel scrolls the list.
using System;
using System.Collections.Generic;
using System.Text;
using StereoKit;

namespace FulcrumSimTools
{
    internal sealed class HelpOverlay
    {
        private const float Distance = 0.5f;
        private const float Gutter = 0.04f;
        private static readonly float MenuScale =
            float.TryParse(Environment.GetEnvironmentVariable("SIM_TOOLS_MENU_SCALE"),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float s) && s > 0f ? s : 2f;

        private static readonly Color Panel = new(0.015f, 0.015f, 0.02f, 0.85f);
        private static readonly Color Gold  = new(0.95f, 0.72f, 0.17f, 1f);
        private static readonly Color Ink   = new(0.93f, 0.93f, 0.93f, 1f);
        private static readonly Color Dim   = new(0.62f, 0.60f, 0.56f, 1f);
        private static readonly Color Live  = new(0.35f, 0.85f, 0.45f, 1f);
        private static readonly Color Off   = new(0.30f, 0.30f, 0.32f, 1f);
        private static readonly Color Key   = new(0.16f, 0.16f, 0.18f, 1f);
        private static readonly Color Hover = new(0.32f, 0.28f, 0.16f, 1f);
        private static readonly Color Clip  = new(0.95f, 0.3f, 0.25f, 1f);
        // A command that can't run now: recessed, struck through, with a hollow dot.
        private static readonly Color Sunk  = new(0.05f, 0.05f, 0.06f, 1f);
        private static readonly Color SunkHover = new(0.12f, 0.10f, 0.08f, 1f);
        private static readonly Color Muted = new(0.70f, 0.36f, 0.30f, 1f);
        private static readonly Color Faint = new(0.45f, 0.44f, 0.42f, 1f);

        private readonly Func<float> _fov;
        private readonly MenuScreen _screen;
        private RenderLayer _layer = RenderLayer.Layer0;
        private readonly Func<float> _height;
        private readonly Action<float> _setHeight;
        private readonly float _minHeight, _maxHeight;
        private (float L, float T, float R, float B) _sliderRect = (-1f, -1f, -1f, -1f);
        private bool _dragging;
        private readonly Func<string> _camera;
        private readonly Material _panelMat;
        private readonly Material _markMat;
        private readonly Material _dotMat;
        private readonly Material _fontMat;
        private readonly Material _overMat;
        private readonly float[] _levels = new float[SimVoice.LevelHistory];
        private readonly List<(float L, float T, float R, float B, Action Click)> _hits = new();
        private TextStyle _style;
        private float _styleHeight;
        private List<Row>? _rows;
        private int _scroll;
        private int _visible = 1;
        private float _wheel;
        private (float L, float T, float R, float B) _panelRect = (-1f, -1f, -1f, -1f);

        // This frame's geometry, for the button helper.
        private Matrix _frame;
        private float _halfX, _halfY, _charH;
        private Vec2 _mouse = new(-1f, -1f);

        public bool Visible { get; private set; } = true;

        /// <summary>The VOICE page is showing instead of the key list.</summary>
        public bool VoicePage { get; private set; } =
            string.Equals(Environment.GetEnvironmentVariable("SIM_TOOLS_PAGE"), "voice", StringComparison.OrdinalIgnoreCase);

        public HelpOverlay(Func<float> fov, Func<string> camera,
                           Func<float> height, Action<float> setHeight, float minHeight, float maxHeight)
        {
            _fov = fov;
            _screen = new MenuScreen();
            _height = height;
            _setHeight = setHeight;
            _minHeight = minHeight;
            _maxHeight = maxHeight;
            _camera = camera;
            _panelMat = Default.MaterialUnlit.Copy();
            _panelMat.Transparency = Transparency.Blend;
            _panelMat.DepthTest = DepthTest.Always;
            _panelMat.DepthWrite = false;
            _panelMat.FaceCull = Cull.None;
            _panelMat.QueueOffset = 100;
            _markMat = _panelMat.Copy();
            _markMat.QueueOffset = 101;
            _dotMat = _panelMat.Copy();
            _dotMat.QueueOffset = 102;
            _fontMat = Default.MaterialFont.Copy();
            _fontMat.DepthTest = DepthTest.Always;
            _fontMat.DepthWrite = false;
            _fontMat.QueueOffset = 103;
            _overMat = _panelMat.Copy();
            _overMat.QueueOffset = 104;
        }

        /// <summary>The panel, as last drawn, is under <paramref name="mouse"/> (window pixels).</summary>
        public bool Covers(Vec2 mouse) => Visible && Inside(_panelRect, mouse);

        /// <summary>The left button belongs to the HEIGHT slider: it is being dragged, or the mouse is on it.</summary>
        public bool GrabsLeftButton(Vec2 mouse) => Visible && (_dragging || Inside(_sliderRect, mouse));

        private static bool Inside((float L, float T, float R, float B) r, Vec2 p) =>
            p.x >= r.L && p.x <= r.R && p.y >= r.T && p.y <= r.B;

        /// <summary>Switch between the key list and the VOICE page. Shows the mouse cursor on the
        /// way in, since the page is clicked.</summary>
        public void ToggleVoicePage()
        {
            VoicePage = !VoicePage;
            if (VoicePage && !MouseCursor.Visible) MouseCursor.Toggle();
        }

        /// <summary>A click at <paramref name="mouse"/> (window pixels): runs the button under it,
        /// as last drawn, and answers whether there was one.</summary>
        public bool TryClick(Vec2 mouse)
        {
            if (!Visible) return false;
            foreach (var hit in _hits)
            {
                if (mouse.x < hit.L || mouse.x > hit.R || mouse.y < hit.T || mouse.y > hit.B) continue;
                hit.Click();
                return true;
            }
            return false;
        }

        public void Step()
        {
            if (Keys.Pressed(StereoKit.Key.H)) Visible = !Visible;
            _hits.Clear();
            _sliderRect = (-1f, -1f, -1f, -1f);
            if (!Visible) { _panelRect = (-1f, -1f, -1f, -1f); _dragging = false; return; }

            _halfY = Distance * MathF.Tan(_fov() * MathF.PI / 360f);
            float aspect = SK.System.displayHeight > 0 ? (float)SK.System.displayWidth / SK.System.displayHeight : 1.5f;
            _halfX = _halfY * aspect;
            _mouse = Input.Mouse.available ? Input.Mouse.pos : new Vec2(-1f, -1f);

            int px = SK.System.displayHeight > 0 ? SK.System.displayHeight : 720;
            _charH = 2f * _halfY * 6.5f * MenuScale / px;
            float charH = _charH;
            if (MathF.Abs(charH - _styleHeight) > 0.00001f)
            {
                _style = Text.MakeStyle(Font.Default, charH, _fontMat, Color.White);
                _style.RenderLayer = _screen.On ? MenuScreen.Layer : RenderLayer.Layer0;
                _styleHeight = charH;
            }

            // CAMERA, then the HEIGHT slider, then the rest: high enough to stay in a short window.
            var camCaps = new StringBuilder();
            var camLabels = new StringBuilder();
            Section(camCaps, camLabels, "CAMERA", SimToolsStepper.Camera);
            var caps = new StringBuilder();
            var labels = new StringBuilder();
            Section(caps, labels, "OPERATOR (POST /api/action)", SimToolsStepper.Actions);
#if !SIM_NO_WORKBENCH
            if (FakeWorkbench.Instance != null) Section(caps, labels, "REMOTE ASSIST (fake Workbench)", SimToolsStepper.Workbench);
#endif
            Section(caps, labels, "SIM", SimToolsStepper.Chrome);
            caps.Append("Cursor");
            labels.Append(MouseCursor.Visible ? "shown" : "hidden");

            string title = VoicePage ? "VOICE COMMANDS" : "SIMULATOR  keyboard + mouse";
            string last = "Camera: " + _camera() + "\nLast: " + (OperatorApi.LastResult.Length == 0 ? "-" : Clipped(OperatorApi.LastResult, 48))
#if !SIM_NO_WORKBENCH
                          + (FakeWorkbench.Instance is { } wb ? "\nWorkbench: " + wb.Describe() : "")
#endif
                          ;

            Vec2 camCapsSize = Text.SizeLayout(camCaps.ToString(), _style);
            Vec2 camLabelSize = Text.SizeLayout(camLabels.ToString(), _style);
            Vec2 capsSize = Text.SizeLayout(caps.ToString(), _style);
            Vec2 labelSize = Text.SizeLayout(labels.ToString(), _style);
            float capsW = MathF.Max(camCapsSize.x, capsSize.x);
            float camH = MathF.Max(camCapsSize.y, camLabelSize.y);
            Vec2 lastSize = Text.SizeLayout(last, _style);

            float pad = charH * 1.2f;
            float gap = charH * 1.5f;
            float lineGap = charH * 0.8f;
            float titleRow = charH * 1.6f;
            float micRow = charH * 1.8f;
            float waveH = charH * 3f;
            float micBlock = micRow + lineGap * 0.6f + waveH + lineGap * 0.6f + charH * 1.2f;
            // One width for both pages, so switching does not move the panel's edge.
            float bodyW = MathF.Max(MathF.Max(capsW + gap + MathF.Max(labelSize.x, camLabelSize.x), lastSize.x), VoiceWidth());
            float frameH = titleRow + lineGap + lineGap * 1.5f + micBlock;
            if (VoicePage) Scroll();
            float content = VoicePage ? VoiceHeight(bodyW, lineGap, 2f * _halfY * 0.94f - pad * 2f - frameH)
                                      : camH + SliderRowH + PilotRowH * 2f + lineGap * 1.5f + MathF.Max(capsSize.y, labelSize.y) + lineGap + lastSize.y;
            float bodyH = frameH + content;
            float w = bodyW + pad * 2f;
            float h = bodyH + pad * 2f;

            if (_screen.On)
            {
                // Pinned to the window (MenuScreen): drawn before a camera that never moves.
                Pose eye = MenuScreen.Eye;
                _layer = MenuScreen.Layer;
                _frame = Matrix.TR(eye.position + eye.Forward * Distance, eye.orientation * Quat.FromAngles(0f, 180f, 0f));
            }
            else
            {
                // In the world, where the shifted image (ImageShiftView) puts it back in place: the
                // shift slides everything up by NdcShift half-heights, so the panel starts that much lower.
                Pose head = ImageShiftView.Head;
                _layer = RenderLayer.Layer0;
                _frame = Matrix.TR(head.position + head.Forward * Distance - head.Up * (ImageShiftView.NdcShift * _halfY),
                                   head.orientation * Quat.FromAngles(0f, 180f, 0f));
            }

            // +X is the viewer's LEFT in this frame.
            float cx = _halfX - Gutter * _halfY / Distance - w * 0.5f;
            float cy = 0f;
            Mesh.Quad.Draw(_panelMat, Matrix.TS(new Vec3(cx, cy, 0f), new Vec3(w, h, 1f)) * _frame, Panel, _layer);
            _panelRect = ToWindow(cx + w * 0.5f, cy + h * 0.5f, cx - w * 0.5f, cy - h * 0.5f);

            float left = cx + w * 0.5f - pad;
            float y = cy + h * 0.5f - pad;

            // Title, with the page switch at the right end of its row.
            Put(title, left, y - (titleRow - charH) * 0.5f, Gold);
            string page = VoicePage ? "KEYS" : "VOICE";
            float pageW = Text.SizeLayout("VOICE", _style).x + charH * 1.6f;
            Button(page, left - bodyW + pageW, y, pageW, titleRow, false, ToggleVoicePage);
            y -= titleRow + lineGap;

            if (VoicePage)
            {
                y = DrawVoice(left, y, bodyW, lineGap);
            }
            else
            {
                Put(camCaps.ToString(), left, y, Gold);
                Put(camLabels.ToString(), left - capsW - gap, y, Ink);
                y -= camH - _charH * 0.5f;
                y = DrawHeightRow(left, y, bodyW);
                y = DrawPilotRow(left, y, bodyW);
                y = DrawDemoRow(left, y, bodyW) - lineGap * 1.5f - _charH * 0.5f;
                Put(caps.ToString(), left, y, Gold);
                Put(labels.ToString(), left - capsW - gap, y, Ink);
                y -= MathF.Max(capsSize.y, labelSize.y) + lineGap;
                Put(last, left, y, Dim);
                y -= lastSize.y;
            }
            y -= lineGap * 1.5f;
            DrawMic(left, y, bodyW, micRow, waveH, lineGap);
            _screen.Draw(_fov());
        }

        // ------------------------------------------------------------------ the PILOT MODE button

        private float PilotRowH => _charH * 2.2f;

        /// <summary>A full-width button: the console's Pilot Mode, gold while it is on. Returns the y under it.</summary>
        private float DrawPilotRow(float left, float y, float bodyW)
        {
            float top = y - _charH * 0.2f;
            bool on = SimPilot.On;
            Button(on ? "PILOT MODE  ON" : "PILOT MODE  OFF", left, top, bodyW, PilotRowH - _charH * 0.4f, on, SimPilot.Toggle);
            return y - PilotRowH;
        }

        // ------------------------------------------------------------------ the demo buttons

        /// <summary>Two half-width buttons: the home menu's TAK Demo and ARLE Demo. Returns the y under them.</summary>
        private float DrawDemoRow(float left, float y, float bodyW)
        {
            float top = y - _charH * 0.2f;
            float h = PilotRowH - _charH * 0.4f;
            float half = (bodyW - _charH * 0.6f) * 0.5f;
            Button("TAK DEMO", left, top, half, h, false, () => OperatorApi.Post("/api/session/tak", name: "TAK Demo"));
            Button("ARLE DEMO", left - half - _charH * 0.6f, top, half, h, false, () => OperatorApi.Post("/api/session/arle", name: "ARLE Demo"));
            return y - PilotRowH;
        }

        // ------------------------------------------------------------------ the HEIGHT slider

        private float SliderRowH => _charH * 1.8f;

        /// <summary>A row across the panel: HEIGHT, a track to drag along, the value. Returns the y
        /// under it.</summary>
        private float DrawHeightRow(float left, float y, float bodyW)
        {
            float rowH = SliderRowH;
            float cy = y - rowH * 0.5f;
            Put("HEIGHT", left, cy + _charH * 0.5f, Gold);
            float labelW = Text.SizeLayout("HEIGHT  ", _style).x;
            float valueW = Text.SizeLayout("+40% ", _style).x;
            float trackLeft = left - labelW;                 // +X is the viewer's left
            float trackRight = left - bodyW + valueW;
            float trackW = trackLeft - trackRight;
            float trackT = _charH * 0.35f;
            Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3((trackLeft + trackRight) * 0.5f, cy, 0.0005f), new Vec3(trackW, trackT, 1f)) * _frame, Key, _layer);
            _sliderRect = ToWindow(trackLeft + _charH * 0.6f, y, trackRight - _charH * 0.6f, y - rowH);
            var track = ToWindow(trackLeft, y, trackRight, y - rowH);

            var press = Input.Key(StereoKit.Key.MouseLeft);
            if (press.IsJustActive() && Inside(_sliderRect, _mouse)) _dragging = true;
            if (!press.IsActive()) _dragging = false;
            if (_dragging)
            {
                float t = Math.Clamp((_mouse.x - track.L) / MathF.Max(1f, track.R - track.L), 0f, 1f);
                _setHeight(_minHeight + t * (_maxHeight - _minHeight));
            }

            float value = Math.Clamp(_height(), _minHeight, _maxHeight);
            float frac = (value - _minHeight) / (_maxHeight - _minHeight);
            float zeroX = trackLeft - trackW * (0f - _minHeight) / (_maxHeight - _minHeight);
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(zeroX, cy, 0.0007f), new Vec3(_charH * 0.08f, trackT * 3f, 1f)) * _frame, Dim, _layer);
            float thumbX = trackLeft - trackW * frac;
            bool hot = _dragging || Inside(_sliderRect, _mouse);
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(thumbX, cy, 0.0009f), new Vec3(_charH * 0.7f, _charH * 1.3f, 1f)) * _frame, hot ? Gold : Ink, _layer);
            Text.Add($"{value * 100f:+0;-0;0}%", Matrix.T(left - bodyW, cy, 0.001f) * _frame, _style, Ink, Pivot.CenterRight, Align.CenterRight);
            return y - rowH;
        }

        // ------------------------------------------------------------------ the VOICE page

        /// <summary>One line of the voice list: a group heading, a category heading, or a command.</summary>
        private sealed record Row(string Heading, bool Category, VoiceCommand? Command);

        /// <summary>List rows the wheel moves per notch.</summary>
        private const int RowsPerNotch = 3;

        private float RowH => _charH * 1.5f;
        private float RowGap => _charH * 0.35f;
        private float Pitch => RowH + RowGap;

        /// <summary>The catalogue as list rows: each group under its heading, and within it each
        /// category under its own, in the catalogue's order.</summary>
        private List<Row> Rows()
        {
            if (_rows != null) return _rows;
            var rows = new List<Row>();
            var groups = new List<string>();
            foreach (VoiceCommand c in SimVoice.Commands)
                if (!groups.Contains(c.Group)) groups.Add(c.Group);
            foreach (string g in groups)
            {
                rows.Add(new Row(g, false, null));
                var categories = new List<string>();
                foreach (VoiceCommand c in SimVoice.Commands)
                    if (c.Group == g && !categories.Contains(c.Category)) categories.Add(c.Category);
                foreach (string category in categories)
                {
                    if (category.Length > 0) rows.Add(new Row(category, true, null));
                    foreach (VoiceCommand c in SimVoice.Commands)
                        if (c.Group == g && c.Category == category) rows.Add(new Row("", false, c));
                }
            }
            return _rows = rows;
        }

        private List<string> Groups()
        {
            var groups = new List<string>();
            foreach (Row r in Rows()) if (r.Command == null && !r.Category) groups.Add(r.Heading);
            return groups;
        }

        /// <summary>The group whose rows are at the top of the list.</summary>
        private string GroupAt(int row)
        {
            List<Row> rows = Rows();
            for (int i = Math.Min(row, rows.Count - 1); i >= 0; i--)
                if (rows[i].Command == null && !rows[i].Category) return rows[i].Heading;
            return "";
        }

        private void JumpTo(string group)
        {
            List<Row> rows = Rows();
            for (int i = 0; i < rows.Count; i++)
                if (rows[i].Command == null && !rows[i].Category && rows[i].Heading == group) { _scroll = i; break; }
            ClampScroll();
        }

        private void ClampScroll() => _scroll = Math.Clamp(_scroll, 0, Math.Max(0, Rows().Count - _visible));

        /// <summary>The wheel over the panel scrolls the list (the flycam leaves it alone there).</summary>
        private void Scroll()
        {
            if (!Input.Mouse.available || Input.Mouse.scrollChange == 0f || !Inside(_panelRect, _mouse)) return;
            _wheel -= Input.Mouse.scrollChange / 120f * RowsPerNotch;
            int step = (int)_wheel;
            _wheel -= step;
            _scroll += step;
            ClampScroll();
        }

        /// <summary>Wide enough for the longest phrase and a reason beside it.</summary>
        private float VoiceWidth() =>
            Text.SizeLayout("remove front right camera +confirm", _style).x + _charH * 4f
            + Text.SizeLayout("not_ready: cards still loading", _style).x;

        /// <summary>The page's height within <paramref name="room"/>: as many list rows as fit.</summary>
        private float VoiceHeight(float width, float lineGap, float room)
        {
            List<Row> rows = Rows();
            if (rows.Count == 0) return _charH * 2.5f;
            float fixedH = TabLayout(Groups(), width, null) * Pitch + lineGap * 0.5f + _charH * 1.4f + _charH * 3.2f;
            _visible = Math.Clamp((int)((room - fixedH + RowGap) / Pitch), 4, rows.Count);
            ClampScroll();
            return fixedH + _visible * Pitch;
        }

        /// <summary>Lays the group tabs out in rows within <paramref name="width"/>; with
        /// <paramref name="place"/> it draws each one too. Answers the number of rows.</summary>
        private int TabLayout(List<string> groups, float width, Action<string, float, int, float>? place)
        {
            float gapX = _charH * 0.5f;
            float x = 0f;
            int row = 0;
            foreach (string g in groups)
            {
                float tabW = Text.SizeLayout(g, _style).x + _charH * 1.4f;
                if (x > 0f && x + tabW > width) { x = 0f; row++; }
                place?.Invoke(g, x, row, tabW);
                x += tabW + gapX;
            }
            return row + 1;
        }

        private float DrawVoice(float left, float top, float width, float lineGap)
        {
            List<Row> rows = Rows();
            if (rows.Count == 0)
            {
                Put("No voice catalogue in this worktree\n(assets\\voice\\commands.json).", left, top, Dim);
                return top - _charH * 2.5f;
            }

            // Group tabs jump the list to their heading; the lit one is the group at the top.
            string current = GroupAt(_scroll);
            int tabRows = TabLayout(Groups(), width, (g, x, row, tabW) =>
                Button(g, left - x, top - row * Pitch, tabW, RowH, g == current, () => JumpTo(g)));
            float y = top - tabRows * Pitch - lineGap * 0.5f;

            string session = SimVoice.SessionOpen switch
            {
                true => $"Voice session open: {SimVoice.SessionCommands} of {SimVoice.Commands.Count - 1} commands registered",
                false => "No voice session: commands can't run",
                null => "Voice session: none seen yet",
            };
            Put(session, left, y, SimVoice.SessionOpen == false ? Muted : Dim);
            y -= _charH * 1.4f;

            float barW = _charH * 0.45f, barGap = _charH * 0.5f;
            float rowW = width - barW - barGap;
            for (int i = 0; i < _visible && _scroll + i < rows.Count; i++)
            {
                Row r = rows[_scroll + i];
                float ry = y - i * Pitch;
                float textY = ry - (RowH - _charH) * 0.5f;
                if (r.Command is VoiceCommand c)
                {
                    CommandRow(c, left, ry, rowW);
                }
                else if (r.Category)
                {
                    Put(r.Heading, left - _charH * 0.6f, textY, Dim);
                }
                else
                {
                    Put(r.Heading, left, textY, Gold);
                    Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3(left - rowW * 0.5f, ry - RowH + _charH * 0.05f, 0.0005f),
                                                       new Vec3(rowW, _charH * 0.06f, 1f)) * _frame, Gold * new Color(1f, 1f, 1f, 0.35f), _layer);
                }
            }
            Scrollbar(left - width + barW, y, barW, _visible * Pitch - RowGap, rows.Count);
            y -= _visible * Pitch;

            string outcome = SimVoice.LastOutcome.Length == 0 ? "Result: -" : "Result: " + Clipped(SimVoice.LastOutcome, 60);
            Put(outcome + "\nDot: grey idle, green ran, red failed. Struck out, hollow dot: can't run now.",
                left, y - _charH * 0.2f, Dim);
            return y - _charH * 3.2f;
        }

        /// <summary>
        /// One command's row: its phrase, and at the right end what it last did ("running", "ok", the
        /// app's reason). A command the app answered it can't run, or that this session didn't
        /// register, or any command with no voice session, is recessed and struck through. A click
        /// still sends it, since what blocked it may have cleared.
        /// </summary>
        private void CommandRow(VoiceCommand c, float left, float top, float width)
        {
            CommandStatus s = SimVoice.StatusOf(c.Id);
            bool noSession = SimVoice.SessionOpen == false && s.State != CommandState.Active;
            bool blocked = noSession || s.State is CommandState.Refused or CommandState.Unregistered;
            string note = noSession && s.State is not (CommandState.Refused or CommandState.Unregistered) ? "no voice session"
                        : s.State switch
                        {
                            CommandState.Active => "running",
                            CommandState.Idle => "",
                            _ => s.Detail,
                        };
            Button(c.Phrase + (c.Confirm ? " +confirm" : ""), left, top, width, RowH, false, () => SimVoice.Say(c),
                   status: s, blocked: blocked, note: note);
        }

        /// <summary>The list's position at its right edge; a click above or below the thumb pages.</summary>
        private void Scrollbar(float x, float top, float width, float height, int total)
        {
            if (total <= _visible) return;
            float cx = x - width * 0.5f;
            Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3(cx, top - height * 0.5f, 0.0005f), new Vec3(width, height, 1f)) * _frame, Key, _layer);
            float thumbH = MathF.Max(_charH, height * _visible / total);
            float thumbTop = top - (height - thumbH) * _scroll / (total - _visible);
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(cx, thumbTop - thumbH * 0.5f, 0.0007f), new Vec3(width, thumbH, 1f)) * _frame, Dim, _layer);

            var above = ToWindow(x, top, x - width, thumbTop);
            var below = ToWindow(x, thumbTop - thumbH, x - width, top - height);
            _hits.Add((above.L, above.T, above.R, above.B, () => { _scroll -= _visible - 1; ClampScroll(); }));
            _hits.Add((below.L, below.T, below.R, below.B, () => { _scroll += _visible - 1; ClampScroll(); }));
        }

        // ------------------------------------------------------------------ the mic row

        /// <summary>
        /// The microphone: a MIC ON / MIC OFF button (click it, or L), the input device's name,
        /// the level over the last few seconds as a mirrored trace, and the last phrase heard.
        /// </summary>
        private void DrawMic(float left, float top, float width, float rowH, float waveH, float lineGap)
        {
            float charH = _charH;
            bool on = SimVoice.MicOn;
            string label = !SimVoice.Available ? "MIC  -" : on ? "MIC ON" : "MIC OFF";
            float buttonW = Text.SizeLayout("MIC OFF", _style).x + charH * 1.6f;
            Button(label, left, top, buttonW, rowH, on, SimVoice.Toggle, Live);

            string detail = !SimVoice.Available ? SimVoice.Unavailable
                          : on ? Clipped(SimVoice.Device, 44)
                          : "off - click or press L";
            Put(detail, left - buttonW - charH, top - (rowH - charH) * 0.5f, on ? Ink : Dim);

            // The trace: one bar per level sample, newest at the right (the viewer's right is -X),
            // mirrored about a centre line, square-rooted so speech reads clearly above room noise.
            float waveTop = top - rowH - lineGap * 0.6f;
            float mid = waveTop - waveH * 0.5f;
            SimVoice.CopyLevels(_levels);
            float step = width / _levels.Length;
            Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3(left - width * 0.5f, mid, 0.0005f),
                                               new Vec3(width, charH * 0.08f, 1f)) * _frame, Off, _layer);
            for (int i = 0; i < _levels.Length && on; i++)
            {
                float h = MathF.Max(charH * 0.08f, MathF.Sqrt(Math.Clamp(_levels[i], 0f, 1f)) * waveH);
                float x = left - step * (i + 0.5f);
                Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3(x, mid, 0.0007f), new Vec3(step * 0.7f, h, 1f)) * _frame,
                               _levels[i] > 0.9f ? Clip : Gold, _layer);
            }

            string heard = SimVoice.LastHeard.Length == 0 ? "Heard: -" : "Heard: " + Clipped(SimVoice.LastHeard, 40);
            Put(heard, left, waveTop - waveH - lineGap * 0.6f, Dim);
        }

        // ------------------------------------------------------------------ drawing helpers

        /// <summary>
        /// A button with its top-left corner at (<paramref name="x"/>, <paramref name="top"/>) in the
        /// panel's frame (+X is the viewer's left): lit when <paramref name="on"/>, warmer under the
        /// mouse, and registered so a click on it runs <paramref name="click"/>. With a
        /// <paramref name="status"/> it is a command's row: state dot and phrase at the left,
        /// <paramref name="note"/> at the right, recessed and struck through when
        /// <paramref name="blocked"/>.
        /// </summary>
        private void Button(string label, float x, float top, float width, float height, bool on, Action click,
                            Color? onColor = null, CommandStatus? status = null, bool blocked = false, string note = "")
        {
            var rect = ToWindow(x, top, x - width, top - height);
            bool hover = Inside(rect, _mouse);
            Color fill = on ? onColor ?? Gold : blocked ? hover ? SunkHover : Sunk : hover ? Hover : Key;
            float cx = x - width * 0.5f, cy = top - height * 0.5f;
            _hits.Add((rect.L, rect.T, rect.R, rect.B, click));

            if (status is not CommandStatus s)
            {
                Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3(cx, cy, 0.0005f), new Vec3(width, height, 1f)) * _frame, fill, _layer);
                Text.Add(label, Matrix.T(cx, cy, 0.001f) * _frame, _style, on ? Color.Black : Ink, Pivot.Center, Align.Center);
                return;
            }

            // Pressed (gold) while it runs, then fading back over PressFade; a failure flashes red
            // and fades to the row's resting look, which for a refusal is the recessed one.
            float age = (float)(SimVoice.Now - s.Since);
            float fade = Math.Clamp(1f - age / PressFade, 0f, 1f);
            bool failed = s.State is CommandState.Error or CommandState.Refused or CommandState.Unregistered;
            float pressed = s.State == CommandState.Active ? 1f : s.State == CommandState.Idle ? 0f : fade;
            fill = Mix(fill, failed ? Clip : Gold, pressed);
            Mesh.Quad.Draw(_markMat, Matrix.TS(new Vec3(cx, cy, 0.0005f), new Vec3(width, height, 1f)) * _frame, fill, _layer);
            if (blocked && pressed < 0.5f) Outline(cx, cy, width, height, _charH * 0.06f, Muted * new Color(1f, 1f, 1f, 0.6f));

            // The state dot, at the left end: solid for idle, running, done and failed; hollow for
            // a command that can't run now.
            float d = _charH * 0.5f;
            float dotX = x - _charH * 0.55f;
            if (blocked)
            {
                Outline(dotX, cy, d, d, _charH * 0.1f, Muted);
            }
            else
            {
                Color dot = s.State switch
                {
                    CommandState.Active => Live,
                    CommandState.Done => Mix(Dim, Live, fade),
                    CommandState.Error => Clip,
                    _ => Dim,
                };
                Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(dotX, cy, 0.0007f), new Vec3(d, d, 1f)) * _frame, dot, _layer);
            }

            bool dark = pressed > 0.5f;
            float textX = x - _charH * 1.1f;
            float noteRoom = width - _charH * 1.6f - Text.SizeLayout(label, _style).x - _charH * 1.5f;
            Text.Add(label, Matrix.T(textX, cy, 0.001f) * _frame, _style,
                     dark ? Color.Black : blocked ? Faint : Ink, Pivot.CenterLeft, Align.CenterLeft);
            if (blocked && !dark)
            {
                float lw = Text.SizeLayout(label, _style).x;
                Mesh.Quad.Draw(_overMat, Matrix.TS(new Vec3(textX - lw * 0.5f, cy, 0.0011f), new Vec3(lw, _charH * 0.08f, 1f)) * _frame, Faint, _layer);
            }
            if (note.Length > 0 && noteRoom > _charH * 2f)
            {
                Color noteColor = dark ? Color.Black : failed || blocked ? Muted : s.State == CommandState.Active ? Live : Faint;
                Text.Add(Fit(note, noteRoom), Matrix.T(x - width + _charH * 0.6f, cy, 0.001f) * _frame, _style,
                         noteColor, Pivot.CenterRight, Align.CenterRight);
            }
        }

        /// <summary>A rectangle's outline, centred at (<paramref name="cx"/>, <paramref name="cy"/>).</summary>
        private void Outline(float cx, float cy, float w, float h, float t, Color color)
        {
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(cx, cy + (h - t) * 0.5f, 0.0007f), new Vec3(w, t, 1f)) * _frame, color, _layer);
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(cx, cy - (h - t) * 0.5f, 0.0007f), new Vec3(w, t, 1f)) * _frame, color, _layer);
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(cx + (w - t) * 0.5f, cy, 0.0007f), new Vec3(t, h, 1f)) * _frame, color, _layer);
            Mesh.Quad.Draw(_dotMat, Matrix.TS(new Vec3(cx - (w - t) * 0.5f, cy, 0.0007f), new Vec3(t, h, 1f)) * _frame, color, _layer);
        }

        /// <summary>Seconds a command's button takes to fade back once it has run.</summary>
        private const float PressFade = 1f;

        private static Color Mix(Color a, Color b, float t) =>
            new(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);

        /// <summary>A rect in the panel's frame (+X is the viewer's left), as window pixels.</summary>
        private (float L, float T, float R, float B) ToWindow(float x0, float y0, float x1, float y1)
        {
            float w = SK.System.displayWidth, h = SK.System.displayHeight;
            float halfX = _halfX, halfY = _halfY;
            float Px(float x) => (0.5f - x / (2f * halfX)) * w;
            float Py(float y) => (0.5f - y / (2f * halfY)) * h;
            return (MathF.Min(Px(x0), Px(x1)), MathF.Min(Py(y0), Py(y1)),
                    MathF.Max(Px(x0), Px(x1)), MathF.Max(Py(y0), Py(y1)));
        }

        /// <summary><paramref name="text"/>, cut with "..." until it fits <paramref name="width"/>.</summary>
        private string Fit(string text, float width)
        {
            if (Text.SizeLayout(text, _style).x <= width) return text;
            for (int n = text.Length - 1; n > 3; n--)
            {
                string cut = text.Substring(0, n) + "...";
                if (Text.SizeLayout(cut, _style).x <= width) return cut;
            }
            return text.Substring(0, 3);
        }

        private void Put(string text, float x, float y, Color color)
            => Text.Add(text, Matrix.T(x, y, 0.001f) * _frame, _style, color, Pivot.TopLeft, Align.TopLeft);

        private static void Section(StringBuilder caps, StringBuilder labels, string name, Binding[] rows)
        {
            caps.Append(name).Append('\n');
            labels.Append('\n');
            foreach (Binding b in rows)
            {
                caps.Append("  ").Append(b.Caps).Append('\n');
                labels.Append(b.Label).Append('\n');
            }
            caps.Append('\n');
            labels.Append('\n');
        }

        private static string Clipped(string s, int max) => s.Length > max ? s.Substring(0, max) + "..." : s;
    }
}
