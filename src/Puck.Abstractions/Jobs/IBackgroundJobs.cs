using System.Diagnostics;

namespace Puck.Abstractions.Jobs;

/// <summary>The background class a piece of work runs at, as code below the host names it: the background half of
/// <c>Puck.Hosting.Jobs.JobClass</c>, taken in strict order behind the frame's and the tick's forks.</summary>
public enum BackgroundClass {
    /// <summary>Work the frame or the simulation shows or reads when it lands: a mesh bake's stages, a compile, a
    /// navigation domain's bake, a goal field asked for ahead of its read.</summary>
    Bake,
    /// <summary>Work behind every bake: the irradiance volume's, a preview's.</summary>
    Lighting,
}

/// <summary>
/// The background half of the engine's job pool as code below the host reaches it (<c>Puck.Hosting.Jobs.JobPool</c>
/// implements it, as it implements <see cref="IForkPool"/> for forks): resumable work submitted at a background class
/// and run one bounded unit at a time by the pool's workers, behind the frame's and the tick's forks and under the pool's
/// cap while the frame works. The work is ranked in submission order among the pool's other one-off work of its class.
/// <para>No result channel carries the work back: its owner reads what the work itself holds once its ticket has settled
/// (<see cref="IBackgroundTicket"/>), and an owner that needs the work finished now takes it back
/// (<see cref="IBackgroundTicket.Reclaim"/>) and runs what is left on its own thread, so the simulation never waits on a
/// worker the pool has not given the work and never reads a channel.</para>
/// </summary>
public interface IBackgroundJobs {
    /// <summary>Submits work: it runs at <paramref name="backgroundClass"/> on the pool's workers, one unit at a time,
    /// until a unit answers that it has finished, a unit throws, or the ticket is cancelled. Safe from any thread, and never
    /// waits.</summary>
    /// <param name="work">The work, which no other thread touches until its ticket settles.</param>
    /// <param name="backgroundClass">The class it runs at.</param>
    /// <returns>The ticket that cancels it, reclaims it and tells when it has settled.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="work"/> is <see langword="null"/>.</exception>
    /// <remarks>Work submitted to a pool that is settling at shutdown is cancelled at once: its ticket has settled when
    /// this returns and no unit of it has run, so its owner runs it itself if it still needs it.</remarks>
    IBackgroundTicket Submit(IBackgroundWork work, BackgroundClass backgroundClass);
}

/// <summary>
/// Resumable background work (<see cref="IBackgroundJobs.Submit"/>): it keeps its own progress in its fields and does
/// about one bound of work a unit (<see cref="BackgroundUnit.Spent"/>), then returns. Consecutive units may run on
/// different threads, never two at once, so the work owns what it writes, its scratch included, and holds nothing of a
/// thread's. A unit never waits on another job, a frame, or a lock the frame holds.
/// </summary>
public interface IBackgroundWork {
    /// <summary>Runs one unit of the work.</summary>
    /// <param name="unit">The unit's bound and whether the work has been cancelled.</param>
    /// <returns><see langword="true"/> once the work has finished; <see langword="false"/> while work remains, when it
    /// runs again in a later unit.</returns>
    /// <remarks>An exception it throws ends the work: the ticket settles with it (<see cref="IBackgroundTicket.Fault"/>).</remarks>
    bool RunUnit(in BackgroundUnit unit);
}

/// <summary>The context of one unit of <see cref="IBackgroundWork"/>: when it started against its bound, and whether the
/// work has been cancelled.</summary>
public readonly struct BackgroundUnit {
    private readonly IBackgroundTicket? m_ticket;

    /// <summary>Initializes a new instance of the <see cref="BackgroundUnit"/> struct.</summary>
    /// <param name="started">When the unit started, as a <see cref="Stopwatch"/> timestamp.</param>
    /// <param name="boundTicks">The <see cref="Stopwatch"/> ticks a unit holds its thread before it returns.</param>
    /// <param name="ticket">The work's ticket, whose cancellation the unit reads, or <see langword="null"/> for work its
    /// owner runs itself.</param>
    public BackgroundUnit(long started, long boundTicks, IBackgroundTicket? ticket) {
        Started = started;
        BoundTicks = boundTicks;
        m_ticket = ticket;
    }

    /// <summary>Gets a unit with no bound and no cancellation: the one an owner runs the rest of reclaimed work in.</summary>
    public static BackgroundUnit Unbounded => new(boundTicks: long.MaxValue, started: 0L, ticket: null);

    /// <summary>Gets when the unit started, as a <see cref="Stopwatch"/> timestamp.</summary>
    public long Started { get; }
    /// <summary>Gets the <see cref="Stopwatch"/> ticks a unit holds its thread before it returns.</summary>
    public long BoundTicks { get; }
    /// <summary>Gets whether the unit has held its thread for its bound or more: work going through a list returns at the
    /// first item boundary past it.</summary>
    public bool Spent => ((BoundTicks != long.MaxValue) && ((Stopwatch.GetTimestamp() - Started) >= BoundTicks));
    /// <summary>Gets whether the work has been cancelled: a unit that sees it may return at once.</summary>
    public bool CancellationRequested => (m_ticket?.CancellationRequested ?? false);
}

/// <summary>A submission of <see cref="IBackgroundWork"/>: cancels it, takes it back, and tells when no worker will run
/// it again. Every member is safe on any thread.</summary>
public interface IBackgroundTicket {
    /// <summary>Gets whether the work has been cancelled (<see cref="Cancel"/>, <see cref="Reclaim"/>, or the pool's
    /// settlement at shutdown).</summary>
    bool CancellationRequested { get; }
    /// <summary>Gets whether the submission has settled: the work finished, threw, or was cancelled, and no worker runs a
    /// unit of it or will again. Once it reads <see langword="true"/>, the work and everything it wrote are its owner's.</summary>
    bool IsSettled { get; }
    /// <summary>Gets the exception a unit threw, once the submission has settled with one; <see langword="null"/>
    /// otherwise.</summary>
    Exception? Fault { get; }

    /// <summary>Cancels the work without waiting: one no worker holds settles at once, one whose unit runs settles once
    /// the unit returns.</summary>
    void Cancel();
    /// <summary>Takes the work back: cancels it and waits for a unit still running to return (at most one unit's bound),
    /// so afterwards the submission has settled and the owner runs whatever is left of the work itself, on its own
    /// thread. Work that had finished is left finished.</summary>
    void Reclaim();
}
