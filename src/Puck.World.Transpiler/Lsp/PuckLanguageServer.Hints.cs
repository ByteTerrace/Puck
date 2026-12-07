using System.Text.Json.Nodes;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Diagnostics;
using Puck.Transpiler.Editing;
using Puck.Transpiler.Formatting;
using Puck.Transpiler.Lowering;
using Puck.Transpiler.Modules;
using Puck.Transpiler.Parsing;

namespace Puck.World.Transpiler.Lsp;

// Inlay hints: the value each computed top-level `let` in view folds to at compile time, written after it, so an author
// reads what `map(range(4), i => i * 90)` is without running `puck eval`.
public sealed partial class PuckLanguageServer {
    // The longest the hints of one request evaluate for; the lets still unread when it passes show no hint.
    private static readonly TimeSpan HintBudget = TimeSpan.FromMilliseconds(milliseconds: 250);
    // The longest a hint's printed value runs before it is cut with an ellipsis.
    private const int HintWidth = 48;

    // `textDocument/inlayHint`: one hint per computed `let` whose line lies in the requested range, its value printed as
    // Puck source. A literal, a function and a `let` whose value fails or outlasts the budget show none.
    private void HandleInlayHint(JsonNode? id, JsonObject? @params) {
        var uri = (@params?["textDocument"]?["uri"]?.ToString() ?? "");
        var first = ((@params?["range"]?["start"]?["line"]?.GetValue<int>() ?? 0) + 1);
        var last = ((@params?["range"]?["end"]?["line"]?.GetValue<int>() ?? int.MaxValue - 1) + 1);
        var hints = new JsonArray();

        if (m_documents.TryGetValue(key: uri, value: out var text) && (Parsed(text: text) is { Document: { } document } parsed)) {
            var lets = document.Statements.OfType<LetNode>()
                .Where(predicate: let => ((let.Span.Line >= first) && (let.Span.Line <= last) && (let.Value is not (LiteralExpressionNode or FunctionExpressionNode))))
                .ToArray();

            if (lets.Length > 0) { Hint(document: document, hints: hints, lets: lets, text: text, uri: uri, vocabulary: parsed.Vocabulary); }
            HintKinds(first: first, hints: hints, last: last, text: text, uri: uri);
        }
        SendResponse(id: id, result: hints);
    }

    // The kind each state row written in this buffer without one is given, after its name (`slot hp = 10` reads
    // `hp: Int`), read from the buffer's last published compile: the compiled row carries its kind, and a kind the source
    // did not write maps back to the row itself rather than to a span of its own. Nothing shows until a compile of the
    // buffer has been published, and nothing compiles here.
    private void HintKinds(string text, string uri, int first, int last, JsonArray hints) {
        if (!m_lastCompilations.TryGetValue(key: uri, value: out var compilation) || (compilation.Json?["state"] is not JsonObject state)) { return; }
        var path = (TryGetLocalPath(path: out var local, uri: uri) ? Path.GetFullPath(path: local) : null);

        foreach (var (section, node) in state) {
            if (node is not JsonArray rows) { continue; }
            for (var index = 0; (index < rows.Count); index++) {
                var pointer = $"/state/{section}/{index}";

                if ((rows[index]?["kind"]?.ToString() is not { } kind) || (rows[index]?["name"]?.ToString() is not { } name) ||
                    !compilation.SourceMap.TryGetOrigin(jsonPointer: pointer, origin: out var row) ||
                    ((row.SourcePath is { } source) && ((path is null) || !Puck.Abstractions.PuckPaths.Comparer.Equals(x: Path.GetFullPath(path: source), y: path))) ||
                    (row.Span.Line < first) || (row.Span.Line > last)) {
                    continue;
                }
                // The row names itself first after its keyword; a kind it writes follows the name and any `[family]`
                // as `: Kind`.
                var keyword = row.Span.Offset;
                if (keyword >= text.Length) { continue; }
                var at = SourceLexemes.SkipTrivia(text, keyword + IdentifierSpelling.ScanName(text, keyword));
                if (at >= row.Span.Offset + row.Span.Length || IdentifierSpelling.ScanName(text, at) != name.Length ||
                    !text.AsSpan(at, name.Length).SequenceEqual(name)) { continue; }
                var next = (at + name.Length);

                if ((next < text.Length) && (text[next] == '[')) { next = (text.IndexOf(value: ']', startIndex: next) + 1); }
                while ((next > 0) && (next < text.Length) && (text[next] is ' ' or '\t')) { next++; }
                if ((next <= 0) || ((next < text.Length) && (text[next] == ':'))) { continue; }
                var after = SourceLexemes.Span(text, at + name.Length, at + name.Length);

                hints.Add(item: new JsonObject {
                    ["position"] = LspJson.Position(character: (after.Column - 1), line: (after.Line - 1)),
                    ["label"] = $": {kind}",
                    ["kind"] = 1,
                });
            }
        }
    }

    private void Hint(DocumentNode document, LetNode[] lets, string text, string uri, IDocumentVocabulary vocabulary, JsonArray hints) {
        using var deadline = new CancellationTokenSource(delay: HintBudget);
        var diagnostics = new DiagnosticBag();
        var budget = new DocumentEvaluationBudget { CancellationToken = deadline.Token };
        // A buffer with no file resolves no import, so it is read as if it stood in the working directory.
        var path = Path.GetFullPath(path: (TryGetLocalPath(path: out var local, uri: uri) ? local : "untitled.puck"));

        try {
            var imported = ModuleResolver.ImportModules(budget: budget, diagnostics: diagnostics, parsed: out _, rootDoc: document, rootPath: path, sources: m_session.Sources, vocabulary: vocabulary);

            if ((imported is null) || diagnostics.HasErrors) { return; }
            var scope = new DocumentScope(vocabulary: vocabulary, basePath: Path.GetDirectoryName(path: path), diagnostics: diagnostics, schema: document.Schema) { Budget = budget };

            scope.IndexDeclarations(statements: imported.Statements);
            foreach (var let in lets) {
                var reported = diagnostics.Count;
                string printed;

                try {
                    printed = PuckPrinter.PrintValue(value: DocumentLowering.EvaluateQuery(expression: PuckParser.ParseExpression(source: let.Name), scope: scope));
                } catch (DocumentEvaluationException) {
                    continue;
                } catch (PuckParseException) {
                    continue;
                }
                if ((diagnostics.Count != reported) || string.Equals(a: printed, b: PuckPrinter.PrintExpression(expression: let.Value), comparisonType: StringComparison.Ordinal)) { continue; }
                // After the statement's last character: its span runs on over the line break that ends it.
                var end = Math.Min(val1: text.Length, val2: (let.Span.Offset + let.Span.Length));

                while ((end > let.Span.Offset) && char.IsWhiteSpace(c: text[end - 1])) { end--; }
                var at = SourceLexemes.Span(text, end, end);

                hints.Add(item: new JsonObject {
                    ["position"] = LspJson.Position(character: (at.Column - 1), line: (at.Line - 1)),
                    ["label"] = ("= " + ((printed.Length > HintWidth) ? (printed[..(HintWidth - 1)] + "…") : printed)),
                    ["paddingLeft"] = true,
                    ["tooltip"] = printed,
                });
            }
        } catch (OperationCanceledException) when (deadline.IsCancellationRequested) {
            // The budget passed: the hints read so far stand.
        }
    }
}
