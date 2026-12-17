using System.Collections.Concurrent;
using Puck.Commands;
using Puck.Input.Hid;

namespace Puck.Testing;

internal sealed class ManualInputClock : IInputClock {
    public ulong NowTicks { get; set; }
}
/// <summary>
/// An in-memory HID transport. Reads honor the <see cref="IHidDevice"/> contract: a report enqueued while a
/// read is pending completes that read, and a timed read returns zero only once its timeout elapses on
/// <see cref="Time"/>, which moves only when the test advances it. Every read announces itself once its expiry is
/// armed, so a test that awaits read <c>n</c> knows the device loop finished everything it did with read
/// <c>n - 1</c> and is parked on the transport.
/// </summary>
internal sealed class TestHidDevice : IHidDevice {
    private readonly TaskCompletionSource m_disposedSignal = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Lock m_readGate = new();
    private readonly List<(int Ordinal, TaskCompletionSource Signal)> m_readWaiters = [];
    private readonly ConcurrentQueue<byte[]> m_reports = new();
    private TaskCompletionSource m_reportArrived = new(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);

    public string DevicePath { get; init; } = "test:hid";
    public ushort UsagePage { get; init; } = 1;
    public ushort Usage { get; init; } = 5;
    public HidTransport Transport { get; init; } = HidTransport.Usb;
    /// <summary>Gets or sets what the device takes. Like a real transport it enforces the scope on every write, and lists
    /// what it turned away in <see cref="RefusedWrites"/>.</summary>
    public HidWriteScope WriteScope { get => m_writeScope; set => m_writeScope = value; }
    public List<byte[]> RefusedWrites { get; } = [];
    public List<byte[]> Writes { get; } = [];
    public List<byte[]> FeatureWrites { get; } = [];

    private int m_activeReads;
    private bool m_disposed;
    private int m_readsEntered;
    private volatile Exception? m_lost;
    private volatile HidWriteScope m_writeScope;

    public bool BlockReadUntilDisposed { get; init; }
    public bool DisposedWhileReading { get; private set; }
    public int FeatureReportByteLength { get; init; }
    public int InputReportByteLength { get; init; }
    public bool IsDisposed => m_disposed;
    /// <summary>Gets whether every queued report has been read and the reader has come back for more.</summary>
    public bool IsDrained => (m_reports.IsEmpty && (Volatile.Read(location: ref m_activeReads) > 0));
    public int OutputReportByteLength { get; init; }
    public ushort ProductId { get; init; }

    /// <summary>Gets the clock timed reads expire on; a device under test shares it for its own deadlines.</summary>
    public VirtualClock Time { get; init; } = new();

    public ushort VendorId { get; init; }

    private void AnnounceRead() {
        lock (m_readGate) {
            ++m_readsEntered;

            for (var index = (m_readWaiters.Count - 1); (index >= 0); --index) {
                if (m_readWaiters[index].Ordinal <= m_readsEntered) {
                    _ = m_readWaiters[index].Signal.TrySetResult();
                    m_readWaiters.RemoveAt(index: index);
                }
            }
        }
    }
    private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, int? timeoutInMilliseconds, CancellationToken cancellationToken) {
        using var settled = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);

        _ = Interlocked.Increment(location: ref m_activeReads);

        try {
            if (BlockReadUntilDisposed) {
                AnnounceRead();
                await m_disposedSignal.Task;

                return 0;
            }

            // Arm the expiry before announcing the read, so an advance the test makes after observing the read
            // always reaches its timer. A read a report completes disarms its expiry on the way out.
            var expiry = ((timeoutInMilliseconds is { } timeout)
                ? Task.Delay(
                    cancellationToken: settled.Token,
                    delay: TimeSpan.FromMilliseconds(value: timeout),
                    timeProvider: Time
                )
                : null
            );

            AnnounceRead();

            while (true) {
                // Snapshot the arrival pulse before probing the queue so an enqueue between the probe and the
                // await still wakes this read.
                var arrival = Volatile.Read(location: ref m_reportArrived).Task;

                if (m_lost is { } lost) {
                    throw lost;
                }

                if (m_reports.TryDequeue(result: out var report)) {
                    report.CopyTo(destination: buffer);

                    return report.Length;
                }

                if (expiry is null) {
                    await arrival.WaitAsync(cancellationToken: cancellationToken);
                } else if (expiry == await Task.WhenAny(
                    task1: arrival,
                    task2: expiry
                )) {
                    // Propagates cancellation the way a timed delay does.
                    await expiry;

                    return 0;
                }
            }
        } finally {
            settled.Cancel();
            _ = Interlocked.Decrement(location: ref m_activeReads);
        }
    }

    public void Dispose() {
        if (m_disposed) {
            return;
        }

        DisposedWhileReading = (Volatile.Read(location: ref m_activeReads) != 0);
        m_disposed = true;
        _ = m_disposedSignal.TrySetResult();
    }
    public void EnqueueReport(params byte[] report) {
        m_reports.Enqueue(item: report);
        Pulse();
    }
    /// <summary>Takes the device away: the pending read and every later one fail, as an unplugged node's do.</summary>
    public void Unplug(string reason = "errno 19") {
        m_lost = new IOException(message: reason);
        Pulse();
    }
    // Published after the change it announces: a reader that snapshotted the previous pulse before probing the queue
    // either finds the change or is woken by this completion, never neither.
    private void Pulse() => _ = Interlocked.Exchange(
        location1: ref m_reportArrived,
        value: new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously)
    ).TrySetResult();
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) =>
        ReadCoreAsync(
            buffer: buffer,
            cancellationToken: cancellationToken,
            timeoutInMilliseconds: null
        );
    public ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        bool throwOnTimeout = false,
        int timeoutInMilliseconds = 120,
        CancellationToken cancellationToken = default
    ) => ReadCoreAsync(
        buffer: buffer,
        cancellationToken: cancellationToken,
        timeoutInMilliseconds: timeoutInMilliseconds
    );
    /// <summary>Gets the feature reports the device answers, by report id; an id it maps to null is unanswered.</summary>
    public Func<byte, byte[]?>? FeatureReports { get; init; }
    /// <summary>Gets the replies the device sends to output writes: each write's replies, if any, are queued as input.</summary>
    public Func<byte[], IReadOnlyList<byte[]>?>? Responder { get; init; }

    public bool TryGetFeatureReport(Span<byte> buffer) {
        if (FeatureReports?.Invoke(arg: buffer[0]) is not { } report) {
            return false;
        }

        report.AsSpan(
            length: Math.Min(
                val1: report.Length,
                val2: buffer.Length
            ),
            start: 0
        ).CopyTo(destination: buffer);

        return true;
    }
    public bool TrySetFeatureReport(ReadOnlySpan<byte> buffer) {
        var isPermitted = WriteScope.PermitsFeatureReport(report: buffer);

        lock (FeatureWrites) {
            (isPermitted ? FeatureWrites : RefusedWrites).Add(item: buffer.ToArray());
        }

        return isPermitted;
    }
    /// <summary>Completes once the one-based <paramref name="ordinal"/>-th read has begun and armed its expiry.</summary>
    public Task WhenReadAsync(int ordinal, CancellationToken cancellationToken) {
        TaskCompletionSource signal;

        lock (m_readGate) {
            if (m_readsEntered >= ordinal) {
                return Task.CompletedTask;
            }

            signal = new TaskCompletionSource(creationOptions: TaskCreationOptions.RunContinuationsAsynchronously);
            m_readWaiters.Add(item: (ordinal, signal));
        }

        return signal.Task.WaitAsync(cancellationToken: cancellationToken);
    }
    public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
        var written = buffer.ToArray();

        if (!WriteScope.PermitsOutputReports()) {
            lock (FeatureWrites) {
                RefusedWrites.Add(item: written);
            }

            return ValueTask.CompletedTask;
        }

        lock (Writes) {
            Writes.Add(item: written);
        }

        if (Responder?.Invoke(arg: written) is { } replies) {
            foreach (var reply in replies) {
                EnqueueReport(report: reply);
            }
        }

        return ValueTask.CompletedTask;
    }
}
