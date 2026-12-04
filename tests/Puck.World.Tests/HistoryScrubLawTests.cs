using Puck.Commands;
using Puck.World.Server;
using Xunit;

namespace Puck.World.Tests;

/// <summary>Recorded-history branch hashes and saved-tape replay invariants.</summary>
public sealed class HistoryScrubLawTests {
    [Fact]
    public void SwitchingToAKeptBranchReproducesItsRecordedHashesAndKeepsTheDisplacedFuture() {
        using var harness = new WorldHistoryHarness(seats: 1);
        var console = new HistoryConsole(harness: harness);

        harness.Steps(count: 60);
        var original = new Dictionary<ulong, ulong>(dictionary: harness.Live);

        _ = console.Expect(line: "world.history seek 30");
        _ = console.Expect(line: "world.history branch kept");
        harness.Steps(count: 20);
        var replaced = new Dictionary<ulong, ulong>(dictionary: harness.Live);

        Assert.NotEqual(expected: original[50], actual: replaced[50]);

        var switched = console.Expect(line: "world.history switch kept");

        Assert.Contains(expectedSubstring: "matches the branch's recording", actualString: switched.Output, comparisonType: StringComparison.Ordinal);
        Assert.Equal(expected: 60UL, actual: harness.Tick);
        Assert.Equal(expected: original[60], actual: harness.Hash());
        Assert.Contains(collection: harness.History.Status().Branches, filter: static branch => ((branch.Name == "kept") && (branch.ForkTick == 30UL) && (branch.HeadTick == 50UL)));

        // Every re-entered tick is the one the branch recorded.
        for (var tick = 31UL; (tick <= 60UL); tick += 7UL) {
            Assert.True(condition: harness.History.TrySeek(documentPath: null, refusal: out var refusal, report: out var report, target: tick), userMessage: refusal);
            Assert.True(condition: report.Matches, userMessage: $"tick {tick} diverged at {report.DivergedAt}");
            Assert.Equal(expected: original[tick], actual: harness.Hash());
        }

        // Switching back re-enters the future the first switch displaced.
        _ = console.Expect(line: "world.history seek 60");
        _ = console.Expect(line: "world.history switch kept");
        Assert.Equal(expected: 50UL, actual: harness.Tick);
        Assert.Equal(expected: replaced[50], actual: harness.Hash());
    }
    [Fact]
    public void AKeptBranchSavedAsATapeNamesItsForkAndPassesReplayVerify() {
        using var harness = new WorldHistoryHarness(seats: 1);
        var console = new HistoryConsole(harness: harness);

        harness.Steps(count: 60);
        _ = console.Expect(line: "world.history seek 30");
        _ = console.Expect(line: "world.history branch kept");
        harness.Steps(count: 10);

        var saved = console.Expect(line: "world.history save kept kept-tape");

        Assert.Contains(expectedSubstring: "re-drive MATCH", actualString: saved.Output, comparisonType: StringComparison.Ordinal);
        Assert.True(condition: harness.Tape.Verify(name: "kept-tape").Passing);

        var tape = harness.Tape.Read(name: "kept-tape");

        Assert.Equal(expected: "world.history", actual: tape.ForkedFrom?.ParentName);
        Assert.Equal(expected: 30UL, actual: (tape.StartTick + ((ulong)tape.ForkedFrom!.Value.Tick)));
        Assert.Equal(expected: ((30 - ((int)tape.StartTick!.Value)) + 30), actual: tape.TickCount);
    }

    // A command registry over the history's module, with the console's door, addressing one row over the harness's
    // server whose history is the harness's.
    private sealed class HistoryConsole {
        public HistoryConsole(WorldHistoryHarness harness) {
            var row = new WorldInstance(
                documentOrigin: new WorldFileOrigin(resolvedPath: WorldInstanceHost.BootInstanceName),
                federation: new WorldFederationIdentity(Authenticator: new InertAuthenticator(), Subject: harness.Fixture.Server.AuthorityIdentity),
                link: harness.Transport,
                name: WorldInstanceHost.BootInstanceName,
                origin: static () => string.Empty,
                ownedMachines: null,
                server: harness.Fixture.Server
            ) {
                History = harness.History,
                Tape = harness.Tape,
            };

            Registry = new CommandRegistry(modules: [new WorldHistoryCommandModule(authority: new FixedAuthority(instance: row), history: harness.History)], authority: new ConsoleOperates());
        }

        public CommandRegistry Registry { get; }

        public CommandResult Expect(string line) {
            var result = Registry.Submit(line: line);

            Assert.False(condition: result.IsError, userMessage: result.Output);

            return result;
        }
    }
}
