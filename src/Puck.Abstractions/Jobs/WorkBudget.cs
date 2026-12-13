using System.Diagnostics;

namespace Puck.Abstractions.Jobs;

/// <summary>
/// How long a run of resumable work (<see cref="IResumableWork"/>) may go on before it returns to its caller: a
/// <see cref="Stopwatch"/> deadline, or none (<see cref="Unbounded"/>, the default). Code below the host that cannot name
/// <c>Puck.Hosting.Jobs.JobUnit</c> takes one, so a background job's unit (<c>JobUnit.Budget</c>) bounds work it calls
/// into: the work reads <see cref="Spent"/> at its resume points, keeps its cursor and partial outputs in its own state, and
/// answers that it has more, and the job resumes it in a later unit.
/// </summary>
public readonly record struct WorkBudget {
    // The deadline as a Stopwatch timestamp; zero for none, so the default budget is unbounded.
    private readonly long m_deadline;

    private WorkBudget(long deadline) => m_deadline = deadline;

    /// <summary>Gets the budget that is never spent: work run under it runs to its end in one call.</summary>
    public static WorkBudget Unbounded => default;

    /// <summary>Returns the budget spent at <paramref name="deadline"/>.</summary>
    /// <param name="deadline">The deadline, a <see cref="Stopwatch.GetTimestamp"/> reading; one at or before the first
    /// reading of the process's clock is spent at once.</param>
    /// <returns>The budget.</returns>
    public static WorkBudget Until(long deadline) => new(deadline: Math.Max(val1: 1L, val2: deadline));
    /// <summary>Returns the budget spent <paramref name="ticks"/> after <paramref name="started"/>.</summary>
    /// <param name="started">When the work started, a <see cref="Stopwatch.GetTimestamp"/> reading.</param>
    /// <param name="ticks">The span it may run, in <see cref="Stopwatch"/> ticks.</param>
    /// <returns>The budget.</returns>
    public static WorkBudget After(long started, long ticks) => Until(deadline: (((ticks >= (long.MaxValue - started)) ? long.MaxValue : (started + ticks))));

    /// <summary>Gets whether the budget has a deadline.</summary>
    public bool Bounded => (m_deadline != 0L);
    /// <summary>Gets whether the deadline has passed: work reading it at a resume point returns there, keeping what it
    /// has done. Never true of <see cref="Unbounded"/>.</summary>
    public bool Spent => ((m_deadline != 0L) && (Stopwatch.GetTimestamp() >= m_deadline));
}

/// <summary>
/// Work that runs as a sequence of bounded steps: each call of <see cref="Advance"/> runs it from where it stood until it
/// ends or its budget is spent at one of its resume points (the boundaries of its outer loops and between its phases),
/// keeping its cursor and partial outputs in its own state between calls. Whatever budgets cut it, its outputs are those
/// of one unbounded call, bit for bit: a resume point only stops the work, never changes what it computes. Each call does
/// some work before it reads the budget, so a caller whose budget is already spent still advances. Calls never overlap;
/// consecutive ones may run on different threads.
/// </summary>
public interface IResumableWork {
    /// <summary>Runs the work until it ends, or until <paramref name="budget"/> is spent at a resume point.</summary>
    /// <param name="budget">The budget; under <see cref="WorkBudget.Unbounded"/> the work runs to its end.</param>
    /// <returns><see langword="true"/> once the work has ended; <see langword="false"/> while more remains.</returns>
    bool Advance(WorkBudget budget);
}
/// <summary>
/// Resumable work that names its phases, so a caller whose unit ran past its bound can say where: the phase holding the
/// longest stretch between two of its resume points in its latest <see cref="IResumableWork.Advance"/>. A diagnostic only;
/// what the work computes never depends on it.
/// </summary>
public interface IResumableWorkPhases : IResumableWork {
    /// <summary>Gets the phase of the longest stretch between resume points the latest call ran, or
    /// <see langword="null"/> before any.</summary>
    string? LongestPhase { get; }
}
