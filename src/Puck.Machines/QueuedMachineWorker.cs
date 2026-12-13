using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Puck.Abstractions.Machines;
using Puck.Abstractions.Waiting;
using Puck.Abstractions.Sources;
using Puck.Maths;

namespace Puck.Machines;

/// <summary>
/// The machine-neutral queued-host substrate: one machine-owning worker thread executes exact tick/input segments in FIFO
/// order (<see cref="MachineSegment"/>) and puts every native frame the machine completes into a short queue, each
/// stamped with the host clock position it completed at. A host wraps this around an
/// <see cref="IQueuedMachineCore"/> and forwards the neutral <see cref="IMachineRuntime"/>/<see cref="IQueuedMachineRuntime"/>
/// surface to it; every machine family's host is a thin adapter over this one component.
/// <para>
/// The generic <see cref="Step"/> remains synchronous (submit-and-drain); hosts that recognize the queued capability use
/// <see cref="Submit"/> to keep commercial-ROM CPU work off their simulation/render pump while the pending-segment window
/// has capacity. A full window blocks the producer until one exact segment completes rather than dropping or coalescing
/// authoritative history. A consumer copies a complete frame under the frame lock, the newest
/// (<see cref="WriteFrame(Span{byte})"/>) or the one due at the position its display presents
/// (<see cref="WriteFrame(Span{byte}, ulong, long)"/>); the worker holds that lock only to publish a frame it has finished
/// writing. Which frame a consumer takes, and whether any does, never reaches the machine. The save-flush debounce keys
/// on native-frame transitions, so the interval means native ~59.73 Hz frames regardless of submission cadence.
/// </para>
/// <para>
/// A worker can also LEND its core to a <see cref="LinkedMachineGroup"/> for the life of a cable link
/// (<see cref="LendCore"/>/<see cref="ReturnCore"/>). A lent worker has no execution thread: the link steps the whole
/// group through one deterministic interleave and calls <see cref="PublishLentStep"/> per member, so this worker's
/// framebuffer, audio ring, feedback, and step count stay live for every consumer while <see cref="Step"/> and
/// <see cref="Submit"/> refuse work and the peek/poke/reconfigure/flush seams marshal onto the link's thread.
/// </para>
/// </summary>
public sealed class QueuedMachineWorker : IDisposable {
    /// <summary>The finite number of exact tick and input segments a queued machine accepts before its producer
    /// backpressures, unless a caller asks for another window. It bounds segments, not wall-clock time.</summary>
    public const int DefaultMaximumPendingSteps = 8;

    // ~5 seconds at 59.73 fps between battery-save disk writes while dirty; counted in native frames, not work items.
    private const int SaveFlushIntervalFrames = 300;
    // The complete frames the queue holds. A display runs one segment behind the newest (it interpolates toward the
    // latest tick), so the frames of two segments are live at once; the rest absorbs a display hitch. A frame the queue
    // drops is one no display asked for while it was due.
    private const int FrameQueueLength = 6;

    private readonly int m_audioSampleRate;
    private readonly int m_frameByteLength;
    // The region layout WriteFrame writes: one plane of tightly packed RGBA8 rows.
    private readonly ImageSourceUploadHeader m_header;
    private readonly int m_height;
    private readonly QueuedWorkerLifecycle<WorkItem> m_lifecycle;
    private readonly int m_maximumPendingSteps;
    private readonly int m_width;
    private readonly string m_workerName;

    // One emulated second of stereo frames, empty while detached. Guarded by m_audioLock: the worker thread pushes and a
    // consumer reads from any thread.
    private StereoSampleRing m_audioRing;
    private long m_checkpointCompletedSteps;
    private long m_nativeFrameIndex;
    /// <summary>Gets native progress at the latest worker publication.</summary>
    public long NativeFrameIndex => Interlocked.Read(ref m_nativeFrameIndex);
    private IQueuedMachineCore? m_core;
    // The host tick-to-cycle phase: the remainder each engine-tick budget carries into the next conversion.
    private RationalRateAccumulator m_cyclePhase;
    private int m_disposed;
    private Vector3 m_emittedLight;
    // The frame queue: a ring whose newest published slot is m_frameHead and which holds m_frameCount published slots,
    // newest to oldest going backward. Guarded by m_frameLock. The slot after the head is never published, so the
    // producing thread writes pixels into it without the lock.
    private readonly FrameSlot[] m_frames = new FrameSlot[FrameQueueLength];
    private int m_frameCount;
    private int m_frameHead;
    private long m_frameVersion;
    private long m_shownFrame;
    private long m_shownFrames;
    // Half the attached core's native frame period, in engine ticks: how far a display is kept in sequence.
    private ulong m_frameSlackTicks = (FixedTickConversion.TicksPerSecond / 120UL);
    // Reference execution: whole segments, the image held at a segment's end held from its start.
    private volatile bool m_dividesSegments = true;
    // The part in flight, on whichever thread steps the core (this worker's, or a link's while lent): the cycle count
    // the frame being drawn completes at, the cycle count and native frame the newest staged frame was copied at, and
    // the native frame of the last save flush.
    private long m_flushNativeFrame;
    private long m_partFrameEnd;
    private long m_stagedCycle;
    private long m_stagedNativeFrame;
    private IMachineCoreLender? m_lender;
    // Volatile: set under m_lifecycleLock, but read (IsLent, TryRunOnLink, the lending link's own ReturnCore/publish
    // calls) from the link thread and any caller thread without it, so a plain bool would let a reader observe a lend
    // that already ended.
    private volatile bool m_lent;
    private float m_motorLevel;
    private MachineTimeTravel<MachinePads>? m_timeTravel;

    private static readonly Vector128<byte> RepackShuffle = Vector128.Create(
        e0: ((byte)2),
        e1: 1,
        e10: 8,
        e11: 11,
        e12: 14,
        e13: 13,
        e14: 12,
        e15: 15,
        e2: 0,
        e3: 3,
        e4: 6,
        e5: 5,
        e6: 4,
        e7: 7,
        e8: 10,
        e9: 9
    );
    private static readonly Vector128<byte> RepackAlpha = Vector128.Create(value: 0xFF000000u).AsByte();
    private static readonly WaitReason CheckpointWait = new(Subsystem: "machines", WaitsFor: "the worker to reach a checkpoint barrier");
    private static readonly WaitReason WorkerExitWait = new(Subsystem: "machines", WaitsFor: "a stopping worker thread to exit");
    private readonly Lock m_frameLock = new();
    [HeldAcrossWaits(reason: "load, eject, lend, a restore and disposal serialise under it and drain the worker; the worker's own work items never take it, and a lender's teardown reaches ReturnCore, which leaves on m_lent before the lock")]
    private readonly Lock m_lifecycleLock = new();
    private readonly Lock m_audioLock = new();

    /// <summary>Creates a worker sized for a fixed native framebuffer, staging an opaque black frame until a core is
    /// attached.</summary>
    /// <param name="width">The native framebuffer width in pixels.</param>
    /// <param name="height">The native framebuffer height in pixels.</param>
    /// <param name="maximumPendingSteps">The finite number of accepted-but-incomplete segments before the producer
    /// backpressures.</param>
    /// <param name="workerName">The background worker thread's diagnostic name.</param>
    /// <param name="audioSampleRate">The audio output rate in frames per emulated second the neutral
    /// <see cref="IAudioMachine"/> surface reports, or 0 (the default) when no consumer wants audio — a worker built
    /// with 0 never asks the attached core to synthesize audio, so it costs nothing. Fixed for the worker's lifetime,
    /// mirroring how a host opens (or does not open) a speaker device once at construction.</param>
    public QueuedMachineWorker(int width, int height, int maximumPendingSteps, string workerName, int audioSampleRate = 0) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: width,
            other: 1
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: height,
            other: 1
        );
        ArgumentOutOfRangeException.ThrowIfLessThan(
            value: maximumPendingSteps,
            other: 1
        );
        ArgumentOutOfRangeException.ThrowIfNegative(value: audioSampleRate);
        ArgumentNullException.ThrowIfNull(argument: workerName);

        m_width = width;
        m_height = height;
        m_frameByteLength = ((width * height) * 4);
        m_header = ImageSourceUploadLayout.HeaderOf(
            color: ImageColorEncoding.Srgb,
            format: ImagePixelFormat.R8G8B8A8Unorm,
            height: ((uint)height),
            width: ((uint)width)
        );
        m_maximumPendingSteps = maximumPendingSteps;
        m_audioSampleRate = audioSampleRate;
        m_audioRing.Configure(capacityFrames: audioSampleRate);
        m_workerName = workerName;
        m_lifecycle = new QueuedWorkerLifecycle<WorkItem>(
            maximumPendingSteps: maximumPendingSteps,
            role: "worker",
            workerName: workerName
        );

        for (var slot = 0; (slot < m_frames.Length); ++slot) {
            m_frames[slot] = new FrameSlot(pixels: new byte[m_frameByteLength]);
        }

        StageBlackFrame();
    }

    /// <summary>Gets the worker's configured audio output rate in frames per emulated second — the neutral
    /// <see cref="IAudioMachine.SampleRate"/> surface — or 0 when this worker was built with no audio consumer.</summary>
    public int AudioSampleRate =>
        m_audioSampleRate;
    /// <summary>Gets the number of submissions that waited for capacity since the current core was attached.</summary>
    public long BackpressureEvents =>
        m_lifecycle.BackpressureEvents;
    /// <summary>Gets the number of accepted segments whose emulation has completed.</summary>
    public long CompletedSteps =>
        checked((Interlocked.Read(location: ref m_checkpointCompletedSteps) + m_lifecycle.CompletedSteps));
    /// <summary>Gets the host time the worker thread has spent running segments since the current core was
    /// attached.</summary>
    public TimeSpan StepBusyTime =>
        m_lifecycle.StepBusyTime;
    /// <summary>Gets or sets whether a segment runs in parts that end where a seat's image changes and where the machine
    /// completes a frame (<see cref="MachineSegment"/>), which is the default. <see langword="false"/> is the reference
    /// the parts are held to: whole segments, each holding every seat's last image from its start and staging at most
    /// one frame. The machine ends every segment in the same state either way.</summary>
    public bool DividesSegments {
        get => m_dividesSegments;
        set => m_dividesSegments = value;
    }
    /// <summary>Gets the most frames a second the attached core completes, its native rate rounded up; 60 with no core
    /// attached.</summary>
    public uint FrameRateHz { get; private set; } = 60U;
    /// <summary>Gets the complete frames this worker has put in its queue since it was created.</summary>
    public long StagedFrames {
        get {
            lock (m_frameLock) {
                return m_frameVersion;
            }
        }
    }
    /// <summary>Gets how many times a consumer took a frame other than the one taken before it.</summary>
    public long ShownFrames {
        get {
            lock (m_frameLock) {
                return m_shownFrames;
            }
        }
    }
    /// <summary>Gets the light the framebuffer emits — its average color, normalized 0..1.</summary>
    public Vector3 EmittedLight {
        get {
            lock (m_frameLock) {
                return m_emittedLight;
            }
        }
    }
    /// <summary>Gets a value indicating whether a core is attached.</summary>
    public bool IsAssigned => (m_core is not null);
    /// <summary>Gets a value indicating whether the attached core is lent to a link. A lent worker has no execution
    /// thread of its own: the link steps the core and calls <see cref="PublishLentStep"/> to keep this worker's
    /// framebuffer, audio ring, feedback, and completed-step count current, so every host-facing read stays live while
    /// <see cref="Step"/> and <see cref="Submit"/> refuse work.</summary>
    public bool IsLent => m_lent;
    /// <summary>Gets the finite pending-segment capacity.</summary>
    public int MaximumPendingSteps =>
        m_maximumPendingSteps;
    /// <summary>Gets the attached cartridge's current rumble motor level, 0..1 — the neutral <see cref="IFeedbackMachine"/>
    /// surface, sampled on the worker thread after each completed step and published under the same lock as the
    /// framebuffer. Zero while no core is attached or the loaded cartridge has no rumble hardware.</summary>
    public float MotorLevel {
        get {
            lock (m_frameLock) {
                return m_motorLevel;
            }
        }
    }
    /// <summary>Gets the framebuffer's height, in pixels.</summary>
    public int Height => m_height;
    /// <summary>Gets the framebuffer's width, in pixels.</summary>
    public int Width => m_width;
    /// <summary>Gets the number of accepted segments not yet completed, including one currently executing.</summary>
    public long PendingSteps =>
        m_lifecycle.PendingSteps;
    /// <summary>Gets a worker fault description, or <see langword="null"/> while the queue is healthy.</summary>
    public string? QueueFault =>
        m_lifecycle.Fault;
    /// <summary>Gets a one-instant read of the time-travel state (marshaled onto the worker thread).</summary>
    public TimeTravelStatus TimeTravelStatus =>
        RunTimeTravel(
            arg: 0,
            op: TimeTravelOp.Status
        ).Status;

    // Turns a submission whose synchronous wait ran out into its timeout, as the worker's own Step and Submit do.
    internal static QueuedMachineSubmission RequireSettled(QueuedMachineSubmission outcome) =>
        QueuedWorkerLifecycle<WorkItem>.RequireSettled(outcome: outcome);
    internal void RestoreCheckpoint(QueuedMachineCheckpoint checkpoint) => _ = RunCheckpoint(restore: checkpoint, validateOnly: false);
    // Makes every check a restore of the checkpoint makes, behind the same accepted steps, and applies nothing.
    internal void ValidateCheckpoint(QueuedMachineCheckpoint checkpoint) => _ = RunCheckpoint(restore: checkpoint, validateOnly: true);

    // Stops the worker and disposes the core (a forced final save flush rides its Dispose). A lent core is severed from
    // its link first, so the link never steps a core that is being torn down.
    private void DetachCore() {
        if (m_lent) {
            var lender = m_lender;

            m_lent = false;
            m_lender = null;
            lender?.SeverLink();
        }

        // The stop appends an ordered marker, so the worker drains every already-accepted tick/input and flush item
        // before it acknowledges shutdown (load/eject/dispose never discard deterministic history). The core survives
        // it: lending keeps it, detaching disposes it below.
        m_lifecycle.Stop();

        if (m_timeTravel is { } timeTravel) {
            m_timeTravel = null;
            timeTravel.Dispose();
        }

        if (m_core is { } core) {
            m_core = null;
            core.Dispose();
        }
    }
    // Drains the attached core's own presentation-side ring into the worker's host-readable ring, on the worker
    // thread only — a consumer's ReadAudioSamples call never touches the core. The scratch span is stack-allocated
    // (zero heap allocation, matching the substrate's zero-alloc steady state); looping until a short read handles a
    // segment large enough to have produced more than one scratch's worth since the last drain.
    private void DrainAudio(IQueuedMachineCore core) {
        Span<short> scratch = stackalloc short[512];
        int written;

        do {
            written = core.DrainAudioSamples(destination: scratch);

            if (written > 0) {
                lock (m_audioLock) {
                    m_audioRing.Push(interleaved: scratch[..written]);
                }
            }
        } while (written == scratch.Length);
    }
    private QueuedMachineSubmission EnqueueStep(ulong deltaTicks, in MachinePads input, MachineSeatChange[]? changes, ulong? endTicks, bool forceStage, ref ulong generation, WaitDeadline deadline) {
        if (
            (0 != Volatile.Read(location: ref m_disposed)) ||
            (m_lifecycle.Worker is null) ||
            (0UL == deltaTicks)
        ) {
            return QueuedMachineSubmission.Rejected;
        }

        var clock = m_lifecycle.SegmentEnd(
            deltaTicks: deltaTicks,
            endTicks: endTicks
        );
        var item = WorkItem.Step(changes: changes, clock: clock, deltaTicks: deltaTicks, forceStage: forceStage, input: in input);

        return m_lifecycle.SubmitSegment(in item, clock, forceStage, ref generation, deadline);
    }
    private void ExecuteCheckpoint(IQueuedMachineCore core, CheckpointRequest request) {
        if (request.Restore is { } restore) {
            if (
                (restore.Identity != core.CheckpointIdentity) ||
                (restore.CycleScale != core.CycleRate.Seconds)
            ) {
                request.Error = "machine restore requires matching content, configuration, and clock scale";
                return;
            }
            if (request.ValidateOnly) {
                request.Result = restore;
                return;
            }
            core.RestoreState(
                buffer: restore.CoreState,
                length: restore.CoreState.Length
            );
            m_cyclePhase = new RationalRateAccumulator(phase: checked((long)restore.CycleRemainder));
            // The reported count is this offset plus the steps the lifecycle has run, so a restore over a stepped
            // runtime (a world history rewinding it) lands on the captured count as exactly as a fresh one does.
            Interlocked.Exchange(
                location1: ref m_checkpointCompletedSteps,
                value: checked((restore.CompletedSteps - m_lifecycle.CompletedSteps))
            );
            m_timeTravel!.Reset();
            m_timeTravel.SetFastForward(factor: restore.FastForwardFactor);
            m_timeTravel.SetRunahead(frames: restore.RunaheadFrames);
            ResetAudioRing();
            lock (m_frameLock) { m_motorLevel = core.MotorLevel; }
            RestageMachineFrame(core: core);
            request.Result = restore;
            return;
        }
        var status = m_timeTravel!.GetStatus();

        if (status.RewindEnabled) {
            request.Error = "machine checkpoint cannot yet preserve an enabled rewind history";
            return;
        }
        var bytes = Array.Empty<byte>();
        var length = core.CaptureState(buffer: ref bytes);

        request.Result = new(
            core.CheckpointIdentity,
            bytes[..length],
            ((ulong)m_cyclePhase.Phase),
            core.CycleRate.Seconds,
            CompletedSteps,
            status.FastForwardFactor,
            status.RunaheadFrames
        );
    }
    // Executes one marshaled debug memory access on the worker thread, between steps — so a peek observes a coherent
    // inter-instruction snapshot and a poke never lands mid-instruction or races a load/eject. A poke drops the rewind
    // ring in the SAME work item as the mutation (atomic order, not mutate-then-queue): the poked byte is an unrecorded
    // input the history could no longer reconstruct.
    private void ExecuteMemoryAccess(IQueuedMachineCore core, MemoryRequest request) {
        if (request.HardwareAddress is { } address) {
            request.HardwareResult = ((core is IMachineHardwareAccess hardware)
                ? (request.IsWrite
                    ? hardware.Write(
                        address: address,
                        mode: request.HardwareMode,
                        value: request.HardwareValue
                    )
                    : hardware.Read(
                        address: address,
                        mode: request.HardwareMode
                    ))
                : new(
                    MachineAccessStatus.Unsupported,
                    Reason: "The core does not expose hardware access."
                )
            );
            if (request.Mutated) {
                m_timeTravel?.Reset();
            }
        } else if (request.IsWrite) {
            core.PokeByte(
                address: request.Address,
                value: request.Value
            );
            m_timeTravel?.Reset();
        } else if (request.Block is { } block) {
            core.PeekBytes(
                address: request.Address,
                destination: block
            );
        } else {
            request.Result = core.PeekByte(address: request.Address);
        }
    }
    // Executes one marshaled live-reconfigure on the worker thread, between steps — so the model swap observes a coherent
    // inter-instruction boundary and never lands mid-instruction (Machine.SwitchModel's own contract). A successful swap
    // changes the machine's identity, so the rewind ring's snapshots no longer restore into it: drop the history in the
    // SAME work item as the swap (atomic order), then re-stage the framebuffer so the pane reflects the retarget.
    private void ExecuteReconfigure(IQueuedMachineCore core, ReconfigureRequest request) {
        request.Ok = core.Reconfigure(
            options: request.Options,
            reason: out var reason
        );
        request.Reason = reason;

        if (request.Ok) {
            m_timeTravel?.Reset();
            RestageMachineFrame(core: core);
        }
    }
    // Executes one marshaled time-travel command on the worker thread (single-producer with emulation); a rewind that
    // moved the machine re-stages a fresh framebuffer so the pane reflects the landing.
    private void ExecuteTimeTravel(IQueuedMachineCore core, TimeTravelRequest request) {
        if (m_timeTravel is not { } timeTravel) {
            request.Status = default;
            request.IntResult = 0;

            return;
        }

        switch (request.Op) {
            case TimeTravelOp.SetRewindEnabled:
                timeTravel.SetRewindEnabled(enabled: (request.Arg != 0));
                break;
            case TimeTravelOp.RewindBy:
                request.IntResult = timeTravel.RewindBy(
                    frames: request.Arg,
                    hostAccumulator: out var landedAccumulator
                );

                if (request.IntResult > 0) {
                    // The machine jumped to a past instant: restore the tick-to-cycle accumulator phase that frame was
                    // produced under (atomic with the core, so identical future ticks buy identical budgets — H-04),
                    // clear the host audio ring and republish the motor level from the restored core so no consumer
                    // hears samples or feels rumble from the abandoned future (M-01), then re-stage the landed frame.
                    m_cyclePhase = landedAccumulator;

                    ResetAudioRing();

                    lock (m_frameLock) {
                        m_motorLevel = core.MotorLevel;
                    }

                    RestageMachineFrame(core: core);
                }

                break;
            case TimeTravelOp.SetRunahead:
                timeTravel.SetRunahead(frames: request.Arg);
                break;
            case TimeTravelOp.SetFastForward:
                timeTravel.SetFastForward(factor: request.Arg);
                break;
            case TimeTravelOp.Status:
                break;
        }

        request.Status = timeTravel.GetStatus();
    }
    // Takes the slot the next frame is written into, which no consumer can reach: the one after the head, retired
    // first when the queue is full. A restage abandons every queued frame, since they belong to a timeline the machine
    // left. Pair with PublishFrame.
    private FrameSlot TakeFrameSlot(bool restage) {
        lock (m_frameLock) {
            if (restage) {
                m_frameCount = 0;
            } else if (m_frameCount == m_frames.Length) {
                --m_frameCount;
            }

            return m_frames[((m_frameHead + 1) % m_frames.Length)];
        }
    }
    private void PublishFrame(FrameSlot slot, Vector3 light, ulong stamp) {
        lock (m_frameLock) {
            slot.Light = light;
            slot.Sequence = ++m_frameVersion;
            slot.Stamp = stamp;
            m_frameHead = ((m_frameHead + 1) % m_frames.Length);
            ++m_frameCount;
            m_emittedLight = light;
        }
    }
    // The frame due at a clock position: the newest stamped at or before it, or the oldest held when every one is
    // later. A display that names the frame it shows is kept in sequence instead: it gets the next frame while that one
    // is due within half a frame period either way (m_frameSlackTicks), early when nothing newer is due and late when
    // the frame after it has only just come due, so a display at the machine's rate never repeats one frame and skips
    // the next where its clock and the machine's beat. Call under m_frameLock; the queue always holds a frame.
    private FrameSlot FrameDueLocked(ulong dueTicks, long held) {
        var due = m_frames[m_frameHead];
        FrameSlot? next = null;
        FrameSlot? second = null;
        FrameSlot? shown = null;

        for (var age = (m_frameCount - 1); (age >= 0); --age) {
            var slot = m_frames[(((m_frameHead - age) + m_frames.Length) % m_frames.Length)];

            if (
                (age == (m_frameCount - 1)) ||
                (slot.Stamp <= dueTicks)
            ) {
                due = slot;
            }
            if (slot.Sequence == held) {
                shown = slot;
            } else if (slot.Sequence == (held + 1L)) {
                next = slot;
            } else if (slot.Sequence == (held + 2L)) {
                second = slot;
            }
        }

        if (
            (held <= 0L) ||
            (next is null)
        ) {
            return due;
        }
        if (due.Sequence <= held) {
            // Nothing newer is due: the next frame early when it is nearly due, otherwise the one shown again.
            return (((next.Stamp - dueTicks) <= m_frameSlackTicks)
                ? next
                : (shown ?? due)
            );
        }

        // The next frame is due. Skip it only when the one after it has been due a while.
        return (((second is null) || (second.Sequence > due.Sequence) || ((dueTicks - second.Stamp) < m_frameSlackTicks))
            ? next
            : due
        );
    }
    // Repack the framebuffer's 0x00RRGGBB pixels as opaque R,G,B,A bytes into the reused staging array and compute the
    // average color (the emitted light). One integer Vector128 shuffle+widen pass serves both hosts, bit-exact against the
    // scalar tail: the OR with 0xFF forces every alpha byte regardless of the source high byte, matching the scalar write.
    private static Vector3 RepackFramebuffer(ReadOnlySpan<uint> pixels, byte[] target) {
        var count = pixels.Length;
        var index = 0;
        var sumRed = 0L;
        var sumGreen = 0L;
        var sumBlue = 0L;

        if (
            Vector128.IsHardwareAccelerated &&
            (count >= Vector128<uint>.Count)
        ) {
            var source = MemoryMarshal.Cast<uint, byte>(span: pixels);
            var accumulator = Vector128<uint>.Zero;
            var vectorCount = (count - (count % Vector128<uint>.Count));

            for (; (index < vectorCount); index += Vector128<uint>.Count) {
                var src = Vector128.LoadUnsafe(
                    source: ref MemoryMarshal.GetReference(span: source),
                    elementOffset: ((nuint)(index * 4))
                );
                var packed = Vector128.Shuffle(
                    indices: RepackShuffle,
                    vector: src
                ) | RepackAlpha;

                packed.StoreUnsafe(destination: ref target[(index * 4)]);

                var (widenedLow, widenedHigh) = Vector128.Widen(source: src);
                var partial = (widenedLow + widenedHigh);

                var (channelLow, channelHigh) = Vector128.Widen(source: partial);

                accumulator += (channelLow + channelHigh);
            }

            // Lanes are byte-position sums across the packed quad: lane 0 is blue, lane 1 green, lane 2 red (lane 3 the
            // discarded high byte).
            sumBlue = accumulator[0];
            sumGreen = accumulator[1];
            sumRed = accumulator[2];
        }

        for (; (index < count); ++index) {
            var offset = (index * 4);
            var pixel = pixels[index];
            var red = ((byte)(pixel >> 16));
            var green = ((byte)(pixel >> 8));
            var blue = ((byte)pixel);

            target[offset] = red;
            target[(offset + 1)] = green;
            target[(offset + 2)] = blue;
            target[(offset + 3)] = 0xFF;
            sumRed += red;
            sumGreen += green;
            sumBlue += blue;
        }

        var scale = (1f / (255f * count));

        return new Vector3(
            x: (sumRed * scale),
            y: (sumGreen * scale),
            z: (sumBlue * scale)
        );
    }
    // A restored/freshly loaded core starts a fresh audio stream, exactly like the cores' own LoadState behavior —
    // never replay stale output across a cart swap.
    private void ResetAudioRing() {
        lock (m_audioLock) {
            m_audioRing.Clear();
        }
    }
    /// <summary>Orders a checkpoint capture behind every work item accepted so far and returns without waiting for it:
    /// the answer waits for the worker to run it, on whatever thread calls it, once. The state it captures is the one
    /// the work accepted before this call leaves, whatever is accepted after it, so a caller that keeps stepping the
    /// machine still reads the checkpoint of the moment it asked.</summary>
    /// <returns>The completion that waits for the capture and answers it, or throws as a capture would.</returns>
    internal Func<QueuedMachineCheckpoint> BeginCaptureCheckpoint() => BeginCheckpoint(restore: null, validateOnly: false);
    private QueuedMachineCheckpoint RunCheckpoint(QueuedMachineCheckpoint? restore, bool validateOnly) {
        lock (m_lifecycleLock) {
            // A restore holds the lifecycle lock until it has run, so no load or eject comes between.
            return BeginCheckpoint(restore: restore, validateOnly: validateOnly)();
        }
    }
    // Orders the checkpoint request behind every work item accepted so far and answers the completion that waits for the
    // worker to run it and disposes its handle. A queue that closes or faults after accepting the request sets the
    // handle all the same (QueuedWorkerLifecycle.FaultWith, Stop), so the wait always ends.
    private Func<QueuedMachineCheckpoint> BeginCheckpoint(QueuedMachineCheckpoint? restore, bool validateOnly) {
        lock (m_lifecycleLock) {
            ObjectDisposedException.ThrowIf(
                condition: (m_disposed != 0),
                instance: this
            );
            ThrowIfLent(operation: "checkpoint");
            if (m_core is null) { throw new InvalidOperationException(message: "cannot checkpoint an empty machine"); }
            var request = new CheckpointRequest { Restore = restore, ValidateOnly = validateOnly };
            var completion = new ManualResetEventSlim(initialState: false);

            if (!m_lifecycle.Enqueue(item: new WorkItem(
                Checkpoint: request,
                Completion: completion,
                DeltaTicks: 0,
                ForceFlush: false,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.Checkpoint,
                Memory: null,
                Reconfigure: null,
                TimeTravel: null
            ))) {
                completion.Dispose();
                m_lifecycle.ThrowIfFaulted();
                throw new InvalidOperationException(message: "machine checkpoint barrier is closed");
            }

            return () => {
                // The barrier is the caller's own item on the worker: it settles, however long the worker takes, and the
                // worker runs at the waiter's priority meanwhile.
                using (completion) { m_lifecycle.Settle(completion: completion, reason: in CheckpointWait); }
                m_lifecycle.ThrowIfFaulted();
                if (request.Error is { } error) { throw new InvalidOperationException(message: error); }
                return (request.Result ?? throw new InvalidOperationException(message: "machine checkpoint barrier did not complete"));
            };
        }
    }
    // Marshals one debug memory access onto the worker thread (the single-producer discipline: peek/poke touch the same
    // core arrays/mapper state the worker mutates while stepping, so they must never be driven cross-thread), blocking
    // until it completes between steps. A no-op leaving the default result (peek 0) when no core is attached.
    private void RunMemoryAccess(MemoryRequest request) {
        if (TryRunOnLink(work: () => {
            ExecuteMemoryAccess(
                core: m_core!,
                request: request
            );

            if (request.Mutated) {
                m_lender?.InvalidateLinkHistory();
            }
        })) {
            return;
        }

        if (m_lifecycle.Worker is null) {
            return;
        }

        using var completion = new ManualResetEventSlim(initialState: false);

        _ = m_lifecycle.EnqueueAndWait(item: WorkItem.ForMemory(
            completion: completion,
            request: request
        ));
    }
    // Marshals a time-travel command onto the worker thread (the single-producer discipline: rewind/runahead manipulate
    // machine state and must never be driven cross-thread), blocking until it completes. A no-op returning a default
    // status when no core is attached.
    private TimeTravelRequest RunTimeTravel(TimeTravelOp op, int arg) {
        var request = new TimeTravelRequest { Arg = arg, Op = op };

        if (m_lifecycle.Worker is null) {
            return request;
        }

        using var completion = new ManualResetEventSlim(initialState: false);

        _ = m_lifecycle.EnqueueAndWait(item: WorkItem.ForTimeTravel(
            completion: completion,
            request: request
        ));

        return request;
    }
    private void StageBlackFrame() {
        var slot = TakeFrameSlot(restage: true);

        Array.Clear(array: slot.Pixels);

        for (var offset = 3; (offset < slot.Pixels.Length); offset += 4) {
            slot.Pixels[offset] = 0xFF;
        }

        PublishFrame(
            light: Vector3.Zero,
            slot: slot,
            stamp: 0UL
        );

        lock (m_frameLock) {
            m_motorLevel = 0f;
        }
    }
    // Puts the core's current picture in the queue, stamped with the host clock position it is due at.
    private void StageMachineFrame(IQueuedMachineCore core, ulong stamp, bool restage = false) {
        var slot = TakeFrameSlot(restage: restage);

        m_stagedCycle = core.CycleCount;
        m_stagedNativeFrame = core.NativeFrameIndex;
        Interlocked.Exchange(ref m_nativeFrameIndex, m_stagedNativeFrame);
        // Present the runahead lookahead's framebuffer while it is live and primed; otherwise the authoritative machine's
        // own. The real machine stays the tick-locked audio authority either way.
        var pixels = (((m_timeTravel is { } timeTravel) && timeTravel.TryGetDisplayFramebuffer(framebuffer: out var lookahead))
            ? lookahead
            : core.Framebuffer
        );

        PublishFrame(
            light: RepackFramebuffer(
                pixels: pixels,
                target: slot.Pixels
            ),
            slot: slot,
            stamp: stamp
        );
    }
    // Stages the picture of a machine that jumped (a load, a restore, a rewind, a reconfigure) in place of every queued
    // frame, due at once, and restarts the save-flush interval from where the machine landed.
    private void RestageMachineFrame(IQueuedMachineCore core) {
        m_flushNativeFrame = core.NativeFrameIndex;
        StageMachineFrame(
            core: core,
            restage: true,
            stamp: 0UL
        );
    }
    // Notes where the frame being drawn completes, before a part of a segment runs.
    private void BeginPart(IQueuedMachineCore core) {
        var now = core.CycleCount;
        var toEnd = Math.Max(
            val1: 1L,
            val2: core.CyclesToFrameEnd
        );

        // A core that completes no frame answers a distance no clock reaches.
        m_partFrameEnd = ((toEnd > (long.MaxValue - now))
            ? long.MaxValue
            : (now + toEnd)
        );
    }
    // Stages the frame a part completed, if it completed one. A runahead lookahead advances once a segment, so while
    // one supplies the picture the segment's end stages it instead (CompleteSegment).
    private void CompletePart(IQueuedMachineCore core, ulong stamp, bool presents) {
        if (
            presents &&
            (core.CycleCount >= m_partFrameEnd) &&
            (m_timeTravel is not { RunaheadActive: true })
        ) {
            StageMachineFrame(
                core: core,
                stamp: stamp
            );
        }
    }
    // Publishes what a completed segment leaves besides its frames: the motor level, the audio it synthesized, the
    // native-frame progress, the picture a synchronous step or a runahead lookahead owes, the completed-step count and
    // the native-frame-keyed save flush.
    private void CompleteSegment(IQueuedMachineCore core, ulong clock, bool forceStage, long startedTimestamp) {
        lock (m_frameLock) {
            m_motorLevel = core.MotorLevel;
        }

        // Detached (m_audioSampleRate 0) skips this call entirely rather than draining an always-empty ring: the core
        // never synthesized anything to drain (see ConfigureAudio's zero-cost contract).
        if (m_audioSampleRate > 0) {
            DrainAudio(core: core);
        }

        var nativeFrame = core.NativeFrameIndex;

        Interlocked.Exchange(ref m_nativeFrameIndex, nativeFrame);

        // A synchronous step shows the machine as it stands when the step returns, and a lookahead's picture is new
        // once the authority completed a native frame.
        if (
            (forceStage && (m_stagedCycle != core.CycleCount)) ||
            ((m_timeTravel is { RunaheadActive: true }) && (nativeFrame != m_stagedNativeFrame))
        ) {
            StageMachineFrame(
                core: core,
                stamp: clock
            );
        }

        m_lifecycle.CompleteStep(startedTimestamp: startedTimestamp);

        // The interval means native frames, not submitted work items — one native-frame count that is independent of
        // how many exact segments each frame took.
        if ((nativeFrame - m_flushNativeFrame) >= SaveFlushIntervalFrames) {
            m_flushNativeFrame = nativeFrame;
            core.FlushSave(force: false);
        }
    }
    // A fresh attach resets the queue counters; resuming a returned core keeps them, so a host's step count survives a
    // cable link rather than appearing to reboot the machine. Either way the pending window reopens empty.
    private void StartWorker(IQueuedMachineCore core, bool resetCounters = true) =>
        m_lifecycle.Start(
            body: () => WorkerLoop(core: core),
            resetCounters: resetCounters
        );
    private void ThrowIfLent(string operation) {
        if (m_lent) {
            throw new InvalidOperationException(message: $"The {m_workerName} core is lent to a cable link; sever the link before attempting to {operation} it.");
        }
    }
    // Routes one unit of core-touching work onto the link's execution thread while the core is lent, so it observes the
    // same coherent inter-instruction boundary the worker thread would have given it. Returns false when the core is not
    // lent (the caller falls back to its own worker) or when no core is attached at all.
    private bool TryRunOnLink(Action work) {
        if (
            !m_lent ||
            (m_lender is not { } lender) ||
            (m_core is null)
        ) {
            return false;
        }

        return lender.RunOnLinkThread(work: work);
    }
    private void WorkerLoop(IQueuedMachineCore core) {
        var current = default(WorkItem);

        try {
            while (true) {
                current = m_lifecycle.TakeWork(takenTimestamp: out var takenAt);

                switch (current.Kind) {
                    case WorkKind.Step:
                        var parts = new SegmentParts(
                            core: core,
                            worker: this
                        );
                        var held = MachineSegment.Run(
                            changes: current.Changes,
                            core: core,
                            deltaTicks: current.DeltaTicks,
                            divides: m_dividesSegments,
                            endTicks: current.Clock,
                            input: current.Input,
                            observer: ref parts,
                            phase: ref m_cyclePhase,
                            timeTravel: m_timeTravel
                        );

                        // The persistent lookahead advances only after the authoritative parts finish, so presentation
                        // still exposes one final fast-forward frame while the real machine remains the sole audio source.
                        m_timeTravel?.AdvanceLookahead(predicted: in held);
                        CompleteSegment(
                            clock: current.Clock,
                            core: core,
                            forceStage: current.ForceStage,
                            startedTimestamp: takenAt
                        );

                        break;
                    case WorkKind.Flush:
                        core.FlushSave(force: current.ForceFlush);
                        current.Completion!.Set();
                        break;
                    case WorkKind.TimeTravel:
                        ExecuteTimeTravel(
                            core: core,
                            request: current.TimeTravel!
                        );
                        current.Completion!.Set();
                        break;
                    case WorkKind.Checkpoint:
                        ExecuteCheckpoint(
                            core: core,
                            request: current.Checkpoint!
                        );
                        current.Completion!.Set();
                        break;
                    case WorkKind.Memory:
                        ExecuteMemoryAccess(
                            core: core,
                            request: current.Memory!
                        );
                        current.Completion!.Set();
                        break;
                    case WorkKind.Reconfigure:
                        ExecuteReconfigure(
                            core: core,
                            request: current.Reconfigure!
                        );
                        current.Completion!.Set();
                        break;
                    case WorkKind.Barrier:
                        m_lifecycle.CompleteBarrier(current.BarrierGeneration);
                        break;
                    case WorkKind.Stop:
                        current.Completion!.Set();

                        return;
                }
            }
        } catch (Exception exception) {
            m_lifecycle.FaultWith(
                current: current,
                exception: exception
            );
        }
    }

    /// <summary>Runs a validated hardware access at the worker or coupled-link boundary. Reads are coherent, and
    /// successful state-changing accesses invalidate rewind history in the same work item.</summary>
    /// <param name="address">The provider-owned space, unsigned address, and scalar width.</param>
    /// <param name="mode">The requested inspection, patch, or bus semantics.</param>
    /// <param name="value">A scalar to write, or null for a read.</param>
    /// <returns>Explicit availability and any observed value.</returns>
    public MachineAccessResult AccessHardware(MachineMemoryAddress address, MachineAccessMode mode, ulong? value = null) {
        if (QueueFault is { } beforeFault) {
            return new(
                MachineAccessStatus.Faulted,
                Reason: beforeFault
            );
        }
        var request = new MemoryRequest {
            HardwareAddress = address,
            HardwareMode = mode,
            HardwareValue = value.GetValueOrDefault(),
            IsWrite = value.HasValue,
        };

        RunMemoryAccess(request: request);
        return (((request.HardwareResult.Status == MachineAccessStatus.Unavailable) && (QueueFault is { } fault))
            ? new(
                MachineAccessStatus.Faulted,
                Reason: fault
            )
            : request.HardwareResult
        );
    }
    /// <inheritdoc/>
    public void Dispose() {
        if (0 != Interlocked.Exchange(
            location1: ref m_disposed,
            value: 1
        )) {
            return;
        }

        lock (m_lifecycleLock) {
            DetachCore();
        }
    }
    /// <summary>Detaches the core (draining accepted history and disposing it) and returns the framebuffer to black.</summary>
    public void Eject() {
        lock (m_lifecycleLock) {
            if (m_core is null) {
                return;
            }

            ThrowIfLent(operation: "eject");
            DetachCore();
            StageBlackFrame();
            ResetAudioRing();
        }
    }
    /// <summary>Flushes the attached core's persistent save (through the worker when one is running, so it serializes with
    /// emulation), a no-op when no core is attached.</summary>
    /// <param name="force">When <see langword="true"/>, flush even when only a clock-style change is pending.</param>
    public void FlushSave(bool force = false) {
        if (TryRunOnLink(work: () => m_core!.FlushSave(force: force))) {
            return;
        }

        var worker = m_lifecycle.Worker;

        if (worker is null) {
            m_core?.FlushSave(force: force);

            return;
        }

        using var completion = new ManualResetEventSlim(initialState: false);

        if (m_lifecycle.EnqueueAndWait(item: WorkItem.Flush(
            completion: completion,
            force: force
        ))) {
            m_lifecycle.ThrowIfFaulted();
        } else {
            // A refused flush means the worker is stopping or faulted: its thread exits, and the save waits for that.
            HostWaits.Settle(reason: in WorkerExitWait, source: "Puck.Machines", thread: worker);
            m_core?.FlushSave(force: force);
        }
    }
    /// <summary>Quiesces this worker at a frame boundary and lends its core to a link, which then steps it. The worker
    /// drains every already-accepted segment, joins its execution thread, and drops its own rewind ring (the link owns
    /// coupled time travel for the whole group); the core itself, its battery save, and every published surface stay
    /// this worker's. While lent, <see cref="Step"/> and <see cref="Submit"/> refuse work and the host-facing
    /// peek/poke/reconfigure/flush seams marshal onto the link's thread through <paramref name="lender"/>.</summary>
    /// <param name="lender">The link taking the core.</param>
    /// <returns>The lent core, or <see langword="null"/> when no core is attached.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="lender"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The core is already lent to a link.</exception>
    public IQueuedMachineCore? LendCore(IMachineCoreLender lender) {
        ArgumentNullException.ThrowIfNull(argument: lender);

        lock (m_lifecycleLock) {
            ThrowIfLent(operation: "lend");

            if (m_core is not { } core) {
                return null;
            }

            m_lifecycle.Stop();

            if (m_timeTravel is { } timeTravel) {
                m_timeTravel = null;
                timeTravel.Dispose();
            }

            m_lender = lender;
            m_lent = true;

            return core;
        }
    }
    /// <summary>Attaches a freshly built and booted core: stops any running worker (draining accepted history), disposes
    /// the previous core, stages the new core's first frame, and starts its worker thread.</summary>
    /// <param name="core">The booted core to run. The worker takes ownership and disposes it on the next
    /// <see cref="Load"/>/<see cref="Eject"/>/<see cref="Dispose"/>.</param>
    /// <exception cref="ObjectDisposedException">The worker is disposed.</exception>
    public void Load(IQueuedMachineCore core) {
        ArgumentNullException.ThrowIfNull(argument: core);

        lock (m_lifecycleLock) {
            ObjectDisposedException.ThrowIf(
                condition: (0 != Volatile.Read(location: ref m_disposed)),
                instance: this
            );
            ThrowIfLent(operation: "load content into");
            DetachCore();
            m_core = core;
            m_timeTravel = new MachineTimeTravel<MachinePads>(
                core: core,
                cycleRate: core.CycleRate
            );
            m_cyclePhase.Reset();
            Interlocked.Exchange(
                location1: ref m_checkpointCompletedSteps,
                value: 0
            );

            lock (m_frameLock) {
                m_motorLevel = 0f;
            }
            core.ConfigureAudio(sampleRate: m_audioSampleRate);
            ResetAudioRing();
            FrameRateHz = NativeFrameRate(core: core);
            m_frameSlackTicks = (FixedTickConversion.TicksPerSecond / (2UL * FrameRateHz));
            RestageMachineFrame(core: core);
            StartWorker(core: core);
        }
    }
    /// <summary>Reads one byte from the attached core's bus address space through the worker (marshaled between steps),
    /// so a host's <see cref="IMachineMemoryPeek.PeekByte"/> never races the running core. Returns 0 when no core is
    /// attached.</summary>
    /// <param name="address">A machine-defined bus address.</param>
    /// <returns>The byte at that address, or 0.</returns>
    public byte PeekByte(int address) {
        var request = new MemoryRequest { Address = address, IsWrite = false };

        RunMemoryAccess(request: request);

        return request.Result;
    }
    /// <summary>Reads a run of bytes from the attached core's bus address space through the worker as one marshaled
    /// observation, so a host's <see cref="IMachineMemoryPeek.PeekBytes"/> costs one round trip and sees one instant.
    /// Reads as zeros when no core is attached.</summary>
    /// <param name="address">The first machine-defined bus address.</param>
    /// <param name="destination">Receives one byte per address, in order.</param>
    public void PeekBytes(int address, Span<byte> destination) {
        if (destination.IsEmpty) {
            return;
        }

        var request = new MemoryRequest { Address = address, Block = new byte[destination.Length], IsWrite = false };

        RunMemoryAccess(request: request);
        request.Block.CopyTo(destination: destination);
    }
    /// <summary>Forces one byte into the attached core's bus address space through the worker (marshaled between steps),
    /// dropping the rewind history atomically with the mutation, so a host's <see cref="IMachineMemoryPeek.PokeByte"/>
    /// never lands mid-instruction. A no-op when no core is attached.</summary>
    /// <param name="address">A machine-defined bus address.</param>
    /// <param name="value">The byte to store.</param>
    public void PokeByte(int address, byte value) =>
        RunMemoryAccess(request: new MemoryRequest { Address = address, IsWrite = true, Value = value });
    /// <summary>Notes where the lent core's frame completes, before the link runs a part of a segment. Call on the
    /// link's execution thread; a no-op when the core is not lent.</summary>
    public void BeginLentPart() {
        if (
            m_lent &&
            (m_core is { } core)
        ) {
            BeginPart(core: core);
        }
    }
    /// <summary>Stages the frame the lent core completed in the part the link just ran, if it completed one, so a linked
    /// member's video keeps its native rate. Call on the link's execution thread after each part; a no-op when the core
    /// is not lent.</summary>
    /// <param name="stamp">The host clock position the part ended at, in engine ticks.</param>
    /// <param name="presents">Whether the part's frames are for display.</param>
    public void PublishLentPart(ulong stamp, bool presents) {
        if (
            m_lent &&
            (m_core is { } core)
        ) {
            CompletePart(
                core: core,
                presents: presents,
                stamp: stamp
            );
        }
    }
    /// <summary>Publishes one link-driven step's results through this worker's own surfaces — the audio ring drain, the
    /// feedback sample, the completed-step count, and the native-frame-keyed save-flush debounce — so a linked member
    /// looks exactly like an independently stepped one to every consumer. Call on the link's execution thread after the
    /// group's step, once per member. A no-op when the core is not lent.</summary>
    /// <param name="clock">The host clock position the step ended at, in engine ticks.</param>
    /// <param name="forceStage">When <see langword="true"/>, stage the machine's picture as it stands even when the
    /// step's last part completed no frame (the synchronous step path's contract).</param>
    public void PublishLentStep(ulong clock, bool forceStage) {
        if (
            m_lent &&
            (m_core is { } core)
        ) {
            // The step ran on the link's thread, whose own lifecycle charges its time.
            CompleteSegment(
                clock: clock,
                core: core,
                forceStage: forceStage,
                startedTimestamp: 0L
            );
        }
    }
    /// <summary>Drains buffered audio from the worker's own ring — filled on the worker thread from the attached
    /// core's presentation-side ring after each completed segment — into <paramref name="destination"/>, so a
    /// consumer reading off-thread never touches the emulation thread. The neutral <see cref="IAudioMachine.ReadSamples"/>
    /// surface. Always returns 0 when this worker was built with no audio consumer (<see cref="AudioSampleRate"/> 0).</summary>
    /// <param name="destination">The interleaved left/right buffer to fill.</param>
    /// <returns>The number of samples written (always even).</returns>
    public int ReadAudioSamples(Span<short> destination) {
        if (m_audioSampleRate == 0) {
            return 0;
        }

        lock (m_audioLock) {
            return m_audioRing.Read(destination: destination);
        }
    }
    /// <summary>Reconfigures the attached core live across the engine's options vocabulary (marshaled between steps), so a
    /// host's <see cref="Puck.Abstractions.Machines.IReconfigurableMachine.TryReconfigure"/> never lands the swap
    /// mid-instruction or races the running core. Draining the queue first is unnecessary — the request is FIFO-ordered
    /// behind every accepted step, so it executes only after they complete. Returns a failure with a reason when no core
    /// is attached or the core rejects the options.</summary>
    /// <param name="options">The engine-specific options string, or <see langword="null"/> for defaults.</param>
    /// <returns>Whether the reconfigure was accepted, and the engine's reason/advisory text.</returns>
    public (bool Ok, string Reason) Reconfigure(string? options) {
        var request = new ReconfigureRequest { Options = options };

        if (TryRunOnLink(work: () => {
            ExecuteReconfigure(
                core: m_core!,
                request: request
            );

            if (request.Ok) {
                m_lender?.InvalidateLinkHistory();
            }
        })) {
            return (Ok: request.Ok, Reason: request.Reason);
        }

        if (m_lifecycle.Worker is null) {
            return (Ok: false, Reason: "no machine to reconfigure");
        }

        using var completion = new ManualResetEventSlim(initialState: false);

        _ = m_lifecycle.EnqueueAndWait(item: WorkItem.ForReconfigure(
            completion: completion,
            request: request
        ));

        return (Ok: request.Ok, Reason: request.Reason);
    }
    /// <summary>Re-stages the lent core's framebuffer and feedback and clears the host audio ring — the publication a
    /// link performs after a coupled rewind moved the group, so no consumer sees pixels, rumble, or samples from the
    /// abandoned future. Unlike <see cref="PublishLentStep"/> it does not count a step: no segment ran. Call on the
    /// link's execution thread; a no-op when the core is not lent.</summary>
    public void RestageLentFrame() {
        if (
            !m_lent ||
            (m_core is not { } core)
        ) {
            return;
        }

        ResetAudioRing();

        lock (m_frameLock) {
            m_motorLevel = core.MotorLevel;
        }

        RestageMachineFrame(core: core);
    }
    /// <summary>Takes the core back from a severed link and restarts this worker's own execution thread on it, so the
    /// machine steps independently again. The completed/submitted step counts carry across the link rather than
    /// restarting. A no-op when the core is not lent; when the worker is being disposed it only clears the lend, since
    /// the core is about to be torn down.</summary>
    /// <param name="hostAccumulator">The link's tick-to-cycle accumulator phase at the sever, adopted as this worker's
    /// own so the conversion carries no drift across the seam.</param>
    public void ReturnCore(RationalRateAccumulator hostAccumulator) {
        // A lender's own teardown (LinkedMachineGroup.Dispose) calls this for every member, including one that is
        // concurrently severing itself through its own Dispose/DetachCore — which holds m_lifecycleLock for that
        // whole call, cascading into the lender's Dispose while still holding it. Bailing out here on the volatile
        // flag alone, before taking the lock, lets the lender's teardown finish without ever contending for that
        // worker's own lock: the two calls would otherwise deadlock on each other's lock.
        if (!m_lent) {
            return;
        }

        lock (m_lifecycleLock) {
            if (!m_lent) {
                return;
            }

            m_lent = false;
            m_lender = null;

            if (
                (0 != Volatile.Read(location: ref m_disposed)) ||
                (m_core is not { } core)
            ) {
                return;
            }

            m_cyclePhase = hostAccumulator;
            m_timeTravel = new MachineTimeTravel<MachinePads>(
                core: core,
                cycleRate: core.CycleRate
            );

            StartWorker(
                core: core,
                resetCounters: false
            );
        }
    }
    /// <summary>Rewinds to the oldest captured instant inside the requested native-frame window, or the nearest older
    /// instant when that window is empty (marshaled onto the worker thread).</summary>
    /// <param name="frames">The number of native frames to move backward.</param>
    /// <returns>The number of native frames actually rewound, which may exceed <paramref name="frames"/> only when the
    /// history has no captured instant inside the requested window.</returns>
    public int RewindBy(int frames) =>
        RunTimeTravel(
            arg: frames,
            op: TimeTravelOp.RewindBy
        ).IntResult;
    /// <summary>Sets the fast-forward factor (marshaled onto the worker thread).</summary>
    /// <param name="factor">The exact-segment repeat count (clamped to at least 1).</param>
    public void SetFastForward(int factor) =>
        _ = RunTimeTravel(
            arg: factor,
            op: TimeTravelOp.SetFastForward
        );
    /// <summary>Arms or disarms the rewind ring (marshaled onto the worker thread).</summary>
    /// <param name="enabled">Whether to capture rewind history.</param>
    public void SetRewindEnabled(bool enabled) =>
        _ = RunTimeTravel(
            arg: (enabled
            ? 1
            : 0),
            op: TimeTravelOp.SetRewindEnabled
        );
    /// <summary>Arms (0 disarms) runahead at <paramref name="frames"/> frames ahead (marshaled onto the worker thread).</summary>
    /// <param name="frames">The number of frames to run ahead, or 0 to disarm.</param>
    public void SetRunahead(int frames) =>
        _ = RunTimeTravel(
            arg: frames,
            op: TimeTravelOp.SetRunahead
        );
    /// <summary>Advances the machine by one fixed-step tick budget holding <paramref name="input"/>, then stages a fresh
    /// framebuffer — the synchronous submit-and-drain convenience for generic callers.</summary>
    /// <param name="deltaTicks">The frame's fixed-step tick budget.</param>
    /// <param name="input">The seat image held over the budget.</param>
    /// <returns><see langword="true"/> when the machine stepped.</returns>
    public bool Step(ulong deltaTicks, in MachinePads input) {
        var generation = 0UL;
        var result = StepSegment(deltaTicks: deltaTicks, input: in input, drain: true, generation: ref generation,
            deadline: WaitDeadline.Synchronous());
        return QueuedWorkerLifecycle<WorkItem>.RequireSettled(result) != QueuedMachineSubmission.Rejected;
    }
    /// <summary>Accepts one exact tick/input segment for ordered execution, applying producer backpressure at capacity.</summary>
    /// <param name="deltaTicks">The segment's fixed-step tick budget.</param>
    /// <param name="input">The seat image held for the whole segment.</param>
    /// <returns>The observable submission outcome.</returns>
    public QueuedMachineSubmission Submit(ulong deltaTicks, in MachinePads input) {
        var generation = 0UL;
        var result = StepSegment(deltaTicks: deltaTicks, input: in input, drain: false, generation: ref generation,
            deadline: WaitDeadline.Synchronous());
        return QueuedWorkerLifecycle<WorkItem>.RequireSettled(result);
    }

    /// <summary>Submits or resumes a segment within the caller's deadline.</summary>
    /// <param name="deltaTicks">The segment's fixed-step tick budget.</param>
    /// <param name="input">The seat image held at the segment's start.</param>
    /// <param name="drain">Whether the call waits for the segment to complete, which also stages the machine's picture
    /// as it stands then.</param>
    /// <param name="generation">The drain generation a resumed step hands back; zero for a fresh segment.</param>
    /// <param name="deadline">The last instant to wait.</param>
    /// <param name="changes">The seats' changes inside the segment, in rising offset order, or <see langword="null"/>
    /// for none. The worker keeps the array.</param>
    /// <param name="endTicks">The host clock position at the segment's end, in engine ticks, which stamps the frames it
    /// completes; <see langword="null"/> continues the worker's own running clock.</param>
    /// <returns>The observable submission outcome.</returns>
    public QueuedMachineSubmission StepSegment(ulong deltaTicks, in MachinePads input, bool drain, ref ulong generation, WaitDeadline deadline, MachineSeatChange[]? changes = null, ulong? endTicks = null) =>
        EnqueueStep(changes: changes, deltaTicks: deltaTicks, endTicks: endTicks, input: in input, forceStage: drain, generation: ref generation, deadline: deadline);
    /// <summary>Returns the sequence number of the frame due at a host clock position, without writing it: the newest
    /// complete frame stamped at or before <paramref name="dueTicks"/>, or the oldest queued when every one is later.
    /// A display that names the frame it shows now is kept in sequence
    /// (<see cref="IMachineVideoOutput.FrameDue"/>).</summary>
    /// <param name="dueTicks">The host clock position a display presents, in engine ticks on the clock the segments
    /// were stamped with.</param>
    /// <param name="held">The sequence number of the frame the display shows now, or zero for none.</param>
    /// <returns>The due frame's sequence number; positive.</returns>
    public long FrameDue(ulong dueTicks, long held = 0L) {
        lock (m_frameLock) {
            return FrameDueLocked(
                dueTicks: dueTicks,
                held: held
            ).Sequence;
        }
    }
    /// <summary>Writes the newest complete frame into an uploaded source's region: its one plane of tightly packed RGBA8
    /// rows, at <see cref="ImageSourceUploadLayout.HeaderOf"/>'s offset for this worker's extent, leaving the header as it
    /// is. The copy runs under the frame lock, which the worker holds only to publish a frame it finished writing, so the
    /// frame is written whole however the worker runs meanwhile.</summary>
    /// <param name="region">The region; at least <see cref="ImageSourceUploadLayout.ByteCount"/> bytes of the RGBA8
    /// layout of <see cref="Width"/> by <see cref="Height"/>.</param>
    /// <returns>The written frame's sequence number: positive, and rising once per staged frame, the opaque black frame a
    /// worker stages with no core attached included.</returns>
    /// <exception cref="ArgumentException"><paramref name="region"/> is shorter than the layout.</exception>
    public long WriteFrame(Span<byte> region) => WriteFrame(
        dueTicks: ulong.MaxValue,
        region: region
    );
    /// <summary>Writes the frame due at a host clock position (<see cref="FrameDue"/>) into an uploaded source's region,
    /// as <see cref="WriteFrame(Span{byte})"/> writes the newest.</summary>
    /// <param name="region">The region; at least <see cref="ImageSourceUploadLayout.ByteCount"/> bytes of the RGBA8
    /// layout of <see cref="Width"/> by <see cref="Height"/>.</param>
    /// <param name="dueTicks">The host clock position a display presents, in engine ticks.</param>
    /// <param name="held">The sequence number of the frame the display shows now, or zero for none.</param>
    /// <returns>The written frame's sequence number; positive.</returns>
    /// <exception cref="ArgumentException"><paramref name="region"/> is shorter than the layout.</exception>
    public long WriteFrame(Span<byte> region, ulong dueTicks, long held = 0L) {
        var plane = ImageSourceUploadLayout.PlaneOf(
            header: in m_header,
            plane: 0,
            region: region
        );

        lock (m_frameLock) {
            var slot = FrameDueLocked(
                dueTicks: dueTicks,
                held: held
            );

            slot.Pixels.CopyTo(destination: plane);

            if (slot.Sequence != m_shownFrame) {
                m_shownFrame = slot.Sequence;
                ++m_shownFrames;
            }

            return slot.Sequence;
        }
    }

    // The core's native frames a second, rounded up: the frames its rate buys over the cycles one frame takes now.
    private static uint NativeFrameRate(IQueuedMachineCore core) {
        var rate = core.CycleRate;
        var frameCycles = (((UInt128)((ulong)Math.Max(val1: 1L, val2: core.CyclesPerFrame))) * rate.Seconds);

        return ((uint)UInt128.Clamp(
            max: 1000U,
            min: 1U,
            value: ((UInt128)rate.Cycles).CeilingDivide(divisor: frameCycles)
        ));
    }

    // One part of a segment as this worker's own thread publishes it.
    private readonly struct SegmentParts(QueuedMachineWorker worker, IQueuedMachineCore core) : IMachineSegmentObserver {
        public void PartStarting() => worker.BeginPart(core: core);
        public void PartCompleted(ulong stampTicks, bool presents) => worker.CompletePart(
            core: core,
            presents: presents,
            stamp: stampTicks
        );
    }
    // One queued frame: its packed RGBA8 pixels, its sequence number, the host clock position it is due at, and the
    // light it emits.
    private sealed class FrameSlot(byte[] pixels) {
        public readonly byte[] Pixels = pixels;

        public Vector3 Light;
        public long Sequence;
        public ulong Stamp;
    }
    private enum WorkKind {
        Step,
        Flush,
        Barrier,
        Stop,
        TimeTravel,
        Memory,
        Reconfigure,
        Checkpoint,
    }
    private enum TimeTravelOp {
        SetRewindEnabled,
        RewindBy,
        SetRunahead,
        SetFastForward,
        Status,
    }
    // A marshaled debug memory access + its result box, filled on the worker thread and read by the producer after the
    // barrier completes.
    private sealed class MemoryRequest {
        public int Address;
        public byte[]? Block;
        public MachineMemoryAddress? HardwareAddress;
        public MachineAccessMode HardwareMode;
        public MachineAccessResult HardwareResult;
        public ulong HardwareValue;
        public bool IsWrite;
        public byte Result;
        public byte Value;

        public bool Mutated => ((HardwareAddress is null)
            ? IsWrite
            : ((HardwareResult.Status == MachineAccessStatus.Available) && (IsWrite || (HardwareMode == MachineAccessMode.Bus)))
        );
    }
    // A marshaled time-travel command + its result box, filled on the worker thread and read by the producer after the
    // barrier completes.
    private sealed class TimeTravelRequest {
        public int Arg;
        public int IntResult;
        public TimeTravelOp Op;
        public TimeTravelStatus Status;
    }
    // A marshaled live-reconfigure request + its result box, filled on the worker thread (between steps, so the swap
    // never lands mid-instruction) and read by the producer after the barrier completes.
    private sealed class ReconfigureRequest {
        public bool Ok;
        public string? Options;
        public string Reason = string.Empty;
    }
    private sealed class CheckpointRequest {
        public string? Error;
        public QueuedMachineCheckpoint? Restore;
        public QueuedMachineCheckpoint? Result;
        public bool ValidateOnly;
    }
    private readonly record struct WorkItem(
        WorkKind Kind,
        ulong DeltaTicks,
        MachinePads Input,
        bool ForceStage,
        bool ForceFlush,
        ManualResetEventSlim? Completion,
        TimeTravelRequest? TimeTravel,
        MemoryRequest? Memory,
        ReconfigureRequest? Reconfigure,
        CheckpointRequest? Checkpoint = null,
        ulong BarrierGeneration = 0,
        MachineSeatChange[]? Changes = null,
        ulong Clock = 0
    ) : IQueuedWorkItem<WorkItem> {
        public static WorkItem Barrier(ulong generation) =>
            new(
                BarrierGeneration: generation,
                Completion: null,
                DeltaTicks: 0UL,
                ForceFlush: false,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.Barrier,
                Memory: null,
                Reconfigure: null,
                TimeTravel: null
            );
        public static WorkItem Flush(bool force, ManualResetEventSlim completion) =>
            new(
                Completion: completion,
                DeltaTicks: 0UL,
                ForceFlush: force,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.Flush,
                Memory: null,
                Reconfigure: null,
                TimeTravel: null
            );
        public static WorkItem ForMemory(MemoryRequest request, ManualResetEventSlim completion) =>
            new(
                Completion: completion,
                DeltaTicks: 0UL,
                ForceFlush: false,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.Memory,
                Memory: request,
                Reconfigure: null,
                TimeTravel: null
            );
        public static WorkItem ForReconfigure(ReconfigureRequest request, ManualResetEventSlim completion) =>
            new(
                Completion: completion,
                DeltaTicks: 0UL,
                ForceFlush: false,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.Reconfigure,
                Memory: null,
                Reconfigure: request,
                TimeTravel: null
            );
        public static WorkItem ForTimeTravel(TimeTravelRequest request, ManualResetEventSlim completion) =>
            new(
                Completion: completion,
                DeltaTicks: 0UL,
                ForceFlush: false,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.TimeTravel,
                Memory: null,
                Reconfigure: null,
                TimeTravel: request
            );
        public static WorkItem Step(ulong deltaTicks, in MachinePads input, bool forceStage, MachineSeatChange[]? changes, ulong clock) =>
            new(
                Changes: changes,
                Clock: clock,
                Completion: null,
                DeltaTicks: deltaTicks,
                ForceFlush: false,
                ForceStage: forceStage,
                Input: input,
                Kind: WorkKind.Step,
                Memory: null,
                Reconfigure: null,
                TimeTravel: null
            );
        public static WorkItem Stop(ManualResetEventSlim completion) =>
            new(
                Completion: completion,
                DeltaTicks: 0UL,
                ForceFlush: false,
                ForceStage: false,
                Input: default,
                Kind: WorkKind.Stop,
                Memory: null,
                Reconfigure: null,
                TimeTravel: null
            );
    }
}
