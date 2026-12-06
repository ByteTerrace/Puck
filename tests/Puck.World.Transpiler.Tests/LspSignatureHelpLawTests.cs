using System.Text.Json.Nodes;
using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Laws for the editor's signature help and workspace symbols: a call shows its declaration's parameters with
/// the one the cursor fills marked and the comment above it, whether the declaration is the document's own or an
/// aliased import's, and a workspace query finds a declaration by what its comment says it does.</summary>
public sealed class LspSignatureHelpLawTests {
    [Fact]
    public async Task ACallShowsItsParametersTheArgumentItFillsAndItsComment() {
        using var directory = new TemporaryDirectory(prefix: "puck-signature-");
        var libraryPath = directory.WriteText(name: "pieces.puck", text: """
            // Places one piece of a board, sized and coloured.
            template piece(size = 2, color = "red") {
              w: size
            }
            """);
        var rootPath = directory.WriteText(name: "board.puck", text: """
            import "pieces" as p
            // Scales a side by a count.
            function scaled(side, count = 1) = side * count
            v: scaled(3,
            u: p.piece(color:
            """);
        var rootUri = new Uri(uriString: rootPath).AbsoluteUri;
        var transcript = await LanguageServerClient.SessionAsync(
            requests: [
                LanguageServerClient.PositionRequest(character: 13, id: 2, line: 3, method: "textDocument/signatureHelp", uri: rootUri),
                LanguageServerClient.PositionRequest(character: 18, id: 3, line: 4, method: "textDocument/signatureHelp", uri: rootUri),
                LanguageServerClient.PositionRequest(character: 1, id: 4, line: 0, method: "textDocument/signatureHelp", uri: rootUri),
            ],
            text: File.ReadAllText(path: rootPath),
            uri: rootUri
        );
        var local = Assert.IsType<JsonObject>(@object: transcript.Result(id: 2));

        Assert.Equal(expected: "scaled(side, count = 1)", actual: local["signatures"]![0]!["label"]!.ToString());
        Assert.Equal(expected: 1, actual: local["activeParameter"]!.GetValue<int>());
        Assert.Contains(expectedSubstring: "Scales a side", actualString: local["signatures"]![0]!["documentation"]!["value"]!.ToString());

        var imported = Assert.IsType<JsonObject>(@object: transcript.Result(id: 3));

        Assert.Equal(expected: "p.piece(size = 2, color = \"red\")", actual: imported["signatures"]![0]!["label"]!.ToString());
        Assert.Equal(expected: 1, actual: imported["activeParameter"]!.GetValue<int>());
        Assert.Contains(expectedSubstring: "Places one piece", actualString: imported["signatures"]![0]!["documentation"]!["value"]!.ToString());
        Assert.Null(@object: transcript.Result(id: 4));
        Assert.True(condition: File.Exists(path: libraryPath));
    }

    [Fact]
    public async Task AComputedLetShowsTheValueItFoldsTo() {
        const string Source = """
            let side = 3
            let area = side * 4
            let corners = map(range(0, 4), i => i * 90)
            function twice(x) = x * 2
            """;
        var transcript = await LanguageServerClient.SessionAsync(text: Source, requests: [
            LanguageServerClient.Request(id: 2, method: "textDocument/inlayHint", @params: new JsonObject {
                ["textDocument"] = new JsonObject { ["uri"] = LanguageServerClient.DefaultUri },
                ["range"] = new JsonObject {
                    ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                    ["end"] = new JsonObject { ["line"] = 4, ["character"] = 0 },
                },
            }),
        ]);
        var hints = Assert.IsType<JsonArray>(@object: transcript.Result(id: 2))
            .Select(selector: static hint => (Line: hint!["position"]!["line"]!.GetValue<int>(), Label: hint["label"]!.ToString()))
            .ToArray();

        // The literal and the function show nothing; each computed value shows at the end of its line.
        Assert.Equal(expected: [(1, "= 12"), (2, "= [0, 90, 180, 270]")], actual: hints);
    }

    [Fact]
    public async Task AStateRowWrittenWithoutAKindShowsTheKindItIsGiven() {
        const string Source = """
            schema: "puck.world.definition.v1"
            state {
              world {
                slot hp = 10
                slot speed = 1.5
                slot alive: Bool = true
              }
            }
            """;
        var transcript = await LanguageServerClient.SessionAsync(text: Source, requests: [
            LanguageServerClient.Request(id: 2, method: "textDocument/inlayHint", @params: new JsonObject {
                ["textDocument"] = new JsonObject { ["uri"] = LanguageServerClient.DefaultUri },
                ["range"] = new JsonObject {
                    ["start"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                    ["end"] = new JsonObject { ["line"] = 9, ["character"] = 0 },
                },
            }),
        ]);
        var hints = Assert.IsType<JsonArray>(@object: transcript.Result(id: 2))
            .Select(selector: static hint => (Line: hint!["position"]!["line"]!.GetValue<int>(), Character: hint["position"]!["character"]!.GetValue<int>(), Label: hint["label"]!.ToString()))
            .ToArray();

        // Each hint follows the row's name; the row that writes its kind shows none.
        Assert.Equal(expected: [(3, 11, ": Int"), (4, 14, ": Fixed")], actual: hints);
    }

    [Fact]
    public async Task AWorkspaceQueryFindsADeclarationByItsComment() {
        using var directory = new TemporaryDirectory(prefix: "puck-workspace-");
        var libraryPath = directory.WriteText(name: "timers.puck", text: """
            // A flag per body that lapses by itself.
            template lapsingFlag(name, keys = []) {
              w: 1
            }
            """);
        var rootUri = new Uri(uriString: (directory.RootPath.TrimEnd('\\', '/') + "/")).AbsoluteUri;
        var transcript = await LanguageServerClient.ExchangeAsync(messages: [
            LanguageServerClient.Request(id: 1, method: "initialize", @params: new JsonObject { ["rootUri"] = rootUri }),
            LanguageServerClient.Request(id: 2, method: "workspace/symbol", @params: new JsonObject { ["query"] = "lapses" }),
            LanguageServerClient.Request(id: 9999, method: "shutdown"),
            LanguageServerClient.Notification(method: "exit"),
        ]);
        var symbols = Assert.IsType<JsonArray>(@object: transcript.Result(id: 2));
        var found = Assert.Single(collection: symbols);

        Assert.Equal(expected: "lapsingFlag", actual: found!["name"]!.ToString());
        Assert.Equal(expected: new Uri(uriString: libraryPath).AbsoluteUri, actual: found["location"]!["uri"]!.ToString(), ignoreCase: true);
    }
}
