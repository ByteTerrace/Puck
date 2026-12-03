using System.Collections.Concurrent;
using Puck.Abstractions;

namespace Puck.Testing;

internal sealed class RecordingEngineDiagnostics(string? onlySource = null) : IEngineDiagnosticSink {
    public ConcurrentQueue<(string Source, string Line)> Entries { get; } = new();

    public bool IsEnabled(string source) => ((onlySource is null) || (source == onlySource));

    public void WriteLine(string source, string? value) => Entries.Enqueue(item: (source, value ?? string.Empty));
}
