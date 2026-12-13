using System.Diagnostics;
using Puck.Abstractions.Waiting;

namespace Puck.Hosting.Jobs;

/// <summary>Where a host's frame loop stands, as its <see cref="JobPool"/> reads it to cap background work.</summary>
public enum JobFramePhase {
    /// <summary>No frame loop holds the pool, or the frame thread is between its produce and its pacer's wait: every
    /// worker is open to background work.</summary>
    Open,
    /// <summary>The frame thread works, from its control phase to the end of produce: background work runs on at most the
    /// cap less the foreground's width (<see cref="JobPool.BeginFrameWork"/>).</summary>
    FrameWork,
    /// <summary>The frame thread waits for its pacer: every worker is open to background work, and no unit starts within
    /// one unit bound of the pacer's deadline (<see cref="JobPool.BeginPacerWait"/>).</summary>
    PacerWait,
}

/// <summary>A reading of a <see cref="JobPool"/>'s background scheduling, for diagnostics: a moment's, its parts read
/// one after another.</summary>
/// <param name="Workers">The pool's worker threads.</param>
/// <param name="Phase">Where the frame loop stands.</param>
/// <param name="Cap">The cap a frame without a tick works under.</param>
/// <param name="TickCap">The cap a frame that carries a tick works under.</param>
/// <param name="BackgroundRoom">The background permits free now.</param>
/// <param name="BackgroundRunning">The workers running background work.</param>
/// <param name="ForegroundRunning">The workers running frame or tick partitions: the foreground's width.</param>
/// <param name="Queued">The jobs runnable in their owners' queues, deferred ones included.</param>
/// <param name="Unsettled">The jobs submitted and not yet settled.</param>
/// <param name="Deferring">The owners whose next job waits for the byte account's room.</param>
public readonly record struct JobSchedulerReading(int Workers, JobFramePhase Phase, int Cap, int TickCap, int BackgroundRoom, int BackgroundRunning, int ForegroundRunning, int Queued, int Unsettled, int Deferring);

public sealed partial class JobPool {
    /// <summary>The work one background unit holds, in milliseconds: a job returns after about this much, so a frame or
    /// tick fork waits at most this long for any worker, and no unit starts within this long of the pacer's deadline. A
    /// design parameter, to be calibrated against the bake's measured actions (<see cref="JobOwner.UnitsOverBound"/>).</summary>
    public const double UnitBoundMilliseconds = 2.0;
    /// <summary>How far past <see cref="UnitBoundMilliseconds"/>, in milliseconds, a unit may run before it counts as over
    /// its bound (<see cref="JobOwner.UnitsOverBound"/>): a job working through a list returns at the first item boundary
    /// past the bound (<see cref="JobUnit.Spent"/>, <see cref="JobUnit.Budget"/>), so a unit that stops there runs over
    /// by up to one stride of items, which is its work split as designed; one past the grace held its worker for work it
    /// did not split.</summary>
    public const double UnitGraceMilliseconds = 0.5;
    /// <summary>The iterations in a row that must run at least <see cref="CapRiseMarginMilliseconds"/> under their budget
    /// before the cap rises by one; to be calibrated.</summary>
    public const int CapRiseIterations = 60;
    /// <summary>How far under its budget, in milliseconds, an iteration's work must stay to count toward the cap's rise;
    /// to be calibrated.</summary>
    public const double CapRiseMarginMilliseconds = 1.0;
    /// <summary>The least the cap falls to: background work keeps one worker beside a frame that is always over its
    /// budget, while no foreground partition holds one, so it always progresses.</summary>
    public const int LeastCap = 1;
    /// <summary>The worker time an owner of <see cref="JobUrgency.Awaited"/> work is given within its class for each unit
    /// of time a <see cref="JobUrgency.Backlog"/> owner is, while both have runnable work; to be calibrated.</summary>
    public const int AwaitedShare = 4;
    /// <summary>The most a competitor's account may stand ahead of its class's clock, in a backlog owner's units
    /// (<see cref="UnitBound"/>): however long one unit of an owner ran (a compile, a driver's pipeline creation), the class
    /// runs at most this many backlog units, or <see cref="AwaitedShare"/> times as many awaited ones, before that owner's
    /// next job; to be calibrated.</summary>
    public const int ShareLeadUnits = 8;

    /// <summary>Gets the work one background unit holds (<see cref="UnitBoundMilliseconds"/>).</summary>
    public static TimeSpan UnitBound { get; } = TimeSpan.FromMilliseconds(value: UnitBoundMilliseconds);
    internal static readonly long UnitBoundTicks = ((long)((Stopwatch.Frequency * UnitBoundMilliseconds) / 1000.0));
    // The most a competitor's account stands ahead of its class's clock (ShareLeadUnits), in virtual ticks. Declared
    // after UnitBoundTicks in the same file: a partial type's static initializers run in file order, so one in another
    // file would read UnitBoundTicks before it is set, as zero.
    private static readonly long ShareLeadTicks = (ShareLeadUnits * UnitBoundTicks * AwaitedShare);
    // The length past which a unit counts as over its bound: the bound and its grace.
    internal static readonly long UnitOverTicks = ((long)((Stopwatch.Frequency * (UnitBoundMilliseconds + UnitGraceMilliseconds)) / 1000.0));
    private static readonly TimeSpan CapRiseMargin = TimeSpan.FromMilliseconds(value: CapRiseMarginMilliseconds);

    // Where the frame loop stands (JobFramePhase), the cap the frame's work runs under now, and the timestamp past which
    // no unit starts in the pacer's wait: its deadline less one unit bound.
    private int m_mode;
    private int m_frameCap;
    private long m_pacerClosesAt;
    // The cap and its run of iterations under budget, for iterations without a tick ([0]) and with one ([1]): only the
    // frame thread writes them.
    private readonly CapRecord[] m_records = new CapRecord[2];

    /// <summary>Marks the start of the frame thread's work, its control phase: until <see cref="EndFrameWork"/> background
    /// classes run on at most the cap less the foreground's width (the workers running frame or tick partitions), the cap
    /// being the record of the iteration's kind.</summary>
    /// <param name="carriesTick">Whether the iteration is expected to carry a simulation tick: tick and non-tick
    /// iterations keep separate caps.</param>
    /// <remarks>The frame loop's calls (<see cref="BeginFrameWork"/>, <see cref="EndFrameWork"/>,
    /// <see cref="BeginPacerWait"/>, <see cref="RecordIteration"/>, <see cref="EndFrameLoop"/>) are the frame thread's.
    /// A unit already running finishes; the cap applies from the next unit.</remarks>
    public void BeginFrameWork(bool carriesTick) {
        Volatile.Write(location: ref m_frameCap, value: m_records[carriesTick ? 1 : 0].Cap);
        // Interlocked, so a worker that counted itself idle either reads the new phase or is counted by the wake.
        _ = Interlocked.Exchange(location1: ref m_mode, value: (int)JobFramePhase.FrameWork);
        // A pacer window that closed before its deadline left workers idle that the cap may admit.
        WakeBackground(wanted: int.MaxValue);
    }
    /// <summary>Marks the end of the frame thread's work, the end of produce: every worker is open to background work
    /// until the pacer's wait or the next frame's work begins.</summary>
    public void EndFrameWork() {
        _ = Interlocked.Exchange(location1: ref m_mode, value: (int)JobFramePhase.Open);
        WakeBackground(wanted: int.MaxValue);
    }
    /// <summary>Opens the pacer's wait: every worker is open to background work, and no unit starts within one unit bound
    /// of <paramref name="deadline"/>, so the next frame's work finds every worker within a unit of its start. The window
    /// lasts until the next <see cref="BeginFrameWork"/>.</summary>
    /// <param name="deadline">When the pacer expects the wait to end: its timer's deadline, or the refresh the swap chain
    /// is expected to accept the next frame on.</param>
    public void BeginPacerWait(WaitDeadline deadline) {
        Volatile.Write(location: ref m_pacerClosesAt, value: (deadline.Timestamp - UnitBoundTicks));
        _ = Interlocked.Exchange(location1: ref m_mode, value: (int)JobFramePhase.PacerWait);
        WakeBackground(wanted: int.MaxValue);
    }
    /// <summary>Records one closed iteration against its budget: one over it drops its kind's cap by one at once, and
    /// <see cref="CapRiseIterations"/> in a row at least <see cref="CapRiseMarginMilliseconds"/> under it raise the cap by
    /// one, up to every worker. Tick and non-tick iterations keep separate records.</summary>
    /// <param name="carriedTick">Whether the iteration carried a simulation tick.</param>
    /// <param name="work">The iteration's work: its interval less the pacer's wait and its fence waits
    /// (<c>HostFrameTimeline</c>'s).</param>
    /// <param name="budget">The period the iteration was paced to; zero or less records nothing.</param>
    public void RecordIteration(bool carriedTick, TimeSpan work, TimeSpan budget) {
        if (budget <= TimeSpan.Zero) {
            return;
        }

        ref var record = ref m_records[carriedTick ? 1 : 0];

        if (work > budget) {
            record.Cap = Math.Max(val1: LeastCap, val2: (record.Cap - 1));
            record.Streak = 0;
        } else if ((work + CapRiseMargin) <= budget) {
            if (++record.Streak >= CapRiseIterations) {
                record.Cap = Math.Min(val1: m_threads.Length, val2: (record.Cap + 1));
                record.Streak = 0;
            }
        } else {
            record.Streak = 0;
        }
    }
    /// <summary>Marks the end of the host's frame loop: every worker is open to background work, with no cap, until a
    /// frame's work begins again.</summary>
    public void EndFrameLoop() {
        _ = Interlocked.Exchange(location1: ref m_mode, value: (int)JobFramePhase.Open);
        WakeBackground(wanted: int.MaxValue);
    }
    /// <summary>Reads the pool's background scheduling.</summary>
    /// <returns>The reading.</returns>
    public JobSchedulerReading ReadScheduler() {
        int queued;
        int unsettled;
        int deferring;

        lock (m_gate) {
            queued = m_queued;
            unsettled = m_unsettled;
            deferring = m_deferredOwners;
        }
        return new JobSchedulerReading(
            BackgroundRoom: Math.Max(val1: 0, val2: BackgroundRoom()),
            BackgroundRunning: Volatile.Read(location: ref m_backgroundRunning),
            Cap: m_records[0].Cap,
            Deferring: deferring,
            ForegroundRunning: Volatile.Read(location: ref m_foregroundRunning),
            Phase: (JobFramePhase)Volatile.Read(location: ref m_mode),
            Queued: queued,
            TickCap: m_records[1].Cap,
            Unsettled: unsettled,
            Workers: m_threads.Length
        );
    }

    // The workers background work may hold now: under the cap less the foreground's width while the frame works, every
    // worker in the pacer's wait until one unit bound before its deadline and none after, every worker otherwise.
    private int BackgroundAllowance() => ((JobFramePhase)Volatile.Read(location: ref m_mode)) switch {
        JobFramePhase.FrameWork => Math.Max(val1: 0, val2: (Volatile.Read(location: ref m_frameCap) - Volatile.Read(location: ref m_foregroundRunning))),
        JobFramePhase.PacerWait => ((Stopwatch.GetTimestamp() < Volatile.Read(location: ref m_pacerClosesAt)) ? m_threads.Length : 0),
        _ => m_threads.Length,
    };
    // The background permits free now; zero or less when the cap is reached.
    private int BackgroundRoom() => (BackgroundAllowance() - Volatile.Read(location: ref m_backgroundRunning));
    // Takes a background permit when the cap leaves one: checked at each unit's or background partition's start, so a cap
    // that falls takes effect at the next unit.
    private bool TryAcquirePermit() {
        while (true) {
            var running = Volatile.Read(location: ref m_backgroundRunning);

            if (running >= BackgroundAllowance()) {
                return false;
            }
            if (Interlocked.CompareExchange(location1: ref m_backgroundRunning, value: (running + 1), comparand: running) == running) {
                return true;
            }
        }
    }
    // Wakes an idle worker for the jobs a full channel held back, once its reader has made room (JobChannel.Left).
    internal void WakeForRoom() => WakeBackground(wanted: 1);
    // Wakes idle workers for background work: as many as the cap leaves room for and the work in queue can use.
    private void WakeBackground(int wanted) {
        var room = BackgroundRoom();

        if ((room <= 0) || (wanted <= 0)) {
            return;
        }

        var work = (HasUntaken(firstRank: FirstBackground, endRank: ClassCount) ? int.MaxValue : Volatile.Read(location: ref m_queued));

        Wake(wanted: Math.Min(val1: Math.Min(val1: room, val2: wanted), val2: work));
    }

    // One kind of iteration's cap and its run of iterations under budget.
    private struct CapRecord {
        public int Cap;
        public int Streak;
    }
}
