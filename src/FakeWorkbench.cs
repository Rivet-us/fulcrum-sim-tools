#if !SIM_NO_WORKBENCH
using System;
using System.IO;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Fulcrum.Operator.App;
using Fulcrum.Operator.Protocol;

namespace FulcrumSimTools
{
    /// <summary>Up: registers the device. Silent: takes the socket, never acknowledges hello
    /// (the card says Connecting). Offline: refuses the socket (Device offline).</summary>
    internal enum WorkbenchLink { Up, Silent, Offline }

    /// <summary>
    /// An in-process stand-in for Workbench's Remote Assist signaling, the far end of the app's
    /// real RemoteAssistClient (App/RemoteAssistClient.cs, Protocol/RemoteAssistClientSession.cs).
    /// Message shapes as in tests/App.Tests/RemoteAssistClientTests.cs. No network: the client's
    /// sockets come from <see cref="Create"/>.
    /// </summary>
    internal sealed class FakeWorkbench : IRemoteAssistSocketFactory
    {
        public static FakeWorkbench? Instance { get; set; }

        private readonly object _gate = new();
        private FakeWorkbenchSocket? _current;
        private bool _registered;
        private int _calls;

        public WorkbenchLink Link { get; private set; } = WorkbenchLink.Up;
        public string? SessionId { get; private set; }
        public bool Requested { get; private set; }
        public string? CallId { get; private set; }
        public bool CallConnected { get; private set; }
        public bool SupervisorMuted { get; private set; }
        public bool OperatorMuted { get; private set; }

        public IRemoteAssistSocket Create() => new FakeWorkbenchSocket(this);

        public string Describe()
        {
            lock (_gate)
            {
                string link = Link switch
                {
                    WorkbenchLink.Up => _registered ? "registered" : "up",
                    WorkbenchLink.Silent => "no hello ack",
                    _ => "offline",
                };
                string call = CallId == null ? (Requested ? "requested" : "no call")
                    : (CallConnected ? "in call" : "calling")
                      + (SupervisorMuted ? ", expert muted" : "")
                      + (OperatorMuted ? ", mic muted" : "");
                return $"{link}, {call}, headset {(SimHeadset.Instance?.IsAvailable == false ? "off" : "on")}";
            }
        }

        // ------------------------------------------------------------------ desk keys

        /// <summary>Up, then Silent, then Offline, then Up.</summary>
        public void CycleLink()
        {
            lock (_gate)
            {
                Link = Link switch
                {
                    WorkbenchLink.Up => WorkbenchLink.Silent,
                    WorkbenchLink.Silent => WorkbenchLink.Offline,
                    _ => WorkbenchLink.Up,
                };
                if (Link == WorkbenchLink.Up)
                {
                    Log("link UP: Workbench answers again; the client reconnects on its own backoff (up to 15 s)");
                    return;
                }
                DropCurrentLocked();
                Log(Link == WorkbenchLink.Silent
                    ? "link SILENT: socket dropped, hello no longer acknowledged (Connecting)"
                    : "link OFFLINE: socket dropped, connects refused (Device offline)");
            }
        }

        /// <summary>Workbench starts a call (invite), or ends the one it has (bye).</summary>
        public void ToggleCall()
        {
            lock (_gate)
            {
                if (CallId != null)
                {
                    _current?.Push(Wire(RemoteAssistProtocol.MessageTypes.Bye, CallId, new { reason = "ended" }));
                    Log($"Workbench ends {CallId} (bye)");
                    ClearCallLocked();
                    return;
                }
                if (_current == null || !_registered) { Log("start call: device not registered"); return; }
                if (SessionId == null) { Log("start call: device reported no active session"); return; }

                CallId = $"sim-call-{++_calls}";
                _current.Push(Wire(RemoteAssistProtocol.MessageTypes.Invite, CallId,
                    new { deviceId = "sim-workbench", sessionId = SessionId }));
                Log($"Workbench starts {CallId} for session {SessionId} (invite)");
            }
        }

        /// <summary>The supervisor mutes or unmutes (muteState on the call).</summary>
        public void ToggleSupervisorMute()
        {
            lock (_gate)
            {
                if (CallId == null || _current == null) { Log("supervisor mute: no call"); return; }
                SupervisorMuted = !SupervisorMuted;
                _current.Push(Wire(RemoteAssistProtocol.MessageTypes.MuteState, CallId, new { muted = SupervisorMuted }));
                Log($"supervisor {(SupervisorMuted ? "MUTED" : "unmuted")} (muteState)");
            }
        }

        /// <summary>
        /// Workbench drops the socket once and lets the device straight back. The device side has
        /// no message that clears or declines a pending request (presenceChanged is ignored by
        /// devices; RemoteAssistClient.cs), so a drop is the only Workbench-side way to clear it
        /// short of starting the call (FCMWKB-346: the device re-registers with requested:false).
        /// </summary>
        public void DropOnce()
        {
            lock (_gate)
            {
                if (_current == null) { Log("drop: no socket"); return; }
                DropCurrentLocked();
                Log("Workbench dropped the socket once (request and call cleared; device re-registers)");
            }
        }

        // ------------------------------------------------------------------ socket side

        internal void OnConnected(FakeWorkbenchSocket socket)
        {
            lock (_gate)
            {
                if (Link == WorkbenchLink.Offline)
                    throw new SocketException((int)SocketError.ConnectionRefused);
                _current?.ServerClose();
                _current = socket;
                _registered = false;
                ClearCallLocked();
                Requested = false;
            }
        }

        internal void OnClosed(FakeWorkbenchSocket socket)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_current, socket)) return;
                _current = null;
                _registered = false;
                if (CallId != null) Log($"{CallId} gone with the socket");
                ClearCallLocked();
                Requested = false;
            }
        }

        internal void OnClientMessage(FakeWorkbenchSocket socket, string text)
        {
            if (!RemoteAssistWire.TryParse(text, out RemoteAssistEnvelope? m) || m == null)
            {
                Log("device sent an unparseable message");
                return;
            }

            lock (_gate)
            {
                if (!ReferenceEquals(_current, socket)) return;
                JsonElement p = m.Payload;
                switch (m.Type)
                {
                    case RemoteAssistProtocol.MessageTypes.Hello:
                        SessionId = Str(p, "activeSessionId") ?? SessionId;
                        if (Link == WorkbenchLink.Up)
                        {
                            _registered = true;
                            socket.Push(Wire(RemoteAssistProtocol.MessageTypes.HelloAck, null));
                            Log($"hello from {Str(p, "deviceId")}, session {SessionId ?? "-"}: acknowledged");
                        }
                        else Log("hello not acknowledged (link silent)");
                        break;

                    case RemoteAssistProtocol.MessageTypes.Ping:
                        socket.Push(Wire(RemoteAssistProtocol.MessageTypes.Pong, m.CallId));
                        break;

                    case RemoteAssistProtocol.MessageTypes.AssistanceRequest:
                        SessionId = Str(p, "sessionId") ?? SessionId;
                        bool requested = p.TryGetProperty("requested", out JsonElement r) && r.ValueKind == JsonValueKind.True;
                        if (requested != Requested) Log($"assistance request {(requested ? "RAISED" : "cleared")} by the device");
                        Requested = requested;
                        break;

                    case RemoteAssistProtocol.MessageTypes.Accept when m.CallId == CallId:
                        socket.Push(Wire(RemoteAssistProtocol.MessageTypes.Offer, CallId, new { sdp = "sim-workbench-offer" }));
                        Log($"{CallId} accepted; offer sent");
                        break;

                    case RemoteAssistProtocol.MessageTypes.Answer when m.CallId == CallId:
                        socket.Push(Wire(RemoteAssistProtocol.MessageTypes.IceComplete, CallId));
                        break;

                    case RemoteAssistProtocol.MessageTypes.MediaState when m.CallId == CallId:
                        bool connected = p.TryGetProperty("connected", out JsonElement c) && c.ValueKind == JsonValueKind.True;
                        if (connected)
                        {
                            bool audio = !p.TryGetProperty("audioAvailable", out JsonElement a) || a.ValueKind != JsonValueKind.False;
                            if (!CallConnected) socket.Push(Wire(RemoteAssistProtocol.MessageTypes.MediaState, CallId, new { connected = true }));
                            CallConnected = true;
                            Log($"{CallId} media connected, device audio {(audio ? "available" : "UNAVAILABLE (one-way)")}");
                        }
                        else
                        {
                            Log($"{CallId} media ended by the device ({Str(p, "reason") ?? "-"})");
                            ClearCallLocked();
                        }
                        break;

                    case RemoteAssistProtocol.MessageTypes.MuteState when m.CallId == CallId:
                        OperatorMuted = p.TryGetProperty("muted", out JsonElement mu) && mu.ValueKind == JsonValueKind.True;
                        Log($"operator mic {(OperatorMuted ? "MUTED" : "unmuted")} (device muteState)");
                        break;

                    case RemoteAssistProtocol.MessageTypes.Bye when m.CallId == CallId:
                        Log($"{CallId} ended by the device ({Str(p, "reason") ?? "-"})");
                        ClearCallLocked();
                        break;

                    case RemoteAssistProtocol.MessageTypes.Reject when m.CallId == CallId:
                        Log($"{CallId} rejected by the device ({Str(p, "reason") ?? "-"})");
                        ClearCallLocked();
                        break;
                }
            }
        }

        private void DropCurrentLocked()
        {
            _current?.ServerClose();
            _current = null;
            _registered = false;
            ClearCallLocked();
            Requested = false;
        }

        private void ClearCallLocked()
        {
            CallId = null;
            CallConnected = false;
            SupervisorMuted = false;
            OperatorMuted = false;
        }

        private static string Wire(string type, string? callId, object? payload = null) =>
            RemoteAssistWire.Serialize(RemoteAssistWire.Create(type, callId, payload));

        private static string? Str(JsonElement payload, string name) =>
            payload.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static void Log(string line) => SimToolsBootstrap.Log("workbench: " + line);
    }

    /// <summary>One client connection. Workbench's side pushes text into its inbox.</summary>
    internal sealed class FakeWorkbenchSocket : IRemoteAssistSocket
    {
        private readonly FakeWorkbench _workbench;
        private readonly Channel<string?> _inbox = Channel.CreateUnbounded<string?>();
        private int _closed;

        public FakeWorkbenchSocket(FakeWorkbench workbench) => _workbench = workbench;

        public async Task ConnectAsync(Uri endpoint, CancellationToken cancellationToken)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            _workbench.OnConnected(this);
        }

        public Task SendTextAsync(string message, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Volatile.Read(ref _closed) != 0) throw new IOException("Fake Workbench socket is closed.");
            _workbench.OnClientMessage(this, message);
            return Task.CompletedTask;
        }

        public async Task<RemoteAssistSocketMessage> ReceiveTextAsync(CancellationToken cancellationToken)
        {
            try
            {
                string? text = await _inbox.Reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                return text == null ? RemoteAssistSocketMessage.Close : new RemoteAssistSocketMessage(text, false);
            }
            catch (ChannelClosedException)
            {
                return RemoteAssistSocketMessage.Close;
            }
        }

        public Task CloseAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
            {
                _workbench.OnClosed(this);
                _inbox.Writer.TryComplete();
            }
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => new(CloseAsync(CancellationToken.None));

        internal void Push(string text) => _inbox.Writer.TryWrite(text);

        /// <summary>Workbench closes the socket: the client reads a close.</summary>
        internal void ServerClose()
        {
            _inbox.Writer.TryWrite(null);
            _inbox.Writer.TryComplete();
        }
    }
}

#endif
