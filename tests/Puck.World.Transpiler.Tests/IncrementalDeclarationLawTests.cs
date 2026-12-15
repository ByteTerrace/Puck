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

        WorldBootWork Check() {
            var work = new WorldBootWork();
            WorldCompiledSource? result;
            using (WorldBootWork.Attribute(work)) {
                Assert.True(session.TryCompile(root, out result, out var error), error?.Diagnostics.FormatReport());
            }
            var clean = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(clean.Success, clean.Diagnostics.FormatReport());
            var fresh = WorldCompiledSource.From(clean);
            Assert.Equal(fresh.Document, result!.Document);
            Assert.Equal(fresh.Inputs.ToArray(), result.Inputs.ToArray());
            return work;
        }

        void Edit(string original, string replacement, int lowered, int emitted) {
            Replace(root, original, replacement);
            var work = Check();
            Assert.Equal(0, work.Read(WorldBootWork.Compiles));
            Assert.Equal(lowered, work.Read(WorldBootWork.DeclarationsLowered));
            Assert.Equal(emitted, work.Read(WorldBootWork.DeclarationsEmitted));
        }
        _ = Check();
        Edit("First", "Longer", 0, 0);
        Edit("unitCount = 10", "unitCount = 11", 4, 2);
        Edit("unitCount * 6", "unitCount * (2 + 3)", 2, 1);
        Edit("unitCount * 32", "unitCount * 64", 3, 1);
        Edit(", description: \"Longer\"", "", 1, 1);
        Edit("title: \"One\"", "description: \"Grown\", title: \"New\"", 1, 1);

        Replace(root, "unitCount * 64", "unitCount / 0");
        Assert.False(session.TryCompile(root, out _, out var refused));
        var cleanFailure = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(cleanFailure.Success);
        Assert.Equal(cleanFailure.Diagnostics.FormatReport(), refused!.Diagnostics.FormatReport());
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
        Assert.True(session.TryCompile(root, out _, out var error), error?.Diagnostics.FormatReport());

        void Agree(bool recompiled) {
            var work = new WorldBootWork();
            WorldCompiledSource? result;
            using (WorldBootWork.Attribute(work)) {
                Assert.True(session.TryCompile(root, out result, out var failure), failure?.Diagnostics.FormatReport());
            }
            var clean = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(clean.Success, clean.Diagnostics.FormatReport());
            var fresh = WorldCompiledSource.From(clean);
            Assert.Equal(fresh.Document, result!.Document);
            Assert.Equal(fresh.Inputs.ToArray(), result.Inputs.ToArray());
            Assert.Equal(recompiled, work.Read(WorldBootWork.Compiles) > 0);
        }
        Replace(root, "Seconds: 30", "Seconds: (32 + 3)");
        Agree(false);
        Replace(root, "value = 10", "value = 11");
        Agree(true);
        Replace(root, "32 + 3", "32 + 5");
        Replace(module, "Imported", "Different");
        Agree(true);

        Replace(root, "32 + 5", "32 + 7");
        File.Delete(module);
        Assert.False(session.TryCompile(root, out _, out var refused));
        var fresh = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(fresh.Diagnostics.FormatReport(), refused!.Diagnostics.FormatReport());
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

    private static void Replace(string path, string original, string replacement) {
        var text = File.ReadAllText(path);
        Assert.Contains(original, text);
        File.WriteAllText(path, text.Replace(original, replacement, StringComparison.Ordinal));
    }
}
