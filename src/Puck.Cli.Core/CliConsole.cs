using System.Text;

namespace Puck.Cli;

/// <summary>
/// The CLI's standard streams, routed per async flow. The first use replaces <see cref="Console.Out"/> and
/// <see cref="Console.Error"/>, once for the process, with routers that write to the writers bound on the current async
/// flow, or to the process's own streams when none is bound. Everything that redirects output for one piece of work
/// binds here: a verb's <c>--json</c> records (<see cref="CliJsonLines"/>), the MCP operator's per-call transcript, a
/// law's capture. Concurrent work in one process therefore never sees another's output, and never restores a writer
/// another installed.
/// </summary>
public static class CliConsole {
    private static readonly AsyncLocal<Slot?> FlowError = new();
    private static readonly AsyncLocal<Slot?> FlowOut = new();
    private static readonly Lock Gate = new();
    private static TextWriter? BaseError;
    private static TextWriter? BaseOut;
    private static volatile bool Installed;

    /// <summary>Gets the writer standard output reaches on this flow: the bound one, or the process's.</summary>
    public static TextWriter Out {
        get {
            Install();

            return (FlowOut.Value?.Writer ?? BaseOut!);
        }
    }
    /// <summary>Gets the writer standard error reaches on this flow: the bound one, or the process's.</summary>
    public static TextWriter Error {
        get {
            Install();

            return (FlowError.Value?.Writer ?? BaseError!);
        }
    }

    /// <summary>Sends what this flow, and the work it starts or awaits, writes to standard output and standard error to
    /// the given writers until the scope is disposed.</summary>
    /// <param name="output">Where standard output goes.</param>
    /// <param name="error">Where standard error goes; the same writer as <paramref name="output"/> interleaves them.</param>
    /// <returns>The scope; disposing it restores the flow's previous writers, and a thread the flow started that writes
    /// after that falls back to the process's streams rather than to a writer its owner has finished with.</returns>
    public static IDisposable Bind(TextWriter output, TextWriter error) {
        ArgumentNullException.ThrowIfNull(argument: output);
        ArgumentNullException.ThrowIfNull(argument: error);
        Install();

        var outSlot = new Slot(writer: output);
        var errorSlot = (ReferenceEquals(objA: output, objB: error) ? outSlot : new Slot(writer: error));
        var scope = new Scope(errorSlot: errorSlot, outSlot: outSlot, previousError: FlowError.Value, previousOut: FlowOut.Value);

        FlowOut.Value = outSlot;
        FlowError.Value = errorSlot;

        return scope;
    }
    /// <summary>Sends the process's own standard output, where no flow binds one, to <paramref name="output"/>: for a
    /// process whose real standard output belongs to a protocol, so a stray write cannot corrupt it.</summary>
    /// <param name="output">The writer unbound standard output reaches from now on.</param>
    public static void Reserve(TextWriter output) {
        ArgumentNullException.ThrowIfNull(argument: output);
        Install();

        lock (Gate) {
            BaseOut = output;
        }
    }
    private static void Install() {
        if (Installed) {
            return;
        }

        lock (Gate) {
            if (Installed) {
                return;
            }

            BaseError = Console.Error;
            BaseOut = Console.Out;
            Console.SetOut(newOut: new Router(fallback: static () => BaseOut!, flow: FlowOut));
            Console.SetError(newError: new Router(fallback: static () => BaseError!, flow: FlowError));
            Installed = true;
        }
    }

    private sealed class Slot(TextWriter writer) {
        public volatile TextWriter? Writer = writer;
    }
    private sealed class Scope(Slot? previousOut, Slot? previousError, Slot outSlot, Slot errorSlot) : IDisposable {
        public void Dispose() {
            outSlot.Writer = null;
            errorSlot.Writer = null;
            FlowOut.Value = previousOut;
            FlowError.Value = previousError;
        }
    }
    private sealed class Router(AsyncLocal<Slot?> flow, Func<TextWriter> fallback) : TextWriter {
        private TextWriter Target => (flow.Value?.Writer ?? fallback());

        public override Encoding Encoding => Target.Encoding;

        public override void Flush() => Target.Flush();
        public override Task FlushAsync() => Target.FlushAsync();
        public override void Write(char value) => Target.Write(value: value);
        public override void Write(char[] buffer, int index, int count) => Target.Write(buffer: buffer, count: count, index: index);
        public override void Write(ReadOnlySpan<char> buffer) => Target.Write(buffer: buffer);
        public override void Write(string? value) => Target.Write(value: value);
        public override Task WriteAsync(char value) => Target.WriteAsync(value: value);
        public override Task WriteAsync(string? value) => Target.WriteAsync(value: value);
        public override void WriteLine() => Target.WriteLine();
        public override void WriteLine(ReadOnlySpan<char> buffer) => Target.WriteLine(buffer: buffer);
        public override void WriteLine(string? value) => Target.WriteLine(value: value);
        public override Task WriteLineAsync(string? value) => Target.WriteLineAsync(value: value);
    }
}
