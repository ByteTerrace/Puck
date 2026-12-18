using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>What a session holds once a process has finished compiling (<see cref="WorldCompileSession.ReleaseBetweenLoads"/>):
/// none of its compiles, kept evaluations or parses, so a process that compiles once and then runs for hours (a player
/// after its boot, a release driving its bakes) holds none of them meanwhile. A later compile reads them again, from
/// the persistent directory where it has them.</summary>
/// <remarks>A session persisting into a law's own directory writes its kept evaluations after its compile returns, so the
/// law waits for those writes (<see cref="WorldCompileSession.PublishKeptAtCommandEnd"/>, as a command does) before the
/// directory is removed. That wait is the process's, so these laws run with no other law's compiles beside them.</remarks>
[Collection(name: nameof(ComposedDocumentsCollection))]
public sealed class SessionReleaseLawTests {
    [Fact]
    public void ReleaseAlsoDropsTheLastUnsavedDocument() {
        using var files = new TemporaryDirectory();
        var session = new WorldCompileSession();
        var document = CompileUnsaved(session: session, path: files.PathOf(name: "unsaved.puck"));

        session.ReleaseBetweenLoads();
        GC.Collect();
        Assert.False(condition: document.TryGetTarget(target: out _), userMessage: "session kept an editor buffer's compiled document");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference<object> CompileUnsaved(WorldCompileSession session, string path) {
        var result = session.CompileBuffer((WorldSources.Header + "metadata { description: \"draft\" }"), path, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: result.Success, userMessage: result.Diagnostics.FormatReport(filePath: path));
        return new(target: result.RequireJson());
    }

    [Fact]
    public void ASessionReleasedBetweenLoadsHoldsNothingItCompiled() {
        using var files = new TemporaryDirectory();

        _ = files.WriteText(name: "library.puck", text: """
            let which = sum(range(0, 64))
            template start() { description: $"{which}-{sum(range(0, 16))}" }
            """);
        var root = files.WriteText(name: "root.puck", text: (WorldSources.Header + """
            import "library"
            metadata { start() }
            """));
        // Disposed before `files`: the session's kept writes land before their directory is removed.
        using var published = WorldCompileSession.PublishKeptAtCommandEnd();
        var session = new WorldCompileSession(directory: files.PathOf(name: "compiled"));
        var cancellation = TestContext.Current.CancellationToken;
        var first = session.CompileFile(path: root, cancellationToken: cancellation);

        Assert.True(condition: first.Success, userMessage: first.Diagnostics.FormatReport(filePath: root));

        var compiled = $"held {session.HeldDocumentBytes} B, kept {session.Kept.Count}, parses {session.Sources.ParseCount}";
        var parses = session.Sources.ParseCount;

        session.ReleaseBetweenLoads();

        var released = (session.HeldDocumentBytes, session.Kept.Count);
        var again = session.CompileFile(path: root, cancellationToken: cancellation);
        var report = $"compiled: {compiled}; released: held {released.HeldDocumentBytes} B, kept {released.Count}; compiled again: parses {session.Sources.ParseCount}";

        Assert.True(condition: again.Success, userMessage: again.Diagnostics.FormatReport(filePath: root));
        Assert.Equal(expected: first.RequireJson().ToJsonString(), actual: again.RequireJson().ToJsonString());
        Assert.True(condition: ((parses > 0) && (released == (0L, 0)) && (session.Sources.ParseCount > parses)), userMessage: report);
    }
}
