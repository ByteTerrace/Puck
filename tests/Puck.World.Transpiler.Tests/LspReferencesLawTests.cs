using System.Text.Json.Nodes;
using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Laws for the editor's references and rename: a name's uses are found across the sources that import its
/// declaration, each placed exactly on the name even inside a call that holds another use, and a rename replaces the
/// declaration and every use.</summary>
public sealed class LspReferencesLawTests {
    private const string Library = """
        // Scales a side by a count.
        function scaled(side, count = 1) = side * count
        let piece = 1
        """;
    private const string Board = """
        import "sizes" as s
        let wide = s.scaled(s.scaled(2, 3))
        let tall = s.scaled(4)
        rule grow {
          when s.scaled(2) > s.piece and s.piece > 0
          score = 1
        }
        """;

    [Fact]
    public async Task UsesAcrossAnAliasedImportArePlacedOnTheNameAndRenameEditsEachOne() {
        using var directory = new TemporaryDirectory(prefix: "puck-references-");
        var libraryPath = directory.WriteText(name: "worlds/sizes.puck", text: Library);
        var boardPath = directory.WriteText(name: "worlds/board.puck", text: Board);
        var boardUri = new Uri(uriString: boardPath).AbsoluteUri;
        var libraryUri = new Uri(uriString: libraryPath).AbsoluteUri;
        var transcript = await Session(directory: directory, uri: boardUri, text: Board, requests: [
            LanguageServerClient.Request(id: 2, method: "textDocument/references", @params: At(uri: boardUri, line: 1, character: 14, extra: new JsonObject { ["context"] = new JsonObject { ["includeDeclaration"] = true } })),
            LanguageServerClient.Request(id: 3, method: "textDocument/prepareRename", @params: At(uri: boardUri, line: 2, character: 14)),
            LanguageServerClient.Request(id: 4, method: "textDocument/rename", @params: At(uri: boardUri, line: 2, character: 14, extra: new JsonObject { ["newName"] = "grown" })),
            LanguageServerClient.Request(id: 5, method: "textDocument/rename", @params: At(uri: boardUri, line: 2, character: 14, extra: new JsonObject { ["newName"] = "9lives" })),
            LanguageServerClient.Request(id: 6, method: "textDocument/rename", @params: At(uri: boardUri, line: 4, character: 24, extra: new JsonObject { ["newName"] = "tile" })),
        ]);
        Assert.True(condition: transcript.Result(id: 2) is JsonArray, userMessage: transcript.Response(id: 2).ToJsonString());
        var references = Assert.IsType<JsonArray>(@object: transcript.Result(id: 2));
        var boardLines = references.Where(predicate: reference => string.Equals(a: reference!["uri"]!.ToString(), b: boardUri, comparisonType: StringComparison.OrdinalIgnoreCase))
            .Select(selector: reference => (Line: reference!["range"]!["start"]!["line"]!.GetValue<int>(), Character: reference["range"]!["start"]!["character"]!.GetValue<int>()))
            .Order().ToArray();

        Assert.Equal(expected: [(1, 13), (1, 22), (2, 13), (4, 9)], actual: boardLines);
        Assert.Contains(collection: references, filter: reference => string.Equals(a: reference!["uri"]!.ToString(), b: libraryUri, comparisonType: StringComparison.OrdinalIgnoreCase) && (reference["range"]!["start"]!["line"]!.GetValue<int>() == 1));
        Assert.Equal(expected: "scaled", actual: transcript.Result(id: 3)?["placeholder"]?.ToString());

        Assert.True(condition: (transcript.Result(id: 4) is JsonObject), userMessage: transcript.Response(id: 4).ToJsonString());
        var changes = Assert.IsType<JsonObject>(@object: transcript.Result(id: 4)?["changes"]);
        var renamed = Apply(text: Board, edits: Assert.IsType<JsonArray>(@object: changes.First(pair => string.Equals(a: pair.Key, b: boardUri, comparisonType: StringComparison.OrdinalIgnoreCase)).Value));
        var renamedLibrary = Apply(text: Library, edits: Assert.IsType<JsonArray>(@object: changes.First(pair => string.Equals(a: pair.Key, b: libraryUri, comparisonType: StringComparison.OrdinalIgnoreCase)).Value));

        Assert.Equal(expected: Board.Replace(oldValue: "scaled", newValue: "grown", comparisonType: StringComparison.Ordinal), actual: renamed);
        Assert.Equal(expected: Library.Replace(oldValue: "function scaled", newValue: "function grown", comparisonType: StringComparison.Ordinal), actual: renamedLibrary);
        Assert.Contains(expectedSubstring: "is not a name", actualString: transcript.Response(id: 5)["error"]?["message"]?.ToString() ?? "");

        var pieceChanges = Assert.IsType<JsonObject>(transcript.Result(id: 6)?["changes"]);
        Assert.Equal(expected: Board.Replace("s.piece", "s.tile", StringComparison.Ordinal),
            actual: Apply(Board, Assert.IsType<JsonArray>(pieceChanges.Single(pair => string.Equals(pair.Key, boardUri, StringComparison.OrdinalIgnoreCase)).Value)));
        Assert.Equal(expected: Library.Replace("let piece", "let tile", StringComparison.Ordinal),
            actual: Apply(Library, Assert.IsType<JsonArray>(pieceChanges.Single(pair => string.Equals(pair.Key, libraryUri, StringComparison.OrdinalIgnoreCase)).Value)));
    }

    [Fact]
    public async Task AnOperandRenameEditsTheBindingBesideAMemberWithTheSameName() {
        using var directory = new TemporaryDirectory(prefix: "puck-rename-");
        const string Source = """
            let size = 2
            rule grow {
              when size > 0 and box.size > 1 and
                /* size */ size > 0
              box.size = size
            }
            """;
        var path = directory.WriteText(name: "worlds/grow.puck", text: Source);
        var uri = new Uri(uriString: path).AbsoluteUri;
        var transcript = await Session(directory: directory, uri: uri, text: Source, requests: [
            LanguageServerClient.Request(id: 2, method: "textDocument/rename", @params: At(uri: uri, line: 0, character: 5, extra: new JsonObject { ["newName"] = "girth" })),
        ]);
        Assert.True(condition: transcript.Result(id: 2) is JsonObject, userMessage: transcript.Response(id: 2).ToJsonString());
        var changes = Assert.IsType<JsonObject>(transcript.Result(id: 2)?["changes"]);
        var edited = Apply(text: Source, edits: Assert.IsType<JsonArray>(changes.Single().Value));

        Assert.Equal(expected: """
            let girth = 2
            rule grow {
              when girth > 0 and box.size > 1 and
                /* size */ girth > 0
              box.size = girth
            }
            """, actual: edited);
    }

    private static Task<LanguageServerTranscript> Session(TemporaryDirectory directory, string uri, string text, IEnumerable<JsonObject> requests) => LanguageServerClient.ExchangeAsync(messages: [
        LanguageServerClient.Request(id: 1, method: "initialize", @params: new JsonObject { ["rootUri"] = new Uri(uriString: (directory.RootPath.TrimEnd('\\', '/') + "/")).AbsoluteUri }),
        LanguageServerClient.Open(text: text, uri: uri),
        .. requests,
        LanguageServerClient.Request(id: 9999, method: "shutdown"),
        LanguageServerClient.Notification(method: "exit"),
    ]);
    private static JsonObject At(string uri, int line, int character, JsonObject? extra = null) {
        var request = new JsonObject {
            ["textDocument"] = new JsonObject { ["uri"] = uri },
            ["position"] = new JsonObject { ["line"] = line, ["character"] = character },
        };

        foreach (var (key, value) in (extra ?? [])) { request[key] = value?.DeepClone(); }
        return request;
    }
    // Applies text edits (line and character ranges) to text, last first.
    private static string Apply(string text, JsonArray edits) {
        var lineStarts = new List<int> { 0 };

        for (var index = 0; (index < text.Length); index++) { if (text[index] == '\n') { lineStarts.Add(item: (index + 1)); } }
        int Offset(JsonNode position) => (lineStarts[position["line"]!.GetValue<int>()] + position["character"]!.GetValue<int>());
        var ordered = edits.Select(selector: edit => (Start: Offset(edit!["range"]!["start"]!), End: Offset(edit["range"]!["end"]!), Text: edit["newText"]!.ToString())).OrderByDescending(keySelector: static edit => edit.Start);

        foreach (var (start, end, replacement) in ordered) { text = string.Concat(text.AsSpan(start: 0, length: start), replacement, text.AsSpan(start: end)); }
        return text;
    }
}
