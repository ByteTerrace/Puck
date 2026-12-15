using System.Diagnostics;

namespace Puck.Platform;

/// <summary>A completed camera scan. A failure carries no device list and must not retire known devices.</summary>
/// <param name="Devices">The worker-owned snapshot from a successful scan, or an empty list on failure.</param>
/// <param name="Failure">The scan failure message, or null on success.</param>
public readonly record struct CameraDeviceScanResult(IReadOnlyList<CameraDeviceInfo> Devices, string? Failure) {
    /// <summary>Whether two successful scans list the same devices, in order, with the same names and sensors.</summary>
    /// <param name="previous">The last adopted snapshot.</param>
    /// <returns>False for either failed scan or any inventory change.</returns>
    public bool Matches(in CameraDeviceScanResult previous) {
        if (Failure is not null || previous.Failure is not null || Devices is null ||
            previous.Devices is null || Devices.Count != previous.Devices.Count) { return false; }
        for (var i = 0; i < Devices.Count; i++) {
            var current = Devices[i];
            var held = previous.Devices[i];
            if (current.Id != held.Id || current.Name != held.Name || current.Sensors.Count != held.Sensors.Count) { return false; }
            for (var sensor = 0; sensor < current.Sensors.Count; sensor++) {
                if (current.Sensors[sensor] != held.Sensors[sensor]) { return false; }
            }
        }
        return true;
    }
}
/// <summary>Runs at most one physical-camera enumeration off the presentation thread. The caller polls completed
/// snapshots without waiting; device/roster reconciliation remains on the caller's thread.</summary>
/// <remarks>Poll and dispose from one owning thread. Disposal neither waits for nor adopts an outstanding scan;
/// the platform service must outlive that operation. The platform scan has no cancellation door.</remarks>
public sealed class CameraDeviceScanner : IDisposable {
    private readonly long m_intervalTicks;
    private readonly ScanWork m_work;

    private bool m_disposed;
    private long m_nextTimestamp;
    private bool m_pending;

    /// <summary>Creates a scanner. The interval starts when a completed scan is consumed, so a slow scan cannot
    /// accumulate queued retries.</summary>
    /// <param name="service">The platform's worker-thread-safe camera service.</param>
    /// <param name="interval">The positive delay between completion and the next scan.</param>
    /// <exception cref="ArgumentNullException">The service is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The interval is shorter than one stopwatch tick or exceeds its range.</exception>
    public CameraDeviceScanner(ICameraCaptureService service, TimeSpan interval) {
        ArgumentNullException.ThrowIfNull(service);
        var ticks = (interval.TotalSeconds * Stopwatch.Frequency);

        if (
            !double.IsFinite(d: ticks) ||
            (ticks < 1) ||
            (ticks >= long.MaxValue)
        ) {
            throw new ArgumentOutOfRangeException(paramName: nameof(interval));
        }
        m_work = new ScanWork(service);
        m_intervalTicks = ((long)ticks);
    }

    /// <summary>Gets a task that completes when the outstanding scan finishes, or a completed task when no scan is
    /// outstanding or the scanner is disposed. It never faults, and awaiting it consumes nothing: the next
    /// <see cref="TryPoll"/> still returns the result.</summary>
    public Task ScanCompletion => m_pending ? m_work.Completion : Task.CompletedTask;

    private static CameraDeviceScanResult Scan(ICameraCaptureService service) {
        try {
            if (!service.IsSupported) {
                return new(
                Devices: [],
                Failure: null
            );
            }
            var devices = service.EnumerateDevices();
            var snapshot = new CameraDeviceInfo[devices.Count];

            for (var index = 0; (index < snapshot.Length); index++) {
                var device = devices[index];

                snapshot[index] = device with { Sensors = device.Sensors.ToArray() };
            }
            return new(
                Devices: snapshot,
                Failure: null
            );
        } catch (Exception exception) {
            // A late result is safe to abandon: expected and unexpected platform faults are observed here, never
            // left on an unobserved task. The consumer preserves its previous table and narrates the message.
            return new(
                Devices: [],
                Failure: exception.Message
            );
        }
    }
    // TryPoll only reads the handoff. Allocate a task solely for callers that explicitly
    // await a scan. The worker exchanges the waiter for a ready marker after writing the
    // snapshot, so completion cannot race past a caller registering its waiter.
    private sealed class ScanWork(ICameraCaptureService service) : IThreadPoolWorkItem {
        private static readonly TaskCompletionSource Ready = Completed();
        private TaskCompletionSource? m_completion;
        private CameraDeviceScanResult m_result;

        private static TaskCompletionSource Completed() {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            ready.SetResult();
            return ready;
        }
        public Task Completion {
            get {
                if (Volatile.Read(ref m_completion) is { } existing) { return existing.Task; }
                var waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                return (Interlocked.CompareExchange(ref m_completion, waiter, null) ?? waiter).Task;
            }
        }
        [OffPool(reason: OffPoolReason.Io)]
        public void Start() => _ = ThreadPool.UnsafeQueueUserWorkItem(callBack: this, preferLocal: false);

        public void Execute() {
            m_result = Scan(service);
            Interlocked.Exchange(ref m_completion, Ready)?.SetResult();
        }
        public bool TryTake(out CameraDeviceScanResult result) {
            if (!ReferenceEquals(Volatile.Read(ref m_completion), Ready)) { result = default; return false; }
            result = m_result;
            m_result = default;
            Volatile.Write(ref m_completion, null);
            return true;
        }
    }

    /// <inheritdoc/>
    public void Dispose() {
        m_disposed = true;
        m_pending = false;
    }
    /// <summary>Consumes one completed scan, or queues a due scan and returns false immediately.</summary>
    /// <param name="timestamp">The caller's current monotonic <see cref="Stopwatch.GetTimestamp"/> value.</param>
    /// <param name="result">The completed result only when true is returned.</param>
    /// <returns>Whether a new snapshot is available. Returns false after disposal.</returns>
    public bool TryPoll(long timestamp, out CameraDeviceScanResult result) {
        result = default;
        if (m_disposed) { return false; }
        if (m_pending) {
            if (!m_work.TryTake(out result)) { return false; }
            m_pending = false;
            m_nextTimestamp = ((timestamp > (long.MaxValue - m_intervalTicks))
                ? long.MaxValue
                : (timestamp + m_intervalTicks)
            );
            return true;
        }
        if (timestamp < m_nextTimestamp) { return false; }
        m_work.Start();
        m_pending = true;
        return false;
    }
}
