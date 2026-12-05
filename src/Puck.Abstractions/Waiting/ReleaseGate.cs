namespace Puck.Abstractions.Waiting;

/// <summary>
/// The holders of something one releaser frees while other threads may still be using it, such as a native device a
/// creation on another thread calls into: a holder enters before its first use and leaves after its last, and the
/// releaser closes the gate before it frees anything, which refuses every later entry and waits until the holders already
/// inside have left. A holder therefore either finds the thing standing for as long as it holds, or is refused and never
/// touches it.
/// <para>
/// The gate can open again (<see cref="Open"/>) once the releaser has put a replacement in place, as a device recreated
/// in place after a loss is. A holder that enters after that reads the replacement; one refused while the gate was closed
/// answers its caller by its own rule.
/// </para>
/// <para>
/// <see cref="Close"/> never returns while a holder is inside, since the holder's use cannot be stopped and the free would
/// be a use after free: each <see cref="WaitDeadline.SynchronousBudget"/> it outlasts is written to the diagnostics with
/// the gate's reason and the holders still inside, and the wait goes on. A holder must not wait, while it holds, for
/// anything the releaser holds while it closes, and a thread that holds must not close the gate itself; either waits
/// forever, named each budget. An entry never waits: a holder entering a closed gate, a nested one included, is refused
/// at once.
/// </para>
/// <para>
/// Entering and leaving take no lock: the gate is one word, whose top bit says it is closed and whose other bits count the
/// holders inside, so a hold costs two interlocked operations and a door may hold around every call it makes into the
/// device. Only the releaser's wait, and the last holder to leave a closed gate, take the monitor.
/// </para>
/// </summary>
/// <param name="reason">What the releaser waits for when it closes, such as a device's creations.</param>
/// <param name="open">Whether holders may enter from the start; a gate whose thing does not stand yet starts closed.</param>
public sealed class ReleaseGate(WaitReason reason, bool open) {
    // The word's top bit: set while the gate is closed. The other bits count the holders inside.
    private const int ClosedBit = int.MinValue;
    private const int HolderBits = int.MaxValue;

    // A monitor rather than a System.Threading.Lock, which has no Monitor.Wait; taken only by the releaser's wait and the
    // last holder to leave a closed gate.
    private readonly object m_gate = new();

    private int m_state = (open ? 0 : ClosedBit);

    /// <summary>Gets how many holders are inside.</summary>
    public int Holders => (Volatile.Read(location: ref m_state) & HolderBits);
    /// <summary>Gets whether holders may enter.</summary>
    public bool IsOpen => (Volatile.Read(location: ref m_state) >= 0);

    /// <summary>Enters as a holder unless the gate is closed; never waits.</summary>
    /// <param name="hold">The hold, which the holder disposes exactly once, after its last use; default when refused.</param>
    /// <returns><see langword="true"/> when the holder entered; <see langword="false"/> when the gate is closed, in which
    /// case the holder must not use what the gate guards.</returns>
    public bool TryEnter(out Hold hold) {
        var state = Volatile.Read(location: ref m_state);

        while (true) {
            if (state < 0) {
                hold = default;

                return false;
            }

            var seen = Interlocked.CompareExchange(comparand: state, location1: ref m_state, value: (state + 1));

            if (seen == state) {
                hold = new Hold(gate: this);

                return true;
            }

            state = seen;
        }
    }
    /// <summary>Lets holders enter again, once what the gate guards stands.</summary>
    public void Open() => _ = Interlocked.And(location1: ref m_state, value: HolderBits);
    /// <summary>Refuses every later entry and waits until every holder inside has left, however long that takes. Closing a
    /// closed gate waits the same way and returns at once when no holder is inside.</summary>
    public void Close() {
        _ = Interlocked.Or(location1: ref m_state, value: ClosedBit);

        lock (m_gate) {
            var deadline = WaitDeadline.Synchronous();

            // The last holder to leave pulses under the monitor, so a leave after this test wakes the wait below.
            while (Holders > 0) {
                if ((HostWaits.OnCondition(deadline: deadline, monitor: m_gate, reason: in reason) == WaitOutcome.DeadlinePassed) && (Holders > 0)) {
                    EngineDiagnostics.For(source: "Puck.Abstractions")?.WriteLine(value: $"[{reason.Subsystem}: a release has waited {WaitDeadline.SynchronousBudget.TotalSeconds:0} s more for {Holders} holder(s) to leave ({reason.WaitsFor}); waiting on]");
                    deadline = WaitDeadline.Synchronous();
                }
            }
        }
    }

    private void Exit() {
        var state = Volatile.Read(location: ref m_state);

        while (true) {
            if ((state & HolderBits) == 0) {
                throw new InvalidOperationException(message: $"A hold on a release gate ({reason}) was left twice.");
            }

            var seen = Interlocked.CompareExchange(comparand: state, location1: ref m_state, value: (state - 1));

            if (seen == state) {
                break;
            }

            state = seen;
        }
        // The last holder to leave a closed gate wakes its releaser.
        if ((state - 1) == ClosedBit) {
            lock (m_gate) {
                Monitor.PulseAll(obj: m_gate);
            }
        }
    }

    /// <summary>One holder's place inside a <see cref="ReleaseGate"/>, left by disposing it once. The default value holds
    /// nothing and leaves nothing.</summary>
    public readonly struct Hold : IDisposable {
        private readonly ReleaseGate? m_gate;

        internal Hold(ReleaseGate gate) => m_gate = gate;

        /// <summary>Leaves the gate; the last holder to leave a closed gate wakes its releaser.</summary>
        /// <exception cref="InvalidOperationException">More holds were left than entered.</exception>
        public void Dispose() => m_gate?.Exit();
    }
}
