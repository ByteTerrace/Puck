using Puck.Transpiler.Ast;

namespace Puck.Transpiler.Diagnostics;

/// <summary>The <c>allow</c> lines of one compiled source and the sources it imported, each covering the span of the
/// statement written after it (<see cref="StatementNode.Allows"/>). A warning or note whose code an <c>allow</c>
/// names, and whose span starts inside the statement that <c>allow</c> covers in the same file, is acknowledged: the
/// author keeps what it reports on purpose, so it is not reported. An error is never acknowledged.</summary>
public sealed class SourceAcknowledgements {
    private readonly List<Range> m_ranges = [];
    private readonly string? m_rootPath;

    private readonly record struct Range(string? Path, string Code, int Start, int End);

    private SourceAcknowledgements(string? rootPath) {
        m_rootPath = rootPath;
    }

    /// <summary>Gets the acknowledgements of a source that did not parse: none.</summary>
    public static SourceAcknowledgements None { get; } = new(rootPath: null);

    private static string? Normalize(string? path) => ((path is null) ? null : Puck.Abstractions.PuckPaths.Normalize(path: path));

    /// <summary>Reads every <c>allow</c> line in <paramref name="document"/>, at any depth.</summary>
    /// <param name="document">The parsed source, with the declarations its imports brought in.</param>
    /// <param name="sourcePath">The file <paramref name="document"/> was parsed from, or <see langword="null"/> for a
    /// buffer; a declaration an import brought in is read against its own <c>DefinitionPath</c>.</param>
    /// <returns>The acknowledgements.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is <see langword="null"/>.</exception>
    public static SourceAcknowledgements Of(DocumentNode document, string? sourcePath) {
        ArgumentNullException.ThrowIfNull(argument: document);

        var acknowledgements = new SourceAcknowledgements(rootPath: sourcePath);
        var root = Normalize(path: sourcePath);

        // An import brings a library's lets and templates alone (ModuleResolver.CollectModules), each carrying the file
        // that defines it; every other statement is the source's own. A document an import composes at load keeps its
        // allow lines in its own compile, which WorldFindingLocator reads.
        foreach (var statement in document.Statements) {
            var path = (statement switch {
                LetNode { DefinitionPath: { } defined } => Normalize(path: defined),
                TemplateNode { DefinitionPath: { } defined } => Normalize(path: defined),
                _ => root,
            });

            acknowledgements.Walk(node: statement, path: path);
        }

        return acknowledgements;
    }
    /// <summary>Writes these acknowledgements for <see cref="Read"/> to read back: a held compile carries them in place
    /// of the tree they were read from.</summary>
    /// <param name="writer">The writer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> is <see langword="null"/>.</exception>
    public void Write(BinaryWriter writer) {
        ArgumentNullException.ThrowIfNull(argument: writer);

        writer.Write(value: (m_rootPath is not null));
        if (m_rootPath is not null) { writer.Write(value: m_rootPath); }
        writer.Write(value: m_ranges.Count);
        foreach (var range in m_ranges) {
            writer.Write(value: (range.Path is not null));
            if (range.Path is not null) { writer.Write(value: range.Path); }
            writer.Write(value: range.Code);
            writer.Write(value: range.Start);
            writer.Write(value: range.End);
        }
    }
    /// <summary>Reads acknowledgements <see cref="Write"/> wrote.</summary>
    /// <param name="reader">The reader.</param>
    /// <returns>The acknowledgements, acknowledging what the written ones did.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="reader"/> is <see langword="null"/>.</exception>
    public static SourceAcknowledgements Read(BinaryReader reader) {
        ArgumentNullException.ThrowIfNull(argument: reader);

        var acknowledgements = new SourceAcknowledgements(rootPath: (reader.ReadBoolean() ? reader.ReadString() : null));
        var count = reader.ReadInt32();

        for (var index = 0; (index < count); index++) {
            var path = (reader.ReadBoolean() ? reader.ReadString() : null);

            acknowledgements.m_ranges.Add(item: new Range(Code: reader.ReadString(), Path: path, Start: reader.ReadInt32(), End: reader.ReadInt32()));
        }
        return acknowledgements;
    }
    /// <summary>Removes from <paramref name="diagnostics"/> every diagnostic an <c>allow</c> line of this source, or of
    /// a library it imported, acknowledges: the one step every reporter of a source's findings (its compile, its
    /// lint, its semantic validation) runs before printing them.</summary>
    /// <param name="diagnostics">The diagnostics to filter in place.</param>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostics"/> is <see langword="null"/>.</exception>
    public void Acknowledge(DiagnosticBag diagnostics) {
        ArgumentNullException.ThrowIfNull(argument: diagnostics);

        if (m_ranges.Count > 0) {
            diagnostics.RemoveAll(match: Acknowledges);
        }
    }
    private void Walk(SyntaxNode node, string? path) {
        if (node is StatementNode { Allows.Count: > 0 } statement) {
            foreach (var allow in statement.Allows) {
                m_ranges.Add(item: new Range(Code: allow.Code, End: (statement.Offset + statement.Length), Path: path, Start: statement.Offset));
            }
        }
        foreach (var child in node.Children()) {
            Walk(node: child, path: path);
        }
    }
    /// <summary>Returns whether an <c>allow</c> line acknowledges <paramref name="diagnostic"/>.</summary>
    /// <param name="diagnostic">The diagnostic, its span read in its <see cref="Diagnostic.SourcePath"/> or, when
    /// that is <see langword="null"/>, in the compiled source's own file.</param>
    /// <returns><see langword="true"/> for a warning or note, with a span, that an <c>allow</c> of its code covers.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="diagnostic"/> is <see langword="null"/>.</exception>
    public bool Acknowledges(Diagnostic diagnostic) {
        ArgumentNullException.ThrowIfNull(argument: diagnostic);

        if ((m_ranges.Count == 0) || (diagnostic.Severity == DiagnosticSeverity.Error) || (diagnostic.Span.Line <= 0)) {
            return false;
        }

        var path = Normalize(path: (diagnostic.SourcePath ?? m_rootPath));
        var offset = diagnostic.Span.Offset;

        foreach (var range in m_ranges) {
            if (
                string.Equals(a: range.Code, b: diagnostic.Code, comparisonType: StringComparison.Ordinal) &&
                ((range.Path is null) ? (path is null) : ((path is not null) && Puck.Abstractions.PuckPaths.Comparer.Equals(x: range.Path, y: path))) &&
                (offset >= range.Start) &&
                (offset < range.End)
            ) {
                return true;
            }
        }

        return false;
    }
}
