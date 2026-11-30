using Microsoft.Win32.SafeHandles;

namespace Puck.Abstractions.Waiting;

/// <summary>
/// A <see cref="WaitHandle"/> over a native waitable handle another object owns (a swap chain's frame-latency waitable),
/// so a managed wait (<see cref="HostWaits.PaceOn"/>, <see cref="WaitHandle.WaitAny(WaitHandle[], TimeSpan)"/>) can sleep
/// on it beside other handles. Disposing it never closes the native handle; the owner closes it, after it has stopped
/// waiting on this wrapper.
/// </summary>
public sealed class BorrowedWaitHandle : WaitHandle {
    /// <summary>Initializes a new instance of the <see cref="BorrowedWaitHandle"/> class over
    /// <paramref name="handle"/>.</summary>
    /// <param name="handle">The native handle; must stay open while the wrapper is waited on.</param>
    /// <exception cref="ArgumentException"><paramref name="handle"/> is zero.</exception>
    public BorrowedWaitHandle(nint handle) {
        if (handle == 0) { throw new ArgumentException(message: "A borrowed wait handle wraps an open native handle.", paramName: nameof(handle)); }
        SafeWaitHandle = new SafeWaitHandle(handle, false);
    }
}
