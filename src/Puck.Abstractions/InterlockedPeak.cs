namespace Puck.Abstractions;

/// <summary>
/// Raises a shared peak (a counter's most, a high-water mark) to a value when the value is higher, without a lock: a
/// compare-and-exchange loop that retries only while another thread raised the peak to something still below the value,
/// so the peak never falls and the highest value any thread offers wins. Safe for concurrent use.
/// </summary>
public static class InterlockedPeak {
    /// <summary>Raises <paramref name="location"/> to <paramref name="value"/> where that is higher.</summary>
    /// <param name="location">The peak, read and written only through <see cref="Interlocked"/> and <see cref="Volatile"/>.</param>
    /// <param name="value">The value offered.</param>
    /// <returns>The peak once the value is offered: <paramref name="value"/> or a higher one.</returns>
    public static long Raise(ref long location, long value) {
        for (var peak = Volatile.Read(location: ref location); ; ) {
            if (value <= peak) { return peak; }
            var seen = Interlocked.CompareExchange(location1: ref location, value: value, comparand: peak);

            if (seen == peak) { return value; }
            peak = seen;
        }
    }
    /// <summary>Raises <paramref name="location"/> to <paramref name="value"/> where that is higher.</summary>
    /// <param name="location">The peak, read and written only through <see cref="Interlocked"/> and <see cref="Volatile"/>.</param>
    /// <param name="value">The value offered.</param>
    /// <returns>The peak once the value is offered: <paramref name="value"/> or a higher one.</returns>
    public static int Raise(ref int location, int value) {
        for (var peak = Volatile.Read(location: ref location); ; ) {
            if (value <= peak) { return peak; }
            var seen = Interlocked.CompareExchange(location1: ref location, value: value, comparand: peak);

            if (seen == peak) { return value; }
            peak = seen;
        }
    }
}
