using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.Transpiler.Editing;
using Puck.Transpiler.Modules;

namespace Puck.World.Transpiler.Lsp;

// Signature help and workspace symbols: both read declarations as DocumentDeclarations describes them, the one
// description hover, the library reference and its search show.
public sealed partial class PuckLanguageServer {
    // The workspace the client opened, whose sources workspace symbols search; null before initialize names one.
    private string? m_workspaceRoot;
    // The workspace's declarations, indexed once per change to its sources: the newest write time and the file count
    // stand for the tree.
    private (string Root, DateTime Newest, int Files, IReadOnlyList<DocumentDeclaration> Declarations)? m_workspaceIndex;

    // Reads the workspace root from initialize: the first workspace folder, else the root URI.
    private void NoteWorkspace(JsonObject? @params) {
        var uri = ((@params?["workspaceFolders"] is JsonArray { Count: > 0 } folders) ? folders[0]?["uri"]?.ToString() : @params?["rootUri"]?.ToString());

        m_workspaceRoot = (((uri is not null) && TryGetLocalPath(path: out var path, uri: uri)) ? path : null);
    }

    // `textDocument/signatureHelp`: the parameters of the template or function whose call the cursor stands in, the one
    // the cursor's argument fills marked, and the comment above its declaration.
    private void HandleSignatureHelp(JsonNode? id, JsonObject? @params) {
        var uri = (@params?["textDocument"]?["uri"]?.ToString() ?? "");
        var line = (@params?["position"]?["line"]?.GetValue<int>() ?? 0);
        var character = (@params?["position"]?["character"]?.GetValue<int>() ?? 0);

        if (!m_documents.TryGetValue(key: uri, value: out var text) || (CallAt(offset: LspJson.Offset(character: character, line: line, source: text), text: text) is not var (callee, argument, named))) {
            SendResponse(id: id, result: null);
            return;
        }
        var declaration = Declaration(name: callee, text: text, uri: uri);

        if (declaration is not { Kind: not DocumentDeclarations.Let } callable) {
            SendResponse(id: id, result: null);
            return;
        }
        // The label is the declaration's signature; each parameter is named by its offsets in it.
        var label = callable.Signature;
        var parameters = new JsonArray();
        var at = (callable.Name.Length + 1);

        foreach (var parameter in callable.Parameters) {
            var spelled = ((parameter.Default is null) ? parameter.Name : $"{parameter.Name} = {parameter.Default}");

            parameters.Add(item: new JsonObject { ["label"] = new JsonArray(at, (at + spelled.Length)) });
            at += (spelled.Length + 2);
        }
        var active = ((named is not null)
            ? callable.Parameters.ToList().FindIndex(match: parameter => (parameter.Name == named))
            : argument);
        var signature = new JsonObject { ["label"] = label, ["parameters"] = parameters };

        if (callable.Summary.Length > 0) { signature["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = callable.Summary }; }
        SendResponse(id: id, result: new JsonObject {
            ["signatures"] = new JsonArray(signature),
            ["activeSignature"] = 0,
            ["activeParameter"] = Math.Max(val1: 0, val2: Math.Min(val1: active, val2: Math.Max(val1: 0, val2: (callable.Parameters.Count - 1)))),
        });
    }

    // `workspace/symbol`: the workspace's templates, functions and values the query finds, best first.
    private void HandleWorkspaceSymbol(JsonNode? id, JsonObject? @params) {
        var query = (@params?["query"]?.ToString() ?? "");
        var symbols = new JsonArray();

        if ((m_workspaceRoot is { } root) && (query.Trim().Length > 0)) {
            var directory = (Directory.Exists(path: Path.Combine(path1: root, path2: "worlds")) ? Path.Combine(path1: root, path2: "worlds") : root);
            var terms = query.Split(separator: ' ', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            foreach (var match in DocumentDeclarations.Search(declarations: WorkspaceDeclarations(directory: directory), limit: 100, terms: terms)) {
                var source = (ReadSourceText(path: match.Path) ?? string.Empty);

                symbols.Add(item: new JsonObject {
                    ["name"] = match.Name,
                    ["kind"] = match.Kind switch { DocumentDeclarations.Template => 5, DocumentDeclarations.Function => 12, _ => 14 },
                    ["containerName"] = Path.GetFileName(path: match.Path),
                    ["location"] = new JsonObject { ["uri"] = ToDocumentUri(path: match.Path), ["range"] = LspJson.Range(source: source, span: match.Span) },
                });
            }
        }
        SendResponse(id: id, result: symbols);
    }

    private IReadOnlyList<DocumentDeclaration> WorkspaceDeclarations(string directory) {
        var files = new DirectoryInfo(path: directory).EnumerateFiles(searchPattern: "*.puck", searchOption: SearchOption.AllDirectories).ToArray();
        var newest = ((files.Length == 0) ? DateTime.MinValue : files.Max(selector: static file => file.LastWriteTimeUtc));

        if ((m_workspaceIndex is not { } held) || (held.Root != directory) || (held.Newest != newest) || (held.Files != files.Length)) {
            m_workspaceIndex = (directory, newest, files.Length, DocumentDeclarations.Index(directory: directory, vocabularyFor: source => m_vocabularyResolver.Resolve(source: source)).Declarations);
        }
        return m_workspaceIndex.Value.Declarations;
    }

    // The declaration a name resolves to in a buffer: one of its own top-level declarations, else one its library
    // imports hand it.
    private DocumentDeclaration? Declaration(string name, string text, string uri) {
        var (vocabulary, document) = Parsed(text: text);
        var path = (TryGetLocalPath(path: out var local, uri: uri) ? PuckPaths.Slashed(path: local) : uri);

        if ((document is not null) && DocumentDeclarations.Of(document: document, path: path, source: text).FirstOrDefault(predicate: declared => (declared.Name == name)) is { } own) {
            return own;
        }
        // An aliased import's declarations go by their qualified names (`p.piece`), an unaliased one's by their own.
        foreach (var imported in PuckSymbolResolver.CollectImportedDeclarations(document: document, sourcePath: (TryGetLocalPath(path: out var importer, uri: uri) ? importer : null), sources: m_session.Sources, vocabulary: vocabulary)) {
            if (string.Equals(a: imported.Name, b: name, comparisonType: StringComparison.Ordinal) && (ReadSourceText(path: imported.SourcePath) is { } source) &&
                (DocumentDeclarations.Describe(path: PuckPaths.Slashed(path: imported.SourcePath), source: source, statement: imported.Node) is { } described)) {
                return described with { Name = name };
            }
        }
        return null;
    }

    // The call the cursor at `offset` stands in: the name before its innermost open parenthesis, the zero-based index
    // of the argument the cursor fills (top-level commas before it), and the parameter a `name:` argument names. A
    // string's or a comment's text never opens, closes or separates anything. Null outside every call.
    internal static (string Callee, int Argument, string? Named)? CallAt(string text, int offset) {
        var open = new Stack<(int At, int Commas, int ArgumentStart)>();
        var limit = Math.Min(val1: offset, val2: text.Length);

        for (var index = 0; (index < limit); index++) {
            var character = text[index];

            if ((character == '/') && ((index + 1) < limit) && (text[index + 1] == '/')) {
                while ((index < limit) && (text[index] != '\n')) { index++; }
                continue;
            }
            if (character == '"') {
                for (index++; ((index < limit) && (text[index] != '"')); index++) {
                    if (text[index] == '\\') { index++; }
                }
                continue;
            }
            switch (character) {
                case '(' or '[' or '{':
                    open.Push(item: (index, 0, (index + 1)));
                    break;
                case ')' or ']' or '}':
                    if (open.Count > 0) { _ = open.Pop(); }
                    break;
                case ',' when (open.Count > 0):
                    var top = open.Pop();

                    open.Push(item: (top.At, (top.Commas + 1), (index + 1)));
                    break;
            }
        }
        // The innermost enclosing parenthesis whose opener follows a name is the call.
        foreach (var (at, commas, argumentStart) in open) {
            if (text[at] != '(') { return null; }
            var end = at;

            while ((end > 0) && char.IsWhiteSpace(c: text[end - 1])) { end--; }
            var start = end;

            while ((start > 0) && (char.IsLetterOrDigit(c: text[start - 1]) || (text[start - 1] is '_' or '.' or '$'))) { start--; }
            if (start == end) { return null; }
            var argument = text[argumentStart..limit].TrimStart();
            var colon = argument.IndexOf(value: ':');
            var named = ((colon > 0) && argument[..colon].All(predicate: static c => (char.IsLetterOrDigit(c: c) || (c == '_'))) ? argument[..colon] : null);
            return (text[start..end], commas, named);
        }
        return null;
    }
}
