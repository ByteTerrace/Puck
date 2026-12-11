namespace Puck.Hosting.Jobs;

/// <summary>Cuts a list of independent items into runs of a fixed length, one run a partition of a <see cref="JobPool"/>
/// fork: partition <c>p</c> holds items <c>[p * run, min(count, (p + 1) * run))</c>, so which items a partition holds
/// never depends on the thread that takes it.</summary>
public static class PartitionRuns {
    // The least a partition must hold on a machine whose workers wake at once: 200 microseconds, four wakes of a sleeping
    // worker on an idle host.
    private static readonly long LeastPayingTicks = (System.Diagnostics.Stopwatch.Frequency / 5_000L);
    // The most the measured wake may raise the share to: 2 milliseconds, so one stalled wake never runs a frame's forks
    // on one thread.
    private static readonly long MostPayingTicks = (System.Diagnostics.Stopwatch.Frequency / 500L);
    // The running mean of the pool's wakes, in Stopwatch ticks (NoteWake); zero until a worker has been woken.
    private static long WakeTicks;

    /// <summary>Gets the Stopwatch ticks of work a partition must hold to pay for its fork: below it, waking a worker, its
    /// cold start and the join cost more than running the work beside the rest saves. It is four times the wake the
    /// pool's workers lately took from their signal to their first look for work (<see cref="NoteWake"/>), between 200
    /// microseconds and 2 milliseconds, so it follows the host: workers of an idle machine wake in tens of microseconds,
    /// and workers that share their cores with background threads take many times that. A caller that weighs its items
    /// by their last measured ticks cuts them with <see cref="CutByWeight"/> at this target, so a fork whose whole work
    /// is below it runs as one partition, inline.</summary>
    public static long PayingTicks =>
        Math.Clamp(value: (4L * Volatile.Read(location: ref WakeTicks)), min: LeastPayingTicks, max: MostPayingTicks);

    /// <summary>Folds one worker's wake into the running mean <see cref="PayingTicks"/> reads: the time from the pool's
    /// signal to the worker's return from its wait. Thread-safe; a lost update drops one sample.</summary>
    /// <param name="ticks">The wake's length, in Stopwatch ticks; a negative value is ignored.</param>
    public static void NoteWake(long ticks) {
        if (ticks < 0L) { return; }

        var held = Volatile.Read(location: ref WakeTicks);

        // An eighth of the way to each sample, and the whole sample for the first.
        Volatile.Write(location: ref WakeTicks, value: ((held == 0L) ? ticks : (held + ((ticks - held) / 8L))));
    }

    /// <summary>Returns how many partitions cover <paramref name="count"/> items in runs of <paramref name="run"/>.</summary>
    /// <param name="count">The item count; zero or less needs no partition.</param>
    /// <param name="run">The items a run holds; at least one.</param>
    /// <returns>The partition count.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="run"/> is below one.</exception>
    public static int Count(int count, int run) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: run, other: 1);

        return ((count <= 0) ? 0 : Puck.Maths.BinaryIntegerFunctions.CeilingDivide(value: count, divisor: run));
    }
    /// <summary>Returns the half-open range of items one partition holds.</summary>
    /// <param name="partition">The partition's index.</param>
    /// <param name="count">The item count.</param>
    /// <param name="run">The items a run holds; at least one.</param>
    /// <returns>The first item and one past the last, equal when the partition holds none.</returns>
    public static (int Start, int End) Of(int partition, int count, int run) {
        var start = (int)Math.Min(val1: count, val2: ((long)partition * run));

        return (start, (int)Math.Min(val1: count, val2: ((long)start + run)));
    }
    /// <summary>Cuts a sequence of weighted items, which must stay in order, into contiguous runs of about
    /// <paramref name="target"/> weight each: as many runs as the whole weight holds targets, at least one and at most
    /// <paramref name="limit"/> or one an item, each run taking items until it holds its share and leaving at least one
    /// for every run after it.</summary>
    /// <param name="weights">Each item's weight, in order; at least one item.</param>
    /// <param name="target">The weight a run is worth cutting at; zero or less counts as one.</param>
    /// <param name="limit">The most runs; at least one.</param>
    /// <param name="ends">Receives each run's end, one past its last item, in order; at least
    /// <c>min(weights.Length, limit)</c> long.</param>
    /// <returns>The number of runs written to <paramref name="ends"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="weights"/> is empty or <paramref name="limit"/> is
    /// below one.</exception>
    public static int CutByWeight(ReadOnlySpan<long> weights, long target, int limit, Span<int> ends) {
        ArgumentOutOfRangeException.ThrowIfZero(value: weights.Length);
        ArgumentOutOfRangeException.ThrowIfLessThan(value: limit, other: 1);

        var weight = 0L;

        foreach (var item in weights) { weight += item; }

        var count = ((int)Math.Clamp(value: (weight / Math.Max(val1: target, val2: 1L)), min: 1L, max: Math.Min(val1: weights.Length, val2: limit)));
        var share = (weight / count);
        var first = 0;

        for (var run = 0; (run < count); run++) {
            var last = (run == (count - 1));
            var stop = (first + 1);
            var held = weights[first];

            // Leave at least one item for each run after this one.
            while (!last && (stop < (weights.Length - (count - run - 1))) && (held < share)) {
                held += weights[stop];
                stop++;
            }
            if (last) { stop = weights.Length; }
            ends[run] = stop;
            first = stop;
        }
        return count;
    }
}
