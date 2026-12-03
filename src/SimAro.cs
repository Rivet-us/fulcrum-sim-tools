#if SIM_ROBOT_CAMERAS && !SIM_NO_WORKBENCH
// A desk stand-in for ARO, the robot's controller that runs on the puck: it serves the companion
// feed the app dials (work/aro.robot-feed.yaml, ws://127.0.0.1:8765/) built from the V60 sim's own
// state (SIM_V60, default http://192.168.1.57:8790/state), and the robot's camera roster. The
// cameras' WHEP endpoints point at SimWhep's loopback server; the video itself is the V60 sim's
// real RTSP (SimWhepPeer). Commands are acknowledged, not forwarded.
// Off with SIM_ARO=0.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FulcrumSimTools
{
    internal static class SimAro
    {
        public const int FeedPort = 8765;

        public static string V60Base =>
            (Environment.GetEnvironmentVariable("SIM_V60") ?? "http://192.168.1.57:8790").TrimEnd('/');

        /// <summary>The V60 sim's MediaMTX RTSP, where each camera path is served.</summary>
        public static string RtspBase =>
            Environment.GetEnvironmentVariable("SIM_V60_RTSP") ?? "rtsp://" + new Uri(V60Base).Host + ":8554";

        /// <summary>ARO's eight, as its camera_list names them (tests/RobotFeed.Tests/Aro/Fixtures/Scenarios/nominal.jsonl).</summary>
        public static readonly (string Path, string Label, bool Thermal, bool Ptz, bool Led, double Bearing, double Hfov)[] Cameras =
        {
            ("cam/front-left",  "Front Left",  false, false, false,   0.0, 120.0),
            ("cam/front-right", "Front Right", false, false, false,   0.0, 120.0),
            ("cam/side-left",   "Side Left",   false, false, false, -90.0, 120.0),
            ("cam/side-right",  "Side Right",  false, false, false,  90.0, 120.0),
            ("cam/rear",        "Rear",        false, false, false, 180.0, 120.0),
            ("cam/lowlight",    "Low Light",   false, false, true,    0.0,  90.0),
            ("cam/ptz/eo",      "PTZ EO",      false, true,  false,   0.0,  63.7),
            ("cam/ptz/ir",      "PTZ Thermal", true,  true,  false,   0.0,  69.0),
        };

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
        private static volatile JsonObject? _state;
        private static long _seq;
        private static bool _started;

        public static bool On => Environment.GetEnvironmentVariable("SIM_ARO") != "0";

        public static void Start()
        {
            if (_started || !On) return;
            _started = true;
            _ = Task.Run(PollLoop);
            _ = Task.Run(AcceptLoop);
            SimToolsBootstrap.Log($"ARO stand-in: ws://127.0.0.1:{FeedPort}/ from {V60Base}/state, video {RtspBase}");
        }

        private static async Task PollLoop()
        {
            bool warned = false;
            while (true)
            {
                try
                {
                    string json = await Http.GetStringAsync(V60Base + "/state").ConfigureAwait(false);
                    _state = JsonNode.Parse(json) as JsonObject;
                    warned = false;
                }
                catch (Exception e)
                {
                    _state = null;
                    if (!warned) SimToolsBootstrap.Log($"ARO stand-in: V60 sim unreachable ({e.Message})");
                    warned = true;
                }
                await Task.Delay(500).ConfigureAwait(false);
            }
        }

        private static async Task AcceptLoop()
        {
            TcpListener listener;
            try
            {
                listener = new TcpListener(IPAddress.Loopback, FeedPort);
                listener.Start();
            }
            catch (Exception e)
            {
                SimToolsBootstrap.Log($"ARO stand-in: port {FeedPort} busy ({e.Message}); off");
                return;
            }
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
                    if (head == null || !head.Value.Headers.TryGetValue("sec-websocket-key", out string? key)) return;
                    string accept = Convert.ToBase64String(SHA1.HashData(
                        Encoding.ASCII.GetBytes(key.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
                    byte[] reply = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n" +
                        "Sec-WebSocket-Accept: " + accept + "\r\n\r\n");
                    await stream.WriteAsync(reply).ConfigureAwait(false);

                    using WebSocket ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions { IsServer = true });
                    var sendLock = new SemaphoreSlim(1, 1);
                    async Task Send(JsonObject frame)
                    {
                        frame["v"] = 1;
                        frame["seq"] = Interlocked.Increment(ref _seq);
                        byte[] bytes = Encoding.UTF8.GetBytes(frame.ToJsonString());
                        await sendLock.WaitAsync().ConfigureAwait(false);
                        try { await ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None).ConfigureAwait(false); }
                        finally { sendLock.Release(); }
                    }

                    SimToolsBootstrap.Log("ARO stand-in: the app connected");
                    await Send(new JsonObject { ["type"] = "hello", ["app"] = "sim-aro", ["appVersion"] = "sim", ["commandsEnabled"] = true }).ConfigureAwait(false);
                    await Send(CameraList()).ConfigureAwait(false);
                    _ = Task.Run(() => ReceiveLoop(ws, Send));

                    while (ws.State == WebSocketState.Open)
                    {
                        foreach (JsonObject frame in Telemetry(_state)) await Send(frame).ConfigureAwait(false);
                        await Task.Delay(1000).ConfigureAwait(false);
                    }
                }
                catch (Exception e) when (e is IOException or WebSocketException or ObjectDisposedException or SocketException)
                {
                }
                SimToolsBootstrap.Log("ARO stand-in: the app disconnected");
            }
        }

        private static async Task ReceiveLoop(WebSocket ws, Func<JsonObject, Task> send)
        {
            var buffer = new byte[16 * 1024];
            try
            {
                while (ws.State == WebSocketState.Open)
                {
                    using var message = new MemoryStream();
                    WebSocketReceiveResult r;
                    do
                    {
                        r = await ws.ReceiveAsync(buffer, CancellationToken.None).ConfigureAwait(false);
                        if (r.MessageType == WebSocketMessageType.Close) return;
                        message.Write(buffer, 0, r.Count);
                    } while (!r.EndOfMessage);

                    if (JsonNode.Parse(message.ToArray()) is not JsonObject frame) continue;
                    if ((string?)frame["type"] != "command") continue;
                    string id = (string?)frame["id"] ?? "";
                    SimToolsBootstrap.Log($"ARO stand-in: command {(string?)frame["name"]} {frame["args"]?.ToJsonString()} (acknowledged, not forwarded)");
                    await send(new JsonObject { ["type"] = "command_ack", ["id"] = id, ["status"] = "accepted" }).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }
        }

        private static JsonObject CameraList()
        {
            var streams = new JsonArray();
            foreach (var c in Cameras)
                streams.Add(new JsonObject
                {
                    ["path"] = c.Path, ["label"] = c.Label, ["thermal"] = c.Thermal, ["ptz"] = c.Ptz,
                    ["ledMode"] = c.Led, ["bearingDeg"] = c.Bearing, ["hfovDeg"] = c.Hfov,
                    ["rtspPort"] = 8554, ["whepPort"] = SimWhep.Port,
                });
            return new JsonObject { ["type"] = "camera_list", ["robotHost"] = "127.0.0.1", ["streams"] = streams };
        }

        /// <summary>The V60 sim's state as ARO's frames (docs/specs/aro-companion-feed.md).</summary>
        private static IEnumerable<JsonObject> Telemetry(JsonObject? s)
        {
            if (s == null)
            {
                yield return new JsonObject { ["type"] = "robot_state", ["heartbeat"] = "absent" };
                yield break;
            }
            JsonObject? pos = s["position"] as JsonObject, robot = s["robot"] as JsonObject,
                        op = s["operator"] as JsonObject, lights = s["lights_state"] as JsonObject;
            double alt = (double?)s["site"]?["home"]?["alt"] ?? 0.0;

            yield return new JsonObject { ["type"] = "battery", ["percentage"] = Num(s["battery"]), ["demo"] = false };
            if (pos != null)
                yield return new JsonObject
                {
                    ["type"] = "robot_position", ["latitude"] = Num(pos["lat"]), ["longitude"] = Num(pos["lon"]),
                    ["altitudeMeters"] = alt, ["headingDegrees"] = Num(pos["heading"]), ["stale"] = false,
                };
            if (op != null && (bool?)op["fix"] == true)
                yield return new JsonObject
                {
                    ["type"] = "operator_position", ["latitude"] = Num(op["lat"]), ["longitude"] = Num(op["lon"]),
                    ["altitudeMeters"] = Num(op["alt"]), ["fixQuality"] = 4, ["source"] = (string?)op["mode"] ?? "sim",
                };
            string gnss = (string?)s["gnss"] ?? "ok";
            yield return new JsonObject
            {
                ["type"] = "gnss", ["summary"] = gnss, ["fix"] = gnss == "ok" ? "rtk_fixed" : "none",
                ["satellitesUsed"] = gnss == "ok" ? 21 : 0, ["horizontalSigmaMeters"] = gnss == "ok" ? 0.03 : 25.0,
                ["headingOk"] = gnss == "ok", ["stale"] = false,
            };
            yield return new JsonObject
            {
                ["type"] = "radio", ["status"] = "connected", ["quality"] = (string?)s["radio"] ?? "good", ["neighbors"] = new JsonArray(),
            };
            if (robot != null)
                yield return new JsonObject
                {
                    ["type"] = "robot_state",
                    ["heartbeat"] = (bool?)s["silent"] == true ? "stale" : "healthy",
                    ["estopEngaged"] = (bool?)robot["estop"] ?? false,
                    ["action"] = (string?)robot["action"], ["gait"] = (string?)robot["gait"],
                    ["controlMode"] = (string?)robot["control"], ["pendingAction"] = null,
                    ["pendingEStop"] = false, ["takeoverPending"] = false,
                };
            if (lights != null)
                yield return new JsonObject
                {
                    ["type"] = "lights",
                    ["headlights"] = (string?)lights["head"], ["headlightsStrobe"] = (bool?)lights["head_strobe"] ?? false,
                    ["taillights"] = (string?)lights["tail"], ["taillightsStrobe"] = (bool?)lights["tail_strobe"] ?? false,
                    ["statusLeds"] = (string?)lights["leds"], ["blackout"] = (bool?)lights["blackout"] ?? false,
                    ["pending"] = s["lights_pending"] is not null, ["error"] = (string?)s["lights_fault"],
                };
        }

        private static double Num(JsonNode? n) =>
            n is JsonValue v && v.TryGetValue(out double d) ? d : 0.0;
    }

    /// <summary>Just enough HTTP/1.1 for the two loopback servers.</summary>
    internal static class SimHttp
    {
        public readonly record struct Head(string Method, string Path, Dictionary<string, string> Headers);

        public static async Task<Head?> ReadHead(Stream stream)
        {
            var bytes = new List<byte>(1024);
            var one = new byte[1];
            while (bytes.Count < 16384)
            {
                int n = await stream.ReadAsync(one).ConfigureAwait(false);
                if (n == 0) return null;
                bytes.Add(one[0]);
                int c = bytes.Count;
                if (c >= 4 && bytes[c - 4] == '\r' && bytes[c - 3] == '\n' && bytes[c - 2] == '\r' && bytes[c - 1] == '\n') break;
            }
            string[] lines = Encoding.ASCII.GetString(bytes.ToArray()).Split("\r\n");
            string[] first = lines[0].Split(' ');
            if (first.Length < 2) return null;
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines[1..])
            {
                int colon = line.IndexOf(':');
                if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
            return new Head(first[0], first[1], headers);
        }
    }
}
#endif
