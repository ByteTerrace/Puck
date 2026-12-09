using System.Text;
using System.Text.Json.Nodes;
using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Explicit state promotion writes only local data seeds and is all-or-nothing on refusal.</summary>
public sealed class StateSeedSaveLawTests {
    private const string Source = """
        schema: "puck.world.definition.v1"
        // Preserve unrelated authored expressions and formatting.
        let seed = 3
        state {
          world {
            table ports: Int capacity(4) { one = seed; removed = 8 }
            table links: Int capacity(4)
            table position: Int capacity(4) { one = 1 }
            table derived: Int capacity(4) ruleOwned
          }
        }
        """;

    [Fact]
    public void PromotionSavesAddRemoveAndReplaceButNoOtherState() {
        using var folder = new TemporaryDirectory();
        var path = folder.WriteText(name: "world.puck", text: Source);
        var live = Change(path, Source, rows => {
            rows[0]!["cells"] = new JsonArray(Cell("one", 4), Cell("two", 2));
            rows[1]!["cells"] = new JsonArray(Cell("between", 1));
            rows[2]!["cells"] = new JsonArray(Cell("one", 500));
            rows[3]!["cells"] = new JsonArray(Cell("computed", 99));
        });

        Assert.True(WorldSourceSave.TrySaveStateRows(live, path, new HashSet<string> { "ports", "links" },
            out var bytes, out var written, out var reason), reason);
        Assert.True(bytes > 0);
        Assert.Single(written);
        var saved = File.ReadAllText(path);
        Assert.Contains("table position: Int capacity(4) { one = 1 }", saved);
        Assert.Contains("table derived: Int capacity(4) ruleOwned", saved);
        var definition = Change(path, saved, static _ => { });
        Assert.Equal(new[] { "one", "two" }, definition.AuthoredState[0].Cells!.Select(static cell => cell.Key.Value));
        Assert.Equal("between", Assert.Single(definition.AuthoredState[1].Cells!).Key.Value);
    }

    [Fact]
    public void ARefusedTableLeavesEverySelectedTableUnchanged() {
        using var folder = new TemporaryDirectory();
        var path = folder.WriteText(name: "world.puck", text: Source);
        var live = Change(path, Source, static rows => rows[0]!["cells"] = new JsonArray(Cell("new", 4)));

        Assert.False(WorldSourceSave.TrySaveStateRows(live, path, new HashSet<string> { "ports", "derived" },
            out var bytes, out var written, out var reason));
        Assert.Contains("derived", reason);
        Assert.Equal(0, bytes);
        Assert.Empty(written);
        Assert.Equal(Source, File.ReadAllText(path));
    }

    private static JsonObject Cell(string key, int value) => new() { ["key"] = key, ["value"] = value };

    private static WorldDefinition Change(string path, string source, Action<JsonArray> change) {
        var json = WorldCompileSession.Shared.Compile(source: source, sourcePath: path,
            cancellationToken: TestContext.Current.CancellationToken).RequireJson();
        var draft = (JsonObject)json.DeepClone();
        change(draft["state"]!["world"]!.AsArray());
        Assert.True(WorldCompileSession.Shared.TryReadAuthored(path: path,
            document: Encoding.UTF8.GetBytes(draft.ToJsonString()), authored: out var live, reason: out var reason), reason);
        return live!;
    }
}
