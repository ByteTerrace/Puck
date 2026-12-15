using System.Text.Json.Nodes;
using Puck.Testing;
using Puck.World.Transpiler.Composition;
using Xunit;

namespace Puck.World.Transpiler.Tests;

// Incremental equals clean: a document recomposed from the layers its last composition held, after an edit, is the
// document a composition holding nothing composes from the same files, refusals included, over an edit corpus that
// reaches every way a layer can change (a value, the own body, the basis, a new root member, a null, a collision) and
// over edits to compiler inputs, where a library edit recompiles its reader and keeps the reader's defaults import.
[Collection(name: nameof(ComposedDocumentsCollection))]
public sealed class IncrementalCompositionLawTests {
    private sealed record Composition(bool Composed, string? Json, string Hash, string Reason, long Members, long SharedWalks);

    private static Composition Compose(WorldCompileSession session, string root, byte[] bytes) {
        var work = new WorldBootWork();
        using var attribution = WorldBootWork.Attribute(work: work);
        var composed = WorldDefinitionFileSource.TryComposeChainBytes(composedJson: out var json, contentPin: out var pin, reason: out var reason, rootBytes: bytes, rootResolvedName: root, source: session);

        return new Composition(
            Composed: composed,
            Hash: pin,
            Json: ((json is null) ? null : System.Text.Encoding.UTF8.GetString(bytes: json)),
            Members: work.Read(kind: WorldBootWork.CompositionMembers),
            SharedWalks: work.Read(WorldBootWork.CompositionWalksShared),
            Reason: reason
        );
    }
    // The incremental composition, then the clean one from the same files, which must agree; returns the incremental.
    private static Composition Agree(WorldCompileSession session, string root, byte[] bytes) {
        var incremental = Compose(session: session, root: root, bytes: bytes);

        WorldDefinitionFileSource.ForgetComposedDocuments();

        var clean = Compose(session: session, root: root, bytes: bytes);

        Assert.Equal(expected: clean.Composed, actual: incremental.Composed);
        Assert.Equal(expected: clean.Reason, actual: incremental.Reason);
        Assert.Equal(expected: clean.Json, actual: incremental.Json);
        Assert.Equal(expected: clean.Hash, actual: incremental.Hash);
        // The clean composition holds the layers the next edit recomposes from.
        return incremental;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASharedImportProofServesOnlyIndependentEdits(bool disk) {
        using var files = new TemporaryDirectory();
        var basis = files.WriteText("base.puck", WorldSources.Header + "simulation { rateHz: 60 }");
        var root = files.WriteText("root.puck", WorldSources.Header + """
            import "base" defaults
            metadata {
                title: "First"
                description: "LONG"
            }
            """.Replace("LONG", new string('x', 5000), StringComparison.Ordinal));
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }

        WorldDefinition Load(WorldDefinition? previous, out string pin) {
            Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out var value, out pin, out var reason,
                documents: session, previous: previous), reason);
            return value!;
        }
        var initial = Load(null, out _);
        if (disk) { initial = Load(null, out _); }
        Edit(root, "First", "Second title");
        var work = new WorldBootWork();
        WorldDefinition edited;
        string pin;
        using (WorldBootWork.Attribute(work)) { edited = Load(initial, out pin); }
        Assert.Equal("Second title", edited.Metadata!.Title);
        Assert.Equal(0, work.Read(WorldBootWork.Compositions));
        Assert.Equal(1, work.Read(WorldBootWork.CompositionMembers));

        void AgreeWithFresh(WorldDefinition value, string contentPin) {
            WorldDefinitionFileSource.ForgetComposedDocuments();
            Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out var fresh, out var freshPin, out var why,
                documents: new WorldCompileSession()), why);
            Assert.Equal(freshPin, contentPin);
            Assert.Equal(WorldDefinitionSerialization.Serialize(fresh!), WorldDefinitionSerialization.Serialize(value));
        }
        AgreeWithFresh(edited, pin);
        Edit(root, "Second title", "Third");
        edited = Load(edited, out pin);
        AgreeWithFresh(edited, pin);

        Edit(root, "Third", "Fourth");
        Edit(basis, "60", "90");
        var changed = Load(edited, out pin);
        AgreeWithFresh(changed, pin);
        File.Delete(basis);
        Assert.False(WorldDefinitionLoader.TryLoadFileForEdit(root, out _, out _, out var refused,
            documents: session, previous: changed));
        Assert.False(WorldDefinitionLoader.TryLoadFileForEdit(root, out _, out _, out var clean,
            documents: new WorldCompileSession()));
        Assert.Equal(clean, refused);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolicyEditsRetainTheDefaultsAndRejectChangesToSetup(bool disk) {
        using var files = new TemporaryDirectory();
        var basis = files.WriteText("base.puck", WorldSources.Header + """
            simulation { rateHz: 60 }
            bodies {
              localSeats: 1
              capacity: 8
              reconnectGraceSeconds: 0
              sleepAfterSeconds: 100
            }
            host {
              presentation: None
              width: 640
              height: 480
              surfaceFormat: r8g8b8a8
              fullscreen: false
              presentMode: Vsync
              targetHertz: 60
              exitAfterSeconds: 0
            }
            """);
        var root = files.WriteText("root.puck", WorldSources.Header + """
            import "base" defaults
            metadata { description: "LONG" }
            bodies {
              capacity: 12
              reconnectGraceSeconds: 30
            }
            host { title: "Original" }
            """.Replace("LONG", new string('x', 5000), StringComparison.Ordinal));
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }
        Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out var before, out _, out var reason, documents: session), reason);
        Assert.NotNull(before);

        WorldDefinition Agree(WorldDefinition previous, bool shares) {
            var work = new WorldBootWork();
            WorldDefinition? next;
            string pin;
            using (WorldBootWork.Attribute(work)) {
                Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out next, out pin, out var why,
                    documents: session, previous: previous), why);
            }
            Assert.Equal(shares, work.Read(WorldBootWork.Compositions) == 0);
            if (shares) { Assert.Same(previous.Metadata, next!.Metadata); }
            WorldDefinitionFileSource.ForgetComposedDocuments();
            Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out var fresh, out var expectedPin, out var clean,
                documents: new WorldCompileSession()), clean);
            Assert.Equal(expectedPin, pin);
            Assert.Equal(WorldDefinitionSerialization.Serialize(fresh!), WorldDefinitionSerialization.Serialize(next!));
            return next!;
        }
        Edit(root, "30", "(30 + 4)");
        var changed = Agree(before, true);
        Assert.Equal(34f, changed.Population.ReconnectGraceSeconds);
        Assert.Equal(100m, changed.Population.SleepAfterSeconds);
        Edit(root, "(30 + 4)", "30");
        Edit(root, "Original", "Second");
        changed = Agree(changed, true);
        Assert.Equal(30f, changed.Population.ReconnectGraceSeconds);
        Assert.Equal("Second", changed.Host.Title);
        Assert.Equal(640, changed.Host.Width);

        Edit(basis, "100", "200");
        changed = Agree(changed, false);
        Assert.Equal(200m, changed.Population.SleepAfterSeconds);
        Edit(root, "capacity: 12", "capacity: 16");
        changed = Agree(changed, false);
        Assert.Equal(16, changed.Population.Capacity);
        Edit(root, "capacity: 16", "capacityRow: missing");
        Assert.False(WorldDefinitionLoader.TryLoadFileForEdit(root, out _, out _, out var refused, documents: session, previous: changed));
        Assert.False(WorldDefinitionLoader.TryLoadFileForEdit(root, out _, out _, out var failure, documents: new WorldCompileSession()));
        Assert.Equal(failure, refused);
    }

    [Fact]
    public void AnIndependentRootEditKeepsTheWalkAndAChangedNameRepeatsIt() {
        using var files = new TemporaryDirectory();
        _ = files.WriteText("base.world.json", """{"simulation":{"rateHz":60}}""");
        var root = files.WriteText("root.world.json", """
            {"imports":[{"document":"base","defaults":true}],
             "metadata":{"title":"Small edit"},"prototypes":[{"id":"go"}],
             "host":{"title":"Additional content independent of the edit"}}
            """);
        var session = new WorldCompileSession();
        _ = Agree(session, root, File.ReadAllBytes(root));
        Edit(root, "Small edit", "A longer title");
        var step = Agree(session, root, File.ReadAllBytes(root));
        Assert.True(step.Composed, step.Reason);
        Assert.Equal(1, step.SharedWalks);
        Assert.Equal(1, step.Members);

        Edit(root, "\"go\"", "\"stop\"");
        var changed = Agree(session, root, File.ReadAllBytes(root));
        Assert.True(changed.Composed, changed.Reason);
        Assert.Equal(0, changed.SharedWalks);
        Assert.Equal(1, changed.Members);
    }

    [Fact]
    public void ARecompositionByLayerIsTheCleanComposition() {
        using var files = new TemporaryDirectory();
        var root = files.WriteText(name: "root.world.json", text: "{\"imports\":[{\"document\":\"base\",\"defaults\":true},{\"document\":\"a\"},{\"document\":\"b\"}],\"documentId\":\"root\",\"lights\":[{\"id\":\"lamp\",\"color\":\"red\"}]}");

        files.WriteText(name: "base.world.json", text: "{\"simulation\":{\"rateHz\":60},\"lights\":[{\"id\":\"sun\",\"color\":\"white\"}]}");
        files.WriteText(name: "a.world.json", text: "{\"sky\":{\"tint\":1},\"rows\":[{\"id\":\"r1\",\"v\":1}]}");
        files.WriteText(name: "b.world.json", text: "{\"rows\":[{\"id\":\"r2\",\"v\":2}],\"misc\":{\"x\":1}}");

        var session = new WorldCompileSession();
        var first = Agree(session: session, root: root, bytes: File.ReadAllBytes(path: root));
        var members = JsonNode.Parse(json: first.Json!)!.AsObject().Count;

        void Edit(string name, string from, string to) {
            var path = files.PathOf(name: name);
            var text = File.ReadAllText(path: path);

            Assert.Contains(expectedSubstring: from, actualString: text);
            File.WriteAllText(path: path, contents: text.Replace(oldValue: from, newValue: to));
        }
        long Step(string name, string from, string to) {
            Edit(from: from, name: name, to: to);

            var step = Agree(session: session, root: root, bytes: File.ReadAllBytes(path: root));

            Assert.True(condition: step.Composed, userMessage: step.Reason);

            return step.Members;
        }

        Assert.Equal(expected: members, actual: first.Members);
        // A value an import writes merges its one member again; so does a row two imports share, a value in the own
        // body, and a value in the basis.
        Assert.Equal(expected: 1, actual: Step(from: "\"tint\":1", name: "a.world.json", to: "\"tint\":2"));
        Assert.Equal(expected: 1, actual: Step(from: "\"v\":2", name: "b.world.json", to: "\"v\":3"));
        Assert.Equal(expected: 1, actual: Step(from: "\"red\"", name: "root.world.json", to: "\"blue\""));
        Assert.Equal(expected: 1, actual: Step(from: "\"rateHz\":60", name: "base.world.json", to: "\"rateHz\":120"));
        // A new root member, and a member that turns null, merge whole.
        Assert.Equal(expected: (members + 1), actual: Step(from: "\"sky\":{", name: "a.world.json", to: "\"fog\":{\"density\":1},\"sky\":{"));
        Assert.Equal(expected: members, actual: Step(from: "\"misc\":{\"x\":1}", name: "b.world.json", to: "\"misc\":null"));
        // An edit that makes two imports author one row differently refuses by name, as a clean composition refuses it.
        Edit(from: "{\"id\":\"r1\",\"v\":1}", name: "a.world.json", to: "{\"id\":\"r1\",\"v\":1},{\"id\":\"r2\",\"v\":9}");

        var refused = Agree(session: session, root: root, bytes: File.ReadAllBytes(path: root));

        Assert.False(condition: refused.Composed);
    }
    private static void Edit(string path, string from, string to) {
        var text = File.ReadAllText(path: path);

        Assert.Contains(expectedSubstring: from, actualString: text);
        File.WriteAllText(path: path, contents: text.Replace(oldValue: from, newValue: to));
    }

    [Fact]
    public void AnEditToALibraryRecompilesItsReaderAndKeepsTheBasis() {
        using var files = new TemporaryDirectory();
        _ = files.WriteText(name: "base.puck", text: WorldSources.Header + "state { enum Kind { Empty Full } }");
        var library = files.WriteText(name: "counter.puck", text: "module counter() { state { world { slot score = 1 } } }");
        var root = files.WriteText(name: "root.puck", text: WorldSources.Header + "import \"base\" defaults\nimport \"counter\"\nuse counter as root()");
        var session = new WorldCompileSession();
        var work = new WorldBootWork();
        Assert.True(condition: session.TryCompile(path: root, compiled: out var before, failure: out var failure), userMessage: failure?.Diagnostics.FormatReport());

        Edit(path: library, from: "score = 1", to: "score = 2");
        WorldCompiledSource? after;
        using (WorldBootWork.Attribute(work: work)) {
            Assert.True(condition: session.TryCompile(path: root, compiled: out after, failure: out failure), userMessage: failure?.Diagnostics.FormatReport());
        }

        Assert.Equal(expected: 1, actual: work.Read(kind: WorldBootWork.Compiles));
        Assert.Equal(expected: 2, actual: work.Read(kind: WorldBootWork.PuckParses));
        Assert.Equal(expected: 1, actual: work.Read(kind: WorldBootWork.PuckCacheHits));
        Assert.NotEqual(expected: before!.Document, actual: after!.Document);
        Assert.Equal(
            expected: WorldCompiledSource.From(compilation: new WorldCompileSession().CompileFile(path: root, cancellationToken: TestContext.Current.CancellationToken, includeTests: false)).Document,
            actual: after.Document
        );
        Assert.True(condition: Agree(session: session, root: root, bytes: after.Document!).Composed);
    }
}

/// <summary>The laws that clear or count the process-wide held compositions, which run alone: a composition one forgets
/// is every test's.</summary>
[CollectionDefinition(name: nameof(ComposedDocumentsCollection), DisableParallelization = true)]
public sealed class ComposedDocumentsCollection;
