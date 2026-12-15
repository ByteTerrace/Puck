using Puck.Transpiler.Lowering;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.Transpiler.Diagnostics;

/// <summary>The source provenance retained for one lowered JSON location.</summary>
/// <param name="Span">The defining syntax span.</param>
/// <param name="SourcePath">The source document that defines the syntax, or <see langword="null"/> for in-memory input.</param>
/// <param name="ModuleInstancePath">The slash-separated module instance path, or <see langword="null"/> outside an instance.</param>
public sealed record SourceOrigin(SourceSpan Span, string? SourcePath, string? ModuleInstancePath) {
    /// <summary>Whether this entry defines a diagnostic node, rather than only a replaceable value inside one.</summary>
    public bool DefinesNode { get; init; } = true;
    /// <summary>The authored value expression inside the defining node, when generic value lowering recorded one.</summary>
    public SourceSpan? ValueSpan { get; init; }
    /// <summary>The vocabulary's spelling for a replacement value at this position.</summary>
    public DocumentValueForm ValueForm { get; init; }
    /// <summary>The places that brought the syntax here, innermost first, such as the calls that inlined a function
    /// body into a rule operand; a finding placed at this origin reports them as its related locations.</summary>
    public DiagnosticRelated? Related { get; init; }

    /// <summary>Writes the location and spelling information to a binary cache entry.</summary>
    public void Write(BinaryWriter writer) {
        Span.Write(writer: writer);
        WriteOptionalText(writer: writer, text: SourcePath);
        WriteOptionalText(writer: writer, text: ModuleInstancePath);
        writer.Write(value: DefinesNode);
        writer.Write(value: ValueSpan.HasValue);
        if (ValueSpan is { } value) { value.Write(writer: writer); }
        writer.Write(value: (byte)ValueForm);
        DiagnosticRelated.WriteChain(writer: writer, related: Related);
    }
    /// <summary>Reads an origin written by <see cref="Write"/>.</summary>
    public static SourceOrigin Read(BinaryReader reader) =>
        new(SourceSpan.Read(reader: reader), ReadOptionalText(reader: reader), ReadOptionalText(reader: reader)) {
            DefinesNode = reader.ReadBoolean(),
            ValueSpan = (reader.ReadBoolean() ? SourceSpan.Read(reader: reader) : null),
            ValueForm = (DocumentValueForm)reader.ReadByte(),
            Related = DiagnosticRelated.ReadChain(reader: reader),
        };
}
/// <summary>Maintains bidirectional mapping between canonical JSON pointers and source AST origins.</summary>
public sealed class SourceMap {
    private Dictionary<string, SourceOrigin> m_pathToOrigin = new(comparer: StringComparer.Ordinal);
    private IsolatedEntries? m_isolated;
    private string? m_sourcePath;
    private string? m_moduleInstancePath;

    private static string NormalizePointer(string pointer) {
        if (string.IsNullOrEmpty(value: pointer)) {
            return "";
        }
        if (!pointer.StartsWith(value: '/')) {
            pointer = ("/" + pointer);
        }
        return pointer.TrimEnd(trimChar: '/');
    }

    /// <summary>Captures the current pointer map so a speculative lowering can be rolled back.</summary>
    public IReadOnlyDictionary<string, SourceOrigin> Snapshot() => new Dictionary<string, SourceOrigin>(m_pathToOrigin, StringComparer.Ordinal);
    /// <summary>Enumerates the exact authored values of a completed lowering with the specified vocabulary form.</summary>
    /// <param name="form">The spelling to select.</param>
    /// <returns>Each value pointer and the source location of its expression.</returns>
    public IEnumerable<KeyValuePair<string, SourceOrigin>> Values(DocumentValueForm form) {
        foreach (var entry in m_pathToOrigin) {
            if (entry.Value.ValueForm == form && entry.Value.ValueSpan is not null) { yield return entry; }
        }
    }
    /// <summary>Restores a previously captured pointer map.</summary>
    public void Restore(IReadOnlyDictionary<string, SourceOrigin> snapshot) {
        ArgumentNullException.ThrowIfNull(snapshot);
        DocumentKeptEvaluations.NoteSourceMap(entries: m_isolated);
        if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteUnheld(); }
        m_pathToOrigin.Clear();
        foreach (var entry in snapshot) { m_pathToOrigin[entry.Key] = entry.Value; }
    }
    /// <summary>Temporarily records registrations in a fresh pointer map, restoring the enclosing map in constant
    /// time when the returned scope is disposed, which leaves the fresh map's entries to the caller.</summary>
    /// <returns>The scope, whose <see cref="IsolatedEntries.Entries"/> are the registrations made inside it.</returns>
    public IsolatedEntries PushIsolatedEntries() {
        var previous = m_pathToOrigin;
        var own = new Dictionary<string, SourceOrigin>(comparer: StringComparer.Ordinal);

        m_pathToOrigin = own;
        return m_isolated = new IsolatedEntries(entries: own, owner: this, previous: previous, outer: m_isolated);
    }
    /// <summary>A fresh pointer map pushed by <see cref="PushIsolatedEntries"/>.</summary>
    public sealed class IsolatedEntries : IDisposable {
        private SourceMap? m_owner;
        private readonly Dictionary<string, SourceOrigin> m_previous;
        private readonly IsolatedEntries? m_outer;

        internal IsolatedEntries(SourceMap owner, Dictionary<string, SourceOrigin> entries, Dictionary<string, SourceOrigin> previous, IsolatedEntries? outer) =>
            (m_owner, Entries, m_previous, m_outer) = (owner, entries, previous, outer);

        internal bool Inside(IReadOnlyDictionary<string, SourceOrigin> entries) {
            for (var current = this; current is not null; current = current.m_outer) {
                if (ReferenceEquals(objA: current.Entries, objB: entries)) { return true; }
            }
            return false;
        }

        /// <summary>Gets the registrations made while the scope stood, by normalized pointer, in the order they were
        /// first made.</summary>
        public IReadOnlyDictionary<string, SourceOrigin> Entries { get; }

        /// <summary>Restores the enclosing pointer map.</summary>
        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_owner, value: null) is { } current) {
                current.m_pathToOrigin = m_previous;
                current.m_isolated = m_outer;
            }
        }
    }
    /// <summary>Temporarily supplies source provenance for registrations made inside a lowering scope.</summary>
    /// <param name="sourcePath">A defining source path, or <see langword="null"/> to inherit the current path.</param>
    /// <param name="moduleInstance">A module instance segment to append, or <see langword="null"/> to inherit the current instance path.</param>
    /// <returns>A token that restores the enclosing origin when disposed.</returns>
    public IDisposable PushOrigin(string? sourcePath = null, string? moduleInstance = null) {
        var previousSourcePath = m_sourcePath;
        var previousModuleInstancePath = m_moduleInstancePath;

        if (sourcePath is not null) { m_sourcePath = sourcePath; }
        if (moduleInstance is not null) {
            m_moduleInstancePath = (string.IsNullOrEmpty(value: m_moduleInstancePath)
                ? moduleInstance
                : $"{m_moduleInstancePath}/{moduleInstance}");
        }
        return new OriginScope(moduleInstancePath: previousModuleInstancePath, owner: this, sourcePath: previousSourcePath);
    }
    /// <summary>Registers a JSON pointer path to a source text span under the current origin scope.</summary>
    public void Register(string jsonPointer, SourceSpan span) => Register(
        jsonPointer: jsonPointer,
        origin: CaptureOrigin(span: span)
    );
    /// <summary>Captures a span together with the source and module instance active in this map.</summary>
    /// <param name="span">The source text span to associate with the active origin.</param>
    /// <returns>The complete origin for deferred registration.</returns>
    public SourceOrigin CaptureOrigin(SourceSpan span) => new(ModuleInstancePath: m_moduleInstancePath, SourcePath: m_sourcePath, Span: span);
    /// <summary>Records a value expression without discarding its enclosing authored property's span.</summary>
    /// <param name="jsonPointer">The value's exact JSON pointer.</param>
    /// <param name="span">The value expression's span.</param>
    /// <param name="form">The vocabulary's spelling of the value.</param>
    public void RegisterValue(string jsonPointer, SourceSpan span, DocumentValueForm form) {
        var pointer = NormalizePointer(pointer: jsonPointer);
        // One origin a value: the node already registered there with this value inside it, or this value alone.
        var origin = (m_pathToOrigin.TryGetValue(key: pointer, value: out var existing)
            ? (existing with { ValueSpan = span, ValueForm = form })
            : new SourceOrigin(ModuleInstancePath: m_moduleInstancePath, SourcePath: m_sourcePath, Span: span) { DefinesNode = false, ValueForm = form, ValueSpan = span });

        Register(jsonPointer: pointer, origin: origin);
    }
    /// <summary>Registers a JSON pointer path to an already captured source origin.</summary>
    public void Register(string jsonPointer, SourceOrigin origin) {
        ArgumentNullException.ThrowIfNull(origin);
        if (string.IsNullOrEmpty(value: jsonPointer) || (origin.Span.Line <= 0)) { return; }
        DocumentKeptEvaluations.NoteSourceMap(entries: m_isolated);
        var pointer = NormalizePointer(pointer: jsonPointer);
        if (DocumentKeptEvaluations.Proving) { TrackWrite(pointer: pointer); }

        if (origin.DefinesNode && (origin.ValueSpan is null) && m_pathToOrigin.TryGetValue(key: pointer, value: out var previous)) {
            origin = origin with { ValueSpan = previous.ValueSpan, ValueForm = previous.ValueForm };
        }
        m_pathToOrigin[pointer] = origin;
    }
    private void TrackWrite(string pointer) => DocumentKeptEvaluations.NoteProofAssignment(table: m_pathToOrigin, key: pointer);
    /// <summary>Attempts to resolve a JSON pointer path to its originating source text span.</summary>
    public bool TryGetSpan(string jsonPointer, out SourceSpan span) {
        if (TryGetOrigin(jsonPointer: jsonPointer, origin: out var origin)) {
            span = origin.Span;
            return true;
        }
        span = SourceSpan.None;
        return false;
    }
    /// <summary>Attempts to resolve a JSON pointer path to its originating span, source, and module instance.</summary>
    /// <param name="jsonPointer">The document location.</param>
    /// <param name="origin">The nearest registered source origin.</param>
    /// <param name="includeValues">Whether authored values can locate a finding without defining an editable node.</param>
    /// <returns>True when an origin is registered at or above the pointer.</returns>
    public bool TryGetOrigin(string jsonPointer, out SourceOrigin origin, bool includeValues = false) {
        DocumentKeptEvaluations.NoteSourceMap(entries: m_isolated);
        var pointer = NormalizePointer(pointer: jsonPointer);

        while (true) {
            if (m_pathToOrigin.TryGetValue(key: pointer, value: out origin!) && (includeValues || origin.DefinesNode)) { return true; }
            var lastSlash = pointer.LastIndexOf(value: '/');

            if (lastSlash <= 0) { break; }
            pointer = pointer[..lastSlash];
        }
        origin = new SourceOrigin(ModuleInstancePath: null, SourcePath: null, Span: SourceSpan.None);
        return false;
    }

    /// <summary>Returns the origin of the nearest authored node at or above a JSON pointer.</summary>
    /// <param name="jsonPointer">The pointer; a node the map does not know takes its nearest registered ancestor.</param>
    /// <param name="includeValues">Whether a value expression alone can supply the origin.</param>
    /// <returns>The origin, or <see langword="null"/> when no node at or above the pointer is registered.</returns>
    public SourceOrigin? OriginOf(string jsonPointer, bool includeValues = false) =>
        TryGetOrigin(jsonPointer: jsonPointer, origin: out var origin, includeValues: includeValues) ? origin : null;
    /// <summary>Places a finding about the node a JSON pointer names on the line that authored it, and attributes it to
    /// the source that authored it, an import's row against the import.</summary>
    /// <param name="diagnostic">The finding.</param>
    /// <param name="jsonPointer">The pointer of the node the finding is about; a node the map does not know is placed at
    /// its nearest authored ancestor.</param>
    /// <returns>The finding with its span, source and the origin's related locations, or <paramref name="diagnostic"/>
    /// unchanged when no node at or above the pointer is authored.</returns>
    public Diagnostic Place(Diagnostic diagnostic, string jsonPointer) {
        ArgumentNullException.ThrowIfNull(diagnostic);

        return ((OriginOf(jsonPointer: jsonPointer) is { } origin) ? (diagnostic with { Related = (origin.Related ?? diagnostic.Related), SourcePath = origin.SourcePath, Span = origin.Span }) : diagnostic);
    }

    private sealed class OriginScope(SourceMap owner, string? sourcePath, string? moduleInstancePath) : IDisposable {
        private SourceMap? m_owner = owner;

        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_owner, value: null) is not { } current) { return; }
            current.m_sourcePath = sourcePath;
            current.m_moduleInstancePath = moduleInstancePath;
        }
    }
}
