using Puck.Abstractions.Machines;
using Puck.Abstractions.Sources;
using Puck.Abstractions.Waiting;
using Puck.Maths;

namespace Puck.Machines;

/// <summary>The neutral outcome of a <see cref="QueuedHostContractProbe"/> check — a pass/fail flag and a detail message
/// each battery maps to its own Post outcome type.</summary>
/// <param name="Passed">Whether the checked contract held.</param>
/// <param name="Detail">The human-readable detail (the failure reason, or the pass summary).</param>
public readonly record struct QueuedHostProbeResult(bool Passed, string Detail) {
    /// <summary>A failing result.</summary>
    public static QueuedHostProbeResult Fail(string detail) => new(
        Detail: detail,
        Passed: false
    );
    /// <summary>A passing result.</summary>
    public static QueuedHostProbeResult Pass(string detail) => new(
        Detail: detail,
        Passed: true
    );
}
/// <summary>
/// The machine-neutral contract prover for the <see cref="QueuedMachineWorker"/> substrate — the single source of truth
/// each core's Post battery exercises against its own host. It pins the observable behavior the substrate owns: the
/// bounded pending-segment window with producer backpressure, exactly-once completion, and whole frames written into an
/// uploaded source's region while the worker keeps completing newer ones. A host supplies factories that build it
/// with the core's own synthetic content; the probe drives the shared <see cref="QueuedMachineHost"/> substrate,
/// including its standalone tick/input API and optional media capabilities, so both hosts run identical checks.
/// </summary>
public static class QueuedHostContractProbe {
    private const int BudgetProbeInterval = 8;
    private const int BudgetProbeStateBytes = 512;
    private const int FastForwardFactor = 4;
    private const int LongHorizon = 240;
    private const int RewindBackFrames = 30;
    private const int RewindDriveFrames = 90;
    private const int RunaheadFrames = 6;
    // The 30 Hz segments VerifySegmentParts runs, about two native frames each.
    private const int SegmentPartsSteps = 96;
    // The steps VerifyWholeFrameWrites runs on its own thread while it writes frames on the probe's.
    private const int WholeFrameSteps = 30;
    // What a frame write must leave in the region's header.
    private const byte HeaderSentinel = 0xA5;

    // The probe's startup rendezvous budget: how long a helper thread it starts may take to begin. A default awaiting
    // measurement on the slowest probe host.
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(value: 15);
    private const string DiagnosticsSource = "Puck.Machines";
    private static readonly WaitReason RendezvousWait = new(Subsystem: "machines", WaitsFor: "a probe's helper thread to begin");
    private static readonly WaitReason ProbeThreadExit = new(Subsystem: "machines", WaitsFor: "a probe's helper thread to exit");

    private static void DriveOrderedPokeSchedule<THost>(THost host, int steps, ulong budget, in MachinePadState input, int scratchAddress)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, IMachineMemoryPeek {
        for (var step = 0; (step < steps); ++step) {
            _ = host.Step(
                deltaTicks: budget,
                inputs: MachinePads.One(input: in input)
            );
            host.PokeByte(
                address: scratchAddress,
                value: ((byte)(step & 0xFF))
            );
        }
    }
    private static void DriveSchedule<THost>(THost host, int from, int count, ulong budget)
        where THost : QueuedMachineHost {
        for (var frame = from; (frame < (from + count)); ++frame) {
            var input = ScheduledInput(frame: frame);

            _ = host.Step(
                deltaTicks: budget,
                inputs: MachinePads.One(input: in input)
            );
        }
    }
    // A deterministic varying full-input image for frame f: cycling face/dpad buttons plus a swept tilt, light level and
    // pointer, so the recorded ring carries — and a rewind replays — the whole sensor image, not just the buttons.
    private static MachinePadState ScheduledInput(int frame) {
        var buttons = ((MachineButtons)(1 << (frame % 8)));
        var tilt = new System.Numerics.Vector2(
            x: (((frame % 5) - 2) * 0.25f),
            y: (((frame % 3) - 1) * 0.5f)
        );

        return new MachinePadState(
            Buttons: buttons,
            LeftStick: default,
            LeftTrigger: 0f,
            LightLevel: ((byte)((frame * 7) & 0xFF)),
            Pointer: (((frame % 4) == 3)
                ? MachinePointer.Off
                : new MachinePointer(
                    x: ((ushort)((frame * 4099) & 0xFFFF)),
                    y: ((ushort)((frame * 1031) & 0xFFFF))
                )
            ),
            RightStick: default,
            RightTrigger: 0f,
            Tilt: tilt
        );
    }
    private static byte[] SnapshotRegion<THost>(THost host, int start, int length)
        where THost : IMachineMemoryPeek {
        var region = new byte[length];

        host.PeekBytes(
            address: start,
            destination: region
        );

        return region;
    }
    // A region laid out for the host's frames, its header bytes set to a sentinel a frame write must leave alone.
    private static (byte[] Region, ImageSourceUploadHeader Header) FrameRegion(QueuedMachineHost host) {
        var header = ImageSourceUploadLayout.HeaderOf(
            color: ImageColorEncoding.Srgb,
            format: host.Format,
            height: ((uint)host.Height),
            width: ((uint)host.Width)
        );
        var region = new byte[ImageSourceUploadLayout.ByteCount(header: in header)];

        region.AsSpan(
            length: ImageSourceUploadLayout.HeaderBytes,
            start: 0
        ).Fill(value: HeaderSentinel);

        return (region, header);
    }
    private static bool HeaderIntact(ReadOnlySpan<byte> region) =>
        !region[..ImageSourceUploadLayout.HeaderBytes].ContainsAnyExcept(value: HeaderSentinel);
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    private static QueuedHostProbeResult? VerifyConcurrentPokeStress<THost>(Func<THost> withContent, ulong budget, in MachinePadState input, int scratchAddress, int hammers)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, IMachineMemoryPeek {
        var padState = input;

        using var host = withContent();
        using var stop = new ManualResetEventSlim(initialState: false);
        using var started = new ManualResetEventSlim(initialState: false);
        var submitted = 0L;
        Exception? producerFault = null;
        var producer = new Thread(start: () => {
            try {
                while (!stop.IsSet) {
                    if (host.Submit(
                        deltaTicks: budget,
                        inputs: MachinePads.One(input: in padState)
                    ) == QueuedMachineSubmission.Rejected) {
                        throw new InvalidOperationException(message: "the concurrent step producer was rejected by an assigned host");
                    }
                    if (Interlocked.Increment(location: ref submitted) == 1L) {
                        started.Set();
                    }
                }
            } catch (Exception exception) {
                producerFault = exception;
            } finally {
                started.Set();
            }
        });

        producer.Start();

        try {
            if (
                (HostWaits.Wait(deadline: WaitDeadline.Synchronous(budget: OperationTimeout), reason: in RendezvousWait, signal: started) != WaitOutcome.Completed) ||
                (Volatile.Read(location: ref submitted) == 0L)
            ) {
                return QueuedHostProbeResult.Fail(detail: $"the concurrent step producer never submitted work: {producerFault}");
            }
            for (var hammer = 0; (hammer < hammers); ++hammer) {
                var value = ((byte)(hammer & 0xFF));

                host.PokeByte(
                    address: scratchAddress,
                    value: value
                );

                var readback = host.PeekByte(address: scratchAddress);

                if (readback != value) {
                    return QueuedHostProbeResult.Fail(detail: $"a concurrent poke/peek round-trip tore at 0x{scratchAddress:X4}: poked 0x{value:X2}, peeked 0x{readback:X2}");
                }
            }
        } finally {
            stop.Set();
            HostWaits.Settle(reason: in ProbeThreadExit, source: DiagnosticsSource, thread: producer);
        }

        if (producerFault is not null) {
            return QueuedHostProbeResult.Fail(detail: $"the step producer faulted during concurrent memory access: {producerFault}");
        }

        return ((host.QueueFault is { } fault)
            ? QueuedHostProbeResult.Fail(detail: $"the queue faulted under concurrent step/peek/poke: {fault}")
            : null
        );
    }
    // An empty host writes the opaque black frame it stages with no core: every pixel black and opaque, the header left
    // alone, a positive sequence that an unchanged frame repeats, and a region shorter than the layout refused.
    private static QueuedHostProbeResult? VerifyEmptyFrameWrite<THost>(Func<THost> empty)
        where THost : QueuedMachineHost {
        using var host = empty();

        if (host.Format != ImagePixelFormat.R8G8B8A8Unorm) {
            return QueuedHostProbeResult.Fail(detail: $"the queued host declares {host.Format}; its worker writes R8G8B8A8Unorm frames");
        }

        var (region, header) = FrameRegion(host: host);
        var sequence = host.WriteFrame(region: region);

        if (sequence <= 0L) {
            return QueuedHostProbeResult.Fail(detail: $"an empty host wrote no frame (sequence {sequence})");
        }

        if (!HeaderIntact(region: region)) {
            return QueuedHostProbeResult.Fail(detail: "a frame write changed the region's header");
        }

        var plane = ImageSourceUploadLayout.PlaneOf(
            header: in header,
            plane: 0,
            region: region
        );

        for (var offset = 0; (offset < plane.Length); offset += 4) {
            if (
                (plane[offset] != 0) ||
                (plane[(offset + 1)] != 0) ||
                (plane[(offset + 2)] != 0) ||
                (plane[(offset + 3)] != 0xFF)
            ) {
                return QueuedHostProbeResult.Fail(detail: $"an empty host's frame is not opaque black at pixel {(offset / 4)}");
            }
        }

        var again = new byte[region.Length];

        again.AsSpan().Fill(value: HeaderSentinel);

        var repeated = host.WriteFrame(region: again);

        if (
            (repeated != sequence) ||
            !again.AsSpan().SequenceEqual(other: region)
        ) {
            return QueuedHostProbeResult.Fail(detail: $"an unchanged frame wrote sequence {repeated} after {sequence}, or other bytes");
        }

        try {
            _ = host.WriteFrame(region: region.AsSpan(
                length: (region.Length - 1),
                start: 0
            ));

            return QueuedHostProbeResult.Fail(detail: "a region one byte shorter than the layout was written");
        } catch (ArgumentException) {
            return null;
        }
    }
    private static QueuedHostProbeResult? VerifyFastForwardCap<THost>(Func<THost> withContent, ulong budget)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, ITimeTravelMachine {
        using var host = withContent();
        var input = MachinePadState.Neutral;
        var cap = MachineTimeTravel<MachinePadState>.MaxFastForwardFactor;

        // An extreme factor must clamp to the workload cap: set int.MaxValue, then step and confirm the worker kept
        // running rather than attempting an unbounded number of exact sub-steps (H-07).
        host.SetFastForward(factor: int.MaxValue);

        if (host.TimeTravelStatus.FastForwardFactor != cap) {
            return QueuedHostProbeResult.Fail(detail: $"an int.MaxValue fast-forward factor read {host.TimeTravelStatus.FastForwardFactor}, expected the clamp to x{cap}");
        }

        _ = host.Step(
            deltaTicks: budget,
            inputs: MachinePads.One(input: in input)
        );

        if (host.QueueFault is { } fault) {
            return QueuedHostProbeResult.Fail(detail: $"an int.MaxValue fast-forward factor faulted the worker loop instead of clamping: {fault}");
        }

        return null;
    }
    private static QueuedHostProbeResult? VerifyFastForwardSubsteps<THost>(Func<THost> withContent, Func<THost, long> observe, ulong budget)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, ITimeTravelMachine {
        using var accelerated = withContent();
        using var baseline = withContent();

        accelerated.SetRewindEnabled(enabled: true);
        accelerated.SetFastForward(factor: FastForwardFactor);

        for (var frame = 0; (frame < RewindDriveFrames); ++frame) {
            var input = ScheduledInput(frame: frame);

            _ = accelerated.Step(
                deltaTicks: budget,
                inputs: MachinePads.One(input: in input)
            );

            for (var repeat = 0; (repeat < FastForwardFactor); ++repeat) {
                _ = baseline.Step(
                    deltaTicks: budget,
                    inputs: MachinePads.One(input: in input)
                );
            }

            if (observe(accelerated) != observe(baseline)) {
                return QueuedHostProbeResult.Fail(detail: $"x{FastForwardFactor} fast-forward diverged from {FastForwardFactor} ordered 1x segments at submission {frame}");
            }
        }

        var rewound = accelerated.RewindBy(frames: 1);

        if (rewound != 1) {
            return QueuedHostProbeResult.Fail(detail: $"x{FastForwardFactor} history rewound {rewound} native frames for RewindBy(1) instead of retaining a one-frame landing");
        }

        return ((accelerated.QueueFault is { } fault)
            ? QueuedHostProbeResult.Fail(detail: $"the fast-forward sub-step host faulted: {fault}")
            : null
        );
    }
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    private static QueuedHostProbeResult? VerifyPeekIsSideEffectFree<THost>(Func<THost> withContent, int steps, ulong budget, in MachinePadState input, int regionStart, int regionLength)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, IMachineMemoryPeek {
        var padState = input;
        byte[] hammeredRegion;

        using (var hammered = withContent()) {
            using var stop = new ManualResetEventSlim(initialState: false);
            using var started = new ManualResetEventSlim(initialState: false);
            Exception? peekFault = null;
            var peekThread = new Thread(start: () => {
                try {
                    _ = hammered.PeekByte(address: 0);
                    started.Set();
                    while (!stop.IsSet) {
                        for (var address = 0; (address <= 0xFFFF); address += 0x40) {
                            _ = hammered.PeekByte(address: address);
                        }
                    }
                } catch (Exception exception) {
                    peekFault = exception;
                } finally {
                    started.Set();
                }
            });

            peekThread.Start();

            try {
                if (HostWaits.Wait(deadline: WaitDeadline.Synchronous(budget: OperationTimeout), reason: in RendezvousWait, signal: started) != WaitOutcome.Completed) {
                    return QueuedHostProbeResult.Fail(detail: "the concurrent peek worker never began reading");
                }
                for (var step = 0; (step < steps); ++step) {
                    _ = hammered.Step(
                        deltaTicks: budget,
                        inputs: MachinePads.One(input: in padState)
                    );
                }
            } finally {
                // A step failure must release the peek worker before the host and its queue are disposed.
                stop.Set();
                HostWaits.Settle(reason: in ProbeThreadExit, source: DiagnosticsSource, thread: peekThread);
            }

            if (peekFault is not null) {
                return QueuedHostProbeResult.Fail(detail: $"the concurrent peek worker faulted: {peekFault}");
            }
            hammeredRegion = SnapshotRegion(
                host: hammered,
                length: regionLength,
                start: regionStart
            );

            if (hammered.QueueFault is { } fault) {
                return QueuedHostProbeResult.Fail(detail: $"peek-hammered host faulted: {fault}");
            }
        }

        using (var quiet = withContent()) {
            for (var step = 0; (step < steps); ++step) {
                _ = quiet.Step(
                    deltaTicks: budget,
                    inputs: MachinePads.One(input: in padState)
                );
            }

            if (!SnapshotRegion(
                host: quiet,
                length: regionLength,
                start: regionStart
            ).AsSpan().SequenceEqual(other: hammeredRegion)) {
                return QueuedHostProbeResult.Fail(detail: "cross-thread peek hammering perturbed machine state — the peek-hammered run diverged from an unhammered one");
            }
        }

        return null;
    }
    // The worker completes frames on its own thread while the probe writes them: every write of one sequence carries the
    // same bytes, so no write tears a frame; the sequence never falls; the header is never touched; and frames kept
    // completing while the writes ran.
    [OffPool(reason: OffPoolReason.DedicatedThread)]
    private static QueuedHostProbeResult? VerifyWholeFrameWrites<THost>(Func<THost> withContent)
        where THost : QueuedMachineHost, IQueuedMachineRuntime {
        using var host = withContent();

        var (region, _) = FrameRegion(host: host);
        var first = host.WriteFrame(region: region);
        var frames = new Dictionary<long, byte[]> {
            [first] = region.ToArray(),
        };
        Exception? stepFault = null;
        var stepping = new Thread(start: () => {
            try {
                var input = MachinePadState.Neutral;

                for (var step = 0; (step < WholeFrameSteps); step++) {
                    _ = host.Step(
                        deltaTicks: FixedTickConversion.PerRate(ratePerSecond: 30U),
                        inputs: MachinePads.One(input: in input)
                    );
                }
            } catch (Exception exception) {
                stepFault = exception;
            }
        });

        stepping.Start();

        var previous = first;
        var writes = 0L;

        while (stepping.IsAlive || (writes == 0L)) {
            var sequence = host.WriteFrame(region: region);

            writes++;

            if (sequence < previous) {
                HostWaits.Settle(reason: in ProbeThreadExit, source: DiagnosticsSource, thread: stepping);

                return QueuedHostProbeResult.Fail(detail: $"a frame write returned sequence {sequence} after {previous}");
            }

            if (!HeaderIntact(region: region)) {
                HostWaits.Settle(reason: in ProbeThreadExit, source: DiagnosticsSource, thread: stepping);

                return QueuedHostProbeResult.Fail(detail: "a frame write changed the region's header");
            }

            if (frames.TryGetValue(
                key: sequence,
                value: out var earlier
            )) {
                if (!earlier.AsSpan().SequenceEqual(other: region)) {
                    HostWaits.Settle(reason: in ProbeThreadExit, source: DiagnosticsSource, thread: stepping);

                    return QueuedHostProbeResult.Fail(detail: $"two writes of frame {sequence} differ: a write tore a frame");
                }
            } else {
                frames.Add(
                    key: sequence,
                    value: region.ToArray()
                );
            }

            previous = sequence;
        }

        if (stepFault is not null) {
            return QueuedHostProbeResult.Fail(detail: $"stepping faulted: {stepFault.GetType().Name}: {stepFault.Message}");
        }

        var last = host.WriteFrame(region: region);

        if (last <= first) {
            return QueuedHostProbeResult.Fail(detail: $"no frame completed while {writes} writes ran (sequence {first} before, {last} after)");
        }

        return null;
    }
    // M-07: the rewind ring must honor its memory ceiling. Driven directly against a controlled-size fake core (so
    // perSpan is known exactly), machine-neutral so both batteries prove it. Three behaviors: a budget below two spans
    // but holding one retains exactly ONE span (never the old forced-minimum two) and over-reports its footprint against
    // the truly retained bytes; a budget too small for even one span is rejected loudly at the first capture; and a
    // growing state image rebuilds capacity before larger keyframes can exceed the ceiling.
    private static QueuedHostProbeResult? VerifyRewindBudgetCeiling() {
        // TInput = byte, so PerFrameRecordBytes = (interval-1) * (32 + sizeof(byte)); perSpan = state image + that.
        var perFrameBytes = (((long)(BudgetProbeInterval - 1)) * (32L + 1L));
        var perSpan = (((long)BudgetProbeStateBytes) + perFrameBytes);

        // (1) 1.5 spans → a one-span ring; SegmentCount must never exceed one, and ByteFootprint must be an honest
        // over-report (>= the one-span retained bytes: the eager per-frame arrays plus a keyframe buffer at the image).
        var oneSpanBudget = (perSpan + (perSpan / 2L));
        var oneSpanCore = new FixedStateCore(stateBytes: BudgetProbeStateBytes);

        using (var oneSpanRing = new MachineTimeTravel<byte>(
            core: oneSpanCore,
            keyframeIntervalFrames: BudgetProbeInterval,
            memoryBudgetBytes: oneSpanBudget
        )) {
            oneSpanRing.SetRewindEnabled(enabled: true);

            for (var frame = 0; (frame < (BudgetProbeInterval * 4)); ++frame) {
                var input = ((byte)frame);

                oneSpanCore.Advance();
                oneSpanRing.Record(
                    budget: 1L,
                    hostAccumulator: default,
                    input: in input
                );
            }

            var status = oneSpanRing.GetStatus();

            if (status.SegmentCount > 1) {
                return QueuedHostProbeResult.Fail(detail: $"a below-two-span rewind budget ({oneSpanBudget} B, perSpan {perSpan} B) retained {status.SegmentCount} spans — the forced min-2 clamp still overruns the ceiling");
            }

            if (status.ByteFootprint < perSpan) {
                return QueuedHostProbeResult.Fail(detail: $"reported ByteFootprint {status.ByteFootprint} B underreports the one-span retained lower bound {perSpan} B");
            }
        }

        // (2) A budget below a single span is an impossible configuration — the first capture must throw rather than
        // silently retain more than the ceiling.
        var impossibleCore = new FixedStateCore(stateBytes: BudgetProbeStateBytes);
        var rejected = false;

        using (var impossibleRing = new MachineTimeTravel<byte>(
            core: impossibleCore,
            keyframeIntervalFrames: BudgetProbeInterval,
            memoryBudgetBytes: (perSpan - 1L)
        )) {
            impossibleRing.SetRewindEnabled(enabled: true);

            try {
                var input = ((byte)0);

                impossibleCore.Advance();
                impossibleRing.Record(
                    budget: 1L,
                    hostAccumulator: default,
                    input: in input
                );
            } catch (InvalidOperationException) {
                rejected = true;
            }
        }

        // (3) A core may grow its state image. The next keyframe must rebuild capacity for that image rather than retain
        // the first image's larger slot count and let the recycled Base buffers exceed the configured ceiling.
        var growthBudget = 2048L;
        var growingCore = new FixedStateCore(stateBytes: 128);

        using (var growingRing = new MachineTimeTravel<byte>(
            core: growingCore,
            keyframeIntervalFrames: BudgetProbeInterval,
            memoryBudgetBytes: growthBudget
        )) {
            growingRing.SetRewindEnabled(enabled: true);

            for (var frame = 0; (frame <= BudgetProbeInterval); ++frame) {
                if (frame == BudgetProbeInterval) {
                    growingCore.StateBytes = BudgetProbeStateBytes;
                }

                var input = ((byte)frame);

                growingCore.Advance();
                growingRing.Record(
                    budget: 1L,
                    hostAccumulator: default,
                    input: in input
                );
            }

            var footprint = growingRing.GetStatus().ByteFootprint;

            if (footprint > growthBudget) {
                return QueuedHostProbeResult.Fail(detail: $"a state image growing from 128 B to {BudgetProbeStateBytes} B retained {footprint} B against a {growthBudget} B rewind ceiling");
            }
        }

        return (rejected
            ? null
            : QueuedHostProbeResult.Fail(detail: $"a rewind budget below one span ({(perSpan - 1L)} B < {perSpan} B) was accepted instead of rejected")
        );
    }
    private static QueuedHostProbeResult? VerifyRewindClearsAudio<THost>(Func<THost> withAudio, ulong budget)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, ITimeTravelMachine, IAudioMachine {
        using var host = withAudio();
        var input = MachinePadState.Neutral;

        host.SetRewindEnabled(enabled: true);
        DriveSchedule(
            budget: budget,
            count: RewindDriveFrames,
            from: 0,
            host: host
        );

        Span<short> drain = stackalloc short[512];
        var flowing = 0;
        int written;

        do {
            written = host.ReadSamples(destination: drain);
            flowing += written;
        } while (written == drain.Length);

        if (flowing == 0) {
            return QueuedHostProbeResult.Fail(detail: "the audio host produced no samples over the drive — cannot prove the rewind cleared them");
        }

        // Refill the ring with abandoned-future audio, then rewind: the barrier must clear the host ring so no consumer
        // hears the discarded future (M-01). A fresh drain right after the rewind must therefore come back empty.
        DriveSchedule(
            budget: budget,
            count: RewindBackFrames,
            from: RewindDriveFrames,
            host: host
        );

        if (host.RewindBy(frames: RewindBackFrames) <= 0) {
            return QueuedHostProbeResult.Fail(detail: "rewind captured no history on the audio host");
        }

        var afterRewind = host.ReadSamples(destination: drain);

        if (afterRewind != 0) {
            return QueuedHostProbeResult.Fail(detail: $"a rewind left {afterRewind} abandoned-future audio samples in the host ring (expected a cleared ring)");
        }

        return ((host.QueueFault is { } fault)
            ? QueuedHostProbeResult.Fail(detail: $"the audio-rewind host faulted: {fault}")
            : null
        );
    }
    private static QueuedHostProbeResult? VerifyRewindDeterminism<THost>(Func<THost> withContent, Func<THost, long> observe, ulong budget)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, ITimeTravelMachine {
        // Held input over remainder-bearing 60 Hz submissions: the timeline is then a pure function of the tick→cycle
        // phase alone, so restoring the wrong accumulator on a rewind is the only thing that can stop a re-driven suffix
        // from re-tracing the original tail. Fingerprint the authority after every submission so the re-drive can be
        // matched against the true recorded timeline without depending on the submission↔native-frame ratio.
        var held = MachinePadState.Neutral with { Buttons = MachineButtons.South };
        var timeline = new long[RewindDriveFrames];

        using var host = withContent();

        host.SetRewindEnabled(enabled: true);

        for (var frame = 0; (frame < RewindDriveFrames); ++frame) {
            _ = host.Step(
                deltaTicks: budget,
                inputs: MachinePads.One(input: in held)
            );
            timeline[frame] = observe(host);
        }

        if (host.RewindBy(frames: RewindBackFrames) <= 0) {
            return QueuedHostProbeResult.Fail(detail: $"rewind captured no history after {RewindDriveFrames} recorded frames");
        }

        // Re-drive held submissions from the landed instant: with the accumulator phase restored atomically with the
        // core (H-04) and the recorded input replayed verbatim, the re-driven states re-trace the original timeline
        // exactly, so the ORIGINAL END fingerprint reappears — confirmed genuine (not a fingerprint collision) by
        // requiring the two states just before it to also match the original tail. A stale phase re-buys different
        // budgets and this three-in-a-row reconvergence never occurs.
        var probeSpan = (RewindBackFrames + 16);
        var last = timeline[(RewindDriveFrames - 1)];
        var prior1 = timeline[(RewindDriveFrames - 2)];
        var prior2 = timeline[(RewindDriveFrames - 3)];
        var first = 0L;
        var second = 0L;

        for (var step = 0; (step < probeSpan); ++step) {
            _ = host.Step(
                deltaTicks: budget,
                inputs: MachinePads.One(input: in held)
            );

            var third = observe(host);

            if (
                (step >= 2) &&
                (third == last) &&
                (second == prior1) &&
                (first == prior2)
            ) {
                return ((host.QueueFault is { } fault)
                    ? QueuedHostProbeResult.Fail(detail: $"the rewind host faulted: {fault}")
                    : null
                );
            }

            first = second;
            second = third;
        }

        return QueuedHostProbeResult.Fail(detail: "a rewound-then-replayed run never re-traced the original timeline — the restored accumulator phase or recorded input did not reproduce the recorded budgets");
    }
    private static QueuedHostProbeResult? VerifyRewindLandingPreference() {
        var core = new FixedStateCore(stateBytes: BudgetProbeStateBytes);

        using var travel = new MachineTimeTravel<byte>(
            core: core,
            keyframeIntervalFrames: BudgetProbeInterval,
            memoryBudgetBytes: (BudgetProbeStateBytes * 4L)
        );
        var input = ((byte)0);

        travel.SetRewindEnabled(enabled: true);
        core.Advance(frames: 4L);
        travel.Record(
            budget: 4L,
            hostAccumulator: default,
            input: in input
        );
        core.Advance(frames: 2L);
        travel.Record(
            budget: 2L,
            hostAccumulator: default,
            input: in input
        );
        core.Advance(frames: 2L);
        travel.Record(
            budget: 2L,
            hostAccumulator: default,
            input: in input
        );

        var rewound = travel.RewindBy(
            frames: 3,
            hostAccumulator: out _
        );

        return ((rewound == 2)
            ? null
            : QueuedHostProbeResult.Fail(detail: $"younger-side lookup rewound {rewound} frames from captures at 4/6/8 for RewindBy(3), expected the in-window frame 6 (distance 2)")
        );
    }
    private static QueuedHostProbeResult? VerifyRunaheadLead<THost>(Func<THost> withContent, Func<THost, long> observe, ulong budget)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, ITimeTravelMachine, IFeedbackMachine {
        // Held input over a long horizon (60 Hz submissions vs the ~59.73 Hz native cadence, so the authority completes
        // a native frame only ~every submission) plus a fast-forward pass: the measured lead must stay pinned to N the
        // whole way, within one native frame. The reported lead is the fork's own native-frame index minus the
        // authority's — not a synthetic per-RunFrame counter that would read N regardless of where the fork actually
        // sits — so it reports the true lead. Because the layer drives the fork to its own index reaching authority+N,
        // that true lead is N, or N+1 in the instant an instruction's overshoot carries the boundary-reaching frame
        // past the target (it self-corrects to N the next submission); the fork-index read holds it to exactly
        // [N, N+1] regardless of cadence mismatch.
        var held = MachinePadState.Neutral with { Buttons = MachineButtons.South };

        foreach (var factor in ((int[])[1, FastForwardFactor])) {
            // Each pass spans the same LongHorizon native frames: a factor-x submission runs factor frames' worth of
            // ticks, so the cadence mismatch slips as often per native frame and the fast-forward pass needs only
            // LongHorizon / factor submissions to cross as many slips as the 1x pass.
            var submissions = (LongHorizon / factor);
            using var host = withContent();
            using var baseline = withContent();

            host.SetFastForward(factor: factor);
            host.SetRunahead(frames: RunaheadFrames);

            for (var frame = 0; (frame < submissions); ++frame) {
                _ = host.Step(
                    deltaTicks: budget,
                    inputs: MachinePads.One(input: in held)
                );

                var status = host.TimeTravelStatus;

                // Once primed the lead holds at N (or N+1 in an overshoot instant); before priming (the first submission)
                // it reads 0.
                if (
                    ((status.RunaheadLeadFrames < RunaheadFrames) || (status.RunaheadLeadFrames > (RunaheadFrames + 1))) &&
                    (frame > 0)
                ) {
                    return QueuedHostProbeResult.Fail(detail: $"runahead lead drifted to {status.RunaheadLeadFrames} (expected {RunaheadFrames} or {(RunaheadFrames + 1)}) at frame {frame} under x{factor} fast-forward — the lookahead did not track the authority's native-frame delta");
                }

                if (status.FastForwardFactor != factor) {
                    return QueuedHostProbeResult.Fail(detail: $"fast-forward factor read {status.FastForwardFactor}, expected {factor}");
                }
            }

            // Runahead drives a separate fork only: the authoritative machine must be byte-identical to a baseline that
            // ran the same input with no runahead armed. Disarm runahead and take one more identical step on both so a
            // light-based observable reads the AUTHORITY's staged frame (not the lookahead's) on both sides.
            host.SetRunahead(frames: 0);
            baseline.SetFastForward(factor: factor);

            for (var frame = 0; (frame <= submissions); ++frame) {
                _ = baseline.Step(
                    deltaTicks: budget,
                    inputs: MachinePads.One(input: in held)
                );
            }

            _ = host.Step(
                deltaTicks: budget,
                inputs: MachinePads.One(input: in held)
            );

            if (observe(host) != observe(baseline)) {
                return QueuedHostProbeResult.Fail(detail: $"runahead perturbed the authoritative machine under x{factor} fast-forward — it diverged from an un-runahead baseline");
            }

            if (host.QueueFault is { } fault) {
                return QueuedHostProbeResult.Fail(detail: $"the runahead host faulted under x{factor} fast-forward: {fault}");
            }
        }

        return null;
    }

    /// <summary>Verifies the neutral audio capability is gated strictly on host attachment: a host built with no audio
    /// consumer reports <see cref="IAudioMachine.SampleRate"/> 0 and never yields a sample no matter how much it runs
    /// (the observable proof that its core performs zero presentation-side synthesis while detached), while a host
    /// built WITH an audio consumer reports the requested rate and, after running enough segments to cover at least
    /// one output frame, yields samples through the same off-thread ring the frame publication lease already proves
    /// a consumer never touches the emulation thread through.</summary>
    /// <typeparam name="THost">The queued host under test.</typeparam>
    /// <param name="attached">Builds a fresh assigned host requesting audio at <paramref name="requestedRate"/>.</param>
    /// <param name="detached">Builds a fresh assigned host requesting no audio (rate 0).</param>
    /// <param name="requestedRate">The nonzero rate <paramref name="attached"/> requests.</param>
    /// <returns>The contract result.</returns>
    public static QueuedHostProbeResult VerifyAudio<THost>(Func<THost> attached, Func<THost> detached, int requestedRate)
        where THost : QueuedMachineHost, IAudioMachine {
        using var silentHost = detached();
        var input = MachinePadState.Neutral;

        if (silentHost.SampleRate != 0) {
            return QueuedHostProbeResult.Fail(detail: $"a host built with no audio consumer reported SampleRate={silentHost.SampleRate} (expected 0)");
        }

        _ = silentHost.Step(
            deltaTicks: FixedTickConversion.TicksPerSecond,
            inputs: MachinePads.One(input: in input)
        );

        Span<short> probe = stackalloc short[256];
        var silentSamples = silentHost.ReadSamples(destination: probe);

        if (silentSamples != 0) {
            return QueuedHostProbeResult.Fail(detail: $"a detached host yielded {silentSamples} audio samples after a full second of ticks (expected 0 — zero synthesis while unattached)");
        }

        using var soundedHost = attached();

        if (soundedHost.SampleRate != requestedRate) {
            return QueuedHostProbeResult.Fail(detail: $"a host built with a {requestedRate} Hz audio consumer reported SampleRate={soundedHost.SampleRate}");
        }

        // One second of ticks guarantees at least one output frame regardless of whether the ROM's mix is silent —
        // a powered mixer emits recentered zero frames, and a powered-off one emits true-silence frames; either way
        // the ring is non-empty once configured, so this proves the drain path itself, not ROM content.
        _ = soundedHost.Step(
            deltaTicks: FixedTickConversion.TicksPerSecond,
            inputs: MachinePads.One(input: in input)
        );

        var drained = 0;
        int written;

        do {
            written = soundedHost.ReadSamples(destination: probe);
            drained += written;
        } while (written == probe.Length);

        if (drained == 0) {
            return QueuedHostProbeResult.Fail(detail: $"an attached {requestedRate} Hz host yielded 0 audio samples after a full second of ticks");
        }

        return QueuedHostProbeResult.Pass(detail: $"detached host: SampleRate=0, 0 samples over 1s of ticks; attached host: SampleRate={requestedRate}, {drained} samples drained");
    }
    /// <summary>Verifies the bounded queue admits a finite number of incomplete exact segments, waits for one completion
    /// under sustained pressure, reports that backpressure observably, and then accepts and completes every segment
    /// without dropping any accepted work.</summary>
    /// <typeparam name="THost">The queued host under test.</typeparam>
    /// <param name="withContent">Builds a fresh assigned host (with the core's synthetic content).</param>
    /// <returns>The contract result.</returns>
    public static QueuedHostProbeResult VerifyBackpressure<THost>(Func<THost> withContent)
        where THost : QueuedMachineHost, IQueuedMachineRuntime {
        using var host = withContent();
        var input = MachinePadState.Neutral;
        var accepted = 0L;
        var observedBackpressure = false;
        var submissionLimit = (host.MaximumPendingSteps + 32);

        for (var index = 0; (index < submissionLimit); ++index) {
            var submission = host.Submit(
                deltaTicks: FixedTickConversion.TicksPerSecond,
                inputs: MachinePads.One(input: in input)
            );

            if (submission == QueuedMachineSubmission.Rejected) {
                return QueuedHostProbeResult.Fail(detail: $"healthy assigned host rejected segment {(index + 1)}");
            }

            ++accepted;

            if (submission == QueuedMachineSubmission.AcceptedAfterBackpressure) {
                observedBackpressure = true;

                break;
            }
        }

        if (!observedBackpressure) {
            return QueuedHostProbeResult.Fail(detail: $"producer never observed the {host.MaximumPendingSteps}-segment capacity over {submissionLimit} one-second segments");
        }

        if (
            (host.PendingSteps < 0L) ||
            (host.PendingSteps > host.MaximumPendingSteps)
        ) {
            return QueuedHostProbeResult.Fail(detail: $"pending segment count {host.PendingSteps} escaped capacity {host.MaximumPendingSteps}");
        }

        if (host.BackpressureEvents != 1L) {
            return QueuedHostProbeResult.Fail(detail: $"expected one backpressure event, observed {host.BackpressureEvents}");
        }

        host.FlushSave();

        if (
            (host.CompletedSteps != accepted) ||
            (host.PendingSteps != 0L)
        ) {
            return QueuedHostProbeResult.Fail(detail: $"accepted {accepted} exact segments but drained completed={host.CompletedSteps}, pending={host.PendingSteps}");
        }

        return QueuedHostProbeResult.Pass(detail: $"bounded queue accepted and completed all {accepted} exact segments; capacity={host.MaximumPendingSteps}, backpressure={host.BackpressureEvents}");
    }
    /// <summary>Proves queued checkpoint import and continuation using complete core bytes, held inputs,
    /// fractional pacing, accepted-work barriers, and playback settings across independent hosts.</summary>
    /// <param name="withContent">Creates a fresh assigned runtime over the same synthetic content.</param>
    /// <typeparam name="THost">The concrete queued host under test.</typeparam>
    /// <returns>The durable checkpoint contract result.</returns>
    public static QueuedHostProbeResult VerifyCheckpoint<THost>(Func<THost> withContent) where THost : QueuedMachineHost {
        using var source = withContent();
        using var target = withContent();
        var budget = (FixedTickConversion.PerRate(ratePerSecond: 60) + 1);

        source.SetFastForward(factor: 3);
        for (var index = 0; (index < 18); index++) {
            source.Seats[0].SetState(state: ScheduledInput(frame: index));
            _ = source.Submit(deltaTicks: budget);
        }
        var checkpoint = source.CaptureCheckpoint();

        if (
            (source.PendingSteps != 0) ||
            (source.CompletedSteps != 18)
        ) {
            return QueuedHostProbeResult.Fail(detail: "checkpoint did not drain every accepted step");
        }
        var decoded = QueuedMachineCheckpoint.Decode(bytes: checkpoint);

        if (decoded.Checkpoint.CycleRemainder == 0) { return QueuedHostProbeResult.Fail(detail: "checkpoint probe did not exercise fractional pacing"); }
        var untouched = target.CaptureCheckpoint();
        var corrupted = checkpoint.ToArray();

        corrupted[^1] ^= 1;
        try { target.RestoreCheckpoint(checkpoint: corrupted); return QueuedHostProbeResult.Fail(detail: "corrupt checkpoint was accepted"); } catch (InvalidDataException) { }
        var wrongIdentity = (decoded.Checkpoint with { Identity = "different-content" }).Encode(
            inputs: decoded.Inputs,
            seats: decoded.Seats
        );

        try { target.RestoreCheckpoint(checkpoint: wrongIdentity); return QueuedHostProbeResult.Fail(detail: "wrong-content checkpoint was accepted"); } catch (InvalidOperationException) { }
        if (!untouched.AsSpan().SequenceEqual(other: target.CaptureCheckpoint())) {
            return QueuedHostProbeResult.Fail(detail: "a refused checkpoint changed the fresh runtime");
        }
        target.RestoreCheckpoint(checkpoint: checkpoint);
        if (!checkpoint.AsSpan().SequenceEqual(other: target.CaptureCheckpoint())) {
            return QueuedHostProbeResult.Fail(detail: "checkpoint import changed complete machine or host state");
        }
        // The first suffix segment intentionally keeps the captured input; subsequent ones change the full pad.
        for (var index = 0; (index < 32); index++) {
            if (index != 0) {
                var input = ScheduledInput(frame: (index + 18));

                source.Seats[0].SetState(state: input); target.Seats[0].SetState(state: input);
            }
            _ = source.Advance(deltaTicks: (budget + ((ulong)(index % 7))));
            _ = target.Advance(deltaTicks: (budget + ((ulong)(index % 7))));
            if (!source.CaptureCheckpoint().AsSpan().SequenceEqual(other: target.CaptureCheckpoint())) {
                return QueuedHostProbeResult.Fail(detail: $"checkpoint continuation diverged at suffix segment {index}");
            }
        }
        source.SetRewindEnabled(enabled: true);
        try { _ = source.CaptureCheckpoint(); return QueuedHostProbeResult.Fail(detail: "checkpoint silently discarded enabled rewind history"); } catch (InvalidOperationException) { }
        return QueuedHostProbeResult.Pass(detail: "queued capture drained all accepted work; independent import and continuation preserved full core state, held input, fractional pacing, playback settings, and step count; corruption and identity mismatch left the target unchanged");
    }
    /// <summary>Verifies that dividing a segment never changes where the machine ends up, and that the division is what
    /// puts every native frame in the video output. Two hosts run the same 30 Hz segments, about two native frames
    /// each, under the same changing input: one in parts (<see cref="MachineSegment"/>), one whole
    /// (<see cref="QueuedMachineWorker.DividesSegments"/> off, the reference). Their checkpoints, which hold the whole
    /// core state, the carried cycle phase and the step count, must be byte-identical; the divided host must have staged
    /// one frame per native frame the machine completed, where the whole one stages at most one a segment. Two further
    /// hosts then take the same segments with a controller change scheduled inside each and must agree with each other,
    /// with their ports holding each segment's last image.</summary>
    /// <typeparam name="THost">The queued host under test.</typeparam>
    /// <param name="withContent">Builds a fresh assigned host with the core's synthetic content.</param>
    /// <returns>The contract result.</returns>
    public static QueuedHostProbeResult VerifySegmentParts<THost>(Func<THost> withContent) where THost : QueuedMachineHost {
        var budget = FixedTickConversion.PerRate(ratePerSecond: 30U);

        using var divided = withContent();
        using var whole = withContent();

        whole.Worker.DividesSegments = false;

        var nativeBefore = divided.Worker.NativeFrameIndex;
        var stagedBefore = divided.StagedFrames;
        var wholeStagedBefore = whole.StagedFrames;

        for (var step = 0; (step < SegmentPartsSteps); step++) {
            var input = ScheduledInput(frame: (step / 3));

            divided.Seats[0].SetState(state: in input);
            whole.Seats[0].SetState(state: in input);

            if (
                (divided.Submit(deltaTicks: budget) == QueuedMachineSubmission.Rejected) ||
                (whole.Submit(deltaTicks: budget) == QueuedMachineSubmission.Rejected)
            ) {
                return QueuedHostProbeResult.Fail(detail: $"segment {step} was rejected");
            }
        }

        // A checkpoint joins the queue behind every accepted segment, so both hosts are read at the same instant.
        if (!divided.CaptureCheckpoint().AsSpan().SequenceEqual(other: whole.CaptureCheckpoint())) {
            return QueuedHostProbeResult.Fail(detail: $"{SegmentPartsSteps} segments run in parts left another state than the same segments run whole");
        }

        var native = (divided.Worker.NativeFrameIndex - nativeBefore);
        var staged = (divided.StagedFrames - stagedBefore);
        var wholeStaged = (whole.StagedFrames - wholeStagedBefore);

        if (Math.Abs(value: (staged - native)) > 1L) {
            return QueuedHostProbeResult.Fail(detail: $"the machine completed {native} native frames over {SegmentPartsSteps} segments and its output took {staged}: every native frame is staged once");
        }
        if (wholeStaged > SegmentPartsSteps) {
            return QueuedHostProbeResult.Fail(detail: $"the reference staged {wholeStaged} frames over {SegmentPartsSteps} whole segments: a whole segment stages at most one");
        }

        using var first = withContent();
        using var second = withContent();

        for (var step = 0; (step < SegmentPartsSteps); step++) {
            var start = ScheduledInput(frame: step);
            var middle = ScheduledInput(frame: (step + 3));
            var last = ScheduledInput(frame: (step + 5));
            var offset = ((budget * ((ulong)((step % 7) + 1))) / 9UL);

            foreach (var host in (ReadOnlySpan<THost>)[first, second]) {
                host.Seats[0].SetState(state: in start);
                host.Seats[0].SetState(
                    offsetTicks: offset,
                    state: in middle
                );
                host.Seats[0].SetState(
                    offsetTicks: (offset + 1UL),
                    state: in last
                );
                _ = host.Submit(deltaTicks: budget);

                if (!host.Seats[0].State.Equals(other: last)) {
                    return QueuedHostProbeResult.Fail(detail: $"after segment {step} a port did not hold the last image scheduled inside it");
                }
            }
        }

        if (!first.CaptureCheckpoint().AsSpan().SequenceEqual(other: second.CaptureCheckpoint())) {
            return QueuedHostProbeResult.Fail(detail: "two hosts given the same controller changes inside each segment diverged");
        }

        // A display at twice the segment rate, 60 Hz here, reading each segment's frames at the two positions it
        // presents inside it: it must take the machine's frames in order, one per presented frame, and skip one only
        // where the machine's rate is above its own.
        using var displayed = withContent();

        var (region, _) = FrameRegion(host: displayed);
        var displayedNative = displayed.Worker.NativeFrameIndex;
        var held = displayed.WriteFrame(region: region);
        var taken = 0L;
        var skipped = 0L;

        for (var step = 0; (step < SegmentPartsSteps); step++) {
            _ = displayed.Submit(deltaTicks: budget);
            // A memory read joins the queue behind the segment, so its frames are queued before the display reads.
            _ = displayed.PeekByte(address: 0);

            for (var present = 0UL; (present < 2UL); present++) {
                var frame = displayed.WriteFrame(
                    dueTicks: ((((ulong)step) * budget) + (((1UL + (2UL * present)) * budget) / 4UL)),
                    held: held,
                    region: region
                );

                if (frame < held) {
                    return QueuedHostProbeResult.Fail(detail: $"a display holding frame {held} was handed the older frame {frame}");
                }
                if (frame > held) {
                    taken++;
                    skipped += ((frame - held) - 1L);
                }

                held = frame;
            }
        }

        displayedNative = (displayed.Worker.NativeFrameIndex - displayedNative);

        // The display runs at 60 Hz exactly and no machine runs more than a quarter of a percent above it, so it may
        // skip one frame over this span and, with the last frames not yet due, end at most a few behind.
        if (
            (skipped > 1L) ||
            (taken < (displayedNative - 4L))
        ) {
            return QueuedHostProbeResult.Fail(detail: $"a 60 Hz display took {taken} of {displayedNative} native frames and skipped {skipped}: it shows every frame the machine completes");
        }

        return QueuedHostProbeResult.Pass(detail: $"{SegmentPartsSteps} segments run in parts and whole left byte-identical checkpoints; the parts staged {staged} frames for {native} native frames (the whole segments {wholeStaged}); two hosts given the same controller changes inside each segment agreed; a 60 Hz display took {taken} of {displayedNative} native frames, skipping {skipped}");
    }
    /// <summary>Verifies the debug memory window (<see cref="IMachineMemoryPeek"/>) is marshaled through the worker
    /// rather than racing the running core: the marshaled poke path is deterministic (the serial reference — two
    /// identical ordered step/poke schedules reach a byte-identical image), cross-thread peek hammering leaves state
    /// replay-identical to an unhammered run (peek is side-effect-free even under concurrency), and, while a producer
    /// thread streams exact step segments, poke/peek round-trips to an address the streaming ROM never writes stay
    /// coherent and never fault the queue. The replay legs use full 60 Hz steps; the concurrent round-trips use
    /// shorter 480 Hz steps so each memory barrier does not wait behind a queue of complete frames. Producer
    /// participation is required before the first round-trip. Only a host that advertises
    /// <see cref="IMachineMemoryPeek"/> runs this.</summary>
    /// <typeparam name="THost">The queued host under test.</typeparam>
    /// <param name="withContent">Builds a fresh assigned host (with the core's synthetic content).</param>
    /// <param name="scratchAddress">A writable bus address the synthetic content's ROM never writes, used for the
    /// poke/peek round-trips.</param>
    /// <param name="regionStart">The first bus address of the ROM-written region compared for reproducibility.</param>
    /// <param name="regionLength">The length of that compared region.</param>
    /// <returns>The contract result.</returns>
    public static QueuedHostProbeResult VerifyConcurrentMemoryAccess<THost>(Func<THost> withContent, int scratchAddress, int regionStart, int regionLength)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, IMachineMemoryPeek {
        const int Steps = 90;
        const int Hammers = 400;

        var budget = FixedTickConversion.PerRate(ratePerSecond: 60);
        var input = MachinePadState.Neutral;
        var lastPoke = ((byte)((Steps - 1) & 0xFF));

        // Check 1 — the marshaled poke path is deterministic (the serial reference). Two hosts driven with the identical
        // strictly-ordered [step, poke] schedule reach a byte-identical ROM-written image; synchronous Step drains and
        // PokeByte blocks on its barrier, so the schedule is fully ordered and each poke lands coherently between steps.
        byte[] referenceRegion;

        using (var host = withContent()) {
            DriveOrderedPokeSchedule(
                budget: budget,
                host: host,
                input: in input,
                scratchAddress: scratchAddress,
                steps: Steps
            );

            if (host.PeekByte(address: scratchAddress) != lastPoke) {
                return QueuedHostProbeResult.Fail(detail: $"a marshaled poke did not land: peeked 0x{host.PeekByte(address: scratchAddress):X2} at 0x{scratchAddress:X4}, expected 0x{lastPoke:X2}");
            }

            referenceRegion = SnapshotRegion(
                host: host,
                length: regionLength,
                start: regionStart
            );

            if (host.QueueFault is { } fault) {
                return QueuedHostProbeResult.Fail(detail: $"ordered poke-schedule host faulted: {fault}");
            }
        }

        using (var replay = withContent()) {
            DriveOrderedPokeSchedule(
                budget: budget,
                host: replay,
                input: in input,
                scratchAddress: scratchAddress,
                steps: Steps
            );

            if (!SnapshotRegion(
                host: replay,
                length: regionLength,
                start: regionStart
            ).AsSpan().SequenceEqual(other: referenceRegion)) {
                return QueuedHostProbeResult.Fail(detail: "the marshaled poke schedule was not reproducible — two identical [step, poke] runs diverged");
            }
        }

        // Check 2 — peek is side-effect-free under concurrency. Drive an identical step schedule on two hosts, hammering
        // one with cross-thread peeks throughout (pokes absent); a peek that perturbed the core or advanced a
        // time-dependent component would leave the hammered run diverged from the unhammered one.
        var concurrent = VerifyPeekIsSideEffectFree(
            budget: budget,
            input: in input,
            regionLength: regionLength,
            regionStart: regionStart,
            steps: Steps,
            withContent: withContent
        );

        if (concurrent is not null) {
            return concurrent.Value;
        }

        // Check 3 — concurrent poke/peek coherence and fault-freedom while a producer thread streams exact step segments.
        // Memory marshaling needs running core work, not a complete video frame before every memory request.
        // Keep all 400 round-trips; the two replay legs above still exercise their full frame schedules.
        var stress = VerifyConcurrentPokeStress(
            budget: FixedTickConversion.PerRate(ratePerSecond: 480),
            hammers: Hammers,
            input: in input,
            scratchAddress: scratchAddress,
            withContent: withContent
        );

        return (stress ?? QueuedHostProbeResult.Pass(detail: $"marshaled poke schedule reproducible; {Hammers} concurrent poke/peek round-trips coherent and fault-free; peek-hammering left state replay-identical"));
    }
    /// <summary>Verifies frames are written into an uploaded source's region whole: an empty host writes its opaque black
    /// frame and leaves the header alone, an unchanged frame repeats its sequence, a short region is refused, and while
    /// the worker completes newer frames on its own thread every write of one sequence carries the same bytes and the
    /// sequence never falls.</summary>
    /// <typeparam name="THost">The queued host under test.</typeparam>
    /// <param name="withContent">Builds a fresh assigned host (with the core's synthetic content).</param>
    /// <param name="empty">Builds a fresh empty (unassigned) host.</param>
    /// <returns>The contract result.</returns>
    public static QueuedHostProbeResult VerifyFramePublication<THost>(Func<THost> withContent, Func<THost> empty)
        where THost : QueuedMachineHost, IQueuedMachineRuntime {
        var empties = VerifyEmptyFrameWrite(empty: empty);

        if (empties is not null) {
            return empties.Value;
        }

        var whole = VerifyWholeFrameWrites(withContent: withContent);

        return (whole ?? QueuedHostProbeResult.Pass(detail: "frames written whole into an uploaded source's region, header untouched, sequences monotonic while the worker kept completing frames"));
    }
    /// <summary>Verifies the machine-neutral time-travel contract the <see cref="MachineTimeTravel{TInput}"/> layer owns
    /// over the queued host: durable checkpoints preserve complete state and matching continuation in a fresh host;
    /// rewind lands on the true past frame and a restored instant plus identical future ticks buys
    /// identical budgets (the host tick-to-cycle accumulator is restored atomically with the core); the runahead
    /// lookahead stays exactly N native frames ahead over a long mismatched-cadence horizon and under fast-forward
    /// without ever perturbing the authoritative machine; an over-cap fast-forward factor clamps instead of faulting the
    /// worker loop; and a rewind clears the abandoned future's queued host audio. The <paramref name="observe"/> delegate
    /// returns a deterministic fingerprint of the AUTHORITATIVE machine's state — a peek fold for a host that exposes a
    /// debug window, its emitted light otherwise — so both cores run the identical checks over whatever each can see.</summary>
    /// <typeparam name="THost">The queued host under test.</typeparam>
    /// <param name="withContent">Builds a fresh assigned host (no audio) with the core's synthetic content.</param>
    /// <param name="withAudio">Builds a fresh assigned host WITH an audio consumer and the core's synthetic content.</param>
    /// <param name="observe">A deterministic fingerprint of the authoritative machine's current state.</param>
    /// <returns>The contract result.</returns>
    public static QueuedHostProbeResult VerifyTimeTravel<THost>(Func<THost> withContent, Func<THost> withAudio, Func<THost, long> observe)
        where THost : QueuedMachineHost, IQueuedMachineRuntime, ITimeTravelMachine, IAudioMachine, IFeedbackMachine {
        var checkpoint = VerifyCheckpoint(withContent: withContent);

        if (!checkpoint.Passed) { return checkpoint; }
        // A remainder-bearing per-frame budget: 60 Hz submissions against a ~59.73 Hz native cadence leave a tick→cycle
        // remainder every frame, so both the accumulator restoration (rewind) and the mismatched-cadence lead (runahead)
        // are genuinely exercised rather than hidden behind a whole-cycle budget.
        var budget = FixedTickConversion.PerRate(ratePerSecond: 60);

        var rewind = VerifyRewindDeterminism(
            budget: budget,
            observe: observe,
            withContent: withContent
        );

        if (rewind is not null) {
            return rewind.Value;
        }

        var fastForwardSubsteps = VerifyFastForwardSubsteps(
            budget: budget,
            observe: observe,
            withContent: withContent
        );

        if (fastForwardSubsteps is not null) {
            return fastForwardSubsteps.Value;
        }

        var landingPreference = VerifyRewindLandingPreference();

        if (landingPreference is not null) {
            return landingPreference.Value;
        }

        var runahead = VerifyRunaheadLead(
            budget: budget,
            observe: observe,
            withContent: withContent
        );

        if (runahead is not null) {
            return runahead.Value;
        }

        var cap = VerifyFastForwardCap(
            budget: budget,
            withContent: withContent
        );

        if (cap is not null) {
            return cap.Value;
        }

        var budgetCeiling = VerifyRewindBudgetCeiling();

        if (budgetCeiling is not null) {
            return budgetCeiling.Value;
        }

        var audio = VerifyRewindClearsAudio(
            budget: budget,
            withAudio: withAudio
        );

        return (audio ?? QueuedHostProbeResult.Pass(detail: $"rewind lands the true past frame and restores accumulator phase (identical future ticks → identical state); x{FastForwardFactor} sub-steps matched the 1x trajectory and retained a one-native-frame rewind landing; younger-side lookup stayed inside the requested window; runahead held its {RunaheadFrames}-frame lead over {LongHorizon} mismatched-cadence frames and under x{FastForwardFactor} fast-forward without perturbing the authority; over-cap fast-forward clamped to x{MachineTimeTravel<MachinePadState>.MaxFastForwardFactor} without faulting; rewind capacity rebuilt under snapshot growth, a below-two-span budget retained one span, and a below-one-span budget was rejected; rewind cleared the abandoned-future audio"));
    }

    // A minimal deterministic core with a controlled-size state image — enough for the rewind budget and sparse-landing
    // checks to capture, restore, and replay exact frame distances. The lookahead surface is intentionally unused.
    private sealed class FixedStateCore(int stateBytes) : ITimeTravelMachineCore<byte> {
        private long m_cycle;
        private long m_frame;

        public bool CarriesBudgetOvershoot => true;
        public long CycleCount => m_cycle;
        public MachineCycleRate CycleRate => new(cycles: 1UL);
        public long CyclesPerFrame => 1L;
        public long CyclesToFrameEnd => 1L;
        public ReadOnlySpan<uint> Framebuffer => default;
        public long NativeFrameIndex => m_frame;
        public int StateBytes { get; set; } = stateBytes;

        // Advances a known native-frame distance so the host-layer probes can construct exact sparse histories.
        public void Advance(long frames = 1L) {
            m_cycle += frames;
            m_frame += frames;
        }
        public void ApplyInput(in byte input) { }
        public int CaptureState(ref byte[] buffer) {
            if (buffer.Length < StateBytes) {
                buffer = new byte[StateBytes];
            }

            BitConverter.TryWriteBytes(
                destination: buffer,
                value: m_cycle
            );
            BitConverter.TryWriteBytes(
                destination: buffer.AsSpan(start: sizeof(long)),
                value: m_frame
            );

            return StateBytes;
        }
        public ITimeTravelLookahead<byte> CreateLookahead() => throw new NotSupportedException();
        public void RestoreState(byte[] buffer, int length) {
            m_cycle = BitConverter.ToInt64(value: buffer);
            m_frame = BitConverter.ToInt64(
                startIndex: sizeof(long),
                value: buffer
            );
        }
        public void RunCycles(long cycles) => Advance(frames: cycles);
    }
}
