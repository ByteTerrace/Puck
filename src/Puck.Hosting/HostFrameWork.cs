using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Waiting;

namespace Puck.Hosting;

/// <summary>Named parts of produce and simulation on the frame thread.</summary>
public enum HostFrameWorkPart {
    /// <summary>Polls the presentation inputs and render packages.</summary>
    Pump,
    /// <summary>Captures the scene and its cameras.</summary>
    Capture,
    /// <summary>Packs a captured frame into render tables.</summary>
    Pack,
    /// <summary>Stages lighting.</summary>
    Lighting,
    /// <summary>Meters and stages exposure.</summary>
    Exposure,
    /// <summary>Waits for the irradiance volume's gate while its background work or another reader holds it.</summary>
    LightingWait,
    /// <summary>Waits for a mesh bake's demand measure to finish.</summary>
    DemandWait,
    /// <summary>Builds the graph schedule.</summary>
    Schedule,
    /// <summary>Prepares the scheduled render packages.</summary>
    Prepare,
    /// <summary>Builds and records the scheduled renders.</summary>
    Record,
    /// <summary>Flushes the render batch.</summary>
    Flush,
    /// <summary>Runs the render root's frame outside every part named beneath it: latching and sealing the frame, its
    /// history, and what follows a produced frame.</summary>
    Frame,
    /// <summary>Runs the presentation host's own share of produce around the render root's frame (a headless host's
    /// device memory service and device-loss bookkeeping, the capture bracket), which the host's timeline times from
    /// the produce phase's start to the root's call and from the call's return to the phase's end. With
    /// <see cref="Frame"/> and every part beneath it, the produce parts sum to produce less its fence waits.</summary>
    Host,
    /// <summary>Applies tick inputs and pending commands.</summary>
    TickIngress,
    /// <summary>Runs the bodies' producer programs.</summary>
    TickProducers,
    /// <summary>Admits the snapshots the bodies' own producers published.</summary>
    TickAdmission,
    /// <summary>Advances bodies and their constraints.</summary>
    TickMotion,
    /// <summary>Solves dynamic contacts.</summary>
    TickContact,
    /// <summary>Collects the tick's collision, region and link events.</summary>
    TickEvents,
    /// <summary>Evaluates world rules and interactions.</summary>
    TickRules,
    /// <summary>Syncs body cells and steps board enforcement, fields and deadlines.</summary>
    TickFields,
    /// <summary>Advances the search jobs, judging their candidates.</summary>
    TickSearch,
    /// <summary>Installs placement responses and deals.</summary>
    TickResponses,
    /// <summary>Advances emulated machines.</summary>
    TickMachines,
    /// <summary>Delivers definition changes and snapshots.</summary>
    TickDelivery,
    /// <summary>Hashes and compares the scoped replays.</summary>
    TickReplay,
    /// <summary>Snapshots the tick's input commands and applies them to the command registry.</summary>
    TickCommandSnapshot,
    /// <summary>Polls the document's source files and the hot reload.</summary>
    TickSourceWatch,
    /// <summary>Replays what the authorities delivered off the pump: each remote authority's observation stream and
    /// route updates, and each local authority's outbox.</summary>
    TickObservation,
    /// <summary>Delivers seat route changes, follows remote joins and drains pending transfers.</summary>
    TickRoutes,
    /// <summary>Advances the seat views and submits the seats' intents to the authorities they route to.</summary>
    TickSeatIntents,
    /// <summary>Scans the boot world's portal triggers and settles its screen sessions, or drains it while it does
    /// not step.</summary>
    TickBootSettle,
    /// <summary>Steps the other instances: their schedules, scans and settles, with the waits for their ticks.</summary>
    TickInstances,
    /// <summary>Publishes a completed tick to console waits, scheduled captures, scripted lines and tick hooks.</summary>
    TickPublish,
    /// <summary>Runs the shell's post-step: roster profiles, the composition's post-step, seat look presentation and
    /// extensions.</summary>
    TickHostPost,
    /// <summary>Copies what the frame reads of the authorities into the values the presentation publishes.</summary>
    TickPresentation,
    /// <summary>Runs the console lines a control phase drains, apart from the work those lines reach through another
    /// named part.</summary>
    Console,
    /// <summary>Closes authoritative inputs before handing the step to its worker.</summary>
    TickAuthorityPrepare,
    /// <summary>Replays the finished step's outbox on the host pump.</summary>
    TickAuthorityCollect,
    /// <summary>Replays state delivery into a host recipient on the collecting thread.</summary>
    TickStateReplay,
    /// <summary>Replays the tick snapshot into a host recipient. </summary>
    TickSnapshotReplay,
    /// <summary>Flushes and folds the committed edit journal.</summary>
    TickJournalFold,
    /// <summary>Closes replay and history bookkeeping after a completed authority step.</summary>
    TickHistory,
    /// <summary>The number of named parts.</summary>
    Count
}

/// <summary>One value per named part, indexed by <see cref="HostFrameWorkPart"/>: exclusive work durations in stopwatch
/// ticks (<see cref="HostFrameWork.Times"/>), or the bytes each part allocated (<see cref="HostFrameWork.Bytes"/>).</summary>
[InlineArray((int)HostFrameWorkPart.Count)]
public struct HostFrameWorkTimes {
    private long m_ticks;
}

/// <summary>Why the frame thread captured a residency's frame, or began preparing (packing) it, during produce: the door
/// whose ask reached the residency first in the frame, since a residency captures and prepares at most once a frame.
/// A door names itself with <see cref="HostFrameWork.Attribute"/>; the residency counts under it
/// (<see cref="HostFrameWork.NoteCapture"/>, <see cref="HostFrameWork.NotePrepare"/>), and a preparation no door names
/// counts under the cause its frame was captured for.</summary>
public enum HostPrepareCause {
    /// <summary>A door no cause names.</summary>
    Other,
    /// <summary>The host residency's own frame, captured at every frame's start to place the cameras and windows the
    /// frame's roots read.</summary>
    Host,
    /// <summary>A parked residency the presentation's sight wants again, woken at the frame's start.</summary>
    Wake,
    /// <summary>A consumer minimum: work a residency owes whether or not anything reads it this frame (meshes arriving,
    /// lighting settling, a first frame to show).</summary>
    Minimum,
    /// <summary>An instance the frame reads, prepared as the frame's readers are found.</summary>
    Read,
    /// <summary>An upload a residency owes whether or not a view renders it: a retirement's unbinding, or the copies the
    /// shared mesh region owes.</summary>
    OwedUpload,
    /// <summary>The freshness check that decides whether an instance stands unchanged this frame
    /// (<c>RenderGraphRuntime.CollectUnchanged</c>).</summary>
    Freshness,
    /// <summary>A render the frame scheduled, prepared before any render records.</summary>
    Scheduled,
    /// <summary>A recording that found its residency's frame unstaged (a graph installed during the frame).</summary>
    Late,
    /// <summary>The number of causes.</summary>
    Count
}

/// <summary>One count per <see cref="HostPrepareCause"/>: the captures or preparations one iteration's produce ran for
/// that cause (<see cref="HostFrameWork.Captures"/>, <see cref="HostFrameWork.Prepares"/>).</summary>
[InlineArray((int)HostPrepareCause.Count)]
public struct HostPrepareCounts {
    private int m_count;
}

/// <summary>One world instance's work within a host iteration, in stopwatch ticks.</summary>
/// <param name="World">The instance's identity.</param>
/// <param name="Steps">The completed world steps.</param>
/// <param name="Ticks">The time those steps took.</param>
public record struct HostWorldWork(string World, int Steps, long Ticks) {
    /// <summary>The named parts of those steps.</summary>
    public HostFrameWorkTimes Parts;
}

/// <summary>Collects exclusive timings for the iteration the frame thread is running.</summary>
public sealed class HostFrameWork {
    [ThreadStatic]
    private static HostFrameWork? Active;
    // The door the calling thread's captures and preparations count under now (Attribute).
    [ThreadStatic]
    private static HostPrepareCause Attributed;
    private readonly Dictionary<string, int> m_worlds = new(StringComparer.Ordinal);
    private readonly List<HostWorldWork> m_worldWork = [];
    private HostFrameWorkTimes m_times;
    private HostFrameWorkTimes m_bytes;
    private HostPrepareCounts m_captures;
    private HostPrepareCounts m_prepares;
    private HostFrameWorkPart m_part = HostFrameWorkPart.Count;
    private int m_world = -1;
    private long m_stamp;
    private long m_allocatedStamp;
    private long m_blocked;
    private long m_executed;

    /// <summary>The named work of this iteration.</summary>
    public HostFrameWorkTimes Times => m_times;
    /// <summary>The bytes each named part of this iteration allocated on the thread that ran it, indexed by
    /// <see cref="HostFrameWorkPart"/> as <see cref="Times"/> is.</summary>
    public HostFrameWorkTimes Bytes => m_bytes;
    /// <summary>World instance timings, held until <see cref="Clear"/>.</summary>
    public ReadOnlySpan<HostWorldWork> Worlds => CollectionsMarshal.AsSpan(m_worldWork);
    /// <summary>Gets the number of graph nodes scheduled in the current iteration.</summary>
    public int ScheduledRenders { get; private set; }
    /// <summary>The residency captures this iteration's produce ran, by cause (<see cref="NoteCapture"/>).</summary>
    public HostPrepareCounts Captures => m_captures;
    /// <summary>The residency preparations this iteration's produce began, by cause (<see cref="NotePrepare"/>).</summary>
    public HostPrepareCounts Prepares => m_prepares;

    /// <summary>Clears the current iteration after the host takes its readings.</summary>
    public void Clear() {
        m_times = default;
        m_bytes = default;
        m_captures = default;
        m_prepares = default;
        m_worlds.Clear();
        m_worldWork.Clear();
        ScheduledRenders = 0;
        m_executed = 0L;
    }

    /// <summary>Spells a cause as every reading of the counts names it: lower case, words joined by hyphens.</summary>
    /// <param name="cause">The cause.</param>
    /// <returns>The spelling.</returns>
    public static string Spell(HostPrepareCause cause) => cause switch {
        HostPrepareCause.Host => "host",
        HostPrepareCause.Wake => "wake",
        HostPrepareCause.Minimum => "minimum",
        HostPrepareCause.Read => "read",
        HostPrepareCause.OwedUpload => "owed-upload",
        HostPrepareCause.Freshness => "freshness",
        HostPrepareCause.Scheduled => "scheduled",
        HostPrepareCause.Late => "late",
        _ => "other",
    };
    /// <summary>Gets the cause the calling thread's captures and preparations count under now: the innermost
    /// <see cref="Attribute"/> scope open on it, or <see cref="HostPrepareCause.Other"/>.</summary>
    public static HostPrepareCause CurrentCause => Attributed;
    /// <summary>Names the door the calling thread's captures and preparations count under until the scope closes, which
    /// restores the enclosing door. Moves no measurement and changes nothing the door does.</summary>
    /// <param name="cause">The door.</param>
    /// <returns>The scope to dispose.</returns>
    public static CauseScope Attribute(HostPrepareCause cause) {
        var previous = Attributed;

        Attributed = cause;
        return new CauseScope(previous);
    }
    /// <summary>Restores the door a cause scope replaced.</summary>
    public readonly ref struct CauseScope(HostPrepareCause previous) {
        /// <summary>Restores the enclosing door.</summary>
        public void Dispose() => Attributed = previous;
    }
    /// <summary>Counts a residency capture the calling thread ran in the iteration it measures, under its cause.</summary>
    /// <param name="cause">The cause the capture ran for.</param>
    public static void NoteCapture(HostPrepareCause cause) {
        if (Active is { } work) { work.m_captures[(int)cause]++; }
    }
    /// <summary>Counts a residency preparation the calling thread began in the iteration it measures, under its
    /// cause.</summary>
    /// <param name="cause">The cause the preparation ran for.</param>
    public static void NotePrepare(HostPrepareCause cause) {
        if (Active is { } work) { work.m_prepares[(int)cause]++; }
    }
    /// <summary>Charges a part work its caller timed itself, outside every part scope (the host's own share of produce,
    /// <see cref="HostFrameWorkPart.Host"/>): stopwatch ticks with the span's fence waits already deducted, as a part
    /// scope deducts them, and the bytes the span allocated. A negative reading charges nothing.</summary>
    /// <param name="part">The part.</param>
    /// <param name="ticks">The stopwatch ticks.</param>
    /// <param name="bytes">The bytes.</param>
    public void Charge(HostFrameWorkPart part, long ticks, long bytes) {
        m_times[(int)part] += Math.Max(0L, ticks);
        m_bytes[(int)part] += Math.Max(0L, bytes);
    }

    /// <summary>Adds the stopwatch ticks a step thread spent executing authority ticks to the calling thread's
    /// measurement: the tick's own cost, apart from what the frame thread spent preparing and collecting it.</summary>
    /// <param name="ticks">The stopwatch ticks the execution took.</param>
    public static void NoteExecuted(long ticks) {
        if (Active is { } work) { work.m_executed += ticks; }
    }
    /// <summary>Takes the stopwatch ticks of tick execution noted or folded in since the last take.</summary>
    /// <returns>The ticks, or zero when no step thread reported any.</returns>
    public long TakeExecuted() {
        var executed = m_executed;

        m_executed = 0L;

        return executed;
    }
    /// <summary>Adds the work another thread measured on the calling thread's behalf to the calling thread's
    /// measurement, world by world and part by part, then clears <paramref name="source"/>. The other thread must have
    /// finished: neither measurement is synchronized. With nothing bound on the calling thread the source is only
    /// cleared.</summary>
    /// <param name="source">The measurement the other thread bound while it worked.</param>
    public static void Fold(HostFrameWork source) {
        ArgumentNullException.ThrowIfNull(source);

        if ((Active is { } work) && !ReferenceEquals(work, source)) {
            for (var part = 0; (part < (int)HostFrameWorkPart.Count); part++) {
                work.m_times[part] += source.m_times[part];
                work.m_bytes[part] += source.m_bytes[part];
            }
            for (var cause = 0; (cause < (int)HostPrepareCause.Count); cause++) {
                work.m_captures[cause] += source.m_captures[cause];
                work.m_prepares[cause] += source.m_prepares[cause];
            }
            foreach (ref readonly var row in CollectionsMarshal.AsSpan(source.m_worldWork)) {
                if (!work.m_worlds.TryGetValue(row.World, out var index)) {
                    index = work.m_worldWork.Count;
                    work.m_worlds.Add(row.World, index);
                    work.m_worldWork.Add(new HostWorldWork(row.World, 0, 0));
                }

                ref var target = ref CollectionsMarshal.AsSpan(work.m_worldWork)[index];

                target.Steps += row.Steps;
                target.Ticks += row.Ticks;
                for (var part = 0; (part < (int)HostFrameWorkPart.Count); part++) {
                    target.Parts[part] += row.Parts[part];
                }
            }
            work.m_executed += source.m_executed;
            work.ScheduledRenders += source.ScheduledRenders;
        }
        source.Clear();
    }

    /// <summary>Enables measurements on the calling thread for the duration of a host phase.</summary>
    public Binding Bind() {
        var previous = Active;
        Active = this;
        return new Binding(previous);
    }

    /// <summary>Restores the thread's prior measurement context.</summary>
    public readonly ref struct Binding(HostFrameWork? previous) {
        /// <summary>Restores the prior context.</summary>
        public void Dispose() => Active = previous;
    }

    /// <summary>Measures a part, deducting time attributed to nested parts and to GPU fences.</summary>
    public static PartScope Measure(HostFrameWorkPart part) {
        if (Active is not { } work) { return default; }
        var previous = work.m_part;
        work.SwitchPart(part);
        return new PartScope(work, previous);
    }

    /// <summary>Attributes a completed world step and its named phases to the instance that ran it.</summary>
    public static WorldScope MeasureWorld(string world) {
        if (Active is not { } work) { return default; }
        if (!work.m_worlds.TryGetValue(world, out var index)) {
            index = work.m_worldWork.Count;
            work.m_worlds.Add(world, index);
            work.m_worldWork.Add(new HostWorldWork(world, 0, 0));
        }
        var previous = work.m_world;
        work.m_world = index;
        return new WorldScope(work, index, previous, Stopwatch.GetTimestamp());
    }

    /// <summary>Records how many graph nodes this frame scheduled.</summary>
    public static void NoteScheduledRenders(int count) {
        if (Active is { } work) { work.ScheduledRenders += count; }
    }

    private void SwitchPart(HostFrameWorkPart next) {
        var now = Stopwatch.GetTimestamp();
        // The time the thread waited for the device (the door's device waits) is the device's, not the part's work.
        var blocked = HostWaits.DeviceBlocked;
        // A part runs on the thread that switches to it, so this thread's own count is the part's.
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        if (m_part != HostFrameWorkPart.Count) {
            var ticks = Math.Max(0L, now - m_stamp - (blocked - m_blocked));
            m_times[(int)m_part] += ticks;
            m_bytes[(int)m_part] += (allocated - m_allocatedStamp);
            if (m_world >= 0) { CollectionsMarshal.AsSpan(m_worldWork)[m_world].Parts[(int)m_part] += ticks; }
        }
        m_part = next;
        m_stamp = now;
        m_blocked = blocked;
        m_allocatedStamp = allocated;
    }

    /// <summary>A named part's measurement.</summary>
    public readonly ref struct PartScope(HostFrameWork? work, HostFrameWorkPart previous) {
        /// <summary>Closes the current part and starts its successor at the same boundary.</summary>
        public void Next(HostFrameWorkPart part) => work?.SwitchPart(part);
        /// <summary>Closes this part and resumes the enclosing part.</summary>
        public void Dispose() => work?.SwitchPart(previous);
    }

    /// <summary>A world step's measurement.</summary>
    public readonly ref struct WorldScope(HostFrameWork? work, int index, int previous, long start) {
        /// <summary>Counts the step once it reaches its publication boundary.</summary>
        public void Complete() {
            if (work is not null) { CollectionsMarshal.AsSpan(work.m_worldWork)[index].Steps++; }
        }
        /// <summary>Closes the world step's measurement.</summary>
        public void Dispose() {
            if (work is null) { return; }
            ref var row = ref CollectionsMarshal.AsSpan(work.m_worldWork)[index];
            row.Ticks += Stopwatch.GetTimestamp() - start;
            work.m_world = previous;
        }
    }
}
