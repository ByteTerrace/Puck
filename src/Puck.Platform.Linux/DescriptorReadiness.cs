using System.Runtime.InteropServices;
using System.Threading.Tasks.Sources;
using Puck.Platform.Linux.Interop;

namespace Puck.Platform.Linux;

/// <summary>
/// One thread that waits in <c>poll</c> on every controller descriptor with a pending read (<c>hidraw</c> and evdev alike) and completes each
/// read's <see cref="DescriptorReadiness"/> when its descriptor turns readable, so idle controllers hold no thread
/// apiece. An <c>eventfd</c> wakes the wait when the set of armed descriptors changes.
/// </summary>
internal sealed class DescriptorPollLoop {
    private readonly Lock m_gate = new();
    private readonly List<DescriptorReadiness> m_armed = [];
    private int m_wakeDescriptor = -1;

    /// <summary>Adds <paramref name="readiness"/> to the wait set.</summary>
    /// <param name="readiness">The armed read.</param>
    [OffPool(reason: OffPoolReason.Io)]
    public void Arm(DescriptorReadiness readiness) {
        lock (m_gate) {
            if (m_wakeDescriptor < 0) {
                m_wakeDescriptor = Libc.EventDescriptor(initialValue: 0, flags: (Libc.EventCloseOnExec | Libc.EventNonBlocking));

                if (m_wakeDescriptor < 0) {
                    throw new IOException(message: $"eventfd failed (errno {Marshal.GetLastPInvokeError()})");
                }

                new Thread(start: Run) { IsBackground = true, Name = "Puck gamepad poll" }.Start();
            }

            m_armed.Add(item: readiness);
        }

        Wake();
    }
    /// <summary>Removes <paramref name="readiness"/> from the wait set if it is still there.</summary>
    /// <param name="readiness">The read to withdraw.</param>
    /// <returns><see langword="true"/> if it was armed.</returns>
    public bool Disarm(DescriptorReadiness readiness) {
        bool removed;

        lock (m_gate) {
            removed = m_armed.Remove(item: readiness);
        }

        if (removed) {
            Wake();
        }

        return removed;
    }

    private unsafe void Wake() {
        var one = 1UL;

        _ = Libc.Write(descriptor: m_wakeDescriptor, buffer: (byte*)&one, count: sizeof(ulong));
    }
    private unsafe void Run() {
        var descriptors = new Libc.PollDescriptor[8];
        var waiting = new List<DescriptorReadiness>();

        while (true) {
            int count;

            lock (m_gate) {
                waiting.Clear();
                waiting.AddRange(collection: m_armed);
                count = (1 + waiting.Count);

                if (descriptors.Length < count) {
                    descriptors = new Libc.PollDescriptor[count * 2];
                }

                descriptors[0] = new Libc.PollDescriptor { Descriptor = m_wakeDescriptor, Events = Libc.PollIn };

                for (var index = 0; index < waiting.Count; ++index) {
                    descriptors[index + 1] = new Libc.PollDescriptor { Descriptor = waiting[index].Descriptor, Events = Libc.PollIn };
                }
            }

            int ready;

            fixed (Libc.PollDescriptor* pointer = descriptors) {
                ready = Libc.Poll(descriptors: pointer, count: (nuint)count, timeoutMilliseconds: -1);
            }

            if (ready <= 0) {
                continue; // EINTR
            }

            if (descriptors[0].ReturnedEvents != 0) {
                var drained = 0UL;

                _ = Libc.Read(descriptor: m_wakeDescriptor, buffer: (byte*)&drained, count: sizeof(ulong));
            }

            // Readable, hung up or invalid all complete the wait: the read that follows reports which.
            for (var index = 0; index < waiting.Count; ++index) {
                if ((descriptors[index + 1].ReturnedEvents != 0) && Disarm(readiness: waiting[index])) {
                    waiting[index].Signal();
                }
            }
        }
    }
}

/// <summary>
/// The reusable wait of one descriptor's reads: armed when a non-blocking read finds no report,
/// completed by <see cref="DescriptorPollLoop"/> or by cancellation. One read at a time, as the gamepad I/O loop issues
/// them; it allocates nothing per wait.
/// </summary>
internal sealed class DescriptorReadiness(DescriptorPollLoop loop, int descriptor) : IValueTaskSource {
    private const int Idle = 0;
    private const int Armed = 1;

    private ManualResetValueTaskSourceCore<bool> m_core = new() { RunContinuationsAsynchronously = true };
    private CancellationTokenRegistration m_registration;
    private int m_state = Idle;

    /// <summary>Gets the descriptor waited on.</summary>
    public int Descriptor { get; } = descriptor;

    /// <summary>Waits until the descriptor is readable or <paramref name="cancellationToken"/> is cancelled.</summary>
    /// <param name="cancellationToken">The token that ends the wait with <see cref="OperationCanceledException"/>.</param>
    /// <returns>The wait.</returns>
    public ValueTask WaitAsync(CancellationToken cancellationToken) {
        m_core.Reset();
        Volatile.Write(location: ref m_state, value: Armed);
        // Registered before arming so GetResult always disposes this wait's registration; a token already
        // cancelled fails the wait here and it is never armed.
        m_registration = cancellationToken.UnsafeRegister(
            callback: static (state, token) => ((DescriptorReadiness)state!).Fail(exception: new OperationCanceledException(token)),
            state: this
        );

        if (Volatile.Read(location: ref m_state) == Armed) {
            loop.Arm(readiness: this);
        }

        return new ValueTask(source: this, token: m_core.Version);
    }
    /// <summary>Ends a pending wait because the device is closing.</summary>
    public void Abort() => Fail(exception: new ObjectDisposedException(objectName: nameof(DescriptorReadiness)));

    /// <summary>Completes the wait as readable.</summary>
    internal void Signal() {
        if (Interlocked.CompareExchange(location1: ref m_state, value: Idle, comparand: Armed) == Armed) {
            m_core.SetResult(result: true);
        }
    }

    private void Fail(Exception exception) {
        if (Interlocked.CompareExchange(location1: ref m_state, value: Idle, comparand: Armed) == Armed) {
            _ = loop.Disarm(readiness: this);
            m_core.SetException(error: exception);
        }
    }

    void IValueTaskSource.GetResult(short token) {
        m_registration.Dispose();
        m_core.GetResult(token: token);
    }
    ValueTaskSourceStatus IValueTaskSource.GetStatus(short token) => m_core.GetStatus(token: token);
    void IValueTaskSource.OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags) => m_core.OnCompleted(
        continuation: continuation,
        flags: flags,
        state: state,
        token: token
    );
}
