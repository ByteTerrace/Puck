using Puck.Testing;
using Puck.World.Transpiler.Composition;
using Xunit;

namespace Puck.World.Transpiler.Tests;

[Collection(nameof(ComposedDocumentsCollection))]
public sealed class IncrementalDeclarationLawTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComputationsBindingsAndStructureReemitTheirReaders(bool disk) {
        using var files = new TemporaryDirectory();
        var root = files.WriteText("root.puck", WorldSources.Header + """
            let unitCount = 10
            let paneWidth = (unitCount * 32)
            simulation { rateHz: (unitCount * 6) }
            host { width: paneWidth, height: (paneWidth / 2) }
            metadata { title: "One", description: "First" }
            """);
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }

        void Edit(string original, string replacement, int lowered, int emitted) {
            Replace(root, original, replacement);
            var work = Agree(session, root);
            Assert.Equal(0, work.Read(WorldBootWork.Compiles));
            Assert.Equal(lowered, work.Read(WorldBootWork.DeclarationsLowered));
            Assert.Equal(emitted, work.Read(WorldBootWork.DeclarationsEmitted));
        }
        _ = Agree(session, root);
        Edit("First", "Longer", 0, 0);
        Edit("unitCount = 10", "unitCount = 11", 4, 2);
        Edit("unitCount * 6", "unitCount * (2 + 3)", 2, 1);
        Edit("unitCount * 32", "unitCount * 64", 3, 1);
        Edit(", description: \"Longer\"", "", 1, 1);
        Edit("title: \"One\"", "description: \"Grown\", title: \"New\"", 1, 1);

        Replace(root, "unitCount * 64", "unitCount / 0");
        Refusal(session, root);
    }

    [Fact]
    public void AComputedMemberInAMixedBlockCannotHideAChangedImportOrAnUnselectedUse() {
        using var files = new TemporaryDirectory();
        var module = files.WriteText("config.puck", """module config() { metadata { title: "Imported" } }""");
        var root = files.WriteText("root.puck", WorldSources.Header + """
            import "config"
            let value = 10
            bodies {
              capacity: value
              reconnectGraceSeconds: 30
              seatSpawns [forecourt]
            }
            state { world { slot lives = value } }
            use config as options()
            """);
        var session = new WorldCompileSession();
        _ = Agree(session, root);
        Replace(root, "Seconds: 30", "Seconds: (32 + 3)");
        Assert.Equal(0, Agree(session, root).Read(WorldBootWork.Compiles));
        Replace(root, "value = 10", "value = 11");
        Assert.True(Agree(session, root).Read(WorldBootWork.Compiles) > 0);
        Replace(root, "32 + 3", "32 + 5");
        Replace(module, "Imported", "Different");
        Assert.True(Agree(session, root).Read(WorldBootWork.Compiles) > 0);

        Replace(root, "32 + 5", "32 + 7");
        File.Delete(module);
        Refusal(session, root);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ANewlyCreatedDependencyInvalidatesTheDeclarationIndex(bool disk) {
        using var files = new TemporaryDirectory();
        var root = files.WriteText("root.puck", WorldSources.Header + "simulation { rateHz: (30 * 2) }");
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }
        Assert.True(session.TryCompile(root, out var first, out var error), error?.Diagnostics.FormatReport());
        var absent = Assert.Single(first!.Inputs, input => input.Kind == Puck.Assets.CompileInputKind.Absent &&
            input.Path.EndsWith(".embeddings.json", StringComparison.Ordinal));
        File.WriteAllText(absent.Path, "{}");
        Replace(root, "30 * 2", "40 * 2");

        var work = new WorldBootWork();
        WorldCompiledSource? next;
        using (WorldBootWork.Attribute(work)) {
            Assert.True(session.TryCompile(root, out next, out error), error?.Diagnostics.FormatReport());
        }
        Assert.True(work.Read(WorldBootWork.Compiles) > 0);
        var clean = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false,
            cancellationToken: TestContext.Current.CancellationToken);
        var fresh = WorldCompiledSource.From(clean);
        Assert.Equal(fresh.Document, next!.Document);
        Assert.Equal(fresh.Inputs.ToArray(), next.Inputs.ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SectionsAndSharedBindingsCanJoinLeaveAndMoveIndependently(bool disk) {
        using var files = new TemporaryDirectory();
        var root = files.WriteText("root.puck", WorldSources.Header);
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }
        WorldDefinition? previous = null;

        void Check(string source, int lowered, int emitted) {
            File.WriteAllText(root, WorldSources.Header + source);
            var work = Agree(session, root);
            if (lowered >= 0) {
                Assert.Equal(0, work.Read(WorldBootWork.Compiles));
                Assert.Equal(lowered, work.Read(WorldBootWork.DeclarationsLowered));
                Assert.Equal(emitted, work.Read(WorldBootWork.DeclarationsEmitted));
            }
            Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out var next, out var pin, out var why,
                documents: session, previous: previous), why);
            WorldDefinitionFileSource.ForgetComposedDocuments();
            Assert.True(WorldDefinitionLoader.TryLoadFileForEdit(root, out var clean, out var cleanPin, out why,
                documents: new WorldCompileSession()), why);
            Assert.Equal(cleanPin, pin);
            Assert.Equal(WorldDefinitionSerialization.Serialize(clean!), WorldDefinitionSerialization.Serialize(next!));
            previous = next;
        }

        const string Metadata = "metadata { title: \"Section sample\" }\n";
        const string Simulation = "simulation { rateHz: (n * 3) }\n";
        const string Bodies = "bodies { localSeats: 1, capacity: (m + 10), networkPlayers: m }\n";
        const string Rate = "let n = 20\n";
        const string Players = "let m = (n / 2)\n";
        Check(Metadata + Rate + Simulation, -1, -1);
        Check(Metadata + Rate + Players + Bodies + Simulation, 3, 1);
        Check(Rate + Players + Simulation + Bodies + Metadata, 0, 0);
        Check("let n = 24\n" + Players + Simulation + Bodies + Metadata, 4, 2);
        Check(Rate + Players + Bodies + Metadata, 3, 1);
        Check(Rate + Players + Bodies, 0, 0);
        Check(Metadata, 1, 1);
        Check(Metadata + Rate + Simulation, 2, 1);
        Check(Metadata + "let baseRate = 24\nsimulation { rateHz: (baseRate * 3) }", 2, 1);
        File.WriteAllText(root, WorldSources.Header + Metadata + "\n\nlet baseRate = 0\nsimulation { rateHz: (20 / baseRate) }");
        Refusal(session, root);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RootEditsRetainOpaqueRowsAndImportedLiteralsAtTheirNewOffsets(bool disk) {
        using var files = new TemporaryDirectory();
        var leaf = files.WriteText("caption.puck", """module caption() { host { title: "Portal" } }""");
        var root = files.WriteText("root.puck", WorldSources.Header + """
            import "caption"
            let n = 12
            simulation { rateHz: (n * 5) }
            bodies {
              capacity: n
              seatSpawns [forecourt]
            }
            use caption as entrance()
            """);
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }
        _ = Agree(session, root);
        Replace(root, "n = 12", "n = 100");
        var shared = Agree(session, root);
        Assert.Equal(0, shared.Read(WorldBootWork.Compiles));
        Assert.Equal(3, shared.Read(WorldBootWork.DeclarationsLowered));
        Assert.Equal(2, shared.Read(WorldBootWork.DeclarationsEmitted));
        File.AppendAllText(root, "\nmetadata { title: \"New\" }\n");
        var inserted = Agree(session, root);
        Assert.Equal(0, inserted.Read(WorldBootWork.Compiles));
        Assert.Equal(1, inserted.Read(WorldBootWork.DeclarationsEmitted));
        Replace(leaf, "Portal", "A much longer word");
        var moved = Agree(session, root);
        Assert.Equal(1, moved.Read(WorldBootWork.CompiledLiterals));
        Replace(root, "simulation { rateHz: (n * 5) }", "");
        Replace(root, "n = 100", "n = 10");
        var removed = Agree(session, root);
        Assert.Equal(0, removed.Read(WorldBootWork.Compiles));
        Assert.Equal(1, removed.Read(WorldBootWork.DeclarationsEmitted));

        Replace(root, "n = 10", "n = 11");
        File.WriteAllText(leaf, "\n\nmodule caption() { host { width: (1 / 0) } }");
        Refusal(session, root);
        File.Delete(leaf);
        Refusal(session, root);
        File.WriteAllText(leaf, """module caption() { host { title: "Restored" } }""");
        Assert.True(Agree(session, root).Read(WorldBootWork.Compiles) > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ComputedTextAndNumbersShareAReaderUntilItEscapesToAStateRow(bool disk) {
        using var files = new TemporaryDirectory();
        var root = files.WriteText("root.puck", WorldSources.Header + """
            let n = 10
            let m = (n * 2)
            simulation { rateHz: (n * 6) }
            metadata { title: $"Day {m}" }
            """);
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }
        _ = Agree(session, root);
        Replace(root, "n = 10", "n = 12");
        var shared = Agree(session, root);
        Assert.Equal(0, shared.Read(WorldBootWork.Compiles));
        Assert.Equal(4, shared.Read(WorldBootWork.DeclarationsLowered));
        Assert.Equal(2, shared.Read(WorldBootWork.DeclarationsEmitted));
        Replace(root, "Day {m}", "Day {m + 1}");
        Assert.Equal(1, Agree(session, root).Read(WorldBootWork.DeclarationsEmitted));

        File.AppendAllText(root, "\nstate { world { slot lives = m } }\n");
        Assert.True(Agree(session, root).Read(WorldBootWork.Compiles) > 0);
        Replace(root, "n = 12", "n = 14");
        Assert.True(Agree(session, root).Read(WorldBootWork.Compiles) > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedOrRemovedLibraryInvalidatesEachDirectAndTransitiveReader(bool disk) {
        using var files = new TemporaryDirectory();
        var constants = files.WriteText("constants.puck", "let sharedRate = 60");
        _ = files.WriteText("indirect.puck", "import \"constants\"\nlet derived = (sharedRate + 2)");
        var direct = files.WriteText("direct.puck", WorldSources.Header + "import \"constants\"\nsimulation { rateHz: sharedRate }");
        var reader = files.WriteText("reader.puck", WorldSources.Header + "import \"indirect\"\nsimulation { rateHz: derived }");
        var own = files.WriteText("own.puck", WorldSources.Header + "simulation { rateHz: 30 }");
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }
        _ = Agree(session, direct);
        _ = Agree(session, reader);
        _ = Agree(session, own);
        Replace(constants, "60", "90");
        Assert.True(Agree(session, direct).Read(WorldBootWork.Compiles) > 0);
        Assert.True(Agree(session, reader).Read(WorldBootWork.Compiles) > 0);
        Assert.Equal(0, Agree(session, own).Read(WorldBootWork.Compiles));
        File.Delete(constants);
        Refusal(session, direct);
        Refusal(session, reader);
        Assert.Equal(0, Agree(session, own).Read(WorldBootWork.Compiles));
    }

    private static WorldBootWork Agree(WorldCompileSession session, string root) {
        var work = new WorldBootWork();
        WorldCompiledSource? result;
        using (WorldBootWork.Attribute(work)) {
            Assert.True(session.TryCompile(root, out result, out var error), error?.Diagnostics.FormatReport());
        }
        var fresh = new WorldCompileSession();
        var clean = fresh.CompileFile(root, allowMultiple: true, includeTests: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(clean.Success, clean.Diagnostics.FormatReport());
        var snapshot = WorldCompiledSource.From(clean);
        Assert.Equal(snapshot.Document, result!.Document);
        Assert.Equal(snapshot.Inputs.ToArray(), result.Inputs.ToArray());
        Assert.True(session.TryComposeBytes(root, result.Document!, out var actual, out var pin, out var reason, sourceCompilation: result), reason);
        WorldDefinitionFileSource.ForgetComposedDocuments();
        Assert.True(fresh.TryComposeBytes(root, snapshot.Document!, out var expected, out var hash, out reason, sourceCompilation: snapshot), reason);
        Assert.Equal(expected, actual);
        Assert.Equal(hash, pin);
        return work;
    }

    private static void Refusal(WorldCompileSession session, string root) {
        Assert.False(session.TryCompile(root, out _, out var refused));
        var clean = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(clean.Success);
        Assert.Equal(clean.Diagnostics.FormatReport(), refused!.Diagnostics.FormatReport());
        Assert.Equal(clean.Diagnostics.Select(static diagnostic => (diagnostic.SourcePath, diagnostic.Span)),
            refused.Diagnostics.Select(static diagnostic => (diagnostic.SourcePath, diagnostic.Span)));
    }

    private static void Replace(string path, string original, string replacement) {
        var text = File.ReadAllText(path);
        Assert.Contains(original, text);
        File.WriteAllText(path, text.Replace(original, replacement, StringComparison.Ordinal));
    }
}
