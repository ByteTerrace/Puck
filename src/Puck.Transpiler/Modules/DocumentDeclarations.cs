using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Lowering;

namespace Puck.Transpiler.Modules;

/// <summary>One parameter of a template or function as its declaration writes it.</summary>
/// <param name="Name">The parameter's name.</param>
/// <param name="Default">The default's source text, or <see langword="null"/> for a parameter every call names.</param>
public sealed record DocumentParameter(string Name, string? Default);

/// <summary>A top-level compile-time declaration as an author reads it: what it is called, what it takes, what its
/// comment says it does and where it stands. The one description every reader of declarations shows (hover, signature
/// help, workspace symbols, the library reference and its search).</summary>
/// <param name="Name">The declared name.</param>
/// <param name="Kind">The declaration's kind: <c>template</c>, <c>function</c> or <c>let</c>.</param>
/// <param name="Parameters">The parameters in declared order; empty for a <c>let</c>.</param>
/// <param name="Summary">The comment lines directly above the declaration, joined by line breaks; empty for none.</param>
/// <param name="Path">The source the declaration stands in.</param>
/// <param name="Span">Where it stands.</param>
public sealed record DocumentDeclaration(string Name, string Kind, IReadOnlyList<DocumentParameter> Parameters, string Summary, string Path, SourceSpan Span) {
    /// <summary>Gets the declaration's call spelling: <c>name(a, b = 2)</c>, or the bare name of a <c>let</c>.</summary>
    public string Signature => ((Kind == DocumentDeclarations.Let)
        ? Name
        : $"{Name}({string.Join(separator: ", ", values: Parameters.Select(selector: static parameter => ((parameter.Default is null) ? parameter.Name : $"{parameter.Name} = {parameter.Default}")))})");
    /// <summary>Gets the summary's first sentence, for a one-line listing; empty when there is no summary.</summary>
    public string FirstSentence {
        get {
            var text = Summary.Replace(oldValue: "\n", newValue: " ", comparisonType: StringComparison.Ordinal);
            var end = text.IndexOf(value: ". ", comparisonType: StringComparison.Ordinal);

            return ((end < 0) ? text : text[..(end + 1)]);
        }
    }
}

/// <summary>Describes a source's top-level compile-time declarations (<see cref="DocumentDeclaration"/>).</summary>
public static class DocumentDeclarations {
    /// <summary>The kind of a template declaration.</summary>
    public const string Template = "template";
    /// <summary>The kind of a <c>function</c> declaration.</summary>
    public const string Function = "function";
    /// <summary>The kind of a value <c>let</c>.</summary>
    public const string Let = "let";

    /// <summary>Returns the top-level declarations of one parsed source, in source order.</summary>
    /// <param name="document">The parsed source.</param>
    /// <param name="source">Its text, which the spans index.</param>
    /// <param name="path">Its path.</param>
    /// <returns>The declarations.</returns>
    public static IReadOnlyList<DocumentDeclaration> Of(DocumentNode document, string source, string path) {
        ArgumentNullException.ThrowIfNull(argument: document);
        var declarations = new List<DocumentDeclaration>();

        foreach (var statement in document.Statements) {
            if (Describe(path: path, source: source, statement: statement) is { } declaration) { declarations.Add(item: declaration); }
        }
        return declarations;
    }
    /// <summary>Describes one declaration statement.</summary>
    /// <param name="statement">A template or <c>let</c> statement.</param>
    /// <param name="source">The text of the source the statement stands in.</param>
    /// <param name="path">That source's path.</param>
    /// <returns>The description, or <see langword="null"/> for any other statement.</returns>
    public static DocumentDeclaration? Describe(StatementNode statement, string source, string path) => statement switch {
        TemplateNode template => new DocumentDeclaration(Kind: Template, Name: template.Name, Parameters: Parameters(parameters: template.Parameters, source: source),
            Path: path, Span: template.Span, Summary: CommentAbove(offset: template.Offset, source: source)),
        LetNode { Value: FunctionExpressionNode function } let => new DocumentDeclaration(Kind: Function, Name: let.Name, Parameters: Parameters(parameters: function.Parameters, source: source),
            Path: path, Span: let.Span, Summary: CommentAbove(offset: let.Offset, source: source)),
        LetNode let => new DocumentDeclaration(Kind: Let, Name: let.Name, Parameters: [], Path: path, Span: let.Span, Summary: CommentAbove(offset: let.Offset, source: source)),
        _ => null,
    };
    /// <summary>Indexes every <c>.puck</c> source under a directory, in ordinal path order: the one index the library
    /// reference, its search and an editor's workspace symbols read.</summary>
    /// <param name="directory">The directory, searched recursively.</param>
    /// <param name="vocabularyFor">The vocabulary a source's text reads with.</param>
    /// <returns>Every top-level declaration, and the sources that did not parse cleanly: a source with a parse error is
    /// named there even when recovery kept some of its declarations, so a caller that needs every declaration can tell
    /// its answer is partial.</returns>
    public static (IReadOnlyList<DocumentDeclaration> Declarations, IReadOnlyList<string> Unparsed) Index(string directory, Func<string, IDocumentVocabulary> vocabularyFor) =>
        Index(files: Directory.EnumerateFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*.puck"), vocabularyFor: vocabularyFor);
    /// <summary>Indexes the given <c>.puck</c> sources, in ordinal path order, as <see cref="Index(string, Func{string, IDocumentVocabulary})"/>
    /// does for a directory: for a caller that chooses the sources itself.</summary>
    /// <param name="files">The sources' paths.</param>
    /// <param name="vocabularyFor">The vocabulary a source's text reads with.</param>
    /// <returns>Every top-level declaration, and the sources that did not parse cleanly.</returns>
    public static (IReadOnlyList<DocumentDeclaration> Declarations, IReadOnlyList<string> Unparsed) Index(IEnumerable<string> files, Func<string, IDocumentVocabulary> vocabularyFor) {
        ArgumentNullException.ThrowIfNull(argument: files);
        ArgumentNullException.ThrowIfNull(argument: vocabularyFor);
        var declarations = new List<DocumentDeclaration>();
        var unparsed = new List<string>();

        foreach (var path in files.Order(comparer: StringComparer.Ordinal)) {
            var source = File.ReadAllText(path: path);
            var slashed = path.Replace(oldChar: '\\', newChar: '/');

            var parsed = Parsing.PuckParser.ParseDocumentWithDiagnostics(source: source, vocabulary: vocabularyFor(arg: source));

            if (parsed.Diagnostics.HasErrors) {
                unparsed.Add(item: slashed);
            }
            if (parsed.Value is { } document) {
                declarations.AddRange(collection: Of(document: document, path: slashed, source: source));
            }
        }
        return (declarations, unparsed);
    }
    /// <summary>Returns the declarations every term finds, best first: a term matches a declaration's name, its
    /// comment or its source's path, ignoring case, and a name match ranks above a comment match.</summary>
    /// <param name="declarations">The declarations to search.</param>
    /// <param name="terms">The terms; every one must match.</param>
    /// <param name="limit">The most results returned.</param>
    /// <returns>The matches.</returns>
    public static IReadOnlyList<DocumentDeclaration> Search(IReadOnlyList<DocumentDeclaration> declarations, IReadOnlyList<string> terms, int limit) {
        ArgumentNullException.ThrowIfNull(argument: declarations);
        ArgumentNullException.ThrowIfNull(argument: terms);
        var scored = new List<(DocumentDeclaration Declaration, int Score)>();

        foreach (var declaration in declarations) {
            var score = 0;

            foreach (var term in terms) {
                var points = Score(declaration: declaration, term: term);

                if (points == 0) { score = 0; break; }
                score += points;
            }
            if (score > 0) { scored.Add(item: (declaration, score)); }
        }
        return [.. scored
            .OrderByDescending(keySelector: static match => match.Score)
            .ThenBy(keySelector: static match => (match.Declaration.Kind == Let))
            .ThenBy(keySelector: static match => match.Declaration.Name, comparer: StringComparer.Ordinal)
            .Take(count: limit)
            .Select(selector: static match => match.Declaration)];

        static int Score(DocumentDeclaration declaration, string term) =>
            (string.Equals(a: declaration.Name, b: term, comparisonType: StringComparison.OrdinalIgnoreCase) ? 100
            : declaration.Name.StartsWith(value: term, comparisonType: StringComparison.OrdinalIgnoreCase) ? 50
            : declaration.Name.Contains(value: term, comparisonType: StringComparison.OrdinalIgnoreCase) ? 30
            : declaration.Summary.Contains(value: term, comparisonType: StringComparison.OrdinalIgnoreCase) ? 10
            : declaration.Path.Contains(value: term, comparisonType: StringComparison.OrdinalIgnoreCase) ? 5
            : 0);
    }
    /// <summary>Returns the comment lines directly above <paramref name="offset"/>: each <c>//</c> line with its
    /// markers and surrounding space removed, nearest last, stopping at the first line that is not a comment.</summary>
    /// <param name="source">The source text.</param>
    /// <param name="offset">The offset of the declaration's first character.</param>
    /// <returns>The lines joined by line breaks, or empty for none.</returns>
    public static string CommentAbove(string source, int offset) {
        ArgumentNullException.ThrowIfNull(argument: source);
        if ((offset <= 0) || (offset > source.Length)) { return string.Empty; }

        var lines = source[..offset].Split(separator: '\n');
        var comments = new List<string>();

        for (var index = (lines.Length - 2); (index >= 0); --index) {
            var line = lines[index].Trim();

            if (!line.StartsWith(value: "//", comparisonType: StringComparison.Ordinal)) { break; }
            comments.Add(item: line[2..].TrimStart(trimChar: '/').Trim());
        }
        comments.Reverse();
        return string.Join(separator: "\n", values: comments);
    }
    private static DocumentParameter[] Parameters(IReadOnlyList<TemplateParameterNode> parameters, string source) =>
        [.. parameters.Select(selector: parameter => new DocumentParameter(Default: ((parameter.DefaultValue is { } value) ? Slice(node: value, source: source) : null), Name: parameter.Name))];
    // A default's own text; an offset outside the source (a node parsed from other text) falls back to its kind.
    private static string Slice(SyntaxNode node, string source) => (((node.Offset >= 0) && (node.Length > 0) && ((node.Offset + node.Length) <= source.Length))
        ? string.Join(separator: " ", values: source.Substring(startIndex: node.Offset, length: node.Length).Split(separator: (char[])['\r', '\n'], options: StringSplitOptions.RemoveEmptyEntries).Select(selector: static line => line.Trim()))
        : "…");
}
