using System.Globalization;
using System.Text;
using static Puck.Assets.BinaryCacheEntry;

namespace Puck.Transpiler.Diagnostics;

/// <summary>A link in the chain of related source locations for a diagnostic (for example, the import statements
/// that pulled in a library, or the call sites that expanded an imported template).</summary>
/// <param name="SourcePath">The source file that owns <paramref name="Span"/>, or <see langword="null"/> for the compilation root.</param>
/// <param name="Span">The source span in that file.</param>
/// <param name="Message">Why this location relates to the diagnostic.</param>
/// <param name="Next">The enclosing related location, or <see langword="null"/> at the compilation root.</param>
public sealed record DiagnosticRelated(
    string? SourcePath,
    SourceSpan Span,
    string Message,
    DiagnosticRelated? Next = null
) {
    /// <summary>Writes a diagnostic's related locations from its immediate site back to the root.</summary>
    public static void WriteChain(BinaryWriter writer, DiagnosticRelated? related) {
        var links = (related?.Chain().ToArray() ?? []);
        writer.Write(value: links.Length);
        foreach (var link in links) {
            WriteOptionalText(writer: writer, text: link.SourcePath);
            link.Span.Write(writer: writer);
            writer.Write(value: link.Message);
        }
    }

    /// <summary>Reads related locations written by <see cref="WriteChain"/>.</summary>
    public static DiagnosticRelated? ReadChain(BinaryReader reader) {
        var links = new (string? SourcePath, SourceSpan Span, string Message)[ReadCount(reader: reader)];
        for (var index = 0; index < links.Length; index++) {
            links[index] = (ReadOptionalText(reader: reader), SourceSpan.Read(reader: reader), reader.ReadString());
        }
        DiagnosticRelated? related = null;
        for (var index = links.Length - 1; index >= 0; index--) {
            var link = links[index];
            related = new DiagnosticRelated(link.SourcePath, link.Span, link.Message, Next: related);
        }
        return related;
    }

    /// <summary>Walks this link and every enclosing link in order, innermost first.</summary>
    /// <returns>Each link from the immediate site back to the root.</returns>
    public IEnumerable<DiagnosticRelated> Chain() {
        for (var current = this; (current is not null); current = current.Next) {
            yield return current;
        }
    }
    /// <summary>Formats this link as a single line (<c>imported from file(line,col): message</c> for an import edge,
    /// or <c>from file(line,col): message</c> for a call or expansion site), substituting
    /// <paramref name="rootFilePath"/> when <see cref="SourcePath"/> is <see langword="null"/>.</summary>
    /// <param name="rootFilePath">The compilation root's path, if known.</param>
    /// <returns>The formatted single-line link without leading indentation.</returns>
    public string FormatLine(string? rootFilePath = null) {
        var path = (SourcePath ?? rootFilePath);
        var loc = ((Span.Line > 0)
            ? $"({Span.Line.ToString(provider: CultureInfo.InvariantCulture)},{Span.Column.ToString(provider: CultureInfo.InvariantCulture)})"
            : ""
        );
        var location = (string.IsNullOrEmpty(value: path)
            ? loc
            : $"{path}{loc}"
        );
        var label = (Message.StartsWith(value: "Imported ", comparisonType: StringComparison.Ordinal)
            ? "imported from"
            : "from");

        if (string.IsNullOrEmpty(value: location)) {
            return (string.IsNullOrEmpty(value: Message) ? label : $"{label}: {Message}");
        }

        return (string.IsNullOrEmpty(value: Message)
            ? $"{label} {location}"
            : $"{label} {location}: {Message}"
        );
    }
}
/// <summary>Represents a compiler diagnostic message with location and severity.</summary>
/// <param name="Code">The unique diagnostic identifier (e.g. PUCK001).</param>
/// <param name="Message">The human-readable diagnostic message.</param>
/// <param name="Severity">The severity level (Error, Warning, Information).</param>
/// <param name="Span">The source span where the diagnostic applies.</param>
public sealed record Diagnostic(string Code, string Message, DiagnosticSeverity Severity, SourceSpan Span) {
    /// <summary>Gets the source that owns <see cref="Span"/> when it differs from the compilation root.</summary>
    public string? SourcePath { get; init; }
    /// <summary>Gets an optional related location (such as the use site in the importing file) that led to this diagnostic.</summary>
    public DiagnosticRelated? Related { get; init; }

    /// <inheritdoc/>
    public bool Equals(Diagnostic? other) => (
        (other is not null) &&
        string.Equals(a: Code, b: other.Code, comparisonType: StringComparison.Ordinal) &&
        string.Equals(a: Message, b: other.Message, comparisonType: StringComparison.Ordinal) &&
        (Severity == other.Severity) &&
        (Span == other.Span) &&
        string.Equals(a: SourcePath, b: other.SourcePath, comparisonType: StringComparison.Ordinal)
    );
    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(
        value1: StringComparer.Ordinal.GetHashCode(obj: Code),
        value2: StringComparer.Ordinal.GetHashCode(obj: Message),
        value3: Severity,
        value4: Span,
        value5: ((SourcePath is null) ? 0 : StringComparer.Ordinal.GetHashCode(obj: SourcePath))
    );

    /// <summary>Creates an error diagnostic.</summary>
    public static Diagnostic Error(string code, string message, SourceSpan span) =>
        new(
            Code: code,
            Message: message,
            Severity: DiagnosticSeverity.Error,
            Span: span
        );
    /// <summary>Formats the diagnostic in standard compiler format: "file(line,col): severity code: message",
    /// followed by one indented line per link in <see cref="Related"/> when present.</summary>
    public string Format(string? filePath = null) {
        var rootFilePath = filePath;
        filePath = (SourcePath ?? filePath);
        var prefix = (string.IsNullOrEmpty(value: filePath)
            ? ""
            : $"{filePath}"
        );
        var loc = ((Span.Line > 0)
            ? $"({Span.Line},{Span.Column})"
            : ""
        );
        var sev = Severity.ToString().ToLowerInvariant();
        var head = (string.IsNullOrEmpty(value: prefix)
            ? string.Format(
                CultureInfo.InvariantCulture,
                "{0}: {1} {2}: {3}",
                loc,
                sev,
                Code,
                Message
            ).TrimStart(
                ':',
                ' '
            )
            : string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1}: {2} {3}: {4}",
                prefix,
                loc,
                sev,
                Code,
                Message
            )
        );

        if (Related is null) {
            return head;
        }

        var builder = new StringBuilder(value: head);

        foreach (var link in Related.Chain()) {
            builder.Append(value: '\n').Append(value: "  ").Append(value: link.FormatLine(rootFilePath: rootFilePath));
        }

        return builder.ToString();
    }
    /// <summary>Lists the errors among <paramref name="diagnostics"/>, one indented line each with its file, line and
    /// column, so a message about a source that failed can carry what to fix instead of telling the author to go
    /// and look.</summary>
    /// <param name="diagnostics">The diagnostics of the source.</param>
    /// <param name="filePath">The source's path, as the author would open it.</param>
    /// <param name="limit">The most errors listed; the rest are counted.</param>
    /// <returns>The lines, joined by newlines; empty when there is no error.</returns>
    public static string Summarize(IEnumerable<Diagnostic> diagnostics, string? filePath = null, int limit = 3) {
        ArgumentNullException.ThrowIfNull(diagnostics);

        var errors = diagnostics.Where(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)).ToArray();
        var text = string.Join(separator: "\n", values: errors.Take(count: limit).Select(selector: diagnostic => $"  {diagnostic.Format(filePath: filePath)}"));

        return ((errors.Length > limit)
            ? $"{text}\n  and {(errors.Length - limit).ToString(provider: CultureInfo.InvariantCulture)} more in the same source."
            : text
        );
    }
    /// <summary>Creates an informational diagnostic.</summary>
    public static Diagnostic Info(string code, string message, SourceSpan span) =>
        new(
            Code: code,
            Message: message,
            Severity: DiagnosticSeverity.Information,
            Span: span
        );
    /// <inheritdoc/>
    public override string ToString() => Format();
    /// <summary>Creates a warning diagnostic.</summary>
    public static Diagnostic Warning(string code, string message, SourceSpan span) =>
        new(
            Code: code,
            Message: message,
            Severity: DiagnosticSeverity.Warning,
            Span: span
        );
}
