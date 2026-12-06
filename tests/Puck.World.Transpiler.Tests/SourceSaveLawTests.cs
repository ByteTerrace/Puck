using System.Text.Json.Nodes;
using System.Text;
using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>Source saves change the authored row while retaining unrelated source and refusing expansion-owned rows.</summary>
public sealed class SourceSaveLawTests {
    private const string Source = (WorldSources.Header + """
        // Keep this heading and the spacing beneath it.
        let distance = 2

        template marker(id) {
            placement id { prototype: "post" }
        }

        placements {
          // The other row keeps its expression and this comment.
          placement "still" { prototype: "post" position [distance, 0, 0] yawDegrees: 0 scale: 1 }

          placement "moved" { prototype: "post" position [0, 0, 0] yawDegrees: 0 scale: 1 }
        }
        // Keep this tail.

        """);

    [Fact]
    public void ChangedPlacementRoundTripsAndEveryOtherByteRemains() {
        var compiled = WorldCompileSession.Shared.Compile(source: Source, cancellationToken: TestContext.Current.CancellationToken);
        var target = compiled.RequireJson().DeepClone().AsObject();

        target["placements"]!["rows"]![1]!["position"] = new JsonArray(4, 5, 6);

        Assert.True(condition: WorldSourceEdits.TryRewrite(source: Source, target: target, rewritten: out var saved, reason: out var reason), userMessage: reason);
        Assert.True(condition: JsonNode.DeepEquals(node1: target, node2: WorldCompileSession.Shared.Compile(source: saved, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));
        var origin = compiled.SourceMap.Snapshot()["/placements/rows/1"];

        Assert.StartsWith(expectedStartString: Source[..origin.Span.Offset], actualString: saved);
        Assert.EndsWith(expectedEndString: Source[(origin.Span.Offset + origin.Span.Length)..], actualString: saved);
    }
    [InlineData("for i in range(0, 1) { placement $\"loop-{i}\" { prototype: \"post\" } }", "compile-time for", "loop-0")]
    [InlineData("marker(id: \"templated\")", "template 'marker'", "templated")]
    [Theory]
    public void GeneratedPlacementRefusesByConstructAndName(string generated, string construct, string name) {
        var source = (((WorldSources.Header + "template marker(id) { placement id { prototype: \"post\" } }\nplacements { ") + generated) + " }\n");
        var target = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken).RequireJson().DeepClone().AsObject();

        target["placements"]!["rows"]![0]!["position"] = new JsonArray(1, 0, 0);

        Assert.False(condition: WorldSourceEdits.TryRewrite(source: source, target: target, rewritten: out var saved, reason: out var reason));
        Assert.Equal(actual: saved, expected: source);
        Assert.Contains(actualString: reason, expectedSubstring: construct);
        Assert.Contains(actualString: reason, expectedSubstring: name);
        Assert.Contains(actualString: reason, expectedSubstring: "JSON delta");
    }
    [Fact]
    public void DuplicateRequiresAnAuthoredNameBeforeSave() {
        var target = WorldCompileSession.Shared.Compile(source: Source, cancellationToken: TestContext.Current.CancellationToken).RequireJson().DeepClone().AsObject();
        var rows = target["placements"]!["rows"]!.AsArray();
        var duplicate = rows[1]!.DeepClone();

        duplicate["id"] = "moved$duplicate";
        rows.Add(item: duplicate);

        Assert.False(condition: WorldSourceEdits.TryRewrite(source: Source, target: target, rewritten: out var unchanged, reason: out var reason));
        Assert.Equal(actual: unchanged, expected: Source);
        Assert.Contains(actualString: reason, expectedSubstring: "moved$duplicate");
        Assert.Contains(actualString: reason, expectedSubstring: "rename");

        duplicate["id"] = "copy";
        Assert.True(condition: WorldSourceEdits.TryRewrite(source: Source, target: target, rewritten: out var saved, reason: out reason), userMessage: reason);
        Assert.Contains(actualString: saved, expectedSubstring: "placement \"still\" { prototype: \"post\" position [distance, 0, 0] yawDegrees: 0 scale: 1 }");
        Assert.True(condition: JsonNode.DeepEquals(node1: target, node2: WorldCompileSession.Shared.Compile(source: saved, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));
    }
    [Fact]
    public void RemovingOneRowRetainsTheSurvivorsOriginalExpression() {
        var target = WorldCompileSession.Shared.Compile(source: Source, cancellationToken: TestContext.Current.CancellationToken).RequireJson().DeepClone().AsObject();

        target["placements"]!["rows"]!.AsArray().RemoveAt(index: 1);

        Assert.True(condition: WorldSourceEdits.TryRewrite(source: Source, target: target, rewritten: out var saved, reason: out var reason), userMessage: reason);
        Assert.Contains(actualString: saved, expectedSubstring: "position [distance, 0, 0]");
        Assert.Contains(actualString: saved, expectedSubstring: "// Keep this tail.");
        Assert.True(condition: JsonNode.DeepEquals(node1: target, node2: WorldCompileSession.Shared.Compile(source: saved, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));
    }
    [InlineData("marker(id: \"templated\")")]
    [InlineData("for i in range(0, 2) { placement $\"loop-{i}\" { prototype: \"post\" } }")]
    [Theory]
    public void RemovingAnAuthoredRowDoesNotRewriteUntouchedGeneratedRows(string generated) {
        var source = (((WorldSources.Header + "template marker(id) { placement id { prototype: \"post\" } }\nplacements {\nplacement \"authored\" { prototype: \"post\" }\n") + generated) + "\n}\n");
        var compiled = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken);
        var target = compiled.RequireJson().DeepClone().AsObject();

        target["placements"]!["rows"]!.AsArray().RemoveAt(index: 0);
        Assert.True(condition: WorldSourceEdits.TryRewrite(source: source, target: target, rewritten: out var saved, reason: out var reason), userMessage: reason);
        var span = compiled.SourceMap.Snapshot()["/placements/rows/0"].Span;

        // The removed row stood alone on its line, which goes with it.
        Assert.Equal(expected: source.Remove(startIndex: span.Offset, count: (span.Length + 1)), actual: saved);
        Assert.True(condition: JsonNode.DeepEquals(node1: target, node2: WorldCompileSession.Shared.Compile(source: saved, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));
    }
    [Fact]
    public void NewSectionRetainsTheExistingSourceExactly() {
        var source = (WorldSources.Header + "// An unrelated constant.\nlet retained = 3\n");
        var target = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken).RequireJson().DeepClone().AsObject();

        target["state"] = WorldSources.LowerClean(body: "state { world { slot score = 1 } }")["state"]!.DeepClone();

        Assert.True(condition: WorldSourceEdits.TryRewrite(source: source, target: target, rewritten: out var saved, reason: out var reason), userMessage: reason);
        Assert.StartsWith(actualString: saved, expectedStartString: source);
        Assert.True(condition: JsonNode.DeepEquals(node1: target, node2: WorldCompileSession.Shared.Compile(source: saved, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));
    }
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [Theory]
    public void SavedSnapshotRecomposesWithoutCanonicalizingOtherRows(bool basis, bool bom) {
        using var files = new TemporaryDirectory();

        _ = files.WriteText(name: "base.puck", text: (WorldSources.Header + "state { world { slot inherited = 1 } }\n"));
        var source = (basis ? Source.Replace(comparisonType: StringComparison.Ordinal, newValue: (WorldSources.Header + "import \"base\" defaults\n"), oldValue: WorldSources.Header) : Source);
        var sourceBytes = Encoding.UTF8.GetBytes(s: source);
        var path = files.WriteBytes(name: "world.puck", bytes: (bom ? [.. Encoding.UTF8.Preamble, .. sourceBytes] : sourceBytes));
        var compiled = WorldCompileSession.Shared.Compile(source: source, sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);
        var target = compiled.RequireJson().DeepClone().AsObject();

        target["placements"]!["rows"]![1]!["position"] = new JsonArray(7, 8, 9);
        Assert.True(condition: WorldCompileSession.Shared.TryReadAuthored(path: path, document: Encoding.UTF8.GetBytes(s: target.ToJsonString()), authored: out var live, reason: out var reason), userMessage: reason);

        Assert.True(condition: WorldSourceSave.TrySave(definition: live!, path: path, bytesWritten: out var written, reason: out reason), userMessage: reason);

        Assert.Equal(expected: new FileInfo(fileName: path).Length, actual: written);
        Assert.Equal(expected: bom, actual: File.ReadAllBytes(path: path).AsSpan().StartsWith(value: Encoding.UTF8.Preamble));
        var saved = File.ReadAllText(path: path);
        var origin = compiled.SourceMap.Snapshot()["/placements/rows/1"].Span;

        Assert.StartsWith(expectedStartString: source[..origin.Offset], actualString: saved);
        Assert.EndsWith(expectedEndString: source[(origin.Offset + origin.Length)..], actualString: saved);
        var recompiled = WorldCompileSession.Shared.Compile(source: saved, sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: WorldCompileSession.Shared.TryReadAuthored(path: path, document: Encoding.UTF8.GetBytes(s: recompiled.RequireJson().ToJsonString()), authored: out var reloaded, reason: out reason), userMessage: reason);
        Assert.Equal(expected: WorldDefinitionSerialization.Serialize(definition: live!), actual: WorldDefinitionSerialization.Serialize(definition: reloaded!));
    }
    [InlineData(0, "0.2", "0.3")]
    [InlineData(1, "0.8", "0.9")]
    [Theory]
    public void Saving_an_appended_array_leaf_keeps_both_authored_property_spans(int row, string before, string after) {
        var source = (WorldSources.Header + """
            views {
              // First authored array stays separate.
              post [ { name: a, package: "sdf.film-grain", config { strength: 0.2 } } ]
              // The appended row owns a different nested value span.
              post [ { name: b, package: "sdf.film-grain", config { strength: 0.8 } } ]
            }
            """);
        var target = WorldCompileSession.Shared.Compile(source: source, cancellationToken: TestContext.Current.CancellationToken).RequireJson().DeepClone().AsObject();

        target["views"]!["post"]![row]!["config"]!["strength"] = double.Parse(after, System.Globalization.CultureInfo.InvariantCulture);
        Assert.True(condition: WorldSourceEdits.TryRewrite(source: source, target: target, rewritten: out var saved, reason: out var reason), userMessage: reason);
        Assert.Equal(source.Replace(comparisonType: StringComparison.Ordinal, newValue: after, oldValue: before), saved);
    }
    [Fact]
    public void TopLevelRowsAppendInOrderAndReplaceRemovedTailWithoutContainerBlock() {
        const string MaterialsSource = (WorldSources.Header + """
            material "stone" { albedo [0.2, 0.2, 0.2] roughness: 0.8 }
            material "wood" { albedo [0.5, 0.3, 0.1] roughness: 0.6 }
            // Keep this tail.
            """);
        var baseline = WorldCompileSession.Shared.Compile(source: MaterialsSource, cancellationToken: TestContext.Current.CancellationToken).RequireJson();
        var gold = baseline["materials"]![0]!.DeepClone().AsObject();

        gold["name"] = "gold";
        gold["roughness"] = 0.1;

        var appendedOnly = baseline.DeepClone().AsObject();

        appendedOnly["materials"]!.AsArray().Add(item: gold.DeepClone());
        Assert.True(condition: WorldSourceEdits.TryRewrite(source: MaterialsSource, target: appendedOnly, rewritten: out var savedAppended, reason: out var reason), userMessage: reason);
        Assert.True(condition: JsonNode.DeepEquals(node1: appendedOnly, node2: WorldCompileSession.Shared.Compile(source: savedAppended, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));

        var modifiedAndAppended = baseline.DeepClone().AsObject();

        modifiedAndAppended["materials"]![0]!["roughness"] = 0.4;
        modifiedAndAppended["materials"]!.AsArray().Add(item: gold.DeepClone());
        Assert.True(condition: WorldSourceEdits.TryRewrite(source: MaterialsSource, target: modifiedAndAppended, rewritten: out var savedModified, reason: out reason), userMessage: reason);
        Assert.True(condition: JsonNode.DeepEquals(node1: modifiedAndAppended, node2: WorldCompileSession.Shared.Compile(source: savedModified, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));

        var removedTailAndAppended = baseline.DeepClone().AsObject();

        removedTailAndAppended["materials"]!.AsArray().RemoveAt(index: 1);
        removedTailAndAppended["materials"]!.AsArray().Add(item: gold.DeepClone());
        Assert.True(condition: WorldSourceEdits.TryRewrite(source: MaterialsSource, target: removedTailAndAppended, rewritten: out var savedReplaced, reason: out reason), userMessage: reason);
        Assert.True(condition: JsonNode.DeepEquals(node1: removedTailAndAppended, node2: WorldCompileSession.Shared.Compile(source: savedReplaced, cancellationToken: TestContext.Current.CancellationToken).RequireJson()));
    }
}
