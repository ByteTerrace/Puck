using System.Diagnostics;

namespace Puck.World.Protocol;

/// <summary>
/// Arrival timestamps for delivery diagnostics. Outbox replay preserves the original completion time
/// (<see cref="ReplayAt"/>). Placement and simulation use engine ticks.
/// </summary>
public static class WorldDeliveryClock {
    [ThreadStatic] private static long Replayed;

    /// <summary>Gets the stopwatch timestamp a snapshot delivered now on the calling thread arrived at: the time the
    /// replay in progress states, or the current time when none is.</summary>
    public static long Arrival => ((Replayed != 0L) ? Replayed : Stopwatch.GetTimestamp());

    /// <summary>States the arrival time of every delivery the calling thread makes until the returned scope is
    /// disposed.</summary>
    /// <param name="timestamp">The stopwatch timestamp the deliveries arrived at, or zero for the current time at each
    /// delivery.</param>
    /// <returns>The scope whose disposal restores the arrival time stated before it.</returns>
    public static Scope ReplayAt(long timestamp) {
        var scope = new Scope(previous: Replayed);

        Replayed = timestamp;

        return scope;
    }

    /// <summary>A stated arrival time, ended when disposed. Only <see cref="ReplayAt"/> produces one.</summary>
    public readonly ref struct Scope {
        private readonly long m_previous;

        internal Scope(long previous) => m_previous = previous;

        /// <summary>Restores the arrival time stated before this scope.</summary>
        public void Dispose() => Replayed = m_previous;
    }
}
