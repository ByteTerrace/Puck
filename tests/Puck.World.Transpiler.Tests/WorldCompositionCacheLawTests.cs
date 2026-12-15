using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

[Collection(name: nameof(ComposedDocumentsCollection))]
public sealed class WorldCompositionCacheLawTests {
    [Fact]
    public void PlayerReadsShareTheLargeDocumentsOfOneLoadAndReleaseThemBetweenLoads() {
        using var files = new TemporaryDirectory();
        var source = new WorldCompileSession(files.PathOf("compiled"));
        var path = files.WriteText("layer.puck", "state { world { slot score = 1 } }");
        var root = files.WriteText("root.world.json", "{\"imports\":[{\"document\":\"layer\"}],\"documentId\":\"" +
            new string('a', 100_000) + "\"}");
        var bytes = File.ReadAllBytes(root);
        Assert.True(source.TryCompile(path, out var boot, out _));
        Assert.Equal(boot!.RetainedBytes, source.HeldDocumentBytes);
        Assert.True(source.HeldDocumentBytes > 0);
        source.ReleaseBetweenLoads();
        var held = WorldDefinitionFileSource.ComposedDocumentBytes;
        byte[]? previous = null;
        for (var load = 0; load < 3; load++) {
            using var pass = Puck.Assets.CompileInputs.Pass();
            Assert.True(source.TryCompile(path, out var compiled, out _));
            Assert.NotSame(boot, compiled);
            Assert.True(source.TryCompile(path, out var repeated, out _));
            Assert.Same(compiled, repeated);
            Assert.Equal(0L, source.HeldDocumentBytes);
            var document = Read();
            Assert.True(document.Length > 85_000);
            Assert.Same(document, Read());
            if (previous is not null) {
                Assert.NotSame(previous, document);
                Assert.True(previous.AsSpan().SequenceEqual(document));
            }
            Assert.Equal(held, WorldDefinitionFileSource.ComposedDocumentBytes);
            previous = document;
        }

        byte[] Read() {
            Assert.True(WorldDefinitionFileSource.TryComposeChainBytes(source, root, bytes, out var json, out var reason), reason);
            return json!;
        }
    }

    private static (string Json, string Hash, long Compositions) Compose(string root, string cache, string catalog = "") {
        WorldDefinitionFileSource.ForgetComposedDocuments();
        var source = new WorldCompileSession(directory: cache);
        var work = new WorldBootWork();
        using var attribution = WorldBootWork.Attribute(work: work);

        Assert.True(condition: WorldDefinitionFileSource.TryComposeChainBytes(
            catalogFingerprint: catalog, composedJson: out var composed, contentPin: out var pin, reason: out var reason, rootBytes: File.ReadAllBytes(path: root), rootResolvedName: root, source: source), userMessage: reason);
        return (System.Text.Encoding.UTF8.GetString(bytes: composed!), pin, work.Read(kind: WorldBootWork.Compositions));
    }

    [Fact]
    public void DefaultsRefineIndependentlyOfImportOrderAndRemainPeersWithinTheirTier() {
        using var files = new TemporaryDirectory();
        _ = files.WriteText("first.puck", "render { atmosphere { fog { density: 0.012 anisotropy: 0.5 } } }");
        _ = files.WriteText("second.puck", "render { atmosphere { fog { density: 0.0006 } } }");
        var source = new WorldCompileSession(directory: files.PathOf("cache"));
        var path = files.PathOf("root.puck");

        foreach (var imports in new[] {
            "import \"first\" defaults\nimport \"second\"",
            "import \"second\"\nimport \"first\" defaults",
        }) {
            var result = source.Compile(source: imports, sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(result.Diagnostics.HasErrors, result.Diagnostics.FormatReport());
            Assert.True(source.TryCompose(composed: out var composed, rootBytes: System.Text.Encoding.UTF8.GetBytes(result.RequireJson().ToJsonString()), rootResolvedPath: path, reason: out var reason), reason);
            var fog = composed!["render"]!["atmosphere"]!["fog"]!;

            Assert.Equal(0.0006, fog["density"]!.GetValue<double>());
            Assert.Equal(0.5, fog["anisotropy"]!.GetValue<double>());
        }

        foreach (var suffix in new[] { "", " defaults" }) {
            var result = source.Compile(source: $"import \"first\"{suffix}\nimport \"second\"{suffix}", sourcePath: path, cancellationToken: TestContext.Current.CancellationToken);

            Assert.False(source.TryCompose(composed: out _, rootBytes: System.Text.Encoding.UTF8.GetBytes(result.RequireJson().ToJsonString()), rootResolvedPath: path, reason: out var reason));
            Assert.Contains("$.render.atmosphere.fog.density", reason, StringComparison.Ordinal);
            Assert.Contains("'first.puck' and 'second.puck'", reason, StringComparison.Ordinal);
        }
    }

    [InlineData("root.world.json")]
    [InlineData("basis.world.json")]
    [InlineData("module.puck")]
    [Theory]
    public void APersistedCompositionMissesEveryChangedInput(string changed) {
        using var files = new TemporaryDirectory();
        var root = files.WriteText(name: "root.world.json", text: "{\"imports\":[{\"document\":\"basis\",\"defaults\":true},{\"document\":\"module\"}],\"documentId\":\"first\"}");

        files.WriteText(name: "basis.world.json", text: "{\"simulation\":{\"rateHz\":120}}");
        files.WriteText(name: "module.puck", text: "state { world { slot score = 1 } }");
        var directory = files.PathOf(name: "cache");
        var first = Compose(root, directory);

        Assert.True(condition: (first.Compositions > 0));
        var warm = Compose(root, directory);

        Assert.Equal(actual: warm.Compositions, expected: 0);
        Assert.Equal(actual: warm.Json, expected: first.Json);
        Assert.Equal(actual: warm.Hash, expected: first.Hash);
        var path = files.PathOf(name: changed);
        var text = File.ReadAllText(path: path);

        File.WriteAllText(path, changed switch {
            "root.world.json" => text.Replace(newValue: "second", oldValue: "first"),
            "basis.world.json" => text.Replace(newValue: "240", oldValue: "120"),
            _ => text.Replace(newValue: "= 2", oldValue: "= 1"),
        });
        var edited = Compose(root, directory);

        Assert.True(condition: (edited.Compositions > 0));
        Assert.NotEqual(actual: edited.Json, expected: first.Json);
        Assert.NotEqual(actual: edited.Hash, expected: first.Hash);
        Assert.Equal(0, Compose(root, directory).Compositions);
        Assert.True(condition: (Compose(cache: directory, catalog: "another-catalog", root: root).Compositions > 0));
    }
    [Fact]
    public void DocumentOnlyCompilesDoNotLowerTestsAndCannotAnswerATestCompile() {
        using var files = new TemporaryDirectory();
        var path = files.WriteText(name: "root.puck", text: "state { world { slot score = 1 } }\ntest \"score\" { expect { score == 1 } }");
        var directory = files.PathOf(name: "cache");
        var cache = new WorldCompileSession(directory: directory);

        Assert.True(condition: cache.TryCompile(path, out var document, out var failure), userMessage: failure?.Diagnostics.FormatReport(path));
        Assert.Empty(collection: document!.Tests);
        Assert.True(condition: new WorldCompileSession(directory: directory).TryCompile(path, out var tested, out failure, includeTests: true), userMessage: failure?.Diagnostics.FormatReport(path));
        Assert.Single(collection: tested!.Tests);
        Assert.Equal(document.Document, tested.Document);
        Assert.True(condition: new WorldCompileSession(directory: directory).TryCompile(path, out var warm, out failure), userMessage: failure?.Diagnostics.FormatReport(path));
        Assert.Empty(collection: warm!.Tests);
    }
}
