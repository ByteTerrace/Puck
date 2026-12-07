namespace Puck.World;

/// <summary>The one spelling of a test worker's command line: a World given <see cref="BatchFlag"/> and a legs file runs
/// that one batch of scenarios and exits, booting every scenario headless and opening no device.</summary>
public static class WorldTestWorker {
    /// <summary>The flag of a worker that runs the one batch whose legs file follows it.</summary>
    public const string BatchFlag = "--test-batch";

    /// <summary>Returns whether an argument makes its World a test worker.</summary>
    /// <param name="argument">The argument.</param>
    /// <returns><see langword="true"/> for <see cref="BatchFlag"/>, in any case.</returns>
    public static bool IsWorkerFlag(string argument) => string.Equals(a: argument, b: BatchFlag, comparisonType: StringComparison.OrdinalIgnoreCase);
}
