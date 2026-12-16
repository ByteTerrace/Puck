namespace Puck.Cli.Testing;

/// <summary>
/// Captures what a verb writes to <see cref="Console.Out"/> and <see cref="Console.Error"/> without racing any other
/// test, through the CLI's own per-flow console routing (<see cref="CliConsole"/>): concurrent captures never see each
/// other's output and never restore a writer another capture installed, and a verb that redirects its own output
/// (<see cref="CliJsonLines"/>) is captured the way a real invocation's streams would read.
/// </summary>
internal static class ConsoleCapture {
    /// <summary>Runs <paramref name="run"/> with standard output and standard error captured together.</summary>
    public static (int ExitCode, string Output) Run(Func<int> run) {
        using var writer = new StringWriter();
        var exitCode = Run(
            error: writer,
            output: writer,
            run: run
        );

        return (exitCode, writer.ToString());
    }
    /// <summary>Runs <paramref name="run"/> with standard output and standard error captured separately.</summary>
    public static (int ExitCode, string Output, string Error) RunSplit(Func<int> run) {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = Run(
            error: error,
            output: output,
            run: run
        );

        return (exitCode, output.ToString(), error.ToString());
    }
    /// <summary>Awaits <paramref name="run"/> with standard output and standard error captured separately.</summary>
    public static async Task<(int ExitCode, string Output, string Error)> RunSplitAsync(Func<Task<int>> run) {
        using var output = new StringWriter();
        using var error = new StringWriter();

        using (Bind(
            error: error,
            output: output
        )) {
            var exitCode = await run();

            return (exitCode, output.ToString(), error.ToString());
        }
    }

    private static int Run(TextWriter output, TextWriter error, Func<int> run) {
        using (Bind(
            error: error,
            output: output
        )) {
            return run();
        }
    }
    // Binds synchronized writers on the current async flow until the scope is disposed; one writer for both streams
    // interleaves them.
    private static IDisposable Bind(TextWriter output, TextWriter error) {
        var synchronizedOutput = TextWriter.Synchronized(writer: output);

        return CliConsole.Bind(
            error: (ReferenceEquals(objA: output, objB: error) ? synchronizedOutput : TextWriter.Synchronized(writer: error)),
            output: synchronizedOutput
        );
    }
}
