using Puck.Abstractions;
using Puck.Testing;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>CONTRACT UNDER TEST: the client reports through <see cref="WorldClientDiagnostics"/> only. A captured scope
/// receives every diagnostic reported inside it, on any thread the scope's flow starts, and only those; the line a
/// diagnostic spells is the one <c>host.log</c> filters by its leading tag.</summary>
public sealed class WorldClientDiagnosticsLawTests {
    [Fact]
    public async Task ACapturedScopeReadsWhatTheFlowReportsAndNothingAfterIt() {
        var recording = new RecordingEngineDiagnostics();

        using (EngineDiagnostics.Capture(sink: recording)) {
            WorldClientDiagnostics.Report(channel: "player.join", text: "denied: no seat");
            await Task.Run(
                action: static () => WorldClientDiagnostics.Report(channel: "world.lever", text: "dropped"),
                cancellationToken: TestContext.Current.CancellationToken
            );
        }

        var outer = new RecordingEngineDiagnostics();

        using (EngineDiagnostics.Capture(sink: outer)) {
            using (EngineDiagnostics.Capture(sink: recording)) {
                WorldClientDiagnostics.Report(channel: "frame", text: "inner");
            }

            WorldClientDiagnostics.Report(channel: "frame", text: "outer");
        }

        Assert.Equal(
            actual: recording.Entries,
            expected: [("Puck.World.Client", "[player.join: denied: no seat]"), ("Puck.World.Client", "[world.lever: dropped]"), ("Puck.World.Client", "[frame: inner]")]
        );
        Assert.Equal(
            actual: outer.Entries,
            expected: [("Puck.World.Client", "[frame: outer]")]
        );
    }
    [Fact]
    public void AFilteredSourceDoesNotBuildItsMessage() {
        var sink = new RecordingEngineDiagnostics(onlySource: "Puck.World.Client");
        using var capture = EngineDiagnostics.Capture(sink: sink);
        var formatted = 0;

        EngineDiagnostics.For(source: "Puck.Vulkan")?.WriteLine(value: $"message {++formatted}");

        Assert.Equal(expected: 0, actual: formatted);
        Assert.Empty(collection: sink.Entries);
    }
    [Fact]
    public void AFramedLineReadsBackAsTheSameDiagnostic() {
        var framed = new WorldClientDiagnostic(Channel: "world.faces", Text: "'a':'b' shows unbound glass");

        Assert.Equal(
            actual: WorldClientDiagnostic.FromLine(line: framed.Line),
            expected: framed
        );
        Assert.Equal(
            actual: WorldClientDiagnostic.FromLine(line: "not framed"),
            expected: new WorldClientDiagnostic(Channel: "client", Text: "not framed")
        );
    }
}
