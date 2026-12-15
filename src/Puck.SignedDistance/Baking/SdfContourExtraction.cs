using System.Runtime.CompilerServices;
using Puck.Abstractions.Jobs;

namespace Puck.SignedDistance.Baking;

/// <summary>
/// A lattice's contour (<see cref="SdfSampledLattice.Contour"/>) extracted as resumable work
/// (<see cref="SdfSampledLattice.BeginContour"/>): each <see cref="Advance"/> runs the extraction from where it stood until it
/// ends or its budget is spent at a resume point, which lie between its phases, every few dozen cells or few thousand
/// vertices, edges or quads of each long serial phase, and between the chunks a long forked phase forks one at a time, so
/// a bake stage on a pool worker stops near its unit's bound and resumes in a later unit. The run's cursor is its steps'
/// state on the managed heap, and its partial outputs are the lattice's native workspace and the products scope, so
/// consecutive calls may run on different threads; nothing is kept per thread between them. The contour
/// <see cref="Take"/> returns is the one-shot call's, bit for bit, whatever budgets cut the run: a resume point only stops
/// the work, and a chunk of a forked phase holds items that each write their own slots, with whatever its partitions keep
/// joined in item order.
/// </summary>
public sealed class SdfContourExtraction : IResumableWorkPhases, IDisposable {
    /// <summary>When present, a submitted packet suspends the iterator even with an unbounded CPU budget.</summary>
    public SdfGeometryPackets? Geometry { get; init; }
    private readonly StrongBox<SdfContour?> m_contour;
    // The phase the steps run (SdfSampledLattice's contour phases), read after each step.
    private readonly Func<string?> m_phase;
    // The steps still to run, or null once they ended, failed or the run was disposed.
    private IEnumerator<bool>? m_steps;

    internal SdfContourExtraction(StrongBox<SdfContour?> contour, IEnumerable<bool> steps, Func<string?> phase) {
        m_contour = contour;
        m_phase = phase;
        m_steps = steps.GetEnumerator();
    }

    /// <inheritdoc/>
    public string? LongestPhase { get; private set; }

    /// <summary>Gets whether the extraction has ended, so <see cref="Take"/> returns its contour.</summary>
    public bool Ended => ((m_steps is null) && (m_contour.Value is not null));

    /// <summary>Runs the extraction until it ends, or until <paramref name="budget"/> is spent at a resume point; a call
    /// whose budget is already spent still runs to the first resume point.</summary>
    /// <param name="budget">The budget; under <see cref="WorkBudget.Unbounded"/> the extraction runs to its end.</param>
    /// <returns><see langword="true"/> once the extraction has ended; <see langword="false"/> while more remains.</returns>
    /// <exception cref="InvalidOperationException">A second round of fine samples is still to choose
    /// (<see cref="SdfSampledLattice.RefineNear"/>), first thrown by the first call.</exception>
    /// <exception cref="ObjectDisposedException">The run was disposed, or failed in an earlier call, before it
    /// ended.</exception>
    /// <remarks>Whatever the one-shot <see cref="SdfSampledLattice.Contour"/> throws, an
    /// <see cref="ArgumentException"/> or <see cref="InvalidOperationException"/> a bake takes as a refusal among it, this
    /// throws from the call whose step meets it, once the run's workspace is released.</remarks>
    public bool Advance(WorkBudget budget) {
        if (Geometry?.Pending is not null) { return false; }
        if (m_steps is not { } steps) {
            ObjectDisposedException.ThrowIf(condition: (m_contour.Value is null), instance: this);
            return true;
        }

        var longest = 0L;

        try {
            for (var started = System.Diagnostics.Stopwatch.GetTimestamp(); steps.MoveNext();) {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();

                // The stretch since the last resume point is the phase's the steps now stand in.
                if ((now - started) > longest) { (longest, LongestPhase) = ((now - started), m_phase()); }
                if (Geometry?.Pending is not null || budget.Spent) { return false; }
                started = now;
            }
        } catch {
            Dispose();
            throw;
        }
        steps.Dispose();
        m_steps = null;

        return true;
    }
    /// <summary>Returns the contour, once the extraction has ended. Its planes are the products scope's the run was begun
    /// with (managed where none was given), and outlive the run.</summary>
    /// <returns>The contour; empty when no lattice edge changes sign.</returns>
    /// <exception cref="InvalidOperationException">The extraction has not ended.</exception>
    public SdfContour Take() => (Ended ? m_contour.Value! : throw new InvalidOperationException(message: "The contour extraction has not ended (Advance)."));
    /// <summary>Releases the workspace a run that has not ended holds (its lists, maps and scratch scopes); what the
    /// products scope already holds stays the scope's, and a run that has ended holds nothing more, so its contour stays
    /// readable.</summary>
    public void Dispose() {
        var steps = m_steps;

        m_steps = null;
        steps?.Dispose();
    }
}

/// <summary>
/// A lattice's step that leaves its result in the lattice (<see cref="SdfSampledLattice.BeginSurfaceRowsPlan"/>), run as
/// resumable work: each <see cref="Advance"/> runs it from where it stood until it ends or its budget is spent at a resume
/// point, which lie between its phases and every few rows, cells or partitions of each long one, so a bake stage on a pool
/// worker stops near its unit's bound and resumes in a later unit. The lattice holds the step's state between calls, which
/// may run on different threads, and stays as the one-shot call leaves it, bit for bit, whatever budgets cut the run.
/// </summary>
public sealed class SdfLatticeSteps : IResumableWorkPhases, IDisposable {
    /// <summary>When present, a submitted packet suspends the iterator even with an unbounded CPU budget.</summary>
    public SdfGeometryPackets? Geometry { get; init; }
    // The steps still to run, or null once they ended, failed or the run was disposed.
    private IEnumerator<bool>? m_steps;
    private bool m_ended;

    private readonly Func<string?>? m_phase;
    public string? LongestPhase { get; private set; }

    public SdfLatticeSteps(IEnumerable<bool> steps, Func<string?>? phase = null, [CallerMemberName] string stage = "") {
        m_steps = steps.GetEnumerator();
        m_phase = phase;
        LongestPhase = stage;
    }

    /// <summary>Runs the step until it ends, or until <paramref name="budget"/> is spent at a resume point; a call whose
    /// budget is already spent still runs to the first resume point.</summary>
    /// <param name="budget">The budget; under <see cref="WorkBudget.Unbounded"/> the step runs to its end.</param>
    /// <returns><see langword="true"/> once the step has ended; <see langword="false"/> while more remains.</returns>
    /// <exception cref="ObjectDisposedException">The run was disposed, or failed in an earlier call, before it
    /// ended.</exception>
    /// <remarks>Whatever the one-shot call throws, this throws from the call whose step meets it.</remarks>
    public bool Advance(WorkBudget budget) {
        if (Geometry?.Pending is not null) { return false; }
        if (m_steps is not { } steps) {
            ObjectDisposedException.ThrowIf(condition: !m_ended, instance: this);
            return true;
        }

        try {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            var longest = 0L;
            while (steps.MoveNext()) {
                if (m_phase is not null) {
                    var now = System.Diagnostics.Stopwatch.GetTimestamp();
                    if (now - start > longest) {
                        longest = now - start;
                        LongestPhase = m_phase();
                    }
                    start = now;
                }
                if (Geometry?.Pending is not null || budget.Spent) { return false; }
            }
        } catch {
            Dispose();
            throw;
        }
        steps.Dispose();
        m_steps = null;
        m_ended = true;

        return true;
    }
    /// <summary>Stops a run that has not ended, releasing its workspace; the lattice is then left part way through the
    /// step, and only disposing it is safe.</summary>
    public void Dispose() {
        var steps = m_steps;

        m_steps = null;
        steps?.Dispose();
    }
}

/// <summary>
/// A fork over a list of independent items run a chunk at a time (<see cref="Run"/>): each chunk is one fork whose
/// partitions take contiguous runs of it (<see cref="PoolFork.Runs"/>), on other threads while the caller's helpersIdle
/// allows, so resumable work forks one chunk a step and can stop between chunks, where one fork of the whole list run with
/// no helper idle holds its caller to the end. The body is given the list's own items, so a body each of whose items
/// writes only its own slots, and whose partitions' other outputs the caller joins in partition order after each chunk,
/// gives one result whatever the cut. Made once a phase, so a chunk allocates nothing of its own.
/// </summary>
/// <param name="body">The work of one run: its partition within the chunk, its first item, and one past its last.</param>
internal sealed class SdfChunkedFork(Action<int, int, int> body) : IJobPartitions {
    private int m_start;
    private int m_end;
    private int m_run;

    // Runs items start through end - 1 as one fork, no run shorter than `least` items, with helpers while helpersIdle (or
    // PoolFork.Idle where none is given) allows, and returns its partition count, at most end - start over least rounded
    // up.
    public int Run(int start, int end, int least, Func<bool>? helpersIdle) {
        var (partitions, run) = PoolFork.Runs(count: (end - start), least: least);

        (m_start, m_end, m_run) = (start, end, run);
        PoolFork.Run(body: this, helpers: PoolFork.Helpers(idle: helpersIdle, partitions: partitions), partitions: partitions);

        return partitions;
    }

    void IJobPartitions.Run(int partition) {
        var start = (m_start + (partition * m_run));

        body(partition, start, ((int)Math.Min(val1: m_end, val2: (((long)start) + m_run))));
    }
}
