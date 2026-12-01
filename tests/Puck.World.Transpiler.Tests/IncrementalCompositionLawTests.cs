using System.Text.Json.Nodes;
using Puck.Testing;
using Puck.World.Transpiler.Composition;
using Xunit;

namespace Puck.World.Transpiler.Tests;

// Incremental equals clean: a document recomposed from the layers its last composition held, after an edit, is the
// document a composition holding nothing composes from the same files, refusals included, over an edit corpus that
// reaches every way a layer can change (a value, the own body, the basis, a new root member, a null, a collision) and
// over edits in the tree's lab, where a colour leaves the root's held compile standing and a library's number recompiles
// the root alone.
public sealed class IncrementalCompositionLawTests {
    private sealed record Composition(bool Composed, string? Json, string Hash, string Reason, long Members);

    private static Composition Compose(WorldCompileSession session, string root, byte[] bytes) {
        var work = new WorldBootWork();
        using var attribution = WorldBootWork.Attribute(work: work);
        var composed = WorldDefinitionFileSource.TryComposeChainBytes(composedJson: out var json, contentPin: out var pin, reason: out var reason, rootBytes: bytes, rootResolvedName: root, source: session);

        return new Composition(
            Composed: composed,
            Hash: pin,
            Json: ((json is null) ? null : System.Text.Encoding.UTF8.GetString(bytes: json)),
            Members: work.Read(kind: WorldBootWork.CompositionMembers),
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

    [Fact]
    public void ARecompositionByLayerIsTheCleanComposition() {
        using var files = new TemporaryDirectory();
        var root = files.WriteText(name: "root.world.json", text: "{\"basis\":\"base\",\"imports\":[{\"document\":\"a\"},{\"document\":\"b\"}],\"documentId\":\"root\",\"lights\":[{\"id\":\"lamp\",\"color\":\"red\"}]}");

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
    // The tree's lab over a copy of the shipped worlds: an edit to a document it composes at load keeps its root compile,
    // and an edit to a library it imports recompiles that one source, which serves every document it reads held and is
    // the compile it would be from nothing.
    // A copy of the shipped worlds, so a law can edit them; answers the tree lab's root in it.
    private static string CopyShippedWorlds(TemporaryDirectory files) {
        var worlds = files.PathOf(name: "worlds");

        foreach (var file in Directory.EnumerateFiles(path: ShippedWorlds.FindDirectory(), searchOption: SearchOption.AllDirectories, searchPattern: "*")) {
            var target = Path.Combine(path1: worlds, path2: Path.GetRelativePath(path: file, relativeTo: ShippedWorlds.FindDirectory()));

            Directory.CreateDirectory(path: Path.GetDirectoryName(path: target)!);
            File.Copy(sourceFileName: file, destFileName: target);
        }
        return Path.Combine(path1: worlds, path2: "debug", path3: "labs", path4: "tree.puck");
    }
    private static void Edit(string path, string from, string to) {
        var text = File.ReadAllText(path: path);

        Assert.Contains(expectedSubstring: from, actualString: text);
        File.WriteAllText(path: path, contents: text.Replace(oldValue: from, newValue: to));
    }

    [Fact]
    public void AnEditInTheTreeLabRecompilesOnlyTheSourceThatReadsIt() {
        using var files = new TemporaryDirectory();
        var lab = CopyShippedWorlds(files: files);
        var worlds = Path.GetDirectoryName(path: Path.GetDirectoryName(path: Path.GetDirectoryName(path: lab)))!;
        var session = new WorldCompileSession();

        Assert.True(condition: session.TryCompile(path: lab, compiled: out var before, failure: out var failure), userMessage: failure?.Diagnostics.FormatReport(File.ReadAllText(path: lab)));

        var first = Agree(session: session, root: lab, bytes: before!.Document!);

        (WorldCompiledSource Compiled, WorldBootWork Work) Recompile() {
            var work = new WorldBootWork();
            WorldCompiledSource? held;

            using (WorldBootWork.Attribute(work: work)) {
                Assert.True(condition: session.TryCompile(path: lab, compiled: out held, failure: out var refused), userMessage: refused?.Diagnostics.FormatReport(File.ReadAllText(path: lab)));
            }
            // Whatever it served or compiled again is the compile from nothing: a session that holds and keeps nothing.
            Assert.Equal(expected: WorldCompiledSource.From(compilation: new WorldCompileSession().CompileFile(allowMultiple: true, cancellationToken: TestContext.Current.CancellationToken, includeTests: false, path: lab)).Document, actual: held!.Document);
            return (held, work);
        }

        // The lab composes the day at load, so a colour the day writes leaves the root's held compile standing.
        Edit(from: "moonColor: \"#7088E8\"", path: Path.Combine(path1: worlds, path2: "debug", path3: "day.puck"), to: "moonColor: \"#7088E9\"");

        var (coloured, colourWork) = Recompile();

        Assert.Equal(expected: 0, actual: colourWork.Read(kind: WorldBootWork.Compiles));

        var recoloured = Agree(session: session, root: lab, bytes: coloured.Document!);

        Assert.NotEqual(expected: first.Json, actual: recoloured.Json);
        Assert.InRange(actual: recoloured.Members, high: 8, low: 1);

        // A number in a library the lab imports recompiles the lab's own source, and only it: its basis, read for its
        // enums, is served held, and the edited library is the one library parsed again.
        Edit(from: "let treeDeck = 0.2\n", path: Path.Combine(path1: worlds, path2: "debug", path3: "gallery", path4: "tree.puck"), to: "let treeDeck = 0.25\n");

        var (deeper, deckWork) = Recompile();

        Assert.Equal(expected: 1, actual: deckWork.Read(kind: WorldBootWork.Compiles));
        Assert.Equal(expected: 2, actual: deckWork.Read(kind: WorldBootWork.PuckParses));
        Assert.Equal(expected: 1, actual: deckWork.Read(kind: WorldBootWork.PuckCacheHits));
        Assert.NotEqual(expected: coloured.Document, actual: deeper.Document);
        Assert.True(condition: Agree(session: session, root: lab, bytes: deeper.Document!).Composed);
    }
    // Kept evaluations equal clean ones: after each edit the session's compile of the tree lab, served every function
    // call and binding whose reads stand, is the compile a session keeping nothing makes, byte for byte and work unit for
    // work unit. The edits reach a library's number (read by some evaluations and not others), a library function's
    // body, a declaration a kept evaluation found absent (a function that hides a builtin), and the edit's undoing.
    [Fact]
    public void AServedCompileOfTheTreeLabIsTheCleanCompile() {
        using var files = new TemporaryDirectory();
        var lab = CopyShippedWorlds(files: files);
        var worlds = Path.GetDirectoryName(path: Path.GetDirectoryName(path: Path.GetDirectoryName(path: lab)))!;
        var tree = Path.Combine(path1: worlds, path2: "debug", path3: "gallery", path4: "tree.puck");
        var limbs = Path.Combine(path1: worlds, path2: "standard", path3: "limbs.puck");
        var session = new WorldCompileSession();

        Assert.True(condition: session.TryCompile(path: lab, compiled: out _, failure: out var failure), userMessage: failure?.Diagnostics.FormatReport(File.ReadAllText(path: lab)));
        Assert.True(condition: (session.Kept.Count > 0));

        string? Served(bool served = true) {
            var kept = session.CompileFile(allowMultiple: true, cancellationToken: TestContext.Current.CancellationToken, includeTests: false, path: lab);
            var clean = new WorldCompileSession().CompileFile(allowMultiple: true, cancellationToken: TestContext.Current.CancellationToken, includeTests: false, path: lab);

            Assert.True(condition: clean.Success, userMessage: clean.Diagnostics.FormatReport());
            Assert.Equal(expected: clean.Diagnostics.FormatReport(), actual: kept.Diagnostics.FormatReport());
            Assert.Equal(expected: clean.Json!.ToJsonString(), actual: kept.Json!.ToJsonString());
            Assert.Equal(expected: clean.EvaluationWork, actual: kept.EvaluationWork);
            if (served) {
                // A compile from nothing serves a call it already evaluated in the same compile; a later compile is served
                // more of its work than that.
                Assert.InRange(actual: kept.KeptWork, high: kept.EvaluationWork, low: (clean.KeptWork + 1));
            }
            return kept.Json.ToJsonString();
        }

        var before = Served();

        Edit(from: "let treeDeck = 0.2\n", path: tree, to: "let treeDeck = 0.25\n");
        var deck = Served();

        Assert.NotEqual(expected: before, actual: deck);
        Edit(from: "j => (0.7 + (0.6 * weylShare(", path: limbs, to: "j => (0.75 + (0.6 * weylShare(");
        var planks = Served();

        Assert.NotEqual(expected: deck, actual: planks);
        // `fraction` was the builtin every kept call of weylShare read; a function of that name now answers instead.
        Edit(from: "let treeDeck = 0.25\n", path: tree, to: "let treeDeck = 0.25\nfunction fraction(x) = ((x - floor(x)) * 0.5)\n");
        var hidden = Served();

        Assert.NotEqual(expected: planks, actual: hidden);
        Edit(from: "function fraction(x) = ((x - floor(x)) * 0.5)\n", path: tree, to: string.Empty);
        Assert.Equal(expected: planks, actual: Served());
    }
}
