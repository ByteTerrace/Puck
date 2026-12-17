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

        Assert.True(condition: WorldStaging.TryStageReaching(
            catalog: CliWorldVocabulary.EnsureInstalled(),
            directory: files.PathOf(name: "staged/a"),
            name: "entry",
            path: out _,
            reason: out var reason,
            sourceDirectory: files.PathOf(name: "source/a"),
            world: entry
        ), userMessage: reason);

        Assert.Contains(expectedSubstring: "\"leaf-a\"", actualString: File.ReadAllText(path: files.PathOf(name: "staged/a/leaf.world.json")));
        Assert.Contains(expectedSubstring: "\"mid-b\"", actualString: File.ReadAllText(path: files.PathOf(name: "staged/b/mid.world.json")));
        Assert.Contains(expectedSubstring: "\"leaf-b\"", actualString: File.ReadAllText(path: files.PathOf(name: "staged/b/leaf.world.json")));
        Assert.False(condition: Directory.Exists(path: files.PathOf(name: "staged/a/b")));
    }

    private static string Document(string id, string? reference) {
        var document = new JsonObject { ["schema"] = WorldDefinition.SchemaVersion, ["documentId"] = id };

        if (reference is not null) {
            document["references"] = new JsonArray { new JsonObject { ["document"] = reference } };
        }

        return document.ToJsonString();
    }
}
