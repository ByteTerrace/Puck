using System.Globalization;

namespace Puck.World;

/// <summary>The one spelling of a test worker's command line and of the lines a serving worker answers with. A worker
/// runs one batch of scenarios (<see cref="BatchFlag"/> and the legs file), or serves batch after batch, each legs
/// file's path a line on its standard input (<see cref="ServeFlag"/>), answering each with a <see cref="Done"/> line on
/// its standard output. Either way it boots every scenario headless and opens no device.</summary>
public static class WorldTestWorker {
    /// <summary>The flag of a worker that runs the one batch whose legs file follows it.</summary>
    public const string BatchFlag = "--test-batch";
    /// <summary>The flag of a worker that serves batches named on its standard input until it ends.</summary>
    public const string ServeFlag = "--test-serve";
    /// <summary>The line a serving worker writes once it reads batches.</summary>
    public const string Ready = "[test.serve: ready]";

    private const string DonePrefix = "[test.serve: done ";

    /// <summary>Returns whether an argument makes its World a test worker.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns><see langword="true"/> for <see cref="BatchFlag"/> or <see cref="ServeFlag"/>, in any case.</returns>
    public static bool IsWorkerFlag(string argument) =>
        (string.Equals(a: argument, b: BatchFlag, comparisonType: StringComparison.OrdinalIgnoreCase) ||
         string.Equals(a: argument, b: ServeFlag, comparisonType: StringComparison.OrdinalIgnoreCase));
    /// <summary>Returns the line a serving worker answers a batch with.</summary>
    /// <param name="exitCode">The batch's exit code.</param>
    /// <returns>The line.</returns>
    public static string Done(int exitCode) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{DonePrefix}{exitCode}]");
    /// <summary>Reads a serving worker's answer to a batch.</summary>
    /// <param name="line">A line of the worker's standard output.</param>
    /// <param name="exitCode">The batch's exit code, or 0 when the line is no answer.</param>
    /// <returns><see langword="true"/> when the line is a <see cref="Done"/> line.</returns>
    public static bool TryReadDone(string line, out int exitCode) {
        exitCode = 0;

        return (line.StartsWith(value: DonePrefix, comparisonType: StringComparison.Ordinal) && line.EndsWith(value: ']') &&
            int.TryParse(s: line.AsSpan(start: DonePrefix.Length, length: (line.Length - DonePrefix.Length - 1)), style: NumberStyles.AllowLeadingSign, provider: CultureInfo.InvariantCulture, result: out exitCode));
    }
}
