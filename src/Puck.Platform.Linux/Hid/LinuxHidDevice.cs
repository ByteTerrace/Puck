using System.Globalization;
using System.Runtime.InteropServices;
using Puck.Input.Hid;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Hid;

/// <summary>
/// One top-level collection of a Linux <c>hidraw</c> node, opened as an <see cref="IHidDevice"/>. It presents the
/// collection as the Windows transport does: a report always begins with its report id (id 0 is supplied for a
/// device that numbers none), only reports the collection declares are delivered, and an input report is
/// zero-padded to <see cref="InputReportByteLength"/>. Reads wait on <see cref="HidrawPollLoop"/>, never a
/// thread of their own.
/// </summary>
internal sealed class LinuxHidDevice : IHidDevice {
    private readonly HidCollectionCaps m_caps;
    private readonly int m_descriptor;
    private readonly bool m_numberedReports;
    private readonly HidrawReadiness m_readiness;
    private readonly TimeProvider m_timeProvider;
    private CancellationTokenSource? m_readTimeoutSource;
    private int m_disposed;

    /// <inheritdoc />
    public string DevicePath { get; }
    /// <inheritdoc />
    public ushort VendorId { get; }
    /// <inheritdoc />
    public ushort ProductId { get; }
    /// <inheritdoc />
    public ushort UsagePage => m_caps.UsagePage;
    /// <inheritdoc />
    public ushort Usage => m_caps.Usage;
    /// <inheritdoc />
    public HidTransport Transport { get; }
    /// <inheritdoc />
    public int InputReportByteLength => m_caps.InputReportByteLength;
    /// <inheritdoc />
    public int OutputReportByteLength => m_caps.OutputReportByteLength;
    /// <inheritdoc />
    public int FeatureReportByteLength => m_caps.FeatureReportByteLength;

    private LinuxHidDevice(string devicePath, HidDeviceInfo info, HidCollectionCaps caps, bool numberedReports, int descriptor, HidrawPollLoop loop, TimeProvider timeProvider) {
        DevicePath = devicePath;
        VendorId = info.VendorId;
        ProductId = info.ProductId;
        Transport = info.Transport;
        m_caps = caps;
        m_numberedReports = numberedReports;
        m_descriptor = descriptor;
        m_readiness = new HidrawReadiness(descriptor: descriptor, loop: loop);
        m_timeProvider = timeProvider;
    }

    /// <summary>Opens the collection <paramref name="devicePath"/> names (<c>/dev/hidrawN</c>, or
    /// <c>/dev/hidrawN#k</c> for its collection <c>k</c> past the first).</summary>
    /// <param name="devicePath">The path <see cref="LinuxHidDeviceSource"/> enumerated.</param>
    /// <param name="loop">The poll loop reads wait on.</param>
    /// <param name="timeProvider">The clock timed reads run on.</param>
    /// <returns>The opened device, or <see langword="null"/> if the node is gone, unreadable or lacks the collection.</returns>
    public static LinuxHidDevice? Open(string devicePath, HidrawPollLoop loop, TimeProvider timeProvider) {
        var hash = devicePath.IndexOf(value: '#');
        var nodePath = (hash < 0) ? devicePath : devicePath[..hash];
        var collection = (hash < 0) ? 0 : int.Parse(s: devicePath.AsSpan(start: hash + 1), provider: CultureInfo.InvariantCulture);

        if (
            !LinuxHidDeviceSource.TryDescribe(nodePath: nodePath, info: out var info, collections: out var collections, numberedReports: out var numbered) ||
            (collection >= collections.Length)
        ) {
            return null;
        }

        const int Flags = (Hidraw.OpenNonBlocking | Hidraw.OpenCloseOnExec);
        var descriptor = Hidraw.Open(path: nodePath, flags: (Hidraw.OpenReadWrite | Flags));

        if ((descriptor < 0) && (Marshal.GetLastPInvokeError() == Hidraw.ErrorAccessDenied)) {
            descriptor = Hidraw.Open(path: nodePath, flags: (Hidraw.OpenReadOnly | Flags));
        }

        return (descriptor < 0)
            ? null
            : new LinuxHidDevice(
                caps: collections[collection],
                descriptor: descriptor,
                devicePath: devicePath,
                info: info,
                loop: loop,
                numberedReports: numbered,
                timeProvider: timeProvider
            );
    }

    /// <inheritdoc />
    public ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => ReadCoreAsync(
        buffer: buffer,
        cancellationToken: cancellationToken
    );
    /// <inheritdoc />
    public async ValueTask<int> ReadAsync(Memory<byte> buffer, bool throwOnTimeout = false, int timeoutInMilliseconds = 120, CancellationToken cancellationToken = default) {
        // Reads are serialized on the device's I/O loop, so one resettable timeout source serves every timed read.
        var timeoutSource = (m_readTimeoutSource ??= new CancellationTokenSource(delay: Timeout.InfiniteTimeSpan, timeProvider: m_timeProvider));

        timeoutSource.CancelAfter(millisecondsDelay: timeoutInMilliseconds);

        try {
            using var callerRegistration = cancellationToken.UnsafeRegister(
                callback: static state => ((CancellationTokenSource)state!).Cancel(),
                state: timeoutSource
            );

            return await ReadCoreAsync(buffer: buffer, cancellationToken: timeoutSource.Token);
        } catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && !throwOnTimeout) {
            return 0;
        } finally {
            if (!timeoutSource.TryReset()) {
                timeoutSource.Dispose();
                m_readTimeoutSource = null;
            }
        }
    }
    /// <inheritdoc />
    public ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();

        // hidraw takes the report id as the first byte and strips id 0, the same framing the Windows transport takes.
        var written = Transfer(buffer: buffer.Span);

        return (written < 0)
            ? ValueTask.FromException(exception: new IOException(message: $"hidraw write to {DevicePath} failed (errno {Marshal.GetLastPInvokeError()})"))
            : ValueTask.CompletedTask;
    }
    /// <inheritdoc />
    public unsafe bool TryGetFeatureReport(Span<byte> buffer) {
        if (buffer.IsEmpty || (Volatile.Read(location: ref m_disposed) != 0)) {
            return false;
        }

        fixed (byte* pointer = buffer) {
            return (Hidraw.Ioctl(descriptor: m_descriptor, request: Hidraw.GetFeature(length: buffer.Length), argument: pointer) >= 0);
        }
    }
    /// <inheritdoc />
    public unsafe bool TrySetFeatureReport(ReadOnlySpan<byte> buffer) {
        if (buffer.IsEmpty || (Volatile.Read(location: ref m_disposed) != 0)) {
            return false;
        }

        fixed (byte* pointer = buffer) {
            return (Hidraw.Ioctl(descriptor: m_descriptor, request: Hidraw.SetFeature(length: buffer.Length), argument: pointer) >= 0);
        }
    }
    /// <inheritdoc />
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) == 0) {
            m_readiness.Abort();
            _ = Hidraw.Close(descriptor: m_descriptor);
            m_readTimeoutSource?.Dispose();
            m_readTimeoutSource = null;
        }
    }

    private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken cancellationToken) {
        while (true) {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(condition: (Volatile.Read(location: ref m_disposed) != 0), instance: this);

            var read = TryReadReport(buffer: buffer.Span, wouldBlock: out var wouldBlock);

            if (read > 0) {
                return read;
            }

            if (wouldBlock) {
                await m_readiness.WaitAsync(cancellationToken: cancellationToken);
            }
        }
    }
    // Returns the delivered report's length, or zero with wouldBlock set when none is pending, or zero alone when
    // the report read belongs to another collection of the node.
    private unsafe int TryReadReport(Span<byte> buffer, out bool wouldBlock) {
        wouldBlock = false;

        var offset = (m_numberedReports ? 0 : 1);

        if (buffer.Length <= offset) {
            return 0;
        }

        nint read;

        fixed (byte* pointer = buffer) {
            do {
                read = Hidraw.Read(descriptor: m_descriptor, buffer: (pointer + offset), count: (nuint)(buffer.Length - offset));
            } while ((read < 0) && (Marshal.GetLastPInvokeError() == Hidraw.ErrorInterrupted));
        }

        if (read < 0) {
            var error = Marshal.GetLastPInvokeError();

            if (error == Hidraw.ErrorWouldBlock) {
                wouldBlock = true;

                return 0;
            }

            throw new IOException(message: $"hidraw read from {DevicePath} failed (errno {error})");
        }

        if (read == 0) {
            throw new IOException(message: $"hidraw read from {DevicePath} ended");
        }

        if (!m_numberedReports) {
            buffer[0] = 0;
        }

        if (!m_caps.InputReportIds.Contains(reportId: buffer[0])) {
            return 0;
        }

        var length = (int)(read + offset);
        var padded = Math.Min(val1: buffer.Length, val2: Math.Max(val1: length, val2: m_caps.InputReportByteLength));

        buffer[length..padded].Clear();

        return padded;
    }
    private unsafe nint Transfer(ReadOnlySpan<byte> buffer) {
        fixed (byte* pointer = buffer) {
            nint written;

            do {
                written = Hidraw.Write(descriptor: m_descriptor, buffer: pointer, count: (nuint)buffer.Length);
            } while ((written < 0) && (Marshal.GetLastPInvokeError() == Hidraw.ErrorInterrupted));

            return written;
        }
    }
}
