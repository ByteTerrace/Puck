using System.Text;

namespace Puck.Abstractions;

/// <summary>Receives messages from Puck's engine libraries.</summary>
public interface IEngineDiagnosticSink {
    /// <summary>Reports whether this sink accepts messages from the named source.</summary>
    /// <param name="source">The reporting library.</param>
    /// <returns>Whether to prepare and write the message.</returns>
    bool IsEnabled(string source) => true;

    /// <summary>Writes one message. Implementations can be called concurrently and must not throw.</summary>
    /// <param name="source">The reporting library.</param>
    /// <param name="value">The message, without a final line terminator.</param>
    void WriteLine(string source, string? value);
}

/// <summary>Routes engine diagnostics to a host-supplied sink.</summary>
public static class EngineDiagnostics {
    private sealed class StandardErrorSink : IEngineDiagnosticSink {
        public void WriteLine(string source, string? value) => Console.Error.WriteLine(value: value);
    }

    private sealed class DiagnosticWriter(string source) : TextWriter {
        public override Encoding Encoding => Encoding.UTF8;
        public override void WriteLine(string? value) => For(source: source)?.WriteLine(value: value);
    }

    private static readonly AsyncLocal<IEngineDiagnosticSink?> ScopedSink = new();
    private static IEngineDiagnosticSink? ProcessSink = new StandardErrorSink();

    /// <summary>Gets or sets the process-wide sink. The initial sink writes to the current standard error.
    /// Set this to <see langword="null"/> to disable process-wide reporting.</summary>
    public static IEngineDiagnosticSink? Sink {
        get => Volatile.Read(location: ref ProcessSink);
        set => Volatile.Write(location: ref ProcessSink, value: value);
    }

    /// <summary>Replaces the sink for the current logical execution flow. Dispose scopes in reverse order.</summary>
    /// <param name="sink">The sink that receives the flow's diagnostics.</param>
    /// <returns>The scope that restores the previous sink.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="sink"/> is <see langword="null"/>.</exception>
    public static AmbientScope<IEngineDiagnosticSink?> Capture(IEngineDiagnosticSink sink) {
        ArgumentNullException.ThrowIfNull(argument: sink);
        return AmbientScope<IEngineDiagnosticSink?>.Enter(slot: ScopedSink, value: sink);
    }

    /// <summary>Gets an enabled destination. Use conditional access to skip preparing a disabled message. A sink whose
    /// <see cref="IEngineDiagnosticSink.IsEnabled"/> throws reads as disabled.</summary>
    /// <param name="source">The reporting library.</param>
    /// <param name="writer">An optional writer explicitly supplied for this instance.</param>
    /// <returns>The destination, or <see langword="null"/> when the message is disabled.</returns>
    public static Destination? For(string source, TextWriter? writer = null) {
        if (writer is not null) { return new Destination(source: source, sink: null, writer: writer); }

        var sink = (ScopedSink.Value ?? Sink);

        return ((sink is not null) && Enabled(sink: sink, source: source))
            ? new Destination(source: source, sink: sink, writer: null)
            : null;
    }
    // A report never fails the code that makes it: many are written from inside a wait that must not unwind while the
    // work it waits on still runs (a fork's join, a lane's collect, a GPU fence wait), so the sink's own failure is
    // dropped here, at the one door every report passes, rather than at each caller.
    private static bool Enabled(IEngineDiagnosticSink sink, string source) {
        try {
            return sink.IsEnabled(source: source);
        } catch (Exception) {
            return false;
        }
    }

    /// <summary>Adapts the sink to a consumer that writes complete lines through <see cref="TextWriter.WriteLine(string)"/>.</summary>
    /// <param name="source">The reporting library.</param>
    /// <returns>A writer that resolves the sink at each write.</returns>
    public static TextWriter LineWriter(string source) => new DiagnosticWriter(source: source);

    /// <summary>The sink selected for one diagnostic write.</summary>
    public readonly struct Destination {
        private readonly string m_source;
        private readonly IEngineDiagnosticSink? m_sink;
        private readonly TextWriter? m_writer;

        internal Destination(string source, IEngineDiagnosticSink? sink, TextWriter? writer) {
            m_source = source;
            m_sink = sink;
            m_writer = writer;
        }

        /// <summary>Writes the diagnostic through the selected sink. Never throws: a sink or writer that fails drops the
        /// message, so a report made inside a wait never unwinds it while the work it waits on runs.</summary>
        /// <param name="value">The message, without a final line terminator.</param>
        public void WriteLine(string? value) {
            try {
                if (m_writer is { } writer) { writer.WriteLine(value: value); }
                else { m_sink?.WriteLine(source: m_source, value: value); }
            } catch (Exception) {
                // The reporting channel itself failed; there is nowhere left to report that.
            }
        }

        /// <summary>Writes a failure as one message: <paramref name="line"/>, then <c>failure=</c> with the failure's type
        /// and message, then, below them, the failure's whole text, its stack and inner exceptions included, when that
        /// type and message are not the ones last written whole. A failure that repeats writes its line each time and its
        /// stack once.</summary>
        /// <param name="line">The line naming what failed, without a final line terminator.</param>
        /// <param name="failure">The failure.</param>
        /// <param name="written">The type and message last written whole, which become the failure's.</param>
        /// <exception cref="ArgumentNullException"><paramref name="failure"/> is <see langword="null"/>.</exception>
        public void WriteFailure(string line, Exception failure, ref string? written) {
            ArgumentNullException.ThrowIfNull(argument: failure);

            var reason = $"{failure.GetType().Name}: {failure.Message}";
            var whole = !string.Equals(a: reason, b: written, comparisonType: StringComparison.Ordinal);

            written = reason;
            WriteLine(value: (whole ? $"{line} failure={reason}{Environment.NewLine}{failure}" : $"{line} failure={reason}"));
        }
    }
}
