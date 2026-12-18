using Puck.Testing;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>What a session holds once a process has finished compiling (<see cref="WorldCompileSession.ReleaseBetweenLoads"/>):
/// none of its compiles, kept evaluations or parses, so a process that compiles once and then runs for hours (a player
/// after its boot, a release driving its bakes) holds none of them meanwhile. A later compile reads them again, from
/// the persistent directory where it has them.</summary>
public sealed class SessionReleaseLawTests {
    [Fact]
    public void ASessionReleasedBetweenLoadsHoldsNothingItCompiled() {
        using var files = new TemporaryDirectory();
        var root = files.WriteText("root.puck", WorldSources.Header + """
            let which = sum(range(0, 64))
            template start() { description: $"{which}-{sum(range(0, 16))}" }
            metadata { start() }
            """);
        var session = new WorldCompileSession(directory: files.PathOf("compiled"));
        var cancellation = TestContext.Current.CancellationToken;
        var first = session.CompileFile(path: root, cancellationToken: cancellation);

        Assert.True(condition: first.Success, userMessage: first.Diagnostics.FormatReport(filePath: root));
        Assert.True(condition: (session.HeldDocumentBytes > 0));
        Assert.True(condition: (session.Kept.Count > 0));

        var parses = session.Sources.ParseCount;

        session.ReleaseBetweenLoads();

        Assert.Equal(expected: 0L, actual: session.HeldDocumentBytes);
        Assert.Equal(expected: 0, actual: session.Kept.Count);

        var again = session.CompileFile(path: root, cancellationToken: cancellation);

        Assert.True(condition: again.Success, userMessage: again.Diagnostics.FormatReport(filePath: root));
        Assert.Equal(expected: first.RequireJson().ToJsonString(), actual: again.RequireJson().ToJsonString());
        // The source is parsed again: the release forgot its parse.
        Assert.True(condition: (session.Sources.ParseCount > parses), userMessage: $"parses {parses} before, {session.Sources.ParseCount} after");
    }
}
