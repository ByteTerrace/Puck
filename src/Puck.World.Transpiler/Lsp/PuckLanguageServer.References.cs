using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.State;
using Puck.Transpiler.Ast;
using Puck.Transpiler.Editing;
using Puck.Transpiler.Parsing;
using Puck.World.Transpiler.Validation;

namespace Puck.World.Transpiler.Lsp;

// Find references and rename: both read where a name is declared and used from DocumentSymbolUses, the finder
// `puck symbol --uses` reads, over the workspace's worlds/ sources, with an open buffer's text in place of its file.
public sealed partial class PuckLanguageServer {
    // The kinds a rename edits: compile-time declarations, whose every use the walk reads. A state row or prototype is also
    // named in strings (a command script, a test step) that no walk reads, so renaming one could leave a use behind.
    private static readonly HashSet<string> RenamedKinds = new(collection: ["template", "function", "let"], comparer: StringComparer.Ordinal);

    // `textDocument/references`: every use of the declarations the name at the cursor resolves to, and the declarations
    // themselves when the context asks.
    private void HandleReferences(JsonNode? id, JsonObject? @params) {
        var located = new JsonArray();

        if ((Resolve(@params: @params, withUses: true) is { } found) && (found.Uses.Refusal is null)) {
            var include = (@params?["context"]?["includeDeclaration"]?.GetValue<bool>() ?? true);

            foreach (var site in Sites(found: found, declarations: include)) {
                located.Add(item: new JsonObject { ["uri"] = ToDocumentUri(path: site.Path), ["range"] = site.Range });
            }
        }
        SendResponse(id: id, result: located);
    }

    // `textDocument/prepareRename`: the name at the cursor and its range, when it names a compile-time declaration.
    private void HandlePrepareRename(JsonNode? id, JsonObject? @params) {
        if ((Resolve(@params: @params, withUses: false) is not { } found) || (found.Uses.Refusal is not null) || (found.Uses.Definitions.Count == 0)) {
            SendResponse(id: id, result: null);
            return;
        }
        if (found.Uses.Definitions.Any(predicate: static definition => !RenamedKinds.Contains(item: definition.Kind))) {
            SendError(code: -32803, id: id, message: "Rename edits templates, functions and lets; a state row or prototype is also named in strings no walk reads, so rename it by hand (puck symbol --uses lists its uses).");
            return;
        }
        SendResponse(id: id, result: new JsonObject {
            ["range"] = LspJson.Range(source: found.Text, span: SourceLexemes.Span(source: found.Text, start: found.Start, end: found.End)),
            ["placeholder"] = found.Segment,
        });
    }

    // `textDocument/rename`: one edit per declaration and use, replacing the name's last segment.
    private void HandleRename(JsonNode? id, JsonObject? @params) {
        var newName = (@params?["newName"]?.ToString() ?? "");

        if (!IdentifierSpelling.IsIdentifier(text: newName)) {
            SendError(code: -32602, id: id, message: $"'{newName}' is not a name: a name starts with a letter or '_' and holds letters, digits and '_'.");
            return;
        }
        if ((Resolve(@params: @params, withUses: true) is not { } found) || (found.Uses.Refusal is { } refusal) || (found.Uses.Definitions.Count == 0)) {
            SendError(code: -32803, id: id, message: ((Resolve(@params: @params, withUses: false)?.Uses.Refusal is { } why) ? why : "The cursor names no template, function or let."));
            return;
        }
        if (found.Uses.Definitions.Any(predicate: static definition => !RenamedKinds.Contains(item: definition.Kind))) {
            SendError(code: -32803, id: id, message: "Rename edits templates, functions and lets; a state row or prototype is also named in strings no walk reads.");
            return;
        }
        var changes = new JsonObject();

        foreach (var file in Sites(found: found, declarations: true).GroupBy(keySelector: static site => site.Path, comparer: PuckPaths.Comparer)) {
            var edits = new JsonArray();

            foreach (var site in file.DistinctBy(keySelector: static site => site.Range.ToJsonString())) {
                edits.Add(item: new JsonObject { ["range"] = site.Range.DeepClone(), ["newText"] = newName });
            }
            changes[ToDocumentUri(path: file.Key)] = edits;
        }
        SendResponse(id: id, result: new JsonObject { ["changes"] = changes });
    }

    // The name at the request's cursor, resolved in its buffer's scope: its declarations and, when asked, their uses
    // across the workspace's worlds/ sources.
    private (DocumentSymbolUses Uses, string Text, string Segment, int Start, int End)? Resolve(JsonObject? @params, bool withUses) {
        var uri = (@params?["textDocument"]?["uri"]?.ToString() ?? "");
        var line = (@params?["position"]?["line"]?.GetValue<int>() ?? 0);
        var character = (@params?["position"]?["character"]?.GetValue<int>() ?? 0);

        if (!m_documents.TryGetValue(key: uri, value: out var text) || !TryGetLocalPath(path: out var path, uri: uri)) { return null; }
        var word = PuckSymbolResolver.WordContextAt(targetCol: character, targetLine: line, text: text);

        if ((word.Qualified ?? word.Word) is not { } name) { return null; }
        var importers = (withUses ? WorkspaceSources() : null);
        var uses = DocumentSymbolUses.Find(
            importers: importers,
            name: name,
            path: Path.GetFullPath(path: path),
            read: SourceOf,
            source: text,
            vocabularyFor: source => m_vocabularyResolver.Resolve(source: source));

        return (uses, text, QualifiedName.Parse(text: name).Last, word.StartOffset, word.EndOffset);
    }

    // The workspace's .puck sources, as workspace symbols search them; none before initialize names a workspace.
    private IEnumerable<string> WorkspaceSources() {
        if (m_workspaceRoot is not { } root) { return []; }
        var directory = (Directory.Exists(path: Path.Combine(path1: root, path2: "worlds")) ? Path.Combine(path1: root, path2: "worlds") : root);

        return Directory.EnumerateFiles(path: directory, searchOption: SearchOption.AllDirectories, searchPattern: "*.puck");
    }

    // A source's text: its open buffer when the editor has it open, else its file.
    private string? SourceOf(string path) => (m_documents.TryGetValue(key: ToDocumentUri(path: path), value: out var open) ? open : ReadSourceText(path: path));

    private IEnumerable<(string Path, JsonObject Range)> Sites((DocumentSymbolUses Uses, string Text, string Segment, int Start, int End) found, bool declarations) {
        var files = found.Uses.Uses.Values
            .SelectMany(selector: static sites => sites)
            .Concat(second: (declarations ? found.Uses.Definitions : []))
            .GroupBy(keySelector: static site => site.Path, comparer: PuckPaths.Comparer);

        foreach (var file in files) {
            var text = SourceOf(path: file.Key);
            foreach (var span in file.Select(static site => site.NameSpan ?? site.Span).Distinct()) {
                yield return (file.Key, LspJson.Range(source: text, span: span));
            }
        }
    }
}
