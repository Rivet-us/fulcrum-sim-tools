#if SIM_ROBOT_CAMERAS && !SIM_NO_WORKBENCH
// The robot's cameras on the desk. The desktop head has no WebRTC peer, so:
//  - SimWhep is a loopback WHEP endpoint (the camera_list's robotHost:whepPort) that answers any
//    offer with an H264 answer naming the camera's RTSP URL on the V60 sim;
//  - SimWhepPeer, handed in through OperatorPlatformDependencies.WhepPeerFactory, reads that URL
//    with ffmpeg and hands its frames over as NV12, as the Android peer does.
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Fulcrum.Operator.Whep;

namespace FulcrumSimTools
{
    internal static class SimWhep
    {
        public const int Port = 18889;
        public const string RtspAttribute = "a=x-sim-rtsp:";

        private static bool _started;

        public static void Start()
        {
            if (_started) return;
            _started = true;
            _ = Task.Run(AcceptLoop);
        }

        private static async Task AcceptLoop()
        {
            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Start();
            }
            catch (Exception e)
            {
                SimToolsBootstrap.Log($"sim WHEP: port {Port} busy ({e.Message}); off");
                return;
            }
            SimToolsBootstrap.Log($"sim WHEP: http://127.0.0.1:{Port}/<path>/whep -> {SimAro.RtspBase}/<path>");
            while (true)
            {
                TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                _ = Task.Run(() => Serve(client));
            }
        }

        private static async Task Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    NetworkStream stream = client.GetStream();
                    var head = await SimHttp.ReadHead(stream).ConfigureAwait(false);
                    if (head is not { } h) return;
                    if (h.Headers.TryGetValue("content-length", out string? len) && int.TryParse(len, out int n) && n > 0)
                    {
                        var body = new byte[n];
                        int read = 0;
                        while (read < n)
                        {
                            int got = await stream.ReadAsync(body.AsMemory(read)).ConfigureAwait(false);
                            if (got == 0) break;
                            read += got;
                        }
                    }

                    string response;
                    if (h.Method == "POST" && h.Path.EndsWith("/whep", StringComparison.Ordinal))
                    {
                        string path = h.Path.Substring(1, h.Path.Length - "/whep".Length - 1);
                        string answer =
                            "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=sim\r\nt=0 0\r\n" +
                            "m=video 9 UDP/TLS/RTP/SAVPF 96\r\nc=IN IP4 127.0.0.1\r\na=recvonly\r\n" +
                            "a=rtpmap:96 H264/90000\r\n" + RtspAttribute + SimAro.RtspBase + "/" + path + "\r\n";
                        response = "HTTP/1.1 201 Created\r\nContent-Type: application/sdp\r\n" +
                                   $"Location: /session/{Guid.NewGuid():N}\r\nContent-Length: {Encoding.UTF8.GetByteCount(answer)}\r\n" +
                                   "Connection: close\r\n\r\n" + answer;
                    }
                    else
                    {
                        response = "HTTP/1.1 200 OK\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
                    }
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(response)).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
        }
    }

    internal sealed class SimWhepPeer : IWhepPeer
    {
        private readonly ConcurrentQueue<WhepPeerEvent> _events = new();
        private readonly object _gate = new();
        private Process? _ffmpeg;
        private byte[]? _latest;
        private int _w, _h;
        private bool _fresh, _firstFrame, _stopped;

        public bool Start(out string error)
        {
            error = "";
            _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.Offer,
                "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=sim\r\nt=0 0\r\nm=video 9 UDP/TLS/RTP/SAVPF 96\r\na=recvonly\r\na=rtpmap:96 H264/90000\r\n"));
            return true;
        }

        public bool ApplyAnswer(string answerSdp)
        {
            string? url = null;
            foreach (string line in answerSdp.Split('\n'))
                if (line.StartsWith(SimWhep.RtspAttribute, StringComparison.Ordinal))
                    url = line.Substring(SimWhep.RtspAttribute.Length).Trim();
            if (url == null) return false;

            var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("FULCRUM_FFMPEG_PATH") ?? "ffmpeg")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (string a in new[]
                     {
                         "-hide_banner", "-loglevel", "error", "-rtsp_transport", "tcp", "-fflags", "nobuffer",
                         "-flags", "low_delay", "-i", url, "-an", "-vf", "scale=960:540", "-pix_fmt", "nv12",
                         "-f", "rawvideo", "pipe:1",
                     })
                psi.ArgumentList.Add(a);
            try
            {
                Process p = Process.Start(psi) ?? throw new InvalidOperationException("no process");
                lock (_gate) _ffmpeg = p;
                p.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.Log, "ffmpeg: " + e.Data)); };
                p.BeginErrorReadLine();
                _ = Task.Run(() => ReadFrames(p, 960, 540, url));
            }
            catch (Exception e)
            {
                _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.Error, "ffmpeg: " + e.Message));
                return true;
            }
            _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.Log, "sim peer reading " + url));
            _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.Connected));
            return true;
        }

        private void ReadFrames(Process p, int w, int h, string url)
        {
            int size = w * h * 3 / 2;
            Stream output = p.StandardOutput.BaseStream;
            try
            {
                while (true)
                {
                    var frame = new byte[size];
                    int read = 0;
                    while (read < size)
                    {
                        int got = output.Read(frame, read, size - read);
                        if (got == 0) throw new EndOfStreamException();
                        read += got;
                    }
                    lock (_gate)
                    {
                        _latest = frame;
                        _w = w;
                        _h = h;
                        _fresh = true;
                    }
                    if (!_firstFrame)
                    {
                        _firstFrame = true;
                        _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.FirstFrame, $"{w}x{h}"));
                    }
                }
            }
            catch (Exception)
            {
                if (!_stopped) _events.Enqueue(new WhepPeerEvent(WhepPeerEventKind.Disconnected, "ffmpeg ended reading " + url));
            }
        }

        public bool TryDequeueEvent(out WhepPeerEvent peerEvent) => _events.TryDequeue(out peerEvent);

        public bool TryTakeFrame(ref byte[] nv12, out int width, out int height)
        {
            lock (_gate)
            {
                width = _w;
                height = _h;
                if (!_fresh || _latest == null) return false;
                if (nv12 == null || nv12.Length < _latest.Length) nv12 = new byte[_latest.Length];
                Buffer.BlockCopy(_latest, 0, nv12, 0, _latest.Length);
                _fresh = false;
                return true;
            }
        }

        public void Stop()
        {
            Process? p;
            lock (_gate)
            {
                _stopped = true;
                p = _ffmpeg;
                _ffmpeg = null;
            }
            if (p == null) return;
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch (Exception) { }
            p.Dispose();
        }

        public void Dispose() => Stop();
    }
}
#endif
