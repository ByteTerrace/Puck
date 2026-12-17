using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Cli.Azure;
using Puck.Testing;
using Puck.World;
using Puck.World.Server;
using Xunit;

namespace Puck.Cli.Release.Tests;

// Synthetic package layouts and digest inputs exercise both image stores without publishing an image.
public sealed class WorldReleaseOfficialPackageTests {
    internal static byte[] DeferredDrawDefinition() {
        const string Json = """
            {"schema":"puck.world.definition.v1","host":{"width":320,"height":200},
             "state":{"world":[{"name":"cadence","kind":"Fixed","cells":[],
                "draw":{"generator":{"source":"UniformRange","rangeMin":65536,"rangeMax":131072},"timing":"Boot"}}]},
             "prototypes":[{"id":"actor","document":{"schema":"puck.creation.v2","name":"actor","shapes":[],
                "drivers":[{"name":"stride","signal":"planarTravel","cadence":"state.cadence"}]}}]}
            """;
        var tree = JsonNode.Parse(Json)!;

        tree["host"] = JsonNode.Parse(WorldDefinitionSerialization.Serialize(definition: new WorldDefinition(HostRaw: WorldHostDefaults.Absent with { Width = 320, Height = 200 })))!["host"]!.DeepClone();
        Assert.True(
            condition: WorldDefinitionLoader.TryReadPublishable(
                definition: out var definition,
                json: tree.ToJsonString(),
                reason: out var reason,
                sourceName: "draw fixture"
            ),
            userMessage: reason
        );
        var bytes = WorldDefinitionSerialization.Serialize(definition: definition);

        Assert.Throws<InvalidDataException>(testCode: () => WorldDefinitionSerialization.Deserialize(utf8Json: bytes));
        return bytes;
    }

    /// <summary>LAW: a neighbour in a sibling package (a moon beside the world it circles, `../moon/moon`) is composed
    /// beside the primary, its own asset paths rebased to resolve from there, since no reference leaves the authored worlds
    /// directory the packages stand in. Before, the hosted composition bounded references by the primary's own package
    /// directory and refused the debug world, which links the moon package, so the self-update canary could not prepare
    /// its payload.</summary>
    [Fact]
    public void HostedCompositionTakesANeighbourFromASiblingPackage() {
        using var temporary = new TemporaryDirectory(prefix: "puck-hosted-sibling-");
        var debug = Directory.CreateDirectory(path: Path.Combine(path1: temporary.RootPath, path2: "worlds", path3: "debug"));
        var moon = Directory.CreateDirectory(path: Path.Combine(path1: temporary.RootPath, path2: "worlds", path3: "moon"));
        var output = Path.Combine(path1: temporary.RootPath, path2: "output");
        var primary = JsonNode.Parse(WorldDefinitionSerialization.Serialize(definition: new WorldDefinition()))!;
        var neighbour = JsonNode.Parse(WorldDefinitionSerialization.Serialize(definition: new WorldDefinition()))!;

        File.WriteAllText(Path.Combine(path1: debug.FullName, path2: "manifest.json"), """{"schema":"puck.asset-package.v1","id":"debug","name":"Debug","entry":"primary"}""");
        File.WriteAllText(Path.Combine(path1: moon.FullName, path2: "manifest.json"), """{"schema":"puck.asset-package.v1","id":"moon","name":"Moon","entry":"moon"}""");
        primary["references"] = JsonNode.Parse("""[{"name":"moon","document":"../moon/moon"}]""");
        File.WriteAllText(Path.Combine(path1: debug.FullName, path2: "primary.world.json"), primary.ToJsonString());
        neighbour["machines"] = JsonNode.Parse("""
            [{"name":"console","engine":"gaming-brick","running":false,"configuration":{
              "schema":"puck.gaming-brick.configuration.v1","model":"cgb","content":{"path":"cartridges/game.cgb"}}}]
            """);
        File.WriteAllText(Path.Combine(path1: moon.FullName, path2: "moon.world.json"), neighbour.ToJsonString());

        Assert.Equal(expected: 0, actual: Puck.Cli.Assemble.WorldAssembly.AssembleHosted(entry: Path.Combine(path1: debug.FullName, path2: "primary.world.json"), folder: output));
        Assert.Equal(
            expected: "../moon/cartridges/game.cgb",
            actual: JsonNode.Parse(File.ReadAllText(path: Path.Combine(path1: output, path2: "moon.world.json")))!["machines"]![0]!["configuration"]!["content"]!["path"]!.GetValue<string>()
        );
        Assert.Equal(
            expected: "moon",
            actual: JsonNode.Parse(File.ReadAllText(path: Path.Combine(path1: output, path2: "primary.world.json")))!["references"]![0]!["document"]!.GetValue<string>()
        );
    }
    [Fact]
    public void HostedCompositionRebasesNestedMachineAssetsWithoutPinningTheBuildDirectory() {
        using var temporary = new TemporaryDirectory(prefix: "puck-hosted-origins-");

        var source = Directory.CreateDirectory(path: Path.Combine(
            path1: temporary.RootPath,
            path2: "worlds"
        ));
        var nested = Directory.CreateDirectory(path: Path.Combine(
            path1: source.FullName,
            path2: "nested"
        ));
        var output = Path.Combine(
            path1: temporary.RootPath,
            path2: "output"
        );
        var primary = JsonNode.Parse(WorldDefinitionSerialization.Serialize(definition: new WorldDefinition()))!;

        primary["references"] = JsonNode.Parse("""[{"name":"child","document":"nested/child"}]""");
        File.WriteAllText(
            Path.Combine(
                path1: source.FullName,
                path2: "primary.world.json"
            ),
            primary.ToJsonString()
        );
        var child = JsonNode.Parse(WorldDefinitionSerialization.Serialize(definition: new WorldDefinition()))!;

        child["machines"] = JsonNode.Parse("""
            [{"name":"console","engine":"gaming-brick","running":false,"configuration":{
              "schema":"puck.gaming-brick.configuration.v1","model":"cgb","content":{"path":"../../cartridges/game.cgb"}}}]
            """);
        File.WriteAllText(
            Path.Combine(
                path1: nested.FullName,
                path2: "child.world.json"
            ),
            child.ToJsonString()
        );
        Assert.Equal(
            0,
            Puck.Cli.Assemble.WorldAssembly.AssembleHosted(entry: Path.Combine(path1: source.FullName, path2: "primary.world.json"), folder: output)
        );
        var published = File.ReadAllText(path: Path.Combine(
            path1: output,
            path2: "child.world.json"
        ));

        Assert.Equal(
            "../cartridges/game.cgb",
            JsonNode.Parse(published)!["machines"]![0]!["configuration"]!["content"]!["path"]!.GetValue<string>()
        );
        Assert.DoesNotContain(
            temporary.RootPath,
            published
        );
        Assert.Equal(
            child.ToJsonString(),
            File.ReadAllText(path: Path.Combine(
                path1: nested.FullName,
                path2: "child.world.json"
            ))
        );
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void OfficialPreparationPinsEveryCohostedWorldAndBindsThePrimaryBeforeHashing(bool deferredDraw) {
        using var temporary = new TemporaryDirectory(prefix: "puck-official-package-");

        var source = Path.Combine(
            path1: temporary.RootPath,
            path2: "source"
        );
        var output = Path.Combine(
            path1: temporary.RootPath,
            path2: "package"
        );

        Directory.CreateDirectory(path: source);
        var original = (deferredDraw
            ? DeferredDrawDefinition()
            : WorldDefinitionSerialization.Serialize(definition: new WorldDefinition(HostRaw: WorldHostDefaults.Absent with { Width = 320, Height = 200 }))
        );

        foreach (var world in new[] { "amber", "plum" }) {
            File.WriteAllBytes(
                Path.Combine(
                    path1: source,
                    path2: (world + ".world.json")
                ),
                original
            );
        }
        var owner = Guid.NewGuid();
        var outputs = new JsonObject {
            ["worldSiloOwner"] = new JsonObject { ["value"] = owner.ToString(format: "D") },
            ["worldSiloConfiguration"] = new JsonObject {
                ["value"] = new JsonObject {
                    ["worldName"] = "amber",
                    ["port"] = 4433,
                    ["dns"] = new JsonObject { ["recordName"] = "world", ["zoneName"] = "example.com" },
                },
            },
        };
        var image = ("sha256/" + new string(
            c: 'b',
            count: 64
        ));

        AzureCommand.PrepareOfficialWorldReleasePackage(
            outputs,
            new string(
                c: 'a',
                count: 40
            ),
            image,
            source,
            source,
            output
        );
        var first = File.ReadAllBytes(path: Path.Combine(
            path1: output,
            path2: "release.json"
        ));
        var manifest = JsonSerializer.Deserialize<WorldReleaseManifest>(first)!;

        Assert.Equal(
            WorldReleaseManifest.CurrentCoordinatorContract,
            manifest.CoordinatorContract
        );
        Assert.True(
            condition: WorldReleaseManifest.TryVerify(
                manifest: manifest,
                packageDirectory: output,
                reason: out var reason
            ),
            userMessage: reason
        );
        Assert.Equal(
            new[] { $"{owner:D}/amber", $"{owner:D}/plum" },
            manifest.Definitions.Keys.Order(comparer: StringComparer.Ordinal)
        );
        var primary = JsonNode.Parse(File.ReadAllBytes(path: Path.Combine(
            path1: output,
            path2: "amber.world.json"
        )))!;

        Assert.Equal(
            "world.example.com:4433",
            primary["host"]!["authority"]!.GetValue<string>()
        );
        Assert.Equal(
            $"{AzureCommand.DeploymentListenAddress}:4433",
            primary["host"]!["listen"]!.GetValue<string>()
        );
        Assert.Equal(
            original,
            File.ReadAllBytes(path: Path.Combine(
                path1: source,
                path2: "amber.world.json"
            ))
        );
        AzureCommand.PrepareOfficialWorldReleasePackage(
            outputs,
            new string(
                c: 'a',
                count: 40
            ),
            image,
            source,
            source,
            output
        );
        Assert.Equal(
            first,
            File.ReadAllBytes(path: Path.Combine(
                path1: output,
                path2: "release.json"
            ))
        );
        File.Delete(path: Path.Combine(
            path1: source,
            path2: "amber.world.json"
        ));
        Assert.Throws<InvalidDataException>(testCode: () => AzureCommand.PrepareOfficialWorldReleasePackage(
            outputs,
            new string(
                c: 'a',
                count: 40
            ),
            image,
            source,
            source,
            output
        ));
        Assert.Equal(
            first,
            File.ReadAllBytes(path: Path.Combine(
                path1: output,
                path2: "release.json"
            ))
        );
    }
    [Fact]
    public void PublishedCommitReuseChecksTheIdentityExposedByEachDockerStore() {
        var index = ("sha256:" + new string(
            c: 'a',
            count: 64
        ));
        var config = ("sha256:" + new string(
            c: 'b',
            count: 64
        ));
        var modern = new JsonObject { ["Id"] = index, ["Descriptor"] = new JsonObject { ["digest"] = index } };

        Assert.True(condition: AzureCommand.MatchesPublishedContainer(
            index,
            modern,
            new JsonObject { ["manifests"] = new JsonArray() }
        ));
        Assert.False(condition: AzureCommand.MatchesPublishedContainer(
            config,
            modern,
            new JsonObject { ["config"] = new JsonObject { ["digest"] = index } }
        ));
        var classic = new JsonObject { ["Id"] = config };

        Assert.True(condition: AzureCommand.MatchesPublishedContainer(
            index,
            classic,
            new JsonObject { ["config"] = new JsonObject { ["digest"] = config } }
        ));
        Assert.False(condition: AzureCommand.MatchesPublishedContainer(
            index,
            classic,
            new JsonObject { ["config"] = new JsonObject { ["digest"] = index } }
        ));
        Assert.False(condition: AzureCommand.MatchesPublishedContainer(
            index,
            classic,
            new JsonObject { ["manifests"] = new JsonArray() }
        ));
    }
}
