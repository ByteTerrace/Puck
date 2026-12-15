using Puck.Testing;
using Puck.World.Transpiler.Composition;
using Xunit;

namespace Puck.World.Transpiler.Tests;

[Collection(nameof(ComposedDocumentsCollection))]
public sealed class IncrementalLiteralLawTests {
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AChangedRootOrLeafEmitsOnlyItsLiteralAndMatchesACleanCompilation(bool disk) {
        using var files = new TemporaryDirectory();
        var leaf = files.WriteText("caption.puck", """module caption() { host { title: "Window" } }""");
        _ = files.WriteText("base.puck", WorldSources.Header + "simulation { rateHz: 60 }");
        var root = files.WriteText("root.puck", WorldSources.Header + """
            import "base" defaults
            import "caption"
            metadata {
              title: "First"
              description: "A small scene"
            }
            use caption as sign()
            """);
        var session = new WorldCompileSession(disk ? files.PathOf("compiled") : null);
        if (disk) { session.ReleaseBetweenLoads(); }

        WorldCompiledSource Check(int count) {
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
            Assert.Equal(count, work.Read(WorldBootWork.CompiledLiterals));
            if (count > 0) { Assert.Equal(0, work.Read(WorldBootWork.Compiles)); }
            return result;
        }

        _ = Check(0);
        Edit(root, "First", "A title that grew");
        _ = Check(1);
        Edit(leaf, "Window", "A");
        _ = Check(1);
        Edit(root, "grew", "grew again");
        Edit(root, "A small scene", "Revised");
        _ = Check(2);

        // A literal and an unrelated token move in one save. A full compile must see both.
        Edit(root, "Revised", "Different");
        File.AppendAllText(root, "\nstate { world { slot lives = 4 } }\n");
        _ = Check(0);

        // A refusal rechecks the file graph, preserving the failing source location.
        File.AppendAllText(leaf, "\nmodule unfinished(\n");
        Assert.False(session.TryCompile(root, out _, out var refused));
        var cleanFailure = new WorldCompileSession().CompileFile(root, allowMultiple: true, includeTests: false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(cleanFailure.Success);
        Assert.Equal(cleanFailure.Diagnostics.FormatReport(), refused!.Diagnostics.FormatReport());
    }

    private static void Edit(string path, string oldText, string replacement) {
        var text = File.ReadAllText(path);
        Assert.Contains(oldText, text);
        File.WriteAllText(path, text.Replace(oldText, replacement, StringComparison.Ordinal));
    }
}
