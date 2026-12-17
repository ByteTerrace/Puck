using Puck.Commands;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>world.wait ready &lt;seconds&gt;</c> holds only its issuing session until the engine
/// readiness it was composed with reads ready, whatever the tick, and a host that composes no renderer refuses it by
/// name; <c>world.wait bakes &lt;seconds&gt;</c> holds the same way until the mesh-bake readiness reads settled since the frame mark it armed on, and a host
/// that composes no renderer refuses it by name; <c>world.wait captures &lt;seconds&gt;</c> holds the same way until every armed
/// capture has landed, and a host that composes no renderer refuses it by name. The readiness here is a flag the law sets, so nothing is timed; the deadline path is left to the canaries that
/// run a real engine.
/// </summary>
public sealed partial class WorldWaitReadyLawTests {
    private sealed class FlagReadiness : IWorldEngineReadiness {
        public bool CapturesSettled { get; set; }
        public bool IsReady { get; set; }
        public string? NotReadyReason => (IsReady
            ? null
            : "the engine's pipeline set is building (0 of 12 pipelines created)"
        );
    }
    private sealed class FlagBakes : IWorldBakeReadiness {
        public long Frames { get; set; }
        public bool IsSettled { get; set; }
        public bool IsResident { get; set; }
        public IReadOnlyList<string> UnloadedWorlds() => ["unused"];
        public bool IsResidentSince(long mark) => (IsSettledSince(mark) && IsResident);
        public string? PendingResidencyReasonSince(long mark) => (IsResidentSince(mark) ? null : "geometry upload pending");
        public bool IsSettledSince(long mark) => (IsSettled && (Frames > mark));
        public string? PendingReasonSince(long mark) => (IsSettledSince(mark: mark) ? null : "still baking: world");
    }
    // Answers at once, so its answer shows whether the session behind a wait was drained.
    private sealed class ProbeModule : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                bindability: CommandBindability.Unbindable,
                description: "Answers at once.",
                handler: static (_, _) => CommandResult.None,
                name: "probe"
            );
        }
    }

    private static (TextCommandSource Source, TextCommandSession Session, List<(string Line, CommandResult Result)> Answered) Console(HostRow row, IWorldEngineReadiness? readiness, IWorldBakeReadiness? bakes = null) {
        var answered = new List<(string Line, CommandResult Result)>();
        var source = new TextCommandSource(registry: new CommandRegistry(modules: [
            new WorldWaitCommandModule(
                authority: new FixedAuthority(instance: row.Instance),
                gates: new FixedGate(gate: new WorldConsoleWaitGate()),
                readiness: readiness,
                bakes: bakes
            ),
            new ProbeModule(),
        ]));
        var session = source.CreateSession(
            onResult: (line, result) => answered.Add(item: (line, result)),
            principal: Principal.Console
        );

        return (source, session, answered);
    }

    [Fact]
    public void AReadyWaitHoldsItsSessionUntilTheEngineIsReady() {
        using var row = HostRow.Build(
            definition: Fixtures.BuildDocument(),
            name: "boot"
        );
        var readiness = new FlagReadiness();

        var (source, session, answered) = Console(
            readiness: readiness,
            row: row
        );

        session.Enqueue(line: "world.wait ready 600");
        session.Enqueue(line: "probe");

        // No tick is ever published: only readiness can release the hold.
        for (var drain = 0; (drain < 8); drain++) {
            source.Collect();
        }

        var armed = Assert.Single(collection: answered);

        Assert.Equal(
            actual: (armed.Line, armed.Result.IsError, armed.Result.Output),
            expected: ("world.wait ready 600", false, "[world.wait: holding until the engine is ready, at most 600 seconds, from tick 0]")
        );

        readiness.IsReady = true;
        source.Collect();

        Assert.Equal(
            actual: answered.Select(selector: static answer => answer.Line),
            expected: ["world.wait ready 600", "probe"]
        );
    }
    [Fact]
    public void AReadyWaitRefusesByNameWithoutARendererAndOutsideItsDeadlineRange() {
        using var row = HostRow.Build(
            definition: Fixtures.BuildDocument(),
            name: "boot"
        );

        var (headless, headlessSession, headlessAnswers) = Console(
            readiness: null,
            row: row
        );
        var (rendered, renderedSession, renderedAnswers) = Console(
            readiness: new FlagReadiness(),
            row: row
        );

        headlessSession.Enqueue(line: "world.wait ready 5");
        headless.Collect();
        renderedSession.Enqueue(line: "world.wait ready 0");
        renderedSession.Enqueue(line: "world.wait ready 3601");
        rendered.Collect();

        Assert.Equal(
            actual: headlessAnswers.Concat(second: renderedAnswers).Select(selector: static answer => (answer.Result.IsError, answer.Result.Output)),
            expected: [
                (true, "[world.wait: refused (this host composes no renderer, so no engine will ever be ready)]"),
                (true, "[world.wait: '0' is not a whole number of seconds in 1..3600]"),
                (true, "[world.wait: '3601' is not a whole number of seconds in 1..3600]"),
            ]
        );
    }
    [Fact]
    public void ABakesWaitHoldsItsSessionUntilTheBakesAreSettledAndRefusesWithoutThem() {
        using var row = HostRow.Build(
            definition: Fixtures.BuildDocument(),
            name: "boot"
        );
        var bakes = new FlagBakes { Frames = 5 };

        var (source, session, answered) = Console(
            bakes: bakes,
            readiness: null,
            row: row
        );
        var (bakeless, bakelessSession, bakelessAnswers) = Console(
            readiness: null,
            row: row
        );

        session.Enqueue(line: "world.wait bakes 600");
        session.Enqueue(line: "probe");

        for (var drain = 0; (drain < 8); drain++) {
            source.Collect();
        }

        var armed = Assert.Single(collection: answered);

        Assert.Equal(
            actual: (armed.Line, armed.Result.IsError, armed.Result.Output),
            expected: ("world.wait bakes 600", false, "[world.wait: holding until the bakes are settled, at most 600 seconds, from tick 0]")
        );

        // Settled bakes of the program held when the wait armed do not release it: a change delivered before the wait
        // may still be queued, so the hold waits for a frame captured since its mark.
        bakes.IsSettled = true;
        source.Collect();

        Assert.Single(collection: answered);

        bakes.Frames = 6;
        source.Collect();

        Assert.Equal(
            actual: answered.Select(selector: static answer => answer.Line),
            expected: ["world.wait bakes 600", "probe"]
        );

        bakelessSession.Enqueue(line: "world.wait bakes 5");
        bakeless.Collect();

        Assert.Equal(
            actual: bakelessAnswers.Select(selector: static answer => (answer.Result.IsError, answer.Result.Output)),
            expected: [(true, "[world.wait: refused (this host composes no renderer, so no mesh bake will ever settle)]")]
        );
    }
    // A wait for a condition names the condition, not a time: with no seconds it holds until the bakes settle.
    [Fact]
    public void ABakesWaitWithNoSecondsHoldsUntilTheBakesAreSettled() {
        using var row = HostRow.Build(definition: Fixtures.BuildDocument(), name: "boot");
        var bakes = new FlagBakes { Frames = 5 };
        var (source, session, answered) = Console(row, null, bakes);

        session.Enqueue("world.wait bakes");
        session.Enqueue("probe");
        for (var drain = 0; (drain < 8); drain++) { source.Collect(); }

        var armed = Assert.Single(answered);

        Assert.Equal(("world.wait bakes", false, "[world.wait: holding until the bakes are settled, from tick 0]"), (armed.Line, armed.Result.IsError, armed.Result.Output));
        bakes.IsSettled = true;
        bakes.Frames = 6;
        source.Collect();
        Assert.Equal(["world.wait bakes", "probe"], answered.Select(static answer => answer.Line));
    }
    [Fact]
    public void AResidencyWaitHoldsPastBakeCompletionUntilAdmittedGeometryLands() {
        using var row = HostRow.Build(definition: Fixtures.BuildDocument(), name: "boot");
        var bakes = new FlagBakes { Frames = 5, IsSettled = true };
        var (source, session, answered) = Console(row, null, bakes);
        session.Enqueue("world.wait residency 600");
        session.Enqueue("probe");
        source.Collect();
        bakes.Frames++;
        source.Collect();
        Assert.Single(answered);
        bakes.IsResident = true;
        source.Collect();
        Assert.Equal(["world.wait residency 600", "probe"], answered.Select(static answer => answer.Line));
    }

    [Fact]
    public void ACapturesWaitHoldsItsSessionUntilEveryCaptureHasLandedAndRefusesWithoutARenderer() {
        using var row = HostRow.Build(
            definition: Fixtures.BuildDocument(),
            name: "boot"
        );
        var readiness = new FlagReadiness { IsReady = true };

        var (source, session, answered) = Console(
            readiness: readiness,
            row: row
        );
        var (headless, headlessSession, headlessAnswers) = Console(
            readiness: null,
            row: row
        );

        // A capture is pending: the engine is ready, so only the capture's landing can release the hold.
        session.Enqueue(line: "world.wait captures 600");
        session.Enqueue(line: "probe");

        for (var drain = 0; (drain < 8); drain++) {
            source.Collect();
        }

        var armed = Assert.Single(collection: answered);

        Assert.Equal(
            actual: (armed.Line, armed.Result.IsError, armed.Result.Output),
            expected: ("world.wait captures 600", false, "[world.wait: holding until the captures have landed, at most 600 seconds, from tick 0]")
        );

        readiness.CapturesSettled = true;
        source.Collect();

        Assert.Equal(
            actual: answered.Select(selector: static answer => answer.Line),
            expected: ["world.wait captures 600", "probe"]
        );

        headlessSession.Enqueue(line: "world.wait captures 5");
        headless.Collect();

        Assert.Equal(
            actual: headlessAnswers.Select(selector: static answer => (answer.Result.IsError, answer.Result.Output)),
            expected: [(true, "[world.wait: refused (this host composes no renderer, so no capture will ever land)]")]
        );
    }

    [Fact]
    public void AWordOrClauseWaitGuessIsAnsweredWithTheRegisteredForms() {
        using var row = HostRow.Build(
            definition: Fixtures.BuildDocument(),
            name: "boot"
        );
        var (source, session, answered) = Console(
            readiness: new FlagReadiness(),
            row: row
        );

        session.Enqueue(line: "world.wait bake");
        session.Enqueue(line: "world.wait ready=10");
        source.Collect();

        Assert.Equal(2, answered.Count);
        Assert.True(answered[0].Result.IsError);
        Assert.StartsWith("[world.wait: unrecognized 'bake' — expected <ticks> | until <tick> | ready [<seconds>] | bakes [<seconds>]", answered[0].Result.Output);
        Assert.True(answered[1].Result.IsError);
        Assert.StartsWith("[world.wait: unrecognized 'ready=10' — write 'ready 10'; expected ", answered[1].Result.Output);
    }
}
