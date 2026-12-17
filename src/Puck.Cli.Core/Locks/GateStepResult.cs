namespace Puck.Cli.Gate;

/// <summary>One step's outcome: its exit code and everything it wrote, both streams together.</summary>
public sealed record GateStepResult(int ExitCode, string Output) {
    /// <summary>Preserves both streams' observed order and annotates a captured process timeout.</summary>
    public static GateStepResult Captured(CliProcessResult run, TimeSpan timeout) => new(
        ExitCode: (run.TimedOut ? CliExit.Refused : run.ExitCode),
        Output: (string.Join(separator: '\n', values: run.OutputLines.Select(selector: static line => line.Line)) + (run.TimedOut ? $"\n(timed out after {timeout})" : string.Empty))
    );
}
