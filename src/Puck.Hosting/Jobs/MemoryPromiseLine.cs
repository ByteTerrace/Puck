using System.Globalization;

namespace Puck.Hosting.Jobs;

/// <summary>
/// The line a process prints on standard error with the host bytes its <see cref="MemoryAccount"/> has promised its
/// owners and they have not yet allocated (<see cref="MemoryReading.Reserved"/>), which no reading from outside the process
/// can see: <c>[memory: host promised 123 bytes]</c>. A launch that admits other work beside the process reserves exactly
/// that figure. It is the process's own promise, not an estimate. A process that has printed none promises nothing, since
/// the account's doors pace whatever it has not promised against the machine's free memory: work they defer is slowed,
/// never overcommitted.
/// </summary>
public static class MemoryPromiseLine {
    /// <summary>The prefix of the line.</summary>
    public const string Prefix = "[memory: host promised ";

    /// <summary>Returns the line.</summary>
    /// <param name="bytes">The host bytes promised and not yet allocated, zero or more.</param>
    /// <returns>The line.</returns>
    public static string Of(long bytes) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{Prefix}{bytes} bytes]");
    /// <summary>Reads the bytes a promise line names.</summary>
    /// <param name="line">The line.</param>
    /// <param name="bytes">The bytes it names when it is a promise line; zero otherwise.</param>
    /// <returns>Whether <paramref name="line"/> is a promise line.</returns>
    public static bool TryRead(string line, out long bytes) {
        bytes = 0L;
        if (!line.StartsWith(value: Prefix, comparisonType: StringComparison.Ordinal)) { return false; }

        var rest = line.AsSpan(start: Prefix.Length);
        var end = rest.IndexOf(value: ' ');

        return ((end > 0) && long.TryParse(s: rest[..end], style: NumberStyles.None, provider: CultureInfo.InvariantCulture, result: out bytes));
    }
}
