using System.Text.Json.Nodes;
using Puck.Testing;
using Puck.World;
using Puck.World.Transpiler.Composition;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>Staging places each reached document where its referrer's directory stands in the tree, and tells
/// documents apart by where they stand, not by the name that reaches them.</summary>
public sealed class WorldStagingReachLawTests {
    // THE LAW: a reached document is staged relative to the document that names it, so a name that climbs
    // (`../b/mid`) lands beside its source's place in the tree, and two documents of one name in different directories
    // are both staged. The red legs are `b/mid` staged under the entry's directory, and `b/leaf` never staged.
    [Fact]
    public void Reached_documents_are_staged_beside_their_referrer_and_told_apart_by_directory() {
        using var files = new TemporaryDirectory(prefix: "puck-staging-reach-");

        // Synthetic fixture: distinct documentIds verify each staged leaf came from its own source directory.
        files.WriteText(name: "source/a/leaf.world.json", text: Document(id: "leaf-a", reference: null));
        files.WriteText(name: "source/b/leaf.world.json", text: Document(id: "leaf-b", reference: null));
        files.WriteText(name: "source/b/mid.world.json", text: Document(id: "mid-b", reference: "leaf"));

        var entry = new JsonObject {
            ["schema"] = WorldDefinition.SchemaVersion,
            ["references"] = new JsonArray {
                new JsonObject { ["document"] = "leaf" },
                new JsonObject { ["document"] = "../b/mid" },
            },
        };

        var outside = files.WriteText(name: "staged/b/mid.world.json", text: "personal work");
        Assert.True(condition: WorldStaging.TryStageReaching(
            catalog: CliWorldVocabulary.EnsureInstalled(),
            directory: files.PathOf(name: "staged/a"),
            name: "entry",
            path: out var path,
            reason: out var reason,
            sourceDirectory: files.PathOf(name: "source/a"),
            world: entry
        ), userMessage: reason);

        Assert.Equal(actual: File.ReadAllText(path: outside), expected: "personal work");
        var home = Path.GetDirectoryName(path: path)!;
        foreach (var (file, id) in new[] { ("leaf", "leaf-a"), ("../b/mid", "mid-b"), ("../b/leaf", "leaf-b") }) {
            var target = Path.GetFullPath(basePath: home, path: $"{file}.world.json");
            Assert.True(condition: Puck.Confinement.ConfinedDirectory.Contains(path: target, root: files.PathOf(name: "staged/a")), userMessage: target);
            Assert.Contains(expectedSubstring: $"\"{id}\"", actualString: File.ReadAllText(path: target));
        }
    }

    // A test world somebody downloaded is staged before it runs. A reference by a full path was once staged onto the very
    // file it named, and a documentId that climbs named any file above the staging directory.
    [Fact]
    public void Staging_never_replaces_a_file_outside_its_own_tree() {
        using var files = new TemporaryDirectory(prefix: "puck-staging-escape-");
        var mine = files.WriteText(name: "mine/world.world.json", text: Document(id: "mine", reference: null));
        var before = File.ReadAllText(path: mine);
        var named = Puck.Abstractions.PuckPaths.Slashed(path: files.PathOf(name: "mine/world"));

        _ = Directory.CreateDirectory(path: files.PathOf(name: "source"));
        Assert.False(condition: Stage(documentId: "entry", reason: out var reason, reference: named, staged: out _));
        Assert.Contains(actualString: reason, expectedSubstring: "is named by its full path");
        foreach (var documentId in new[] { "../../mine/world", named }) {
            Assert.True(condition: Stage(documentId: documentId, reason: out reason, reference: null, staged: out var staged), userMessage: reason);
            Assert.True(condition: Puck.Abstractions.PuckPaths.IsWithin(path: staged, root: files.PathOf(name: "staged/a")), userMessage: staged);
        }
        Assert.Equal(actual: File.ReadAllText(path: mine), expected: before);

        bool Stage(string documentId, string? reference, out string staged, out string reason) => WorldStaging.TryStageReaching(
            catalog: CliWorldVocabulary.EnsureInstalled(),
            directory: files.PathOf(name: "staged/a"),
            name: "entry",
            path: out staged,
            reason: out reason,
            sourceDirectory: files.PathOf(name: "source"),
            world: JsonNode.Parse(json: Document(id: documentId, reference: reference))!.AsObject()
        );
    }

    private static string Document(string id, string? reference) {
        var document = new JsonObject { ["schema"] = WorldDefinition.SchemaVersion, ["documentId"] = id };

        if (reference is not null) {
            document["references"] = new JsonArray { new JsonObject { ["document"] = reference } };
        }

        return document.ToJsonString();
    }
}
