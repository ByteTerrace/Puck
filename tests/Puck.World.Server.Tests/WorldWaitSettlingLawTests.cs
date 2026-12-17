using Puck.Commands;
using Puck.Testing;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: in a text session that settles its results, as an operator attachment's session does,
/// <c>world.wait</c> answers when its hold ends, never as it arms, so the caller's call waits out the hold and its next
/// call runs at once. The tick form answers with its release tick; the ready form with its release report. Against an
/// answer deadline, a tick wait the world's rate cannot complete in time is refused before it arms, and a wait still
/// held when the answer is due ends with a refusal that names it. Ticks are published by hand and the deadline runs
/// on a <see cref="VirtualClock"/>, so nothing is timed.
/// </summary>
public sealed class WorldWaitSettlingLawTests {
    private sealed class FlagReadiness : IWorldEngineReadiness {
        public bool CapturesSettled { get; set; }
        public bool IsReady { get; set; }
        public string Reason { get; set; } = "the pipeline set is building";
        public string? NotReadyReason => (IsReady ? null : Reason);
    }
    private sealed class ProbeModule : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                bindability: CommandBindability.Unbindable,
                description: "Answers at once.",
                handler: static (_, _) => new CommandResult(Output: "[probe]"),
                name: "probe"
            );
        }
    }
    private sealed class SettlingConsole : IDisposable {
        private readonly HostRow m_row;

        public SettlingConsole(IWorldEngineReadiness? readiness = null) {
            m_row = HostRow.Build(
                definition: Fixtures.BuildDocument(),
                name: "boot"
            );
            Source = new TextCommandSource(registry: new CommandRegistry(modules: [
                new WorldWaitCommandModule(
                    authority: new FixedAuthority(instance: m_row.Instance),
                    gates: new FixedGate(gate: Gate),
                    clock: Clock,
                    readiness: readiness
                ),
                new ProbeModule(),
            ]));
            Session = Source.CreateSession(
                onSettled: (line, result) => Answered.Add(item: (line, result.IsError, result.Output)),
                principal: Principal.Console
            );
        }

        public List<(string Line, bool IsError, string Output)> Answered { get; } = [];
        public VirtualClock Clock { get; } = new();
        public WorldConsoleWaitGate Gate { get; } = new();
        public int RateHz => m_row.Instance.Server.Definition.SimulationRateHz;
        public TextCommandSession Session { get; }
        public TextCommandSource Source { get; }

        public void Dispose() {
            Session.Dispose();
            m_row.Dispose();
        }
        public void Due(TimeSpan budget) => Session.AnswerDeadline = new TextAnswerDeadline(
            budget: budget,
            clock: Clock
        );
    }
    // A refusal names the engine's reason, then what stands in the process's door (HostWaits, process-global, so other
    // tests running beside this one may be holding a wait there). Pins the text around that one slot and requires the
    // slot to read `bare` (what it reads with nothing in the door) or the door's own clause, opened by `door`.
    private static void AssertRefusal((string Line, bool IsError, string Output) answer, string line, string before, string after, string bare = "", string door = "; waiting in the door: ") {
        Assert.Equal(expected: (line, true), actual: (answer.Line, answer.IsError));
        Assert.StartsWith(expectedStartString: before, actualString: answer.Output, comparisonType: StringComparison.Ordinal);
        Assert.EndsWith(expectedEndString: after, actualString: answer.Output, comparisonType: StringComparison.Ordinal);

        var slot = answer.Output[before.Length..^after.Length];

        Assert.True(condition: (string.Equals(a: slot, b: bare, comparisonType: StringComparison.Ordinal) || slot.StartsWith(value: door, comparisonType: StringComparison.Ordinal)), userMessage: $"unexpected text where the engine's reason or the door's clause stands: '{slot}'");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyAnExplicitDurationEndsAReadyWaitBeforeReadiness(bool timed) {
        var ready = new FlagReadiness();
        using var console = new SettlingConsole(readiness: ready);

        console.Session.Enqueue(line: (timed ? "world.wait ready 3600" : "world.wait ready"));
        console.Source.Collect();
        console.Clock.Advance(by: TimeSpan.FromDays(days: 1));
        console.Source.Collect();
        if (!timed) {
            Assert.Empty(console.Answered);
            ready.IsReady = true;
            console.Source.Collect();
        }
        var answer = Assert.Single(console.Answered);
        Assert.Equal(timed, answer.IsError);
        Assert.Contains((timed ? "after 3600 seconds" : "ready at tick"), answer.Output);
    }

    [Fact]
    public void ARemoteTickCannotOverflowItsDurationOrRequireAnImpossibleDeadline() {
        using var console = new SettlingConsole();
        console.Due(budget: TimeSpan.FromSeconds(seconds: 1));
        console.Session.Enqueue(line: $"world.wait until {ulong.MaxValue}");
        console.Source.Collect();
        var answer = Assert.Single(console.Answered);
        Assert.True(answer.IsError);
        Assert.Contains("omit the operation deadline", answer.Output);
    }

    [Fact]
    public void ATickWaitAnswersAtItsReleaseTickWithNoLineBehindIt() {
        using var console = new SettlingConsole();

        console.Session.Enqueue(line: "world.wait 3");
        console.Source.Collect();

        for (var tick = 1UL; (tick < 3UL); tick++) {
            console.Gate.PublishTick(tick: tick);
            console.Source.Collect();
        }

        Assert.Empty(collection: console.Answered);

        console.Gate.PublishTick(tick: 3UL);
        console.Source.Collect();
        console.Session.Enqueue(line: "probe");
        console.Source.Collect();

        Assert.Equal(
            actual: console.Answered,
            expected: [
                ("world.wait 3", false, "[world.wait: 3 ticks from 0 — released at tick 3]"),
                ("probe", false, "[probe]"),
            ]
        );
    }
    [Fact]
    public void ATickWaitTheRateCannotCompleteBeforeTheAnswerIsDueIsRefusedBeforeItArms() {
        using var console = new SettlingConsole();
        var budget = TimeSpan.FromSeconds(seconds: 1);
        var fits = ((ulong)console.RateHz);

        console.Due(budget: budget);
        console.Session.Enqueue(line: $"world.wait {(fits + 1UL)}");
        console.Session.Enqueue(line: "probe");
        console.Source.Collect();

        var refused = console.Answered[0];

        Assert.True(condition: refused.IsError);
        Assert.StartsWith(
            actualString: refused.Output,
            expectedStartString: $"[world.wait: refused ({(fits + 1UL)} ticks at {console.RateHz} Hz take "
        );
        // The refusal names a deadline that suffices: the hold's second and a bit, rounded up, and the answer's way back.
        Assert.EndsWith(actualString: refused.Output, expectedEndString: "give the call a deadline of at least 5 s)]");
        Assert.Equal(
            actual: console.Answered.Select(selector: static answer => answer.Line),
            expected: [$"world.wait {(fits + 1UL)}", "probe"]
        );

        // A wait that fits arms; a world completing ticks slower than its rate leaves it held when the answer is due,
        // and the refusal releases the session.
        console.Answered.Clear();
        console.Due(budget: budget);
        console.Session.Enqueue(line: $"world.wait {fits}");
        console.Session.Enqueue(line: "probe");
        console.Source.Collect();
        console.Gate.PublishTick(tick: 1UL);
        console.Source.Collect();
        Assert.Empty(collection: console.Answered);

        console.Clock.Advance(by: budget);
        console.Source.Collect();

        // With a wait standing in the process's door, the refusal names it as what stands in place of the rate.
        Assert.Collection(
            console.Answered,
            refused => AssertRefusal(
                after: $" — world.wait {fits - 1UL} in a call with a longer deadline waits out the rest]",
                answer: refused,
                bare: "the world is completing ticks slower than its rate",
                before: $"[world.wait: this call's answer was due at tick 1, before release tick {fits}, so the session stopped waiting; ",
                door: "standing: waiting in the door: ",
                line: $"world.wait {fits}"
            ),
            probe => Assert.Equal(expected: ("probe", false, "[probe]"), actual: probe)
        );
    }
    [Fact]
    public void ATickWaitReleasedByAStalledWorldAnswersWithARefusal() {
        using var console = new SettlingConsole();

        console.Session.Enqueue(line: "world.wait 5");
        console.Source.Collect();
        console.Gate.PublishTick(tick: 2UL);
        _ = console.Gate.ReleaseStalled();
        console.Source.Collect();

        Assert.Equal(
            actual: console.Answered,
            expected: [("world.wait 5", true, "[world.wait: released at tick 2, before release tick 5 — the world stopped stepping or its clock was reset]")]
        );
    }
    [Fact]
    public void AReadyWaitAnswersWithItsReleaseReport() {
        var readiness = new FlagReadiness();
        using var console = new SettlingConsole(readiness: readiness);

        console.Session.Enqueue(line: "world.wait ready 600");
        console.Source.Collect();
        console.Source.Collect();
        Assert.Empty(collection: console.Answered);

        readiness.IsReady = true;
        console.Source.Collect();

        Assert.Equal(
            actual: console.Answered,
            expected: [("world.wait ready 600", false, "[engine: ready at tick 0, world.wait released]")]
        );

        // Not ready when the answer is due: the hold ends with a refusal naming why, and the session is free.
        console.Answered.Clear();
        readiness.IsReady = false;
        console.Due(budget: TimeSpan.FromSeconds(seconds: 5));
        console.Session.Enqueue(line: "world.wait ready 600");
        console.Session.Enqueue(line: "probe");
        console.Source.Collect();
        Assert.Empty(collection: console.Answered);

        console.Clock.Advance(by: TimeSpan.FromSeconds(seconds: 5));
        console.Source.Collect();

        Assert.Collection(
            console.Answered,
            refused => AssertRefusal(answer: refused, line: "world.wait ready 600", before: "[engine: not ready when this call's answer was due, so world.wait released: the pipeline set is building", after: "]"),
            probe => Assert.Equal(expected: ("probe", false, "[probe]"), actual: probe)
        );
    }
    // THE LAW (C0.4): a wait that releases before its condition holds names what stands, never the bare timeout: while a
    // frame is withheld for a program build, the ready and captures forms release with that build's reason, and a tick
    // wait the held tick cannot reach releases naming it as what stands.
    [Fact]
    public void AWaitReleasedWhileABuildStandsNamesThatBuild() {
        const string Build = "the instance 'world' produced no output: residency 'world' holds its frame while the composition's program for its changed slot layout is building";
        var readiness = new FlagReadiness { Reason = Build };
        using var console = new SettlingConsole(readiness: readiness);
        var budget = TimeSpan.FromSeconds(seconds: 5);

        foreach (var line in ((string[])["world.wait ready 5", "world.wait captures 5", "world.wait 2"])) {
            console.Due(budget: budget);
            console.Session.Enqueue(line: line);
            console.Source.Collect();
            console.Clock.Advance(by: budget);
            console.Source.Collect();
        }

        Assert.Collection(
            console.Answered,
            ready => AssertRefusal(answer: ready, line: "world.wait ready 5", before: $"[engine: not ready when this call's answer was due, so world.wait released: {Build}", after: "]"),
            captures => AssertRefusal(answer: captures, line: "world.wait captures 5", before: $"[captures: not settled when this call's answer was due, so world.wait released: {Build}", after: "]"),
            tick => AssertRefusal(answer: tick, line: "world.wait 2", before: $"[world.wait: this call's answer was due at tick 0, before release tick 2, so the session stopped waiting; standing: {Build}", after: " — world.wait 2 in a call with a longer deadline waits out the rest]")
        );
    }
}
