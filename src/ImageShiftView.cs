// The HEIGHT slider as a true image shift: the scene renders into a texture through the window's
// own perspective with its centre slid up or down (an off-axis projection), and that texture covers
// the window. Perspective is unchanged; only the image moves. Off at zero, where nothing extra renders.
using System;
using StereoKit;
using SkInput = StereoKit.Input;

namespace FulcrumSimTools
{
    internal sealed class ImageShiftView
    {
        /// <summary>The covering quad's layer, left out of the shifted render.</summary>
        public const RenderLayer Layer = RenderLayer.Layer9;
        private const float QuadDistance = 0.5f;

        private Tex? _target;
        private Material? _material;
        private int _width, _height;
        private Matrix _headLocal = Matrix.Identity;
        private float _scale = 1f;
        private RenderLayer? _mainFilter;   // the main view's own filter, while this one is in place

        /// <summary>NDC units the image slides up: twice <see cref="ImageShift.Applied"/>.</summary>
        public static float NdcShift => 2f * ImageShift.Applied;

        /// <summary>Before the flycam writes this frame's root: the head under the root and the
        /// root's scale (an app may scale the root after the flycam, as RivetTips does in Poke).</summary>
        public void Capture()
        {
            Matrix root = Renderer.CameraRoot;
            _scale = root.TransformNormal(Vec3.UnitX).Length;
            if (_scale < 1e-4f) _scale = 1f;
            // The head under the root, read only while the root holds still: as the camera turns,
            // Input.Head can lag the root by a frame, and a head read then would shake everything
            // placed from it. Held still, the two agree, and the head under the root barely moves.
            if (!_hasRoot || Near(root, _lastRoot)) _headLocal = SkInput.Head.ToMatrix() * root.Inverse;
            _lastRoot = root;
            _hasRoot = true;
        }

        private Matrix _lastRoot = Matrix.Identity;
        private bool _hasRoot;

        private static bool Near(Matrix a, Matrix b)
        {
            System.Numerics.Matrix4x4 d = (System.Numerics.Matrix4x4)a - (System.Numerics.Matrix4x4)b;
            return MathF.Abs(d.M11) + MathF.Abs(d.M12) + MathF.Abs(d.M13) + MathF.Abs(d.M21) + MathF.Abs(d.M22)
                 + MathF.Abs(d.M23) + MathF.Abs(d.M31) + MathF.Abs(d.M32) + MathF.Abs(d.M33)
                 + MathF.Abs(d.M41) + MathF.Abs(d.M42) + MathF.Abs(d.M43) < 1e-5f;
        }

        /// <summary>This frame's head as the window will draw it, set by <see cref="Resolve"/> once the
        /// flycam has moved the root. StereoKit's Input.Head can still hold the last frame's here,
        /// and anything placed from that trails a turning camera by a frame.</summary>
        public static Pose Head { get; private set; } = Pose.Identity;

        /// <summary>After the flycam: this frame's head (<see cref="Head"/>).</summary>
        public void Resolve()
        {
            Matrix m = _headLocal * Matrix.S(_scale) * Renderer.CameraRoot;
            Vec3 fwd = m.TransformNormal(Vec3.Forward).Normalized;
            Vec3 up = m.TransformNormal(Vec3.Up).Normalized;
            Vec3 at = m.Transform(Vec3.Zero);
            Head = new Pose(at, Quat.LookAt(at, at + fwd, up));
        }

        /// <summary>After the flycam: render shifted and cover the window, or nothing at zero.</summary>
        public void Draw(float fovDegrees)
        {
            float s = NdcShift;
            int w = SK.System.displayWidth, h = SK.System.displayHeight;
            if (MathF.Abs(s) < 1e-4f || w <= 0 || h <= 0)
            {
                if (_mainFilter is RenderLayer own) { Renderer.LayerFilter = own; _mainFilter = null; }
                return;
            }
            Ensure(w, h);
            // The window shows only the covering quad; the scene goes through the shifted render.
            _mainFilter ??= Renderer.LayerFilter;
            Renderer.LayerFilter = Layer;

            // This frame's camera as the window will see it: the head under the flycam's root, with
            // the root's last scale on top (an app's scale lands after this stepper).
            Matrix camera = _headLocal * Matrix.S(_scale) * Renderer.CameraRoot;
            Renderer.GetClip(out float near, out float far);
            var slide = System.Numerics.Matrix4x4.Identity;
            slide.M42 = s;   // clip.y += s * clip.w: NDC y slides by s
            Matrix projection = Matrix.Perspective(fovDegrees, (float)w / h, near, far) * (Matrix)slide;
            Renderer.RenderTo(_target!, camera, projection, _mainFilter.Value & ~Layer, 0, RenderClear.All, new Rect(0, 0, 1, 1));

            // Cover the window: a quad filling the view, turned to face the eye (Mesh.Quad faces +Z).
            Pose head = Head;
            float halfY = QuadDistance * MathF.Tan(fovDegrees * MathF.PI / 360f);
            float halfX = halfY * w / h;
            Matrix at = Matrix.S(new Vec3(2f * halfX, 2f * halfY, 1f))
                      * Matrix.TR(head.position + head.Forward * QuadDistance, head.orientation * Quat.FromAngles(0f, 180f, 0f));
            Mesh.Quad.Draw(_material!, at, Color.White, Layer);
        }

        /// <summary>The mouse's ray through the shifted image: the world point drawn under the cursor.</summary>
        public static Ray MouseRay(float fovDegrees)
        {
            float s = NdcShift;
            if (!SkInput.Mouse.available) return SkInput.Mouse.Ray;   // from this frame's head, shifted or not
            int w = SK.System.displayWidth, h = SK.System.displayHeight;
            if (w <= 0 || h <= 0) return SkInput.Mouse.Ray;
            float tanY = MathF.Tan(fovDegrees * MathF.PI / 360f);
            float tanX = tanY * w / h;
            Vec2 m = SkInput.Mouse.pos;
            float nx = m.x / w * 2f - 1f;
            float ny = 1f - m.y / h * 2f - s;
            Pose head = Head;
            Vec3 dir = head.orientation * new Vec3(nx * tanX, ny * tanY, -1f);
            return new Ray(head.position, dir.Normalized);
        }

        private void Ensure(int w, int h)
        {
            if (_target != null && w == _width && h == _height) return;
            _width = w;
            _height = h;
            _target = new Tex(TexType.Rendertarget, TexFormat.Rgba32);
            _target.SetSize(w, h);
            _target.AddZBuffer(TexFormat.Depth32);
            if (_material == null)
            {
                _material = Default.MaterialUnlit.Copy();
                _material.DepthTest = DepthTest.Always;
                _material.DepthWrite = false;
                _material.FaceCull = Cull.None;
                _material.QueueOffset = 1000;
            }
            _material[MatParamName.DiffuseTex] = _target;
        }
    }
}
