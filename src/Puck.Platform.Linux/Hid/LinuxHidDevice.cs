using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Puck.Input.Hid;
using Puck.Platform.Linux.Gamepad;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux.Hid;

/// <summary>
/// One top-level collection of a Linux <c>hidraw</c> node, opened as an <see cref="IHidDevice"/>. It presents the
/// collection as the Windows transport does: a report always begins with its report id (id 0 is supplied for a
/// device that numbers none), only reports the collection declares are delivered, and an input report is
/// zero-padded to <see cref="InputReportByteLength"/>. Reads wait on <see cref="DescriptorPollLoop"/>, never a
/// thread of their own. Every write passes the <see cref="GamepadNodeLease"/> the directory holds on the node, and a
/// lease that ends fails the next read, so the manager lets the device go.
/// </summary>
internal sealed class LinuxHidDevice : IHidDevice {
    private readonly HidCollectionCaps m_caps;
    private readonly bool m_numberedReports;
    private readonly SafeFileHandle m_handle;
    private readonly GamepadNodeLease m_lease;
    private readonly DescriptorReadiness m_readiness;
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

    /// <inheritdoc />
    public HidWriteScope WriteScope => m_lease.Scope;

    private LinuxHidDevice(NativeGamepad pad, GamepadNodeLease lease, SafeFileHandle handle, DescriptorPollLoop loop, TimeProvider timeProvider) {
        DevicePath = LinuxGamepadDirectory.DevicePath(pad: pad);
        VendorId = pad.Node.VendorId;
        ProductId = pad.Node.ProductId;
        Transport = pad.Node.Transport;
        m_caps = pad.Node.Collections[pad.Collection];
        m_numberedReports = pad.Node.NumberedReports;
        m_handle = handle;
        m_lease = lease;
        m_readiness = new DescriptorReadiness(descriptor: ((int)handle.DangerousGetHandle()), loop: loop);
        m_timeProvider = timeProvider;
    }

    /// <summary>Opens a controller's collection.</summary>
    /// <param name="pad">The controller.</param>
    /// <param name="lease">What the engine may do with it.</param>
    /// <param name="loop">The poll loop reads wait on.</param>
    /// <param name="timeProvider">The clock timed reads run on.</param>
    /// <returns>The opened device, or <see langword="null"/> if the node is gone or cannot be opened.</returns>
    public static LinuxHidDevice? Open(NativeGamepad pad, GamepadNodeLease lease, DescriptorPollLoop loop, TimeProvider timeProvider) {
        var descriptor = Libc.Open(
            flags: (((pad.Scope == HidWriteScope.None) ? Libc.OpenReadOnly : Libc.OpenReadWrite) | Libc.OpenNonBlocking | Libc.OpenCloseOnExec),
            path: pad.Node.Path
        );

        return ((descriptor < 0)
            ? null
            : new LinuxHidDevice(
                handle: new SafeFileHandle(ownsHandle: true, preexistingHandle: descriptor),
                lease: lease,
                loop: loop,
                pad: pad,
                timeProvider: timeProvider
            )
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

        if (!m_lease.Scope.PermitsOutputReports()) {
            return ValueTask.CompletedTask;
        }

        // hidraw takes the report id as the first byte and strips id 0, the same framing the Windows transport takes.
        var written = Transfer(buffer: buffer.Span);

        return (written < 0)
            ? ValueTask.FromException(exception: new IOException(message: $"hidraw write to {DevicePath} failed (errno {Marshal.GetLastPInvokeError()})"))
            : ValueTask.CompletedTask;
    }
    /// <inheritdoc />
    public bool TryGetFeatureReport(Span<byte> buffer) => TryExchange(
        buffer: buffer,
        request: Hidraw.GetFeature(length: buffer.Length)
    );
    /// <inheritdoc />
    public bool TrySetFeatureReport(ReadOnlySpan<byte> buffer) => (
        m_lease.Scope.PermitsFeatureReport(report: buffer) &&
        TryExchange(
            buffer: buffer,
            request: Hidraw.SetFeature(length: buffer.Length)
        )
    );
    /// <inheritdoc />
    public void Dispose() {
        if (Interlocked.Exchange(location1: ref m_disposed, value: 1) == 0) {
            m_readiness.Abort();
            m_handle.Dispose();
            m_readTimeoutSource?.Dispose();
            m_readTimeoutSource = null;
        }
    }

    private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken cancellationToken) {
        while (true) {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(condition: (Volatile.Read(location: ref m_disposed) != 0), instance: this);

            if (m_lease.Ended is { } reason) {
                throw new IOException(message: $"{DevicePath} was let go: {reason}");
            }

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
                read = Libc.Read(device: m_handle, buffer: (pointer + offset), count: (nuint)(buffer.Length - offset));
            } while ((read < 0) && (Marshal.GetLastPInvokeError() == Libc.Interrupted));
        }

        if (read < 0) {
            var error = Marshal.GetLastPInvokeError();

            if (error == Libc.ErrorWouldBlock) {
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
    private unsafe bool TryExchange(ReadOnlySpan<byte> buffer, nuint request) {
        if (buffer.IsEmpty || (Volatile.Read(location: ref m_disposed) != 0)) {
            return false;
        }

        try {
            fixed (byte* pointer = buffer) {
                return (Libc.Ioctl(argument: pointer, device: m_handle, request: request) >= 0);
            }
        } catch (ObjectDisposedException) {
            return false; // closed since the check above
        }
    }
    private unsafe nint Transfer(ReadOnlySpan<byte> buffer) {
        fixed (byte* pointer = buffer) {
            nint written;

            do {
                written = Libc.Write(device: m_handle, buffer: pointer, count: (nuint)buffer.Length);
            } while ((written < 0) && (Marshal.GetLastPInvokeError() == Libc.Interrupted));

            return written;
        }
    }
}
