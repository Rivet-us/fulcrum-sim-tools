#if !SIM_NO_WORKBENCH
using System;
using System.Threading;
using System.Threading.Tasks;
using Fulcrum.Operator.App;
using Fulcrum.Operator.Media.RemoteAssist;
using Fulcrum.Operator.Platform;

namespace FulcrumSimTools
{
    /// <summary>
    /// A media peer with no media: answers the offer, reports connected once remote ICE is
    /// complete, and confirms capture mute while a call runs, so the client's mirrored mute state
    /// (RemoteAssistClient.cs, MuteToggleRequested) follows it. Never opens the camera it is handed.
    /// </summary>
    internal sealed class SimMediaPeer : IFrameThreadRemoteAssistMediaPeer
    {
        private readonly ICameraProvider? _camera;
        private readonly RemoteAssistMediaMode _mode;
        private volatile bool _disposed;
        private volatile bool _running;
        private volatile bool _muted;
        private int _generation;

        public SimMediaPeer(ICameraProvider? camera, RemoteAssistMediaMode mode)
        {
            _camera = camera;
            _mode = mode;
        }

        public bool IsAvailable => !_disposed;

        public event Action<RemoteAssistIceCandidate>? IceCandidateReady { add { } remove { } }
        public event Action? IceGatheringComplete { add { } remove { } }
        public event Action<bool>? ConnectionStateChanged;

        public Task<string> ApplyOfferAsync(string sessionDescription, CancellationToken cancellationToken)
        {
            _running = true;
            _muted = false;
            Interlocked.Increment(ref _generation);
            return Task.FromResult(_mode == RemoteAssistMediaMode.PassivePovVideo ? "sim-pov-answer" : "sim-device-answer");
        }

        public Task AddIceCandidateAsync(RemoteAssistIceCandidate candidate, CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task CompleteRemoteIceAsync(CancellationToken cancellationToken)
        {
            int generation = Volatile.Read(ref _generation);
            _ = Task.Run(async () =>
            {
                await Task.Delay(250).ConfigureAwait(false);
                if (_running && !_disposed && Volatile.Read(ref _generation) == generation)
                    ConnectionStateChanged?.Invoke(true);
            });
            return Task.CompletedTask;
        }

        public Task<bool> SetMicrophoneMutedAsync(bool muted, CancellationToken cancellationToken)
        {
            if (_running && _mode == RemoteAssistMediaMode.BidirectionalAudio) _muted = muted;
            return Task.FromResult(_running && _muted);
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            _running = false;
            _muted = false;
            Interlocked.Increment(ref _generation);
            return Task.CompletedTask;
        }

        public void Tick() { }

        public void PrepareForShutdown()
        {
            _running = false;
            _muted = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _running = false;
            try { _camera?.Dispose(); } catch { }
        }
    }

    /// <summary>The headset (call audio device) the platform would report, flipped by a desk key.
    /// The change is raised from <see cref="Poll"/>, on the frame thread, as on the puck.</summary>
    internal sealed class SimHeadset : IRemoteAssistCallAudioAvailability
    {
        public static SimHeadset? Instance { get; set; }

        private volatile bool _available;
        private volatile bool _pending;

        public SimHeadset(bool available) => _available = available;

        public bool IsAvailable => _available;

        public event Action<bool>? AvailabilityChanged;

        public void Toggle()
        {
            _available = !_available;
            _pending = true;
            SimToolsBootstrap.Log("headset " + (_available ? "CONNECTED" : "removed (no call audio device)"));
        }

        public void Poll()
        {
            if (!_pending) return;
            _pending = false;
            AvailabilityChanged?.Invoke(_available);
        }

        public void Dispose() { }
    }

    internal sealed class SimCredential : IRemoteAssistCredentialProvider
    {
        public ValueTask<string?> GetCredentialAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult<string?>("sim-credential");
    }
}

#endif
