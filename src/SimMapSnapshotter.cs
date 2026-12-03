using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fulcrum.Operator.Fleet.Map;

namespace FulcrumSimTools
{
    /// <summary>The desktop head's real map ground: MapLibre Native in Node (maprender/server.js),
    /// so the sim draws the same style and tiles the puck's MapLibre does.</summary>
    internal sealed class SimMapSnapshotter : IFleetMapSnapshotter
    {
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly object StartLock = new();
        private static Process? _server;
        private static int _nextId;

        /// <summary>Off with SIM_MAP=0 (the cards keep their neutral grid).</summary>
        public static bool On => Environment.GetEnvironmentVariable("SIM_MAP") != "0";

        public static int Port =>
            int.TryParse(Environment.GetEnvironmentVariable("SIM_MAP_PORT"), out int p) ? p : 8791;

        private static string Base => "http://127.0.0.1:" + Port.ToString(CultureInfo.InvariantCulture);

        private readonly string _id = Interlocked.Increment(ref _nextId).ToString(CultureInfo.InvariantCulture);
        private readonly ConcurrentQueue<string> _errors = new();
        private readonly object _gate = new();
        private bool _open;
        private bool _busy;
        private byte[]? _done;
        private int _doneW, _doneH;

        public bool Open(string styleJson, out string error)
        {
            error = string.Empty;
            if (!EnsureServer(out error)) return false;
            try
            {
                using var content = new StringContent(styleJson, Encoding.UTF8, "application/json");
                using HttpResponseMessage r = Http.PostAsync(Base + "/open?id=" + _id, content).GetAwaiter().GetResult();
                if (!r.IsSuccessStatusCode)
                {
                    error = "maprender open: " + r.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    return false;
                }
                _open = true;
                return true;
            }
            catch (Exception e)
            {
                error = "maprender open: " + e.Message;
                return false;
            }
        }

        public bool Request(in FleetMapSnapshotRequest q)
        {
            lock (_gate)
            {
                if (!_open || _busy) return false;
                _busy = true;
                _done = null;
            }
            string url = string.Format(CultureInfo.InvariantCulture,
                "{0}/render?id={1}&lat={2:R}&lon={3:R}&zoom={4:R}&bearing={5:R}&pitch={6:R}&w={7}&h={8}",
                Base, _id, q.Latitude, q.Longitude, q.Zoom, q.BearingDegrees, q.PitchDegrees, q.Width, q.Height);
            int w = q.Width, h = q.Height;
            _ = Task.Run(async () =>
            {
                byte[]? bytes = null;
                try
                {
                    using HttpResponseMessage r = await Http.PostAsync(url, null).ConfigureAwait(false);
                    if (r.IsSuccessStatusCode) bytes = await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    else _errors.Enqueue("maprender: " + await r.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
                catch (Exception e) { _errors.Enqueue("maprender: " + e.Message); }
                lock (_gate)
                {
                    if (bytes != null && bytes.Length == w * h * 4) { _done = bytes; _doneW = w; _doneH = h; }
                    _busy = false;
                }
            });
            return true;
        }

        public bool TryTake(ref byte[]? rgba, out int width, out int height)
        {
            lock (_gate)
            {
                width = _doneW;
                height = _doneH;
                if (_done == null) return false;
                if (rgba == null || rgba.Length != _done.Length) rgba = new byte[_done.Length];
                Buffer.BlockCopy(_done, 0, rgba, 0, _done.Length);
                _done = null;
                return true;
            }
        }

        public string? PollError() => _errors.TryDequeue(out string? e) ? e : null;

        public void Dispose()
        {
            if (!_open) return;
            _open = false;
            try { Http.PostAsync(Base + "/close?id=" + _id, null).Wait(2000); } catch { }
        }

        private static bool EnsureServer(out string error)
        {
            error = string.Empty;
            lock (StartLock)
            {
                if (_server is { HasExited: false }) return true;
                string script = Path.Combine(SimToolsRoot(), "maprender", "server.js");
                if (!File.Exists(script)) { error = "maprender: no " + script; return false; }
                try
                {
                    var info = new ProcessStartInfo("node")
                    {
                        WorkingDirectory = Path.GetDirectoryName(script)!,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                    };
                    info.ArgumentList.Add(script);
                    info.ArgumentList.Add(Port.ToString(CultureInfo.InvariantCulture));
                    info.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                    _server = Process.Start(info);
                    if (_server == null) { error = "maprender: node did not start"; return false; }
                    _server.OutputDataReceived += (_, e) => { if (e.Data != null) SimToolsBootstrap.Log(e.Data); };
                    _server.ErrorDataReceived += (_, e) => { if (e.Data != null) SimToolsBootstrap.Log("[maprender] " + e.Data); };
                    _server.BeginOutputReadLine();
                    _server.BeginErrorReadLine();
                }
                catch (Exception e) { error = "maprender: " + e.Message; return false; }

                for (int i = 0; i < 50; i++)
                {
                    try
                    {
                        using HttpResponseMessage r = Http.PostAsync(Base + "/close?id=0", null).GetAwaiter().GetResult();
                        if (r.IsSuccessStatusCode) return true;
                    }
                    catch { }
                    Thread.Sleep(100);
                }
                error = "maprender: server did not answer on " + Base;
                return false;
            }
        }

        private static string SimToolsRoot([CallerFilePath] string here = "") =>
            Path.GetDirectoryName(Path.GetDirectoryName(here)!)!;
    }
}
