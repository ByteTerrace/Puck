using System.Text.Json.Nodes;
using Puck.Testing;
using Puck.World;
using Puck.World.Transpiler.Composition;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

// Synthetic worlds reuse folder names to expose collisions in staged machine content.
/// <summary>A staged world's machine configuration names its content where it lands: the content path a cabinet
/// authors beside its source is relocated to the staged document, as its fonts and asset rows are.</summary>
public sealed class WorldStagingMachineLawTests {
    // THE LAW: composition relocates each inherited cabinet from the document that authored it before staging the
    // merged world. A same-named root file is the red control: relocating an inherited path as a root path loads it.
    [InlineData("defaults")]
    [InlineData("import")]
    [InlineData("alias")]
    [Theory]
    public void An_inherited_cabinet_keeps_its_content_origin_when_staged(string mode) {
        using var files = new TemporaryDirectory(prefix: "puck-staging-inherited-machine-");
        const string Authored = "carts/game.cgb.cartridge.json";

        files.WriteText(name: $"source/library/{Authored}", text: "inherited cartridge");
        files.WriteText(name: $"source/{Authored}", text: "root decoy");
        files.WriteText(name: "source/library/cabinet.world.json", text: $$"""
            {
              "schema": "{{WorldDefinition.SchemaVersion}}",
              "machines": [
                {
                  "name": "cabinet",
                  "engine": "gaming-brick",
                  "configuration": {
                    "schema": "puck.gaming-brick.configuration.v1",
                    "model": "cgb",
                    "boot": "fast",
                    "content": { "path": "{{Authored}}" }
                  }
                }
              ]
            }
            """);
        var world = new JsonObject { ["schema"] = WorldDefinition.SchemaVersion };

        {
            var import = new JsonObject { ["document"] = "library/cabinet" };

            if (mode == "defaults") {
                import["defaults"] = true;
            } else if (mode == "alias") {
                import["as"] = "exhibit";
            }

            world["imports"] = new JsonArray { import };
        }

        Assert.True(condition: WorldStaging.TryWrite(
            catalog: CliWorldVocabulary.EnsureInstalled(),
            directory: files.PathOf(name: "staged"),
            name: "gallery",
            path: out var staged,
            reason: out var reason,
            sourceDirectory: files.PathOf(name: "source"),
            world: world
        ), userMessage: reason);

        var machine = JsonNode.Parse(utf8Json: File.ReadAllBytes(path: staged))!["machines"]![0]!;
        var relocated = machine["configuration"]!["content"]!["path"]!.GetValue<string>();
        var resolved = WorldDocumentPaths.Resolve(documentDirectory: Path.GetDirectoryName(path: staged), path: relocated);

        Assert.Equal(expected: "inherited cartridge", actual: File.ReadAllText(path: resolved));
        Assert.Equal(expected: ((mode == "alias") ? "exhibit$cabinet" : "cabinet"), actual: machine["name"]!.GetValue<string>());
        Assert.Equal(expected: "root decoy", actual: File.ReadAllText(path: files.PathOf(name: $"source/{Authored}")));
    }
    // THE LAW: a content folder relocation can only spell rooted (the staging directory is on another volume than the
    // source) is staged as a relative folder holding the same files, in the same list position; an absent one stays
    // absent. The red leg is the rooted spelling, which the validator refuses.
    [Fact]
    public void A_rooted_content_folder_is_staged_as_a_relative_copy() {
        using var files = new TemporaryDirectory(prefix: "puck-staging-content-folders-");

        files.WriteText(name: "elsewhere/cartridges/one.cgb", text: "one");
        files.WriteText(name: "elsewhere/cartridges/two.cgb", text: "two");
        var present = files.PathOf(name: "elsewhere/cartridges").Replace(newChar: '/', oldChar: '\\');
        var absent = files.PathOf(name: "elsewhere/absent").Replace(newChar: '/', oldChar: '\\');
        var world = ((JsonObject)JsonNode.Parse(json: $$"""
            {
              "schema": "{{WorldDefinition.SchemaVersion}}",
              "machines": [
                {
                  "name": "cabinet",
                  "engine": "gaming-brick",
                  "contentFolders": ["{{absent}}", "{{present}}"],
                  "configuration": {
                    "schema": "puck.gaming-brick.configuration.v1",
                    "model": "cgb",
                    "boot": "fast"
                  }
                }
              ]
            }
            """)!);

        Assert.True(
            condition: WorldStaging.TryWrite(
                catalog: CliWorldVocabulary.EnsureInstalled(),
                directory: files.PathOf(name: "staged"),
                name: "gallery",
                path: out var staged,
                reason: out var reason,
                sourceDirectory: files.PathOf(name: "source"),
                world: world
            ),
            userMessage: reason
        );

        var folders = JsonNode.Parse(utf8Json: File.ReadAllBytes(path: staged))!["machines"]![0]!["contentFolders"]!.AsArray();
        var stagedDirectory = Path.GetDirectoryName(path: staged)!;

        Assert.Equal(expected: ["content/gallery.world.json/0-0", "content/gallery.world.json/0-1"], actual: folders.Select(selector: static folder => folder!.GetValue<string>()));
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: stagedDirectory, path2: folders[0]!.GetValue<string>())));
        Assert.Equal(expected: "two", actual: File.ReadAllText(path: Path.Combine(path1: stagedDirectory, path2: folders[1]!.GetValue<string>(), path3: "two.cgb")));

        // Another world uses the same slot for different content. Neither its default nor its files may merge.
        files.WriteText(name: "elsewhere/other/folder.json", text: "other default");
        world["machines"]![0]!["contentFolders"] = new JsonArray(present, files.PathOf(name: "elsewhere/other").Replace(newChar: '/', oldChar: '\\'));
        Assert.True(condition: WorldStaging.TryWrite(world, "other", files.PathOf(name: "source"), stagedDirectory,
            CliWorldVocabulary.EnsureInstalled(), out var other, out reason), userMessage: reason);
        var otherFolders = JsonNode.Parse(File.ReadAllBytes(path: other))!["machines"]![0]!["contentFolders"]!.AsArray();

        Assert.NotEqual(folders[0]!.GetValue<string>(), otherFolders[0]!.GetValue<string>());
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: stagedDirectory, path2: folders[0]!.GetValue<string>())));
        Assert.False(condition: File.Exists(path: Path.Combine(path1: stagedDirectory, path2: folders[1]!.GetValue<string>(), path3: "folder.json")));
        Assert.Equal("other default", File.ReadAllText(path: Path.Combine(path1: stagedDirectory, path2: otherFolders[1]!.GetValue<string>(), path3: "folder.json")));

        // Restaging the same world with a now-absent source clears the old slot too.
        world["machines"]![0]!["contentFolders"] = new JsonArray(absent, absent);
        Assert.True(condition: WorldStaging.TryWrite(world, "other", files.PathOf(name: "source"), stagedDirectory,
            CliWorldVocabulary.EnsureInstalled(), out _, out reason), userMessage: reason);
        Assert.All(otherFolders, folder => Assert.False(condition: Directory.Exists(path: Path.Combine(path1: stagedDirectory, path2: folder!.GetValue<string>()))));
    }
    // THE LAW: a cabinet's content path resolves beside the staged document to the file it named beside its source. The
    // red leg is the path as authored, which names nothing beside the staged document.
    [Fact]
    public void A_staged_cabinets_content_resolves_to_the_file_beside_its_source() {
        using var files = new TemporaryDirectory(prefix: "puck-staging-machine-");
        const string Authored = "carts/game.cgb.cartridge.json";

        files.WriteText(name: $"source/{Authored}", text: "{}");

        var world = ((JsonObject)JsonNode.Parse(json: $$"""
            {
              "schema": "{{WorldDefinition.SchemaVersion}}",
              "machines": [
                {
                  "name": "cabinet",
                  "engine": "gaming-brick",
                  "configuration": {
                    "schema": "puck.gaming-brick.configuration.v1",
                    "model": "cgb",
                    "boot": "fast",
                    "content": { "path": "{{Authored}}" }
                  }
                }
              ]
            }
            """)!);

        Assert.True(
            condition: WorldStaging.TryWrite(
                catalog: CliWorldVocabulary.EnsureInstalled(),
                directory: files.PathOf(name: "staged/compositions"),
                name: "gallery",
                path: out var staged,
                reason: out var reason,
                sourceDirectory: files.PathOf(name: "source"),
                world: world
            ),
            userMessage: reason
        );

        var stagedDirectory = Path.GetDirectoryName(path: staged)!;
        var relocated = JsonNode.Parse(utf8Json: File.ReadAllBytes(path: staged))!["machines"]![0]!["configuration"]!["content"]!["path"]!.GetValue<string>();

        Assert.Equal(
            actual: Path.GetFullPath(path: Path.Combine(path1: stagedDirectory, path2: relocated)),
            expected: Path.GetFullPath(path: files.PathOf(name: $"source/{Authored}"))
        );
        Assert.False(condition: File.Exists(path: Path.Combine(path1: stagedDirectory, path2: Authored)));
    }
}
