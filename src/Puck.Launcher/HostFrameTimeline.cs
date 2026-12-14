using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Memory;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Waiting;
using Puck.Hosting;
using Puck.Maths;

namespace Puck.Launcher;

/// <summary>The phases of one host iteration, in the order the loop runs them.</summary>
public enum HostFramePhase {
    /// <summary>Window events and input capture.</summary>
    Input,
    /// <summary>The console command drain and its echo flush.</summary>
    Commands,
    /// <summary>The fixed-step simulation's whole steps.</summary>
    Simulate,
    /// <summary>The frame's start: the process account's memory service (<see cref="DeviceMemoryReadings.Refresh"/>,
    /// charged apart by <see cref="HostFrameTimeline.NoteMemoryService"/>) and the presenter's wait for the previous
    /// frames' GPU work.</summary>
    Begin,
    /// <summary>The render root's frame.</summary>
    Produce,
    /// <summary>The capture controller and the present.</summary>
    Present,
    /// <summary>The pacer's wait for the next slot.</summary>
    Wait,
}
/// <summary>
/// The windowed or headless host's per-iteration timeline: a ring of the latest iterations, each the interval from its start to
/// the next one's, split into the loop's phases, with its fixed steps, the garbage collections and pause time that fell
/// inside it and the bytes every thread allocated in it, beside an independent per-step cost ring. The <c>host.frames</c> verb reads both. Phase 1 runs
/// both on the host pump thread; counters use atomic operations for the future thread split.
/// </summary>
/// <remarks>The frame ring uses fixed storage. World-detail buffers grow as needed. Only a reading formats text.</remarks>
public sealed class HostFrameTimeline : IDisposable {
    /// <summary>The iterations the ring holds.</summary>
    public const int Capacity = 4096;
    /// <summary>The iterations the boot recording holds: about four minutes at 60 iterations a second.</summary>
    public const int BootCapacity = 16384;

    private const int PhaseCount = 7;

    private readonly NativeStorage m_storage = new();
    private readonly OwnedBuffer<long> m_phases;
    private readonly OwnedBuffer<long> m_intervals;
    private readonly OwnedBuffer<long> m_pauses;
    private readonly OwnedBuffer<int> m_steps;
    private readonly OwnedBuffer<long> m_late;
    // The period each iteration's pacer paced it to (NotePacedPeriod), in TimeSpan ticks; zero for one nothing paced.
    private readonly OwnedBuffer<long> m_periods;
    // The Stopwatch ticks each iteration's thread spent running its registered services inside its serviced waits
    // (HostWaits.ServicedTicks), and the reading the open iteration started from.
    private readonly OwnedBuffer<long> m_serviced;
    private long m_servicedStart;
    // The most a service finished past its deadline during each iteration (HostWaits.TakeServiceOverrun, taken at each
    // iteration's start), in TimeSpan ticks, and whose it was: the figure a report prints belongs to its window.
    // The host's answer to whether what a reading measures is at rest, asked when a reading prints.
    private readonly Func<IMeasurementState?>? m_measurement;
    private readonly OwnedBuffer<long> m_serviceOverrun;
    private readonly string?[] m_serviceOverrunReason = new string?[Capacity];
    private readonly OwnedBuffer<int> m_collections;
    private readonly OwnedBuffer<long> m_allocated;
    private readonly OwnedBuffer<long> m_threadAllocated;
    private readonly OwnedBuffer<long> m_produceBlocked;
    // Every fence wait outside the pacer's wait (HostFrameSample.Blocked), which an iteration's work leaves out.
    private readonly OwnedBuffer<long> m_blocked;
    // Where the iteration's longest device wait of 20 ms or more blocked (HostWaits.TakeLongestDeviceWait), or null.
    private readonly string?[] m_fenceSites = new string?[Capacity];
    // The memory service's parts each iteration's start ran (NoteMemoryService), in the timeline's ticks.
    private readonly OwnedBuffer<DeviceMemoryService> m_memory;
    private readonly OwnedBuffer<HostFrameWorkTimes> m_workParts;
    // The residency captures and preparations each iteration's produce ran, by cause (HostFrameWork.Captures, Prepares).
    private readonly OwnedBuffer<HostPrepareCounts> m_captures;
    private readonly OwnedBuffer<HostPrepareCounts> m_prepares;
    private readonly long[] m_open = new long[PhaseCount];
    private readonly OwnedBuffer<long> m_tickCosts;
    private readonly OwnedBuffer<long> m_controlGaps;
    private readonly OwnedBuffer<bool> m_besideStep;

    private long m_tickCount;
    private long m_shedSteps;

    private readonly long m_frequency;

    private long m_count;
    private long m_iterationStart;
    private long m_phaseStart;
    private long m_pauseStart;
    private int m_gen0;
    private int m_gen1;
    private int m_gen2;
    private long m_allocatedStart;
    private long m_threadAllocatedStart;
    private long m_blockedAtMark;
    // The thread's allocated bytes at the last mark, and what the open phase spent inside the render root's calls
    // (Produce): this clock's ticks, the fence waits' stopwatch ticks and the bytes. The produce phase's mark charges the
    // rest of the phase to the host's own part (HostFrameWorkPart.Host).
    private long m_allocatedAtMark;
    private long m_openRootTicks;
    private long m_openRootBlocked;
    private long m_openRootBytes;
    private long m_openProduceBlocked;
    private long m_openBlocked;
    private DeviceMemoryService m_openMemory;
    private int m_openSteps;
    private long m_openLate;
    private long m_openControlGap;
    private bool m_openBesideStep;
    private long m_lastControl;
    private HostFrameRecording? m_recording;
    private HostTickWindow? m_tickWindow;
    // The reading windows host.frames stamps: the rolling window opens at the last Reset (at the host's start, never
    // settled, until one), the tick window at TryOpenTickWindow.
    private ReadingWindow m_window = ReadingWindow.AtStart();
    private ReadingWindow? m_tickReading;
    // The period the open iteration's pacer paces it to (NotePacedPeriod), in TimeSpan ticks; zero until one does.
    private long m_openPeriod;

    /// <summary>The share of the period past it an interval may run before it counts as over (<see cref="Describe"/>): a
    /// tenth, above a vsync-paced interval's jitter around the display's measured period and well under the half period
    /// past which an interval is no longer one refresh.</summary>
    public const double IntervalTolerance = 0.1;

    /// <summary>Creates a timeline over the given clock.</summary>
    /// <param name="time">The host loop's clock.</param>
    /// <param name="measurement">The source of the World's measurement state, which stamps each reading settled or
    /// partial; <see langword="null"/> when no World supplies one, and the stamp then reads unknown.</param>
    public HostFrameTimeline(TimeProvider time, Func<IMeasurementState?>? measurement = null) {
        ArgumentNullException.ThrowIfNull(time);

        m_phases = m_storage.Buffer<long>(Capacity * PhaseCount);
        m_intervals = m_storage.Buffer<long>(Capacity);
        m_pauses = m_storage.Buffer<long>(Capacity);
        m_steps = m_storage.Buffer<int>(Capacity);
        m_late = m_storage.Buffer<long>(Capacity);
        m_periods = m_storage.Buffer<long>(Capacity);
        m_serviced = m_storage.Buffer<long>(Capacity);
        m_serviceOverrun = m_storage.Buffer<long>(Capacity);
        m_collections = m_storage.Buffer<int>(Capacity * 3);
        m_allocated = m_storage.Buffer<long>(Capacity);
        m_threadAllocated = m_storage.Buffer<long>(Capacity);
        m_produceBlocked = m_storage.Buffer<long>(Capacity);
        m_blocked = m_storage.Buffer<long>(Capacity);
        m_memory = m_storage.Buffer<DeviceMemoryService>(Capacity);
        m_workParts = m_storage.Buffer<HostFrameWorkTimes>(Capacity);
        m_captures = m_storage.Buffer<HostPrepareCounts>(Capacity);
        m_prepares = m_storage.Buffer<HostPrepareCounts>(Capacity);
        m_tickCosts = m_storage.Buffer<long>(Capacity);
        m_controlGaps = m_storage.Buffer<long>(Capacity);
        m_besideStep = m_storage.Buffer<bool>(Capacity);
        Time = time;
        m_measurement = measurement;
        // Every host has a timeline, so the process's load history starts with the host and covers its every reading.
        _ = ReadingHistory.Start();
        m_frequency = time.TimestampFrequency;
        Boot = new HostFrameRecording(capacity: BootCapacity) { Frequency = m_frequency };
    }

    /// <summary>Gets the clock the timeline reads.</summary>
    public TimeProvider Time { get; }
    /// <summary>Gets the first <see cref="BootCapacity"/> iterations the host ran, from its first, kept for the life of
    /// the host and unaffected by <see cref="Reset"/>: the boot a benchmark reports as its own span. Later iterations are
    /// counted in <see cref="HostFrameRecording.Dropped"/> and not kept.</summary>
    public HostFrameRecording Boot { get; }
    /// <summary>Gets the recording every closing iteration is also written to, or <see langword="null"/>.</summary>
    public HostFrameRecording? Recording => m_recording;
    internal HostFrameWork FrameWork { get; } = new();

    // The render root's frame, measured as the frame's own part (HostFrameWorkPart.Frame) beneath which every named part
    // of produce takes its share; the call's span, device waits and bytes are kept so the produce phase's mark charges what
    // the host did around it to HostFrameWorkPart.Host.
    internal RootFrame Produce(IRenderRoot root, in FrameContext context) {
        var entered = Time.GetTimestamp();
        var blocked = HostWaits.DeviceBlocked;
        var allocated = GC.GetAllocatedBytesForCurrentThread();

        try {
            using var binding = FrameWork.Bind();
            using var frame = HostFrameWork.Measure(part: HostFrameWorkPart.Frame);

            return root.ProduceFrame(context: in context);
        } finally {
            m_openRootTicks += (Time.GetTimestamp() - entered);
            m_openRootBlocked += (HostWaits.DeviceBlocked - blocked);
            m_openRootBytes += (GC.GetAllocatedBytesForCurrentThread() - allocated);
        }
    }

    /// <summary>Registers interval and work readings over this timeline's closed iterations. Both the latest value
    /// and the recent series use the same ring and units as <c>host.frames</c>; reading never resets it.</summary>
    /// <param name="readings">The host's presentation registry.</param>
    public void RegisterReadings(PresentationReadings readings) {
        readings.Register("host.frames.interval", () => ReadIteration(m_count - 1, false), destination => CopyRecent(destination, false));
        readings.Register("host.frames.work", () => ReadIteration(m_count - 1, true), destination => CopyRecent(destination, true));
    }

    private PresentationReading ReadIteration(long index, bool work) {
        if (index < 0) { return new(PresentationReadingState.Unmeasured); }
        var slot = (int)(index % Capacity);
        return new(PresentationReadingState.Present, work ? WorkOf(slot) : Milliseconds(m_intervals[slot]), Sequence: index);
    }

    private int CopyRecent(Span<PresentationReading> destination, bool work) {
        var count = (int)Math.Min(Math.Min(m_count, Capacity), destination.Length);
        for (var index = 0; index < count; index++) {
            destination[index] = ReadIteration(m_count - count + index, work);
        }
        return count;
    }

    /// <summary>Stops writing and releases the boot recording's native storage.</summary>
    public void Dispose() {
        m_recording = null;
        Boot.Dispose();
        m_storage.Dispose();
    }

    /// <summary>Starts writing every iteration that closes from now on to a recording as well as the ring. The ring
    /// and <see cref="Reset"/> are unaffected, so a reader of <c>host.frames</c> sees what it saw before.</summary>
    /// <param name="recording">The recording to write.</param>
    /// <exception cref="InvalidOperationException">A recording is already being written.</exception>
    public void StartRecording(HostFrameRecording recording) {
        ArgumentNullException.ThrowIfNull(recording);
        if (m_recording is not null) {
            throw new InvalidOperationException(message: "The timeline is already writing a recording.");
        }

        recording.Frequency = m_frequency;
        m_recording = recording;
    }
    /// <summary>Stops writing the recording.</summary>
    /// <returns>The recording that was being written, or <see langword="null"/> when none was.</returns>
    public HostFrameRecording? StopRecording() {
        var recording = m_recording;

        m_recording = null;

        return recording;
    }

    /// <summary>Closes the iteration in progress, if any, and opens the next one.</summary>
    public void BeginIteration() {
        var now = Time.GetTimestamp();
        var pause = GC.GetTotalPauseDuration().Ticks;
        var gen0 = GC.CollectionCount(generation: 0);
        var gen1 = GC.CollectionCount(generation: 1);
        var gen2 = GC.CollectionCount(generation: 2);
        var allocated = GC.GetTotalAllocatedBytes(precise: false);
        var threadAllocated = GC.GetAllocatedBytesForCurrentThread();
        var overrun = HostWaits.TakeServiceOverrun(reason: out var overrunReason);

        if (m_iterationStart != 0L) {
            var slot = ((int)(m_count % Capacity));

            m_serviceOverrun[slot] = overrun.Ticks;
            m_serviceOverrunReason[slot] = overrunReason;
            m_intervals[slot] = (now - m_iterationStart);
            m_pauses[slot] = (pause - m_pauseStart);
            m_allocated[slot] = (allocated - m_allocatedStart);
            m_threadAllocated[slot] = (threadAllocated - m_threadAllocatedStart);
            m_produceBlocked[slot] = m_openProduceBlocked;
            m_blocked[slot] = m_openBlocked;
            m_fenceSites[slot] = HostWaits.TakeLongestDeviceWait().Site;
            m_memory[slot] = m_openMemory;
            m_workParts[slot] = FrameWork.Times;
            m_captures[slot] = FrameWork.Captures;
            m_prepares[slot] = FrameWork.Prepares;
            m_steps[slot] = m_openSteps;
            m_late[slot] = m_openLate;
            m_periods[slot] = m_openPeriod;
            m_serviced[slot] = (HostWaits.ServicedTicks - m_servicedStart);
            m_controlGaps[slot] = m_openControlGap;
            m_besideStep[slot] = m_openBesideStep;
            m_collections[(slot * 3)] = (gen0 - m_gen0);
            m_collections[((slot * 3) + 1)] = (gen1 - m_gen1);
            m_collections[((slot * 3) + 2)] = (gen2 - m_gen2);
            var sample = new HostFrameSample {
                Allocated = m_allocated[slot],
                Begin = m_open[((int)HostFramePhase.Begin)],
                Commands = m_open[((int)HostFramePhase.Commands)],
                Gen0 = (gen0 - m_gen0),
                Gen1 = (gen1 - m_gen1),
                Gen2 = (gen2 - m_gen2),
                Input = m_open[((int)HostFramePhase.Input)],
                Interval = m_intervals[slot],
                Late = m_openLate,
                Pause = m_pauses[slot],
                Present = m_open[((int)HostFramePhase.Present)],
                Produce = m_open[((int)HostFramePhase.Produce)],
                ProduceBlocked = m_openProduceBlocked,
                Blocked = m_openBlocked,
                Parts = m_workParts[slot],
                PartBytes = FrameWork.Bytes,
                ScheduledRenders = FrameWork.ScheduledRenders,
                Captures = m_captures[slot],
                Prepares = m_prepares[slot],
                Simulate = m_open[((int)HostFramePhase.Simulate)],
                Steps = m_openSteps,
                ThreadAllocated = m_threadAllocated[slot],
                Wait = m_open[((int)HostFramePhase.Wait)],
            };

            m_tickWindow?.AddIteration(parts: FrameWork.Times, simulate: sample.Simulate);
            Boot.Add(sample: sample, start: m_iterationStart);
            m_recording?.Add(sample: sample, start: m_iterationStart, worlds: FrameWork.Worlds);
            m_open.AsSpan().CopyTo(m_phases.AsSpan(start: slot * PhaseCount, length: PhaseCount));
            m_count++;
        }

        Array.Clear(array: m_open);
        FrameWork.Clear();
        m_openSteps = 0;
        m_openLate = 0L;
        m_openPeriod = 0L;
        m_openControlGap = 0L;
        m_openBesideStep = false;
        m_openProduceBlocked = 0L;
        m_openBlocked = 0L;
        m_openRootTicks = 0L;
        m_openRootBlocked = 0L;
        m_openRootBytes = 0L;
        m_allocatedAtMark = threadAllocated;
        m_openMemory = default;
        m_iterationStart = now;
        m_phaseStart = now;
        m_pauseStart = pause;
        m_gen0 = gen0;
        m_gen1 = gen1;
        m_gen2 = gen2;
        m_allocatedStart = allocated;
        m_threadAllocatedStart = threadAllocated;
        m_blockedAtMark = HostWaits.DeviceBlocked;
        _ = HostWaits.TakeLongestDeviceWait();
        m_servicedStart = HostWaits.ServicedTicks;
    }
    /// <summary>Charges the time since the previous mark to <paramref name="phase"/>, and the part of it the thread spent
    /// blocked waiting for the device (the wait door's device waits, <see cref="HostWaits.DeviceBlocked"/>: every GPU
    /// fence wait, the presentation ring's included) to the iteration's blocked time, outside the pacer's wait, and to
    /// <see cref="HostFramePhase.Produce"/>'s own. A produce phase's share outside the render root's frame (the host's own
    /// work around it, less its device waits) is charged to <see cref="HostFrameWorkPart.Host"/>, so the produce parts
    /// sum to the phase less its device waits. Marks run on the thread whose iteration this is.</summary>
    /// <param name="phase">The phase that just ran.</param>
    public void Mark(HostFramePhase phase) {
        var now = Time.GetTimestamp();
        var blocked = HostWaits.DeviceBlocked;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var span = (now - m_phaseStart);

        m_open[((int)phase)] += span;
        if (phase != HostFramePhase.Wait) {
            var fence = ((long)((blocked - m_blockedAtMark) * ((double)m_frequency / Stopwatch.Frequency)));

            m_openBlocked += fence;
            if (phase == HostFramePhase.Produce) {
                m_openProduceBlocked += fence;
                ChargeProduceHost(span: span, blocked: (blocked - m_blockedAtMark), allocated: (allocated - m_allocatedAtMark));
            }
        }
        m_phaseStart = now;
        m_blockedAtMark = blocked;
        m_allocatedAtMark = allocated;
    }
    // Charges the produce phase less the render root's calls inside it to the host's own part, in stopwatch ticks as
    // every part is: the phase's span less the calls' spans, less the fence waits outside the calls, which every part
    // leaves out; and the bytes the phase allocated outside the calls.
    private void ChargeProduceHost(long span, long blocked, long allocated) {
        var outside = ((long)((span - m_openRootTicks) * ((double)Stopwatch.Frequency / m_frequency)));

        FrameWork.Charge(bytes: (allocated - m_openRootBytes), part: HostFrameWorkPart.Host, ticks: (outside - (blocked - m_openRootBlocked)));
        m_openRootTicks = 0L;
        m_openRootBlocked = 0L;
        m_openRootBytes = 0L;
    }
    /// <summary>Records the parts of the process account's memory service the iteration's start ran
    /// (<see cref="DeviceMemoryReadings.Refresh"/>), which <see cref="HostFramePhase.Begin"/> holds beside the presenter's
    /// wait for the frame queue, so a long start names which it was. Moves no phase.</summary>
    /// <param name="service">The service's parts, in <see cref="Stopwatch"/> timestamp ticks.</param>
    public void NoteMemoryService(DeviceMemoryService service) {
        var scale = ((double)m_frequency / Stopwatch.Frequency);

        m_openMemory = new DeviceMemoryService(
            Owners: (m_openMemory.Owners + ((long)(service.Owners * scale))),
            Read: (m_openMemory.Read + ((long)(service.Read * scale))),
            Reserve: (m_openMemory.Reserve + ((long)(service.Reserve * scale))),
            Trim: (m_openMemory.Trim + ((long)(service.Trim * scale)))
        );
    }
    /// <summary>Records one control phase (a console drain): the gap since the previous one is charged to the iteration
    /// it ends in, which keeps its longest. The control gap bounds how late a console line, an MCP call or an input
    /// sample is read, whatever held the loop.</summary>
    public void NoteControlPhase() {
        var now = Time.GetTimestamp();

        if (m_lastControl != 0L) {
            m_openControlGap = Math.Max(val1: m_openControlGap, val2: (now - m_lastControl));
        }
        m_lastControl = now;
    }
    /// <summary>Records fixed steps the iteration collected: in its step section, after its frame, or in its pacing
    /// wait.</summary>
    /// <param name="steps">The step count.</param>
    public void NoteSteps(int steps) => m_openSteps += steps;
    /// <summary>Records that the iteration produced its frame while a step was still executing on the simulation's
    /// own thread.</summary>
    public void NoteProducedBesideStep() => m_openBesideStep = true;
    // Takes the tick execution a step thread reported into this iteration's work (HostFrameWork.Fold), converted from
    // stopwatch ticks to this timeline's clock ticks; zero when the simulation ran its tick on the pump thread.
    internal long TakeExecutedTicks() => ((long)(FrameWork.TakeExecuted() * (((double)m_frequency) / Stopwatch.Frequency)));

    /// <summary>Records one completed pump step's cost on the independent tick lane: the time a step thread spent
    /// executing the step's ticks, or, for a simulation that runs its tick on the pump thread, the time that thread
    /// spent in the step.</summary>
    /// <param name="ticks">The cost, in ticks of <see cref="Time"/>.</param>
    public void NoteTick(long ticks) {
        m_tickCosts[((int)(m_tickCount % Capacity))] = ticks;
        Interlocked.Increment(location: ref m_tickCount);
        m_tickWindow?.AddTick(cost: ticks, stamp: Time.GetTimestamp());
    }

    /// <summary>Opens a window over the simulation's ticks, which lasts until <see cref="CloseTickWindow"/>: every
    /// completed tick's cost and the frame thread's named tick work from now on. Runs on the host pump.</summary>
    /// <returns><see langword="false"/> when a window is already open.</returns>
    public bool TryOpenTickWindow() {
        if (m_tickWindow is not null) { return false; }

        m_tickWindow = new HostTickWindow(frequency: m_frequency, startStamp: Time.GetTimestamp(), shedAtStart: ShedSteps, openParts: FrameWork.Times, openSimulate: m_open[((int)HostFramePhase.Simulate)]);
        m_tickReading = ReadingWindow.Open(state: m_measurement?.Invoke());

        return true;
    }
    /// <summary>Closes the tick window and describes it, counting the work of the iteration in progress.</summary>
    /// <returns>The window as <c>HostTickWindow.Describe</c> writes it, or <see langword="null"/> when none is open.</returns>
    public JsonObject? CloseTickWindow() {
        if (m_tickWindow is not { } window) { return null; }

        m_tickWindow = null;
        window.AddIteration(parts: FrameWork.Times, simulate: m_open[((int)HostFramePhase.Simulate)]);

        var described = window.Describe(now: Time.GetTimestamp(), shed: ShedSteps);

        described["provenance"] = (m_tickReading ?? ReadingWindow.AtStart()).Close(state: m_measurement?.Invoke(), timing: true).ToJson();
        m_tickReading = null;

        return described;
    }
    /// <summary>Counts owed steps shed past the pump's catch-up bound.</summary>
    /// <param name="steps">The whole steps shed.</param>
    public void NoteShed(ulong steps) => Interlocked.Add(location1: ref m_shedSteps, value: checked((long)steps));

    /// <summary>The total number of shed steps since this host started. Frame-window resets do not reset it.</summary>
    public long ShedSteps => Interlocked.Read(location: ref m_shedSteps);

    /// <summary>Records how far past its deadline the pacer's wait returned, for an iteration whose wait slept.</summary>
    /// <param name="ticks">The overshoot, in the clock's timestamp ticks.</param>
    public void NoteLate(long ticks) => m_openLate = ticks;

    /// <summary>Gets the iterations recorded since the last <see cref="Reset"/>: a coordinate <see cref="Scan"/> reads
    /// a span of.</summary>
    public long Recorded => m_count;

    /// <summary>Reads the iterations from one coordinate to another: how many did more work than a budget, and the
    /// slowest. Work is an iteration's interval less the pacer's wait and its fence waits, so a late wake of the pacer is
    /// not a stall and a GPU-bound frame is not the CPU's.</summary>
    /// <param name="from">The first iteration, a value of <see cref="Recorded"/> taken earlier; one the ring has since
    /// overwritten reads from the oldest it holds.</param>
    /// <param name="to">The end of the span, exclusive: a value of <see cref="Recorded"/>.</param>
    /// <param name="budgetMilliseconds">The work, in milliseconds, past which an iteration is over.</param>
    /// <returns>The iterations read, how many were over, and the most work and the longest interval among them, in
    /// milliseconds.</returns>
    public (int Iterations, int Over, double WorstWork, double WorstInterval) Scan(long from, long to, double budgetMilliseconds) {
        var first = Math.Max(
            val1: from,
            val2: Math.Max(
                val1: (m_count - Capacity),
                val2: 0L
            )
        );
        var last = Math.Min(
            val1: to,
            val2: m_count
        );
        var iterations = 0;
        var over = 0;
        var worstWork = 0.0;
        var worstInterval = 0.0;

        for (var index = first; (index < last); index++) {
            var slot = ((int)(index % Capacity));
            var interval = Milliseconds(ticks: m_intervals[slot]);
            var work = WorkOf(slot: slot);

            iterations++;
            over += ((work > budgetMilliseconds) ? 1 : 0);
            worstWork = Math.Max(
                val1: worstWork,
                val2: work
            );
            worstInterval = Math.Max(
                val1: worstInterval,
                val2: interval
            );
        }

        return (iterations, over, worstWork, worstInterval);
    }
    // An iteration's work, in milliseconds, as HostFrameSample.Work defines it: its interval less the pacer's wait and
    // its fence waits. Every reading judges an iteration over its budget by this, so a vsync-paced interval a few
    // hundredths past the period is not counted as a slow frame, and a GPU-bound frame's wait is never the CPU's work on
    // any backend.
    private double WorkOf(int slot) => Milliseconds(ticks: WorkTicksOf(slot: slot));
    private long WorkTicksOf(int slot) => (m_intervals[slot] - m_phases[((slot * PhaseCount) + ((int)HostFramePhase.Wait))] - m_blocked[slot]);
    // The work of the iteration that closed last (WorkOf), the steps it collected and the period its pacer paced it to
    // (zero for one nothing paced): what the job pool's cap judges, the work against the period, in the record of the
    // iteration's kind (JobPool.RecordIteration). False before an iteration has closed since the last reset.
    internal bool TryReadLastWork(out TimeSpan work, out int steps, out TimeSpan period) {
        if (m_count == 0L) {
            work = TimeSpan.Zero;
            steps = 0;
            period = TimeSpan.Zero;
            return false;
        }

        var slot = ((int)((m_count - 1L) % Capacity));

        work = TimeSpan.FromSeconds(value: (Math.Max(val1: 0L, val2: WorkTicksOf(slot: slot)) / ((double)m_frequency)));
        steps = m_steps[slot];
        period = TimeSpan.FromTicks(value: m_periods[slot]);
        return true;
    }
    // The milliseconds an iteration's pacer wait spent running the thread's registered services (HostWaits.ServicedTicks),
    // which the wait's phase includes: background GPU work answered and taken inside the wait.
    private double ServicedMilliseconds(int slot) => ((m_serviced[slot] * 1000.0) / Stopwatch.Frequency);
    /// <summary>Notes the period the open iteration's pacer paces it to: the timer's period, or the display's refresh
    /// period times the refreshes each present waits for, or a headless loop's step period. The host loop notes it as it
    /// opens each pacer wait (<see cref="HostLoop.OpenPacerWait"/>), the one door every paced iteration passes, so the
    /// job pool's cap judges each iteration's work against it and <see cref="Describe"/> judges intervals against the
    /// newest one when no budget is given. An iteration nothing paces (a throughput run's) notes none.</summary>
    /// <param name="period">The period; zero or less for none.</param>
    public void NotePacedPeriod(TimeSpan period) => m_openPeriod = Math.Max(val1: 0L, val2: period.Ticks);
    // The period, in milliseconds, the newest of the last `count` iterations a pacer paced was paced to; null where none
    // was.
    private double? NewestPeriodMilliseconds(int count) {
        for (var back = 1L; (back <= Math.Min(val1: count, val2: m_count)); back++) {
            var ticks = m_periods[((int)((m_count - back) % Capacity))];

            if (ticks > 0L) { return TimeSpan.FromTicks(value: ticks).TotalMilliseconds; }
        }
        return null;
    }
    /// <summary>Forgets every recorded iteration.</summary>
    public void Reset() {
        m_window = ReadingWindow.Open(state: m_measurement?.Invoke());
        _ = HostWaits.TakeServiceOverrun(reason: out _);
        m_count = 0L;
        m_iterationStart = 0L;
        m_lastControl = 0L;
        Interlocked.Exchange(location1: ref m_tickCount, value: 0L);
    }
    /// <summary>Describes the latest iterations: the interval's distribution; the intervals over the period by more than
    /// <see cref="IntervalTolerance"/> of it, the count whose work is over it, and the missed refreshes, the intervals of
    /// two or more periods; the most work an iteration did, the pacer's greatest lateness, the collections, and the
    /// slowest iterations with their phases, followed by the busiest one when they do not hold it. Work is judged as
    /// <see cref="Scan"/> judges it.</summary>
    /// <param name="frames">The iterations to read, at most <see cref="Capacity"/>.</param>
    /// <param name="budgetMilliseconds">The period, in milliseconds, intervals and work are judged against; or
    /// <see langword="null"/> for the period the newest of the iterations read was paced to
    /// (<see cref="NotePacedPeriod"/>), and one 60 Hz period where a pacer paced none of them.</param>
    /// <param name="worst">The slowest iterations to list.</param>
    /// <returns>The description, one line per listed iteration after the summary.</returns>
    public string Describe(int frames, double? budgetMilliseconds, int worst) {
        var period = (budgetMilliseconds ?? NewestPeriodMilliseconds(count: Math.Clamp(max: Capacity, min: 0, value: frames)) ?? (1000.0 / 60.0));
        var tolerance = (IntervalTolerance * period);

        var available = ((int)Math.Min(
            val1: m_count,
            val2: Capacity
        ));
        var count = Math.Clamp(
            max: available,
            min: 0,
            value: frames
        );

        if (count == 0) {
            return "[host.frames: no iterations recorded]";
        }

        var indices = new long[count];
        var intervals = new double[count];

        for (var i = 0; (i < count); i++) {
            var index = ((m_count - count) + i);

            indices[i] = index;
            intervals[i] = Milliseconds(ticks: m_intervals[((int)(index % Capacity))]);
        }

        var sorted = intervals.ToArray();

        Array.Sort(array: sorted);

        // Iterations whose work ran past the period, iterations whose interval ran past it by more than the tolerance (a
        // late frame, the latter with little work being a late present, a frame-thread overrun the former), and the
        // intervals that spanned two periods or more: each a refresh the display showed no new frame on.
        var over = 0;
        var intervalsOver = 0;
        var missed = 0;
        var total = 0.0;
        var busiest = 0.0;
        var busiestAt = 0;
        var latest = 0.0;
        var collections = 0;
        var pause = 0L;
        // The most any iteration's wait spent running services, and the most a missed refresh's did.
        var mostServiced = 0.0;
        var missedServiced = 0.0;
        // The most a service ran past its deadline in the window's iterations, and whose it was.
        var overranTicks = 0L;
        string? overranReason = null;

        for (var i = 0; (i < count); i++) {
            var slot = ((int)(indices[i] % Capacity));
            var work = WorkOf(slot: slot);

            total += intervals[i];
            // GC.CollectionCount is inclusive (a gen1 collection counts in gen0's too), so gen0's increment is the
            // iteration's collections and gen1 and gen2 its breakdown.
            collections += m_collections[(slot * 3)];
            pause += m_pauses[slot];
            if (work > busiest) {
                busiest = work;
                busiestAt = i;
            }
            latest = Math.Max(
                val1: latest,
                val2: Milliseconds(ticks: m_late[slot])
            );

            if (work > period) {
                over++;
            }
            if (intervals[i] > (period + tolerance)) {
                intervalsOver++;
            }
            mostServiced = Math.Max(val1: mostServiced, val2: ServicedMilliseconds(slot: slot));
            if (m_serviceOverrun[slot] > overranTicks) {
                overranTicks = m_serviceOverrun[slot];
                overranReason = m_serviceOverrunReason[slot];
            }
            if (intervals[i] >= ((2.0 * period) - tolerance)) {
                missed++;
                missedServiced = Math.Max(val1: missedServiced, val2: ServicedMilliseconds(slot: slot));
            }
        }

        var overran = TimeSpan.FromTicks(value: overranTicks);
        var beside = 0;

        for (var i = 0; (i < count); i++) {
            beside += (m_besideStep[((int)(indices[i] % Capacity))] ? 1 : 0);
        }

        var builder = new StringBuilder();
        // The provenance covers the described iterations (their intervals end now), opened no earlier than the last reset,
        // and its quiet stamp heads the reading.
        var spanned = Stopwatch.GetTimestamp() - ((long)((total / 1000.0) * Stopwatch.Frequency));
        var provenance = m_window.Close(from: spanned, state: m_measurement?.Invoke(), timing: true);

        builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"[host.frames: {count} iterations, {MeasurementState.Stamp(state: m_measurement?.Invoke())}, {provenance.Quiet!.Stamp} | avg={(total / count):0.00} p50={OrderStatistics.Quantile(ascending: sorted, fraction: 0.5):0.00} p99={OrderStatistics.Quantile(ascending: sorted, fraction: 0.99):0.00} max={sorted[^1]:0.00} ms | over {period:0.00} ms: {intervalsOver} intervals past {(period + tolerance):0.00} ms, {over} of work, {missed} missed refreshes (intervals of two or more periods) | busiest {busiest:0.00} ms of work | pacer late at most {latest:0.00} ms | serviced in the wait at most {mostServiced:0.00} ms, {missedServiced:0.00} in a missed refresh{((overran > TimeSpan.Zero) ? $", a service ran {overran.TotalMilliseconds:0.00} ms past its deadline ({overranReason})" : "")} | {collections} collections pausing {TimeSpan.FromTicks(value: pause).TotalMilliseconds:0.00} ms]"
        );

        // The frame thread's own work per iteration: produce and simulate, the two phases a frame's cost lives in.
        // Produce's fence waits (the device still finishing earlier frames' work, produce-fence) are read apart from the
        // work it did (produce-work); the two sum to produce for each iteration.
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce", second: null);
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce-work", second: null, lessBlocked: true);
        AppendProduceParts(builder: builder, indices: indices);
        AppendCauses(builder: builder, indices: indices);
        AppendTickParts(builder: builder, indices: indices);
        AppendSeries(builder: builder, indices: indices, label: "produce-fence", values: m_produceBlocked);
        // The longest time between two control phases ending in each iteration: the control plane's latency bound.
        AppendSeries(builder: builder, indices: indices, label: "control-gap", values: m_controlGaps);
        AppendPhases(builder: builder, first: HostFramePhase.Simulate, indices: indices, label: "simulate", second: null);
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce+simulate", second: HostFramePhase.Simulate);
        // Produce split by whether the iteration ran a step, where presentation work a frame carries beside a tick shows.
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce with a step", second: null, stepped: true);
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce without one", second: null, stepped: false);
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce-work with a step", second: null, stepped: true, lessBlocked: true);
        AppendPhases(builder: builder, first: HostFramePhase.Produce, indices: indices, label: "produce-work without one", second: null, stepped: false, lessBlocked: true);
        AppendThreadAllocation(builder: builder, indices: indices);

        var order = Enumerable.Range(
            count: count,
            start: 0
        ).OrderByDescending(keySelector: i => intervals[i]).Take(count: worst).ToList();

        // The busiest iteration follows the slowest ones when they do not hold it, since a pacer's wait can hide its work.
        if ((worst > 0) && !order.Contains(item: busiestAt)) {
            order.Add(item: busiestAt);
        }

        foreach (var i in order) {
            var slot = ((int)(indices[i] % Capacity));
            var phases = (slot * PhaseCount);

            builder.Append(value: '\n');
            builder.Append(
                provider: CultureInfo.InvariantCulture,
                handler: $"  #{indices[i]} {intervals[i]:0.00} ms{((i == busiestAt) ? " (busiest)" : "")}: input={Milliseconds(ticks: m_phases[phases]):0.00} commands={Milliseconds(ticks: m_phases[(phases + 1)]):0.00} simulate={Milliseconds(ticks: m_phases[(phases + 2)]):0.00} ({m_steps[slot]} steps) begin={Milliseconds(ticks: m_phases[(phases + 3)]):0.00} (memory read {Milliseconds(ticks: m_memory[slot].Read):0.00} reserve {Milliseconds(ticks: m_memory[slot].Reserve):0.00} owners {Milliseconds(ticks: m_memory[slot].Owners):0.00} trim {Milliseconds(ticks: m_memory[slot].Trim):0.00}) produce={Milliseconds(ticks: m_phases[(phases + 4)]):0.00} (fence {Milliseconds(ticks: m_produceBlocked[slot]):0.00}) present={Milliseconds(ticks: m_phases[(phases + 5)]):0.00} wait={Milliseconds(ticks: m_phases[(phases + 6)]):0.00} (late {Milliseconds(ticks: m_late[slot]):0.00}) serviced={ServicedMilliseconds(slot: slot):0.00} gc={m_collections[(slot * 3)]}/{m_collections[((slot * 3) + 1)]}/{m_collections[((slot * 3) + 2)]} pause={TimeSpan.FromTicks(value: m_pauses[slot]).TotalMilliseconds:0.00} allocated={m_allocated[slot]} thread-allocated={m_threadAllocated[slot]}"
            );
            if (m_fenceSites[slot] is { } site) { _ = builder.Append(value: " fence-site=(").Append(value: site).Append(value: ')'); }
            AppendSlotParts(builder: builder, slot: slot);
        }

        var tickHead = Interlocked.Read(location: ref m_tickCount);
        var tickCount = ((int)Math.Min(val1: tickHead, val2: Capacity));

        if (tickCount > 0) {
            var costs = new double[tickCount];
            var totalCost = 0.0;

            for (var i = 0; (i < tickCount); i++) {
                costs[i] = Milliseconds(ticks: m_tickCosts[((int)(((tickHead - tickCount) + i) % Capacity))]);
                totalCost += costs[i];
            }
            Array.Sort(array: costs);
            builder.Append(provider: CultureInfo.InvariantCulture,
                handler: $"\n  ticks: count={tickCount} avg={(totalCost / tickCount):0.00} p50={OrderStatistics.Quantile(ascending: costs, fraction: 0.5):0.00} p99={OrderStatistics.Quantile(ascending: costs, fraction: 0.99):0.00} max={costs[^1]:0.00} ms");
        }
        builder.Append(provider: CultureInfo.InvariantCulture, handler: $"\n  produced beside a step: {beside} of {count} iterations");
        builder.Append(provider: CultureInfo.InvariantCulture, handler: $"\n  steps.shed={ShedSteps}");
        builder.Append(value: "\n  provenance: ").Append(value: provenance.ToString());
        return builder.ToString();
    }

    // Appends the named parts of one iteration (HostFrameRecording.AppendNamedParts), produce's and the tick's, so a
    // slow iteration (a boot's first frames) names its work rather than only its phases, then its produce's captures and
    // preparations by cause (HostFrameRecording.AppendCauses); nothing for what none did.
    private void AppendSlotParts(StringBuilder builder, int slot) {
        var mark = builder.Length;

        builder.Append(value: " parts=(");
        if (HostFrameRecording.AppendNamedParts(builder: builder, parts: in m_workParts[slot], separator: ", ")) {
            builder.Append(value: ')');
        } else {
            builder.Length = mark;
        }
        // The captures and preparations its produce ran, by cause, when it ran any.
        mark = builder.Length;
        builder.Append(value: " captures=(");
        if (HostFrameRecording.AppendCauses(builder: builder, counts: in m_captures[slot], separator: ", ")) {
            builder.Append(value: ')');
        } else {
            builder.Length = mark;
        }
        mark = builder.Length;
        builder.Append(value: " prepares=(");
        if (HostFrameRecording.AppendCauses(builder: builder, counts: in m_prepares[slot], separator: ", ")) {
            builder.Append(value: ')');
        } else {
            builder.Length = mark;
        }
    }
    // Appends one phase's (or two phases' summed) distribution over the iterations, or over those that ran a step or
    // none when stepped says which, less produce's fence waits when lessBlocked; nothing when no iteration qualifies.
    private void AppendProduceParts(StringBuilder builder, long[] indices) {
        var total = 0.0;
        foreach (var index in indices) {
            var slot = (int)(index % Capacity);
            total += Milliseconds(m_phases[slot * PhaseCount + (int)HostFramePhase.Produce] - m_produceBlocked[slot]);
        }
        builder.Append("\n  produce-work parts mean [ms]");
        var named = AppendParts(builder: builder, end: HostFrameWorkPart.TickIngress, first: HostFrameWorkPart.Pump, indices: indices, prefix: string.Empty, steppedOnly: false, taken: out var taken);
        // What no part names, and its share of produce-work: the parts (the root's own frame and the host's share around
        // it among them) are read against it, fence waits apart (produce-fence).
        builder.Append(CultureInfo.InvariantCulture, $" other {(total - named) / taken:0.###} ({((total > 0.0) ? (100.0 * (total - named) / total) : 0.0):0.0}% of produce-work)");
    }
    // Appends the residency captures and preparations produce ran, by cause, as the mean per iteration over the
    // iterations read and their totals; "none" when no iteration ran any.
    private void AppendCauses(StringBuilder builder, long[] indices) {
        HostPrepareCounts captures = default;
        HostPrepareCounts prepares = default;

        foreach (var index in indices) {
            var slot = (int)(index % Capacity);

            for (var cause = 0; (cause < (int)HostPrepareCause.Count); cause++) {
                captures[cause] += m_captures[slot][cause];
                prepares[cause] += m_prepares[slot][cause];
            }
        }
        AppendCauseMeans(builder: builder, counts: in captures, iterations: indices.Length, label: "produce captures by cause, per iteration");
        AppendCauseMeans(builder: builder, counts: in prepares, iterations: indices.Length, label: "produce prepares by cause, per iteration");
    }
    private static void AppendCauseMeans(StringBuilder builder, in HostPrepareCounts counts, int iterations, string label) {
        var total = 0L;

        builder.Append(CultureInfo.InvariantCulture, $"\n  {label}:");
        for (var cause = 0; (cause < (int)HostPrepareCause.Count); cause++) {
            if (counts[cause] == 0) { continue; }
            total += counts[cause];
            builder.Append(CultureInfo.InvariantCulture, $" {HostFrameWork.Spell(cause: (HostPrepareCause)cause)} {((double)counts[cause] / iterations):0.###}");
        }
        if (total == 0L) {
            builder.Append(value: " none");
        } else {
            builder.Append(CultureInfo.InvariantCulture, $" (total {total})");
        }
    }
    // Appends the mean of each named part from first up to end over the iterations (those that ran a step alone when
    // steppedOnly), each under its name less prefix, and answers the parts' summed milliseconds and how many
    // iterations were taken. Nothing is appended when none was.
    private double AppendParts(StringBuilder builder, long[] indices, HostFrameWorkPart first, HostFrameWorkPart end, string prefix, bool steppedOnly, out int taken) {
        HostFrameWorkTimes parts = default;

        taken = 0;
        foreach (var index in indices) {
            var slot = (int)(index % Capacity);

            if (steppedOnly && (m_steps[slot] == 0)) { continue; }
            taken++;
            for (var part = (int)first; part < (int)end; part++) { parts[part] += m_workParts[slot][part]; }
        }

        var named = 0.0;

        if (taken == 0) { return named; }
        for (var part = (int)first; part < (int)end; part++) {
            var milliseconds = HostFrameRecording.WorkMilliseconds(parts[part]);

            named += milliseconds;
            builder.Append(CultureInfo.InvariantCulture, $" {((HostFrameWorkPart)part).ToString()[prefix.Length..].ToLowerInvariant()} {milliseconds / taken:0.###}");
        }

        return named;
    }

    // The simulation's named parts, as the mean over the iterations that ran a step: where a tick's time went. The
    // parts are summed rather than taken from the simulate phase, which is only the hand-off when a step thread runs
    // the tick; the ticks line below gives the whole tick to read the sum against.
    private void AppendTickParts(StringBuilder builder, long[] indices) {
        var means = new StringBuilder();
        var named = AppendParts(builder: means, end: HostFrameWorkPart.Count, first: HostFrameWorkPart.TickIngress, indices: indices, prefix: "Tick", steppedOnly: true, taken: out var stepped);

        if (stepped == 0) { return; }
        builder.Append(CultureInfo.InvariantCulture, $"\n  tick parts mean [ms] over {stepped} stepped iterations").Append(means);
        builder.Append(CultureInfo.InvariantCulture, $" sum {named / stepped:0.###}");
    }

    private void AppendPhases(StringBuilder builder, long[] indices, string label, HostFramePhase first, HostFramePhase? second, bool? stepped = null, bool lessBlocked = false) {
        var values = new List<double>(capacity: indices.Length);

        for (var i = 0; (i < indices.Length); i++) {
            var slot = ((int)(indices[i] % Capacity));

            if ((stepped is { } wanted) && ((m_steps[slot] > 0) != wanted)) {
                continue;
            }

            var phases = (slot * PhaseCount);
            var ticks = m_phases[(phases + ((int)first))];

            if (second is { } other) {
                ticks += m_phases[(phases + ((int)other))];
            }
            if (lessBlocked) {
                ticks -= m_produceBlocked[slot];
            }

            values.Add(item: Milliseconds(ticks: ticks));
        }

        AppendDistribution(builder: builder, label: label, values: values);
    }
    // Appends a per-iteration series' distribution, in milliseconds.
    private void AppendSeries(StringBuilder builder, long[] indices, string label, OwnedBuffer<long> values) {
        var read = new List<double>(capacity: indices.Length);

        foreach (var index in indices) {
            read.Add(item: Milliseconds(ticks: values[((int)(index % Capacity))]));
        }
        AppendDistribution(builder: builder, label: label, values: read);
    }
    private static void AppendDistribution(StringBuilder builder, string label, List<double> values) {
        if (values.Count == 0) {
            return;
        }

        var sorted = values.ToArray();

        Array.Sort(array: sorted);
        builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"\n  {label}: avg={sorted.Average():0.00} p50={OrderStatistics.Quantile(ascending: sorted, fraction: 0.5):0.00} p99={OrderStatistics.Quantile(ascending: sorted, fraction: 0.99):0.00} max={sorted[^1]:0.00} ms"
        );
    }
    // Appends the frame thread's allocated bytes per iteration: its distribution and total.
    private void AppendThreadAllocation(StringBuilder builder, long[] indices) {
        var sorted = new double[indices.Length];
        var total = 0L;

        for (var i = 0; (i < indices.Length); i++) {
            var bytes = m_threadAllocated[((int)(indices[i] % Capacity))];

            sorted[i] = bytes;
            total += bytes;
        }
        Array.Sort(array: sorted);
        builder.Append(
            provider: CultureInfo.InvariantCulture,
            handler: $"\n  frame thread allocated: avg={(total / sorted.Length)} p50={OrderStatistics.Quantile(ascending: sorted, fraction: 0.5):0} p99={OrderStatistics.Quantile(ascending: sorted, fraction: 0.99):0} max={sorted[^1]:0} total={total} bytes"
        );
    }
    private double Milliseconds(long ticks) => ((ticks * 1000.0) / m_frequency);
}
