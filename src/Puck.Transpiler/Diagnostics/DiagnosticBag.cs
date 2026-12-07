using System.Collections;
using System.Globalization;
using System.Text;
using Puck.Transpiler.Lowering;

namespace Puck.Transpiler.Diagnostics;

/// <summary>Accumulates diagnostics across compilation stages and formats high-fidelity compiler output.</summary>
/// <remarks>The bag holds each diagnostic once: one fault reported again, because lowering evaluated the source that
/// authored it again (a <c>let</c> read under several fields, a template expanded twice), is the one report already
/// held, under its code, message, severity, span and source alike. A source whose value is a refused read's placeholder
/// (<see cref="MarkRefused"/>) is the cause of every later error or warning whose span encloses it in the same source:
/// whatever judges that placeholder judges a value the author never wrote, after the refusal was reported, so the bag
/// drops the report rather than each vocabulary remembering to skip the placeholder.</remarks>
public sealed class DiagnosticBag : IReadOnlyList<Diagnostic> {
    private readonly List<Diagnostic> m_diagnostics = [];
    private readonly HashSet<Diagnostic> m_held = [];
    // The sources whose value is a refused read's placeholder, with the diagnostic count when each was marked.
    private readonly List<(string? SourcePath, SourceSpan Span, int At)> m_refused = [];
    private List<(string? SourcePath, string? Alias, IReadOnlyList<string> Names)>? m_failedImports;

    private string? m_activeSourcePath;
    private DiagnosticRelated? m_activeRelated;

    /// <summary>Temporarily attributes diagnostics reported without an explicit <see cref="Diagnostic.SourcePath"/>
    /// to <paramref name="sourcePath"/> (or back to the compilation root when <paramref name="sourcePath"/> is
    /// <see langword="null"/>), linking <paramref name="related"/> onto the enclosing chain when present.</summary>
    /// <param name="sourcePath">The source file owning spans reported inside this scope, or <see langword="null"/> for the root.</param>
    /// <param name="related">Optional use-site location in the caller that entered this source.</param>
    /// <returns>A scope that restores the enclosing attribution when disposed.</returns>
    public IDisposable PushSource(string? sourcePath, DiagnosticRelated? related = null) => EnterSource(sourcePath: sourcePath, related: related);

    internal SourceScope EnterSource(string? sourcePath, DiagnosticRelated? related = null) {
        var previousSourcePath = m_activeSourcePath;
        var previousRelated = m_activeRelated;

        m_activeSourcePath = sourcePath;
        m_activeRelated = LinkRelated(head: related, tail: previousRelated);

        return new SourceScope(bag: this, previousRelated: previousRelated, previousSourcePath: previousSourcePath);
    }

    private static DiagnosticRelated? LinkRelated(DiagnosticRelated? head, DiagnosticRelated? tail) {
        if (head is null) {
            return null;
        }
        if (tail is null) {
            return head;
        }
        for (var cursor = head; (cursor is not null); cursor = cursor.Next) {
            if (ReferenceEquals(objA: cursor, objB: tail)) {
                return head;
            }
        }

        return ((head.Next is null)
            ? (head with { Next = tail })
            : (head with { Next = LinkRelated(head: head.Next, tail: tail) }));
    }

    internal struct SourceScope(DiagnosticBag bag, string? previousSourcePath, DiagnosticRelated? previousRelated) : IDisposable {
        private DiagnosticBag? m_bag = bag;

        public void Dispose() {
            if (Interlocked.Exchange(location1: ref m_bag, value: null) is not { } current) { return; }
            current.m_activeSourcePath = previousSourcePath;
            current.m_activeRelated = previousRelated;
        }
    }

    internal DocumentEvaluationException Attribute(DocumentEvaluationException error) =>
        error.WithSource(related: m_activeRelated, sourcePath: m_activeSourcePath);

    internal void NoteFailedImport(string? sourcePath, string? alias, IReadOnlyList<string> names) {
        (m_failedImports ??= []).Add(item: (sourcePath, alias, names));
    }
    internal bool MayComeFromFailedImport(string name) {
        if (m_failedImports is null) { return false; }
        foreach (var (source, alias, names) in m_failedImports) {
            if (!Puck.Abstractions.PuckPaths.Comparer.Equals(x: source, y: m_activeSourcePath)) { continue; }
            var candidate = name;
            if (alias is not null) {
                if (name.Length <= alias.Length || name[alias.Length] != Ast.QualifiedName.Separator ||
                    !name.StartsWith(value: alias, comparisonType: StringComparison.Ordinal)) { continue; }
                candidate = name[(alias.Length + 1)..];
            }
            if (names.Count == 0 || names.Contains(value: candidate, comparer: StringComparer.Ordinal)) { return true; }
        }
        return false;
    }

    /// <summary>Gets the count of diagnostics in the bag.</summary>
    public int Count => m_diagnostics.Count;
    /// <summary>Gets how many reports the bag has taken, each one counted whether or not it held an equal report
    /// already: what tells an evaluation that reported a fault from one that reported none.</summary>
    public long Reported { get; private set; }
    /// <summary>Counts error reports, including repeated reports of the same fault.</summary>
    public long ReportedErrors { get; private set; }
    /// <summary>Gets whether any error-level diagnostics have been reported.</summary>
    public bool HasErrors => m_diagnostics.Exists(match: d => (d.Severity == DiagnosticSeverity.Error));
    /// <summary>Gets whether any warning-level diagnostics have been reported.</summary>
    public bool HasWarnings => m_diagnostics.Exists(match: d => (d.Severity == DiagnosticSeverity.Warning));

    /// <summary>Gets the diagnostic at the specified index.</summary>
    public Diagnostic this[int index] => m_diagnostics[index];

    /// <inheritdoc/>
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    /// <summary>Adds a range of diagnostics to the bag.</summary>
    public void AddRange(IEnumerable<Diagnostic> diagnostics) {
        ArgumentNullException.ThrowIfNull(diagnostics);
        foreach (var diagnostic in diagnostics) {
            Report(diagnostic: diagnostic);
        }
    }
    /// <summary>Attributes diagnostics added at or after <paramref name="startIndex"/> to an imported source. One an
    /// inner expansion already attributed (a library's declaration read inside another library's) keeps its source,
    /// and one the attribution makes a report the bag already holds is dropped.</summary>
    /// <param name="startIndex">The first diagnostic the source authored.</param>
    /// <param name="sourcePath">The source, or <see langword="null"/> for the compiled source itself.</param>
    public void AttributeFrom(int startIndex, string? sourcePath) {
        if (sourcePath is null) { return; }
        for (var mark = 0; (mark < m_refused.Count); mark++) {
            if ((m_refused[mark].At >= startIndex) && (m_refused[mark].SourcePath is null)) { m_refused[mark] = m_refused[mark] with { SourcePath = sourcePath }; }
        }
        for (var index = startIndex; (index < m_diagnostics.Count); index++) {
            var diagnostic = m_diagnostics[index];

            if (diagnostic.SourcePath is not null) { continue; }
            var attributed = (diagnostic with { SourcePath = sourcePath });

            m_held.Remove(item: diagnostic);
            if (m_held.Add(item: attributed)) {
                m_diagnostics[index] = attributed;
            } else {
                m_diagnostics.RemoveAt(index: index--);
            }
        }
    }
    /// <summary>Renders all diagnostics into a formatted multi-line string with source context excerpts.</summary>
    /// <param name="sourceText">Optional full source text for extracting context lines and squiggles.</param>
    /// <param name="filePath">Optional file path to display in diagnostic headings.</param>
    /// <returns>Formatted compiler report.</returns>
    public string FormatReport(string? sourceText = null, string? filePath = null) {
        if (m_diagnostics.Count == 0) {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var lines = ((sourceText is not null)
            ? sourceText.Split(
                options: StringSplitOptions.None,
                separator: ["\r\n", "\r", "\n"]
            )
            : null
        );

        for (var i = 0; (i < m_diagnostics.Count); i++) {
            var diag = m_diagnostics[i];

            sb.AppendLine(value: diag.Format(filePath: filePath));
            sb.AppendLine(value: $"  Learn more: {PuckDiagnosticCodes.HelpPath(code: diag.Code)}");

            // A diagnostic attributed to another source has no line in this one to show.
            if (
                (lines is not null) &&
                (diag.SourcePath is null) &&
                (diag.Span.Line > 0) &&
                (diag.Span.Line <= lines.Length)
            ) {
                var lineIdx = (diag.Span.Line - 1);
                var sourceLine = lines[lineIdx];
                var lineNumStr = diag.Span.Line.ToString(provider: CultureInfo.InvariantCulture);
                var padding = new string(
                    c: ' ',
                    count: lineNumStr.Length
                );

                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"  {lineNumStr} | {sourceLine}"
                );

                var col = Math.Max(
                    val1: 1,
                    val2: diag.Span.Column
                );
                var colIndent = new string(
                    c: ' ',
                    count: (col - 1)
                );
                var length = Math.Max(
                    val1: 1,
                    val2: Math.Min(
                        val1: diag.Span.Length,
                        val2: Math.Max(
                            val1: 1,
                            val2: ((sourceLine.Length - col) + 1)
                        )
                    )
                );
                var squiggles = new string(
                    c: '^',
                    count: length
                );

                sb.AppendLine(
                    CultureInfo.InvariantCulture,
                    $"  {padding} | {colIndent}{squiggles}"
                );
            }
        }

        return sb.ToString();
    }
    /// <inheritdoc/>
    public IEnumerator<Diagnostic> GetEnumerator() => m_diagnostics.GetEnumerator();
    /// <summary>Drops every diagnostic added after the bag held <paramref name="count"/> of them, so a speculative
    /// evaluation that reports through scopes it did not create (a template's own lexical scope) leaves no trace.</summary>
    /// <param name="count">A <see cref="Count"/> read before the speculation began.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or exceeds <see cref="Count"/>.</exception>
    public void TruncateTo(int count) {
        ArgumentOutOfRangeException.ThrowIfNegative(value: count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(other: m_diagnostics.Count, value: count);
        for (var index = count; (index < m_diagnostics.Count); index++) {
            m_held.Remove(item: m_diagnostics[index]);
        }
        m_refused.RemoveAll(match: mark => (mark.At >= count));
        m_diagnostics.RemoveRange(
            count: (m_diagnostics.Count - count),
            index: count
        );
    }
    /// <summary>Removes every diagnostic <paramref name="match"/> selects.</summary>
    /// <param name="match">The predicate selecting the diagnostics to remove.</param>
    /// <returns>The number removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="match"/> is <see langword="null"/>.</exception>
    public int RemoveAll(Predicate<Diagnostic> match) {
        ArgumentNullException.ThrowIfNull(match);

        return m_diagnostics.RemoveAll(match: diagnostic => (match(obj: diagnostic) && m_held.Remove(item: diagnostic)));
    }
    /// <summary>Marks a source whose value is a refused read's placeholder: the refusal is already reported, and a later
    /// error or warning whose span encloses <paramref name="span"/> in the same source judges the placeholder, so the
    /// bag drops it.</summary>
    /// <param name="span">The source the placeholder stands for.</param>
    public void MarkRefused(SourceSpan span) {
        if (span.Line <= 0) { return; }
        if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteUnheld(); }
        m_refused.Add(item: (m_activeSourcePath, span, m_diagnostics.Count));
    }
    /// <summary>Reports an existing diagnostic instance, unless the bag already holds an equal one or it judges a
    /// refused read's placeholder (<see cref="MarkRefused"/>).</summary>
    /// <param name="diagnostic">The diagnostic.</param>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic"/> is <see langword="null"/>.</exception>
    public void Report(Diagnostic diagnostic) {
        ArgumentNullException.ThrowIfNull(diagnostic);
        if (DocumentKeptEvaluations.Proving) { DocumentKeptEvaluations.NoteUnheld(); }
        DocumentKeptEvaluations.Taint();
        Reported++;
        if ((diagnostic.SourcePath is null) && (m_activeSourcePath is not null)) {
            diagnostic = (diagnostic with {
                Related = ((diagnostic.Related is null) ? m_activeRelated : LinkRelated(head: diagnostic.Related, tail: m_activeRelated)),
                SourcePath = m_activeSourcePath,
            });
        } else if ((m_activeRelated is not null) && (diagnostic.SourcePath is not null)) {
            diagnostic = (diagnostic with {
                Related = ((diagnostic.Related is null) ? m_activeRelated : LinkRelated(head: diagnostic.Related, tail: m_activeRelated)),
            });
        }
        if (!JudgesRefused(diagnostic: diagnostic) && m_held.Add(item: diagnostic)) {
            m_diagnostics.Add(item: diagnostic);
        }
        if (diagnostic.Severity == DiagnosticSeverity.Error) { ReportedErrors++; }
    }
    // Whether a marked placeholder's source lies inside the diagnostic's span in the same source.
    private bool JudgesRefused(Diagnostic diagnostic) {
        if ((diagnostic.Severity is not (DiagnosticSeverity.Error or DiagnosticSeverity.Warning)) || (m_refused.Count == 0) || (diagnostic.Span.Line <= 0)) { return false; }
        var start = diagnostic.Span.Offset;
        var end = (start + diagnostic.Span.Length);

        foreach (var cause in m_refused) {
            if (string.Equals(a: cause.SourcePath, b: diagnostic.SourcePath, comparisonType: StringComparison.Ordinal) &&
                (cause.Span.Offset >= start) && ((cause.Span.Offset + cause.Span.Length) <= end)) {
                return true;
            }
        }
        return false;
    }
    /// <summary>Reports an error diagnostic.</summary>
    public void ReportError(string code, string message, SourceSpan span) =>
        Report(diagnostic: Diagnostic.Error(
            code: code,
            message: message,
            span: span
        ));
    /// <summary>Reports an informational diagnostic.</summary>
    public void ReportInfo(string code, string message, SourceSpan span) =>
        Report(diagnostic: Diagnostic.Info(
            code: code,
            message: message,
            span: span
        ));
    /// <summary>Reports an informational diagnostic.</summary>
    public void ReportInformation(string code, string message, SourceSpan span) =>
        Report(diagnostic: Diagnostic.Info(
            code: code,
            message: message,
            span: span
        ));
    /// <summary>Reports a warning diagnostic.</summary>
    public void ReportWarning(string code, string message, SourceSpan span) =>
        Report(diagnostic: Diagnostic.Warning(
            code: code,
            message: message,
            span: span
        ));
}
