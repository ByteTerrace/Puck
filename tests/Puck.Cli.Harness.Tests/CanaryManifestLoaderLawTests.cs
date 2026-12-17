using Puck.Cli.Canary;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Harness.Tests;

/// <summary>
/// Proves <see cref="CanaryManifestLoader"/> against a synthetic repository tree — no dependency on the real
/// <c>tests/Puck.World.Canaries</c> corpus. One good manifest and one orphan directory (no <c>canary.json</c>) sit side by
/// side: loading the good directory as a <c>puck test</c> path succeeds, and discovering the whole canary tree, as
/// <c>puck affected</c> does, refuses on the orphan alone. Headless legs admit up to 90 seconds of simulation work while
/// windowed legs retain their 60-second ceiling, and every member of a shape the harness no longer runs is refused.
/// </summary>
public sealed class CanaryManifestLoaderLawTests : IDisposable {
    private readonly TemporaryDirectory m_directory = new(bestEffortDelete: true, prefix: "puck-cli-tests-canary-loader-");

    public CanaryManifestLoaderLawTests() {
        Directory.CreateDirectory(path: GoodDirectory);
        Directory.CreateDirectory(path: Path.Combine(path1: m_directory.RootPath, path2: "tests/Puck.World.Canaries/orphan-one"));
        File.WriteAllText(path: Path.Combine(path1: GoodDirectory, path2: "positive-world.json"), contents: "{}");
        File.WriteAllText(path: Path.Combine(path1: GoodDirectory, path2: "discriminating-world.json"), contents: "{}");
        File.WriteAllText(path: Path.Combine(path1: GoodDirectory, path2: "positive.script.txt"), contents: "wire.errors\n");
        File.WriteAllText(path: Path.Combine(path1: GoodDirectory, path2: "discriminating.script.txt"), contents: "wire.errors\n");
        // world is resolved against the REPOSITORY root, not the canary directory — script is resolved against the
        // canary directory itself (CanaryManifestLoader.ReadLeg's own basePath split).
        Write(manifest: LegManifest());
    }

    private string GoodDirectory => Path.Combine(path1: m_directory.RootPath, path2: "tests/Puck.World.Canaries/good-one");

    private static string LegManifest(string id = "good-one", string relaunch = "", string root = "") =>
        $$"""
        {
          "id": "{{id}}",
          "title": "a synthetic manifest for the loader's own laws",
          "binding": "a synthetic manifest for the loader's own laws",
          "bootShape": "headless",
          "requirements": [],
          "timeoutSeconds": 10,{{root}}
          "positive": {
            "world": "tests/Puck.World.Canaries/good-one/positive-world.json",
            "script": "positive.script.txt",
            "commands": [ { "verb": "wire.errors", "occurrence": 1, "outcome": "accepted" } ],{{relaunch}}
            "expect": [ { "type": "line", "name": "clean-wire", "stream": "stdout", "match": "contains", "text": "[wire.errors: 0 rejected]", "present": true } ]
          },
          "discriminating": {
            "world": "tests/Puck.World.Canaries/good-one/discriminating-world.json",
            "script": "discriminating.script.txt",
            "commands": [ { "verb": "wire.errors", "occurrence": 1, "outcome": "accepted" } ],
            "expect": [ { "type": "line", "name": "clean-wire", "stream": "stdout", "match": "contains", "text": "[wire.errors: 0 rejected]", "present": true } ]
          }
        }
        """;
    private void Write(string manifest) => File.WriteAllText(path: Path.Combine(path1: GoodDirectory, path2: "canary.json"), contents: manifest);
    private (bool Loaded, CanaryManifest? Manifest, string Error) Load() {
        var loaded = CanaryManifestLoader.TryLoad(directory: GoodDirectory, error: out var error, manifest: out var manifest, repositoryRoot: m_directory.RootPath);

        return (loaded, manifest, error);
    }

    public void Dispose() => m_directory.Dispose();
    [InlineData("", false)]
    [InlineData("\n\"exclusive\": true,", true)]
    [InlineData("\n\"exclusive\": false,", null)]
    [InlineData("\n\"exclusive\": \"yes\",", null)]
    [Theory]
    public void AnExclusiveProofSaysSoAndEveryOtherLeavesTheMemberOut(string member, bool? exclusive) {
        Write(manifest: LegManifest(root: member));
        var (loaded, manifest, error) = Load();

        Assert.Equal(expected: exclusive.HasValue, actual: loaded);
        if (exclusive is { } expected) {
            Assert.Equal(expected: expected, actual: manifest!.Exclusive);
        } else {
            Assert.Contains(actualString: error, expectedSubstring: "exclusive must be true when present");
        }
    }
    [Theory]
    [InlineData("""["only"]""", false)]
    [InlineData("""["first","second"]""", true)]
    public void AnOrderNeedsAtLeastTwoLines(string lines, bool valid) {
        var manifest = System.Text.Json.Nodes.JsonNode.Parse(json: LegManifest())!;
        manifest["positive"]!["expect"]![0] = System.Text.Json.Nodes.JsonNode.Parse(json: $$"""
            { "type": "lines", "name": "ordered", "stream": "stdout", "match": "exact", "lines": {{lines}} }
            """);
        Write(manifest: manifest.ToJsonString());
        var (loaded, _, error) = Load();

        Assert.True(condition: (valid == loaded), userMessage: error);
        if (!valid) { Assert.Contains(expectedSubstring: "lines", actualString: error); }
    }
    // A member of another JSON type is refused by name like a missing one, never left to fail inside the reader.
    [InlineData("\"requirements\": []", "\"requirements\": \"none\"")]
    [InlineData("\"requirements\": [],", "")]
    [Theory]
    public void ARequiredArrayIsRefusedWhenItIsMissingOrAnotherType(string original, string replacement) {
        Write(manifest: ReplaceFirst(original: original, replacement: replacement, text: LegManifest()));
        var (loaded, _, error) = Load();

        Assert.False(condition: loaded);
        Assert.Contains(actualString: error, expectedSubstring: "requirements is required and must be an array");
    }
    [InlineData("title")]
    [InlineData("binding")]
    [Theory]
    public void AStrictLoadStillRefusesInvalidProse(string field) {
        Write(manifest: LegManifest().Replace(comparisonType: StringComparison.Ordinal, newValue: $"\"{field}\": \"\"", oldValue: $"\"{field}\": \"a synthetic manifest for the loader's own laws\""));
        var (loaded, _, error) = Load();

        Assert.False(condition: loaded);
        Assert.Contains(actualString: error, expectedSubstring: field);
    }
    [Fact]
    public void ACanaryIsNamedByItsDirectory() {
        Write(manifest: LegManifest(id: "other-one"));
        var (loaded, _, error) = Load();

        Assert.False(condition: loaded);
        Assert.Contains(actualString: error, expectedSubstring: "does not match its directory name 'good-one'");
    }
    [InlineData("headless", 0, false, 90)]
    [InlineData("headless", 1, true, 90)]
    [InlineData("headless", 61, true, 90)]
    [InlineData("headless", 90, true, 90)]
    [InlineData("headless", 91, false, 90)]
    [InlineData("windowed", 60, true, 60)]
    [InlineData("windowed", 61, false, 60)]
    [InlineData("stub", 60, true, 60)]
    [Theory]
    public void AHeadlessLegHasABoundedSimulationBudgetWithoutWideningTheGpuBudget(string bootShape, int seconds, bool accepted, int ceiling) {
        Write(manifest: LegManifest().Replace(newValue: $"\"bootShape\": \"{bootShape}\"", oldValue: "\"bootShape\": \"headless\"").Replace(newValue: $"\"timeoutSeconds\": {seconds}", oldValue: "\"timeoutSeconds\": 10"));
        var (loaded, manifest, error) = Load();

        Assert.Equal(actual: loaded, expected: accepted);
        if (accepted) {
            Assert.Equal(expected: seconds, actual: manifest!.TimeoutSeconds);
        } else {
            Assert.Contains(actualString: error, expectedSubstring: $"timeoutSeconds must be in 1..{ceiling}");
        }
    }
    // The shapes the harness no longer runs: an offscreen boot and its backends, a federated mesh or companion authority,
    // a prepared shader package with the compiler hidden, and the image and audio observations. Each is refused by name,
    // so a manifest written for one never loads as a proof that silently checks less.
    [InlineData("\"bootShape\": \"headless\"", "\"bootShape\": \"offscreen\"", "bootShape 'offscreen' is invalid")]
    [InlineData("\"requirements\": []", "\"requirements\": [],\n  \"backends\": [\"vulkan\", \"directx\"]", "backends")]
    [InlineData("\"requirements\": []", "\"requirements\": [\"audio-output\"]", "requirement 'audio-output' is invalid")]
    [InlineData("\"script\": \"positive.script.txt\",", "\"script\": \"positive.script.txt\", \"authorityWorld\": \"tests/Puck.World.Canaries/good-one/discriminating-world.json\",", "authorityWorld")]
    [InlineData("\"script\": \"positive.script.txt\",", "\"script\": \"positive.script.txt\", \"authorities\": [],", "authorities")]
    [InlineData("\"script\": \"positive.script.txt\",", "\"script\": \"positive.script.txt\", \"package\": { \"source\": \"positive.script.txt\", \"output\": \"tint\" },", "package")]
    [InlineData("\"script\": \"positive.script.txt\",", "\"script\": \"positive.script.txt\", \"hideShaderCompiler\": true,", "hideShaderCompiler")]
    [InlineData("\"type\": \"line\", \"name\": \"clean-wire\"", "\"type\": \"framesAgree\", \"name\": \"clean-wire\"", "type 'framesAgree' is invalid")]
    [InlineData("\"type\": \"line\", \"name\": \"clean-wire\"", "\"type\": \"imageRegion\", \"name\": \"clean-wire\"", "type 'imageRegion' is invalid")]
    [Theory]
    public void AShapeTheHarnessNoLongerRunsIsRefusedByName(string original, string replacement, string refusal) {
        var manifest = LegManifest();

        Assert.Contains(actualString: manifest, expectedSubstring: original);
        Write(manifest: ReplaceFirst(original: original, replacement: replacement, text: manifest));
        var (loaded, _, error) = Load();

        Assert.False(condition: loaded);
        Assert.Contains(actualString: error, expectedSubstring: refusal);
    }

    private static string ReplaceFirst(string text, string original, string replacement) {
        var index = text.IndexOf(comparisonType: StringComparison.Ordinal, value: original);

        return ((text[..index] + replacement) + text[(index + original.Length)..]);
    }

    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("null", null)]
    [InlineData("1", null)]
    [Theory]
    public void AScheduledLegIsAnExplicitBooleanAndOrdinaryLegsStayUnarmed(string spelling, bool? armed) {
        Write(manifest: LegManifest(relaunch: $"\n\"runSchedule\": {spelling},"));
        var (loaded, manifest, error) = Load();

        Assert.Equal(expected: armed.HasValue, actual: loaded);
        if (armed is { } expected) {
            Assert.Equal(expected: expected, actual: manifest!.Positive.RunSchedule);
            Assert.False(condition: manifest.Discriminating.RunSchedule);
        } else {
            Assert.Contains(actualString: error, expectedSubstring: "runSchedule must be true or false");
        }
    }
    [Fact]
    public void AScheduledRelaunchCanReadARepositoryFixture() {
        Write(manifest: LegManifest(relaunch: """
            "runSchedule": true,
            "relaunch": { "sourceWorld": "tests/Puck.World.Canaries/good-one/discriminating-world.json", "script": "positive.script.txt", "commands": [ { "verb": "wire.errors", "occurrence": 1, "outcome": "accepted" } ] },
            """));
        var (loaded, manifest, error) = Load();

        Assert.True(condition: loaded, userMessage: error);
        Assert.True(condition: manifest!.Positive.RunSchedule);
        Assert.Equal(expected: Path.GetFullPath(path: Path.Combine(path1: GoodDirectory, path2: "discriminating-world.json")).Replace(newChar: '/', oldChar: '\\'),
            actual: manifest.Positive.Relaunch!.WorldSourcePath!.Replace(newChar: '/', oldChar: '\\'));
        Assert.Null(@object: manifest.Positive.Relaunch!.WorldFileName);
    }
    // A relaunch names the document the first boot writes by its bare file name in the run directory, or names none and
    // boots the leg's own world again; a path, which could reach outside that directory, is refused by name.
    [InlineData("saved.world.json", true)]
    [InlineData(null, true)]
    [InlineData("../saved.world.json", false)]
    [InlineData("nested/saved.world.json", false)]
    [InlineData("saved.world.json", true, true)]
    [InlineData(null, true, true)]
    [Theory]
    public void ARelaunchBootsABareNamedSavedDocumentOrItsOwnWorld(string? world, bool loads, bool scheduled = false) {
        Write(manifest: LegManifest(relaunch: $$"""

            "runSchedule": {{(scheduled ? "true" : "false")}},
            "relaunch": { {{((world is null) ? string.Empty : $"\"world\": \"{world}\", ")}}"script": "positive.script.txt", "commands": [ { "verb": "wire.errors", "occurrence": 1, "outcome": "accepted" } ] },
            """));
        var (loaded, manifest, error) = Load();

        Assert.Equal(actual: loaded, expected: loads);
        if (loads) {
            Assert.Equal(actual: manifest!.Positive.Relaunch?.WorldFileName, expected: world);
            Assert.Null(@object: manifest.Discriminating.Relaunch);
        } else {
            Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: "must be a bare file name");
        }
    }
    // A declared fixture may sit in a subdirectory of its canary, a tree a script names by directory; a file there the
    // manifest does not declare, or a directory holding no file, is refused by name.
    [InlineData("tree/passes/kernel.hlsl", null, null)]
    [InlineData("tree/passes/kernel.hlsl", "tree/passes/extra.hlsl", "orphan file 'tree/passes/extra.hlsl'")]
    [InlineData("tree/passes/kernel.hlsl", "empty/", "holds no file")]
    [Theory]
    public void AFixtureTreeHoldsOnlyDeclaredFixtures(string fixture, string? extra, string? refusal) {
        foreach (var path in ((string?[])[fixture, extra]).OfType<string>()) {
            var full = Path.Combine(path1: GoodDirectory, path2: path);

            if (path.EndsWith(value: '/')) {
                Directory.CreateDirectory(path: full);
            } else {
                Directory.CreateDirectory(path: Path.GetDirectoryName(path: full)!);
                File.WriteAllText(contents: "// fixture", path: full);
            }
        }

        Write(manifest: LegManifest().Replace(comparisonType: StringComparison.Ordinal, newValue: $"\"timeoutSeconds\": 10,\n  \"fixtures\": [\"{fixture}\"],", oldValue: "\"timeoutSeconds\": 10,"));
        var (loaded, _, error) = Load();

        Assert.Equal(actual: loaded, expected: (refusal is null));
        if (refusal is not null) {
            Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: refusal);
        }
    }
    [Fact]
    public void DiscoveryRefusesTheWholeCanaryTreeOnTheOrphanAlone() {
        var loaded = CanaryManifestLoader.TryLoadAll(error: out var error, manifests: out _, repositoryRoot: m_directory.RootPath);

        Assert.False(condition: loaded);
        Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: "orphan-one");
        Assert.Contains(actualString: error, comparisonType: StringComparison.Ordinal, expectedSubstring: "no canary.json");
    }
    [Fact]
    public void DiscoveryLoadsEveryCanaryOnceTheTreeHoldsOnlyCanaries() {
        Directory.Delete(path: Path.Combine(path1: m_directory.RootPath, path2: "tests/Puck.World.Canaries/orphan-one"));

        Assert.True(condition: CanaryManifestLoader.TryLoadAll(error: out var error, manifests: out var manifests, repositoryRoot: m_directory.RootPath), userMessage: error);
        Assert.Equal(expected: "good-one", actual: Assert.Single(collection: manifests).Id);
    }
}
