// The menu pinned to the window, as a screen-space canvas would be: HelpOverlay draws it far below
// the world, in front of a camera that never moves; that camera renders it into a texture; and
// shaders/screen_quad.hlsl lays the texture over the window ignoring the scene's camera. Turning
// the view cannot move it. Off (the menu back in the world, before the head) if the shader is missing.
using System;
using System.IO;
using System.Runtime.CompilerServices;
using StereoKit;

namespace FulcrumSimTools
{
    internal sealed class MenuScreen
    {
        /// <summary>The menu's own geometry: only its own render draws it.</summary>
        public const RenderLayer Layer = RenderLayer.Layer8;

        /// <summary>Where the menu is drawn: far below the scene, past every far clip from there.</summary>
        public static readonly Vec3 Origin = new(0f, -2000f, 0f);

        private const float QuadDistance = 0.5f;

        private readonly Material? _quad;
        private Tex? _target;
        private int _width, _height;

        public MenuScreen()
        {
            string path = Path.Combine(ToolsRoot(), "shaders", "screen_quad.hlsl.sks");
            Shader? shader = File.Exists(path) ? Shader.FromFile(path) : null;
            if (shader == null)
            {
                SimToolsBootstrap.Log($"menu: no screen shader at {path}; the menu stays in the world");
                return;
            }
            _quad = new Material(shader)
            {
                Transparency = Transparency.Blend,
                DepthTest = DepthTest.Always,
                DepthWrite = false,
                FaceCull = Cull.None,
                QueueOffset = 2000,
            };
            // The window shows the quad's layer and never the menu's own geometry.
            Renderer.LayerFilter = (Renderer.LayerFilter | ImageShiftView.Layer) & ~Layer;
        }

        /// <summary>The menu draws in screen space this run.</summary>
        public bool On => _quad != null;

        /// <summary>The fixed eye the menu is drawn for: at <see cref="Origin"/>, looking down -Z.</summary>
        public static Pose Eye => new Pose(Origin, Quat.Identity);

        /// <summary>Render the menu drawn this frame and lay it over the window.</summary>
        public void Draw(float fovDegrees)
        {
            if (_quad == null) return;
            int w = SK.System.displayWidth, h = SK.System.displayHeight;
            if (w <= 0 || h <= 0) return;
            if (_target == null || w != _width || h != _height)
            {
                _width = w;
                _height = h;
                _target = new Tex(TexType.Rendertarget, TexFormat.Rgba32);
                _target.SetSize(w, h);
                _target.AddZBuffer(TexFormat.Depth32);
                _quad[MatParamName.DiffuseTex] = _target;
            }

            Renderer.GetClip(out float near, out float far);
            Renderer.RenderTo(_target, Matrix.TR(Origin, Quat.Identity),
                Matrix.Perspective(fovDegrees, (float)w / h, near, far),
                Layer, 0, RenderClear.All, new Rect(0, 0, 1, 1));

            // In front of the eye only so it is not culled; its shader puts it on the window.
            Pose head = ImageShiftView.Head;
            Mesh.Quad.Draw(_quad, Matrix.TR(head.position + head.Forward * QuadDistance, head.orientation),
                           Color.White, ImageShiftView.Layer);
        }

        private static string ToolsRoot([CallerFilePath] string here = "") =>
            Environment.GetEnvironmentVariable("SIM_TOOLS_ROOT")
            ?? Path.GetDirectoryName(Path.GetDirectoryName(here))!;
    }
}
