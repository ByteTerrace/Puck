using System.Globalization;

namespace Puck.World;

/// <summary>
/// The lines a World prints on standard error as its rendering engine becomes ready and as its mesh bakes settle. The World
/// prints each one itself when the fact becomes true (<c>WorldReadinessAnnouncer</c>), and <c>world.wait ready</c> and
/// <c>world.wait bakes</c> answer with the same line marked as the wait's release (<see cref="ReleasedBy"/>), so a reader
/// that needs the fact matches the line's prefix and a script that needs its own wait's answer matches the mark too.
/// </summary>
public static class WorldReadinessLines {
    /// <summary>The prefix of the engine-ready line.</summary>
    public const string EngineReadyPrefix = "[engine: ready at tick ";
    /// <summary>The prefix of the bakes-settled line.</summary>
    public const string BakesSettledPrefix = "[bakes: settled at tick ";
    /// <summary>The words that mark a line as a <c>world.wait</c> answer rather than the World's own report.</summary>
    public const string ReleasedBy = "world.wait released";

    /// <summary>Identifies the release of an armed bake wait, including a release on timeout.</summary>
    /// <param name="line">One line of World output.</param>
    /// <returns>True if the line answers a bake wait.</returns>
    public static bool IsBakeWaitAnswer(string line) =>
        line.StartsWith(value: "[bakes: ", comparisonType: StringComparison.Ordinal)
        && line.Contains(value: ReleasedBy, comparisonType: StringComparison.Ordinal);

    /// <summary>Returns the engine-ready line.</summary>
    /// <param name="tick">The world's last completed tick.</param>
    /// <param name="wait">Whether the line answers a <c>world.wait ready</c>.</param>
    /// <returns>The line.</returns>
    public static string EngineReady(ulong tick, bool wait = false) => Line(prefix: EngineReadyPrefix, tick: tick, wait: wait);
    /// <summary>Returns the bakes-settled line.</summary>
    /// <param name="tick">The world's last completed tick.</param>
    /// <param name="wait">Whether the line answers a <c>world.wait bakes</c>.</param>
    /// <returns>The line.</returns>
    public static string BakesSettled(ulong tick, bool wait = false) => Line(prefix: BakesSettledPrefix, tick: tick, wait: wait);

    private static string Line(string prefix, ulong tick, bool wait) =>
        string.Create(provider: CultureInfo.InvariantCulture, handler: $"{prefix}{tick}{(wait ? $", {ReleasedBy}" : string.Empty)}]");
}
