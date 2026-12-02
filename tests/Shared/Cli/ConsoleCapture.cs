using System.Text;

namespace Puck.Cli.Testing;

/// <summary>
/// Captures what a verb writes to <see cref="Console.Out"/> and <see cref="Console.Error"/> without racing any
/// other test. The process-global writers are replaced once by routers that forward to the writers bound on the
/// current async flow, or to the original writers when none is bound, so concurrent captures never see each
/// other's output and never restore a writer another capture installed.
/// </summary>
internal static class ConsoleCapture {
    private static readonly AsyncLocal<CaptureSlot?> CurrentError = new();
    private static readonly AsyncLocal<CaptureSlot?> CurrentOut = new();
    private static readonly Lock InstallLock = new();

    private static bool Installed;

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
    // Binds the writers on the current async flow until the scope is disposed. A value set here flows into
    // everything the caller starts afterwards, including work it awaits.
    private static Scope Bind(TextWriter output, TextWriter error) {
        Install();

        var synchronizedOutput = TextWriter.Synchronized(writer: output);
        var synchronizedError = (ReferenceEquals(
            objA: output,
            objB: error
        )
            ? synchronizedOutput
            : TextWriter.Synchronized(writer: error)
        );
        var previousOut = CurrentOut.Value;
        var previousError = CurrentError.Value;
        var outSlot = new CaptureSlot(writer: synchronizedOutput);
        var errorSlot = (ReferenceEquals(
            objA: synchronizedOutput,
            objB: synchronizedError
        )
            ? outSlot
            : new CaptureSlot(writer: synchronizedError)
        );

        CurrentOut.Value = outSlot;
        CurrentError.Value = errorSlot;

        return new Scope(
            ErrorSlot: errorSlot,
            OutSlot: outSlot,
            PreviousError: previousError,
            PreviousOut: previousOut
        );
    }
    private static void Install() {
        lock (InstallLock) {
            if (Installed) {
                return;
            }

            Console.SetOut(newOut: new Router(
                current: CurrentOut,
                fallback: Console.Out
            ));
            Console.SetError(newError: new Router(
                current: CurrentError,
                fallback: Console.Error
            ));
            Installed = true;
        }
    }

    private sealed class CaptureSlot(TextWriter writer) {
        public volatile TextWriter? Writer = writer;
    }
    private readonly record struct Scope(CaptureSlot? PreviousOut, CaptureSlot? PreviousError, CaptureSlot OutSlot, CaptureSlot ErrorSlot) : IDisposable {
        public void Dispose() {
            // Clear the slot before restoring so any worker thread spawned inside Run falls back instead of writing to a
            // disposed StringWriter after this scope exits.
            OutSlot.Writer = null;
            ErrorSlot.Writer = null;
            CurrentOut.Value = PreviousOut;
            CurrentError.Value = PreviousError;
        }
    }
    private sealed class Router(AsyncLocal<CaptureSlot?> current, TextWriter fallback) : TextWriter {
        public override Encoding Encoding => Target.Encoding;

        private TextWriter Target => (current.Value?.Writer ?? fallback);

        public override void Flush() => Target.Flush();
        public override void Write(char value) => Target.Write(value: value);
        public override void Write(char[] buffer, int index, int count) => Target.Write(
            buffer: buffer,
            count: count,
            index: index
        );
        public override void Write(ReadOnlySpan<char> buffer) => Target.Write(buffer: buffer);
        public override void Write(string? value) => Target.Write(value: value);
        public override void WriteLine() => Target.WriteLine();
        public override void WriteLine(ReadOnlySpan<char> buffer) => Target.WriteLine(buffer: buffer);
        public override void WriteLine(string? value) => Target.WriteLine(value: value);
        public override Task FlushAsync() => Target.FlushAsync();
        public override Task WriteAsync(char value) => Target.WriteAsync(value: value);
        public override Task WriteAsync(string? value) => Target.WriteAsync(value: value);
        public override Task WriteLineAsync(string? value) => Target.WriteLineAsync(value: value);
    }
}
