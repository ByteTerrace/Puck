using System.Globalization;

namespace Puck.Abstractions.Gpu;

/// <summary>
/// The operator's creation faults for the devices a host creates: which creation of each <see cref="GpuCreationKind"/>
/// fails, and how many of each kind have been made since the faults were last disarmed. A backend wraps the services it
/// creates with its context through <see cref="GpuCreationDoor.Wrap"/>, so every creation of a counted kind passes through here first;
/// an armed creation throws <see cref="GpuCreationFaultException"/> instead of reaching the device, and nothing is
/// created. It also holds one armed device loss: a GPU host counts each frame it produces here
/// (<see cref="ThrowIfLossDue"/>), and the armed frame throws <see cref="DeviceLostException"/> inside the frame body
/// its device-loss policy guards. And it holds one armed recording fault: a render node counts each frame recording it
/// begins here (<see cref="TakeRecordingDue"/>), and the armed recording throws
/// <see cref="GpuRecordingFaultException"/> partway through its command list, so the node's handling of a failed record
/// job can be exercised on a healthy device. Only the <c>gpu.faults</c> console verb, which answers the operator alone,
/// arms it, so a world document can never reach it.
/// <para>
/// Each kind holds at most one armed fault, counted from the moment it is armed, and a fault fires exactly once. The
/// counts are creation calls, the failed one included, in the order the calls arrive: deterministic by count alone,
/// with no randomness and no clock. One instance serves every device a host creates, and is safe to call from any
/// thread.
/// </para>
/// </summary>
public sealed class GpuCreationFaults {
    /// <summary>The refusal code every <see cref="GpuCreationFaultException"/> message starts with.</summary>
    public const string RefusalCode = "GPU_CREATION_FAULT";

    private const int KindCount = (((int)GpuCreationKind.TimestampPool) + 1);

    private static readonly string[] KindNames = ["pipeline", "buffer", "image", "render-pass", "framebuffer", "shader-module", "command-pool", "bindings-pool", "timestamp-pool"];

    /// <summary>The refusal code every armed device loss's <see cref="DeviceLostException"/> message starts with.</summary>
    public const string LossRefusalCode = "GPU_DEVICE_LOSS_FAULT";
    /// <summary>The refusal code every armed recording fault's <see cref="GpuRecordingFaultException"/> message starts
    /// with.</summary>
    public const string RecordingRefusalCode = "GPU_RECORDING_FAULT";

    // Per kind: the one-based creation number the armed fault fails, or zero when none is armed.
    private readonly long[] m_armed = new long[KindCount];
    private readonly Lock m_gate = new();
    private readonly long[] m_seen = new long[KindCount];

    // Frames counted since the last disarm, and the one-based frame the armed loss fires on, or zero.
    private long m_framesSeen;
    private long m_lossArmed;
    private bool m_lossRemoves;
    // Recordings counted since the last disarm, and the one-based recording the armed fault fails, or zero.
    private long m_recordingsSeen;
    private long m_recordingArmed;
    private long m_revision;

    /// <summary>Gets every kind, in declaration order.</summary>
    public static ReadOnlySpan<GpuCreationKind> Kinds => [
        GpuCreationKind.Pipeline,
        GpuCreationKind.Buffer,
        GpuCreationKind.Image,
        GpuCreationKind.RenderPass,
        GpuCreationKind.Framebuffer,
        GpuCreationKind.ShaderModule,
        GpuCreationKind.CommandPool,
        GpuCreationKind.BindingsPool,
        GpuCreationKind.TimestampPool,
    ];

    /// <summary>Returns a kind's one spelling: <c>pipeline</c>, <c>buffer</c>, <c>image</c>, <c>render-pass</c>,
    /// <c>framebuffer</c>, <c>shader-module</c>, <c>command-pool</c> <c>bindings-pool</c> or <c>timestamp-pool</c>.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The kind's name.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a declared kind.</exception>
    public static string NameOf(GpuCreationKind kind) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            other: KindCount,
            value: ((int)kind)
        );

        return KindNames[((int)kind)];
    }
    /// <summary>Reads a kind from its one spelling (<see cref="NameOf"/>), ordinally.</summary>
    /// <param name="name">The spelled kind.</param>
    /// <param name="kind">The kind named, or <see cref="GpuCreationKind.Pipeline"/> when none is.</param>
    /// <returns><see langword="true"/> when <paramref name="name"/> names a kind.</returns>
    public static bool TryParseKind(ReadOnlySpan<char> name, out GpuCreationKind kind) {
        for (var index = 0; (index < KindCount); index++) {
            if (name.SequenceEqual(other: KindNames[index])) {
                kind = ((GpuCreationKind)index);

                return true;
            }
        }

        kind = default;

        return false;
    }
    /// <summary>Arms the <paramref name="nth"/> creation of <paramref name="kind"/> from now to fail, replacing any
    /// fault already armed for that kind.</summary>
    /// <param name="kind">The kind whose creation fails.</param>
    /// <param name="nth">The one-based number, counted from now, of the creation that fails: 1 fails the next.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="kind"/> is not a declared kind, or
    /// <paramref name="nth"/> is less than 1.</exception>
    public void Arm(GpuCreationKind kind, int nth = 1) {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            other: KindCount,
            value: ((int)kind)
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: nth
        );

        lock (m_gate) {
            m_armed[((int)kind)] = (m_seen[((int)kind)] + nth);
            m_revision++;
        }
    }
    /// <summary>Arms a device loss on the <paramref name="nth"/> frame a GPU host produces from now, replacing any loss
    /// already armed: the host's frame throws <see cref="DeviceLostException"/> (<see cref="ThrowIfLossDue"/>) and
    /// recovers through its device-loss policy exactly as from a real loss, on a device that is still healthy.
    /// <para>With <paramref name="remove"/>, the frame removes the device for real instead, through the backend's
    /// <see cref="IGpuDeviceRemoval"/>, and throws nothing itself: the frame's own GPU calls then fail as a removed
    /// device's do, and the backend writes its removal record (Direct3D 12's DRED) as it recovers. A backend that cannot
    /// remove its device loses it as the synthetic loss does, and the loss's message says so.</para></summary>
    /// <param name="nth">The one-based number, counted from now, of the frame that loses the device: 1 loses the
    /// next.</param>
    /// <param name="remove">Whether the frame removes the device for real.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nth"/> is less than 1.</exception>
    public void ArmLoss(int nth = 1, bool remove = false) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: nth
        );

        lock (m_gate) {
            m_lossArmed = (m_framesSeen + nth);
            m_lossRemoves = remove;
            m_revision++;
        }
    }
    /// <summary>Clears every armed fault, the armed loss, every kind's count of creations seen and the count of frames
    /// seen.</summary>
    public void Disarm() {
        lock (m_gate) {
            Array.Clear(array: m_armed);
            Array.Clear(array: m_seen);
            m_framesSeen = 0L;
            m_lossArmed = 0L;
            m_lossRemoves = false;
            m_recordingsSeen = 0L;
            m_recordingArmed = 0L;
            m_revision++;
        }
    }
    /// <summary>Arms the <paramref name="nth"/> frame recording a render node begins from now to fail partway through
    /// its command list, replacing any recording fault already armed.</summary>
    /// <param name="nth">The one-based number, counted from now, of the recording that fails: 1 fails the next.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nth"/> is less than 1.</exception>
    public void ArmRecording(int nth = 1) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: nth
        );

        lock (m_gate) {
            m_recordingArmed = (m_recordingsSeen + nth);
            m_revision++;
        }
    }
    /// <summary>Counts one frame recording a render node is about to record, and returns its number when it is the armed
    /// one, clearing the fault as it fires. A node takes its count as it prepares the recording, on the frame thread in
    /// the order the frame schedules its nodes, however many recordings then run side by side, so the recording a fault
    /// fails depends on the count alone; the node throws <see cref="GpuRecordingFaultException"/> partway through that
    /// recording.</summary>
    /// <returns>The recording's one-based number among those counted since the faults were last disarmed, when it is
    /// the one the armed fault fails; otherwise zero.</returns>
    public long TakeRecordingDue() {
        lock (m_gate) {
            var seen = ++m_recordingsSeen;

            if (seen != m_recordingArmed) { return 0L; }
            m_recordingArmed = 0L;
            m_revision++;

            return seen;
        }
    }
    /// <summary>Reads how many recordings remain before the armed recording fault fires.</summary>
    /// <param name="remaining">The one-based number, counted from now, of the recording that fails: 1 is the next; zero
    /// when none is armed.</param>
    /// <returns><see langword="true"/> when a recording fault is armed.</returns>
    public bool TryGetArmedRecording(out long remaining) {
        lock (m_gate) {
            remaining = ((m_recordingArmed == 0L) ? 0L : (m_recordingArmed - m_recordingsSeen));

            return (m_recordingArmed != 0L);
        }
    }

    /// <summary>Gets how many frame recordings render nodes have counted since the faults were last disarmed.</summary>
    public long RecordingsSeen {
        get {
            lock (m_gate) {
                return m_recordingsSeen;
            }
        }
    }

    /// <summary>Counts one frame a GPU host is about to produce, and throws when it is the frame the armed loss fires
    /// on, clearing the loss as it fires. A host calls this once per frame, inside the frame body its device-loss
    /// policy guards.</summary>
    /// <exception cref="DeviceLostException">This is the frame the armed loss fires on, and the loss is synthetic.</exception>
    public void ThrowIfLossDue() =>
        ThrowIfLossDue<object?>(
            removal: static _ => null,
            state: null
        );
    /// <summary>Counts one frame a GPU host is about to produce, and acts when it is the frame the armed loss fires on,
    /// clearing the loss as it fires: an armed removal removes the device through <paramref name="removal"/>'s answer,
    /// and a synthetic loss, or a removal the backend cannot make, throws. A host calls this once per frame, inside the
    /// frame body its device-loss policy guards.</summary>
    /// <typeparam name="TState">The type of the state <paramref name="removal"/> reads.</typeparam>
    /// <param name="state">The state <paramref name="removal"/> reads, such as the host's context.</param>
    /// <param name="removal">Resolves the backend's removal, or <see langword="null"/> when it has none; called only on
    /// the frame an armed removal fires.</param>
    /// <exception cref="DeviceLostException">This is the frame the armed loss fires on, and the loss is synthetic or the
    /// device could not be removed.</exception>
    public void ThrowIfLossDue<TState>(TState state, Func<TState, IGpuDeviceRemoval?> removal) {
        ArgumentNullException.ThrowIfNull(removal);

        long fired;
        bool removes;

        lock (m_gate) {
            var seen = ++m_framesSeen;

            if (m_lossArmed != seen) {
                return;
            }

            m_lossArmed = 0L;
            removes = m_lossRemoves;
            m_lossRemoves = false;
            m_revision++;
            fired = seen;
        }

        if (removes && (removal(state)?.RemoveDevice() ?? false)) {
            return;
        }

        throw new DeviceLostException(message: (removes
            ? string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"{LossRefusalCode}: gpu.faults could not remove the device on frame {fired}, counted since the faults were last disarmed, because its backend has no removal; it lost the device instead."
            )
            : string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $"{LossRefusalCode}: gpu.faults lost the device on frame {fired}, counted since the faults were last disarmed."
            )));
    }
    /// <summary>Reads how many frames remain before the armed loss fires.</summary>
    /// <param name="remaining">The one-based number, counted from now, of the frame that loses the device: 1 is the
    /// next; zero when none is armed.</param>
    /// <param name="removes">Whether the armed loss removes the device for real (<see cref="ArmLoss"/>).</param>
    /// <returns><see langword="true"/> when a loss is armed.</returns>
    public bool TryGetArmedLoss(out long remaining, out bool removes) {
        lock (m_gate) {
            remaining = ((m_lossArmed == 0L)
                ? 0L
                : (m_lossArmed - m_framesSeen)
            );
            removes = ((m_lossArmed != 0L) && m_lossRemoves);

            return (m_lossArmed != 0L);
        }
    }

    /// <summary>Gets how many frames GPU hosts have counted since the faults were last disarmed.</summary>
    public long FramesSeen {
        get {
            lock (m_gate) {
                return m_framesSeen;
            }
        }
    }
    /// <summary>Gets a number that changes whenever the faults do: an arm, a disarm, or a fault or loss that fires and
    /// clears. A consumer that stays refused until one of its recorded inputs changes records this as one of them, so
    /// the operator's arming or clearing of a fault is a change it retries on.</summary>
    public long Revision {
        get {
            lock (m_gate) {
                return m_revision;
            }
        }
    }

    // Counts one creation of the kind and throws when it is the armed one, clearing the fault as it fires. A decorator
    // calls this before it forwards the creation.
    internal void Enter(GpuCreationKind kind) {
        long fired;

        lock (m_gate) {
            var seen = ++m_seen[((int)kind)];

            if (m_armed[((int)kind)] != seen) {
                return;
            }

            m_armed[((int)kind)] = 0L;
            m_revision++;
            fired = seen;
        }

        throw new GpuCreationFaultException(
            creation: fired,
            kind: kind
        );
    }

    /// <summary>Reads how many creations of <paramref name="kind"/> remain before its armed fault fires.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="remaining">The one-based number, counted from now, of the creation that fails: 1 is the next;
    /// zero when none is armed.</param>
    /// <returns><see langword="true"/> when a fault is armed for <paramref name="kind"/>.</returns>
    public bool TryGetArmed(GpuCreationKind kind, out long remaining) {
        lock (m_gate) {
            var armed = m_armed[((int)kind)];

            remaining = ((armed == 0L)
                ? 0L
                : (armed - m_seen[((int)kind)])
            );

            return (armed != 0L);
        }
    }
    /// <summary>Gets how many creations of <paramref name="kind"/> have been attempted since the faults were last
    /// disarmed, failed ones included.</summary>
    /// <param name="kind">The kind.</param>
    /// <returns>The count.</returns>
    public long SeenOf(GpuCreationKind kind) {
        lock (m_gate) {
            return m_seen[((int)kind)];
        }
    }
}
