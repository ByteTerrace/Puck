
using Xunit;

namespace Puck.Commands.Tests;

/// <summary>Exercises the drain itself: how a session's own hold composes with the read-after-write barrier, and the
/// thread-safety the type's own remarks advertise — background producers enqueueing while the frame thread
/// collects.</summary>
public sealed class TextCommandSourceTests {
    private static TextCommandSource Source(List<string> submitted, out TextCommandSession session) {
        var registry = new CommandRegistry(modules: [new ProbeModule()]);
        var source = new TextCommandSource(registry: registry);

        session = source.CreateSession(
            onResult: (line, _) => submitted.Add(item: line),
            principal: Principal.Console
        );

        return source;
    }

    [Fact]
    public async Task AFailedHostScopeCompletesTheOperationAndDoesNotStrandOtherSessions() {
        var source = new TextCommandSource(new CommandRegistry(modules: []));
        using var scoped = source.CreateSession(
            principal: Principal.Console,
            scope: () => throw new IOException(message: "scope unavailable")
        );
        using var other = source.CreateSession(principal: Principal.Console);
        var failed = scoped.InvokeAsync(
            () => 1,
            cancellationToken: TestContext.Current.CancellationToken
        );
        var ready = other.InvokeAsync(
            () => 42,
            cancellationToken: TestContext.Current.CancellationToken
        );

        source.Collect();
        await Assert.ThrowsAsync<IOException>(testCode: async () => await failed);
        Assert.Equal(
            42,
            await ready
        );
        scoped.Dispose();
        var closed = scoped.InvokeAsync(
            () => 1,
            cancellationToken: TestContext.Current.CancellationToken
        );

        await Assert.ThrowsAsync<ObjectDisposedException>(testCode: async () => await closed);
    }
    [Fact]
    public async Task BackgroundProducersEnqueueWhileTheFrameThreadCollects() {
        const int LinesPerProducer = 250;
        const int Producers = 4;

        var registry = new CommandRegistry(modules: [new ProbeModule()]);
        var source = new TextCommandSource(registry: registry);
        var collected = new List<string>[Producers];
        var sessions = new TextCommandSession[Producers];

        for (var producer = 0; (producer < Producers); producer++) {
            var lines = new List<string>();

            collected[producer] = lines;
            // The result callback runs on the frame thread inside Collect, so a plain list per session is correct
            // here: what is under test is that the QUEUE is safe to write from another thread.
            sessions[producer] = source.CreateSession(
                onResult: (line, _) => lines.Add(item: line),
                principal: Principal.Console
            );
        }

        // Cancelled when the test body leaves, so a failed collection releases every producer rather than stranding it.
        using var producersStop = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);
        var producers = new Task[Producers];

        for (var producer = 0; (producer < Producers); producer++) {
            var index = producer;

            producers[producer] = Task.Factory.StartNew(
                action: () => {
                    for (var line = 0; (line < LinesPerProducer); line++) {
                        producersStop.Token.ThrowIfCancellationRequested();
                        sessions[index].Enqueue(line: $"probe {index} {line}");
                    }
                },
                cancellationToken: CancellationToken.None,
                creationOptions: TaskCreationOptions.LongRunning,
                scheduler: TaskScheduler.Default
            );
        }

        try {
            while (!producers.All(predicate: static producer => producer.IsCompleted)) {
                producersStop.Token.ThrowIfCancellationRequested();
                source.Collect();
                Thread.Yield();
            }
            await Task.WhenAll(producers).WaitAsync(cancellationToken: producersStop.Token);
            source.Collect();
        } finally {
            producersStop.Cancel();
        }

        for (var producer = 0; (producer < Producers); producer++) {
            // Exactly once, and in the order that producer wrote them: a session's queue is its own FIFO, and the
            // rotation that lets a blocked session step aside moves the whole stream rather than reordering it.
            Assert.Equal(
                actual: collected[producer],
                expected: [.. Enumerable.Range(
                        count: LinesPerProducer,
                        start: 0
                    ).Select(selector: line => $"probe {producer} {line}")]
            );
        }
    }
    [Fact]
    public async Task CancellationAfterExecutionStartsDoesNotMisreportAnAppliedOperation() {
        var source = Source(
            session: out var session,
            submitted: []
        );
        using var cancellation = new CancellationTokenSource();
        var operation = session.InvokeAsync(
            () => {
                cancellation.Cancel();
                return 42;
            },
            cancellation.Token
        );

        source.Collect();
        Assert.Equal(
            42,
            await operation
        );
    }
    [Fact]
    public async Task HostOperationWaitsForMutationAndSessionHoldWhileAnotherSessionRuns() {
        var registry = new CommandRegistry(modules: [new ProbeModule(), new DeferredModule()]);
        var router = new InputRouter(
            registry: registry,
            bindings: new EmptyBindings(),
            principalResolver: new ConsolePrincipal()
        );
        var source = new TextCommandSource(registry);
        using var session = source.CreateSession(
            principal: Principal.Console,
            simulationSink: router.ConsoleTextSink
        );
        using var other = source.CreateSession(principal: Principal.Console);

        session.Enqueue(line: "sim.defer payload");
        var ran = false;
        var operation = session.InvokeAsync(
            () => ran = true,
            cancellationToken: TestContext.Current.CancellationToken
        );
        var independent = other.InvokeAsync(
            () => 42,
            cancellationToken: TestContext.Current.CancellationToken
        );

        source.Collect();
        Assert.False(condition: ran);
        Assert.Equal(
            42,
            await independent
        );

        var held = true;

        session.HoldWhile(hold: () => held);
        var snapshot = router.SnapshotForTick(
            tick: 1UL,
            windowEndTick: ulong.MaxValue
        );

        registry.ApplySnapshot(snapshot: in snapshot);
        source.Collect();
        Assert.False(condition: ran);
        held = false;
        source.Collect();
        Assert.True(condition: await operation);
    }
    [Fact]
    public void AHeldSessionWithQueuedLinesAllocatesNothingBetweenPolls() {
        var held = true;
        var exits = 0;
        var registry = new CommandRegistry(modules: [new HoldModule(() => held), new ExitModule(() => exits++)]);
        var source = new TextCommandSource(registry);
        source.Enqueue("hold plain");
        source.Enqueue("# held comment");
        source.Enqueue("exit.host");
        source.Collect();

        Assert.Equal(0L, Puck.Abstractions.Counting.AllocationWindow.Least(() => {
            for (var frame = 0; frame < 128; frame++) { source.Collect(); }
        }));
        Assert.Equal(0, exits);
        held = false;
        source.Collect();
        Assert.Equal(1, exits);
    }

    // THE LAW: a line that ends the host, queued on the administrative session behind a mutation only a step applies
    // (with other lines between), waits for that step alone (AdministrativeExitAwaitsStep), which a host holding its tick
    // for a frame then takes; the lines run at the drain after the step, the exit last. Lines that do not end the host,
    // and an exit behind a hold of the session's own, are not such a wait.
    [Fact]
    public void AnExitQueuedBehindAPendingMutationAwaitsOnlyTheStepThatAppliesIt() {
        var exits = 0;
        var held = true;
        var registry = new CommandRegistry(modules: [new ProbeModule(), new DeferredModule(), new ExitModule(exit: () => exits++), new HoldModule(held: () => held)]);
        var router = new InputRouter(registry: registry, bindings: new EmptyBindings(), principalResolver: new ConsolePrincipal());

        registry.RouteSimulationTo(sink: router.ConsoleTextSink);

        var source = new TextCommandSource(registry);

        source.Enqueue(line: "sim.defer payload");
        source.Enqueue(line: "probe");
        source.Collect();
        Assert.True(condition: source.AdministrativeSessionAwaitsStep);
        Assert.False(condition: source.AdministrativeExitAwaitsStep);
        Step(router: router, registry: registry, tick: 1UL);
        source.Collect();

        source.Enqueue(line: "sim.defer payload");
        source.Enqueue(line: "probe");
        source.Enqueue(line: "exit.host");
        source.Collect();
        Assert.Equal(expected: 0, actual: exits);
        Assert.True(condition: source.AdministrativeExitAwaitsStep);
        Step(router: router, registry: registry, tick: 2UL);
        source.Collect();
        Assert.Equal(expected: 1, actual: exits);
        Assert.False(condition: source.AdministrativeExitAwaitsStep);

        // Behind the session's own hold, the exit waits for the hold, which no step of the host's releases.
        source.Enqueue(line: "hold plain");
        source.Enqueue(line: "sim.defer payload");
        source.Enqueue(line: "exit.host");
        source.Collect();
        Assert.False(condition: source.AdministrativeExitAwaitsStep);
        held = false;
        source.Collect();
        Step(router: router, registry: registry, tick: 3UL);
        source.Collect();
        Assert.Equal(expected: 2, actual: exits);

        static void Step(InputRouter router, CommandRegistry registry, ulong tick) {
            var snapshot = router.SnapshotForTick(tick: tick, windowEndTick: ulong.MaxValue);

            registry.ApplySnapshot(snapshot: in snapshot);
        }
    }
    [InlineData("identity plain")]
    [InlineData("identity \"quoted value\"")]
    [Theory]
    public void ImmediateHandlersReceiveTheOriginatingSessionOnBothTextPaths(string line) {
        TextCommandSession? observed = null;
        var registry = new CommandRegistry(modules: [new IdentityModule(observe: context => observed = context.TextSession)]);
        var source = new TextCommandSource(registry);
        using var session = source.CreateSession(principal: Principal.Console);

        session.Enqueue(line: line);
        source.Collect();
        Assert.Same(
            actual: observed,
            expected: session
        );
        _ = registry.Submit(line: line);
        Assert.Null(@object: observed);
    }
    [Fact]
    public async Task OperationFailureDoesNotStopTheDrainAndDisposalRefusesQueuedWork() {
        var source = Source(
            session: out var session,
            submitted: []
        );
        var failed = session.InvokeAsync<int>(
            () => throw new IOException(message: "operation failed"),
            cancellationToken: TestContext.Current.CancellationToken
        );
        var later = session.InvokeAsync(
            () => 42,
            cancellationToken: TestContext.Current.CancellationToken
        );

        source.Collect();
        await Assert.ThrowsAsync<IOException>(testCode: async () => await failed);
        Assert.Equal(
            42,
            await later
        );

        var abandoned = session.InvokeAsync<int>(
            () => throw new InvalidOperationException(message: "must not execute"),
            cancellationToken: TestContext.Current.CancellationToken
        );

        session.Dispose();
        source.Collect();
        await Assert.ThrowsAsync<ObjectDisposedException>(testCode: async () => await abandoned);
        Assert.Throws<ObjectDisposedException>(testCode: () => session.Enqueue(line: "probe closed"));
    }
    [Fact]
    public async Task QueuedCancellationSkipsTheDelegateAndDoesNotHoldLaterWork() {
        var source = Source(
            session: out var session,
            submitted: []
        );
        using var cancellation = new CancellationTokenSource();
        var ran = false;
        var cancelled = session.InvokeAsync(
            () => ran = true,
            cancellation.Token
        );
        var later = session.InvokeAsync(
            () => 42,
            cancellationToken: TestContext.Current.CancellationToken
        );

        cancellation.Cancel();
        source.Collect();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(testCode: async () => await cancelled);
        Assert.False(condition: ran);
        Assert.Equal(
            42,
            await later
        );
    }
    // Law: a session's own hold rotates only that session; another session's ready line runs in the same drain, which
    // is what lets a second control attachment answer while the first holds on a wait.
    [Fact]
    public void ASessionsOwnHoldHoldsOnlyThatSession() {
        var registry = new CommandRegistry(modules: [new ProbeModule()]);
        var source = new TextCommandSource(registry: registry);
        var first = new List<string>();
        var second = new List<string>();
        var firstHeld = true;
        var sessionOne = source.CreateSession(
            hold: () => firstHeld,
            onResult: (line, _) => first.Add(item: line),
            principal: Principal.Console
        );
        var sessionTwo = source.CreateSession(
            onResult: (line, _) => second.Add(item: line),
            principal: Principal.Console
        );

        sessionOne.Enqueue(line: "probe one");
        sessionTwo.Enqueue(line: "probe two");
        source.Collect();

        Assert.Empty(collection: first);
        Assert.Equal(actual: second, expected: ["probe two"]);

        firstHeld = false;
        source.Collect();

        Assert.Equal(actual: first, expected: ["probe one"]);
    }
    // Law: in a session that settles results, a line that holds its session answers when the hold ends, with its
    // release report or else its own result, even with no line queued behind it; a session that reports at submit
    // time answers at once. A hold still standing when the session's answer is due ends with a refusal.
    [Fact]
    public void AHoldingLineInASettlingSessionAnswersWhenItsHoldEnds() {
        var held = true;
        var settled = new List<(string Line, CommandResult Result)>();
        var submitted = new List<(string Line, CommandResult Result)>();
        var source = new TextCommandSource(registry: new CommandRegistry(modules: [new ProbeModule(), new HoldModule(held: () => held)]));
        using var settling = source.CreateSession(
            onSettled: (line, result) => settled.Add(item: (line, result)),
            principal: Principal.Console
        );
        using var immediate = source.CreateSession(
            onResult: (line, result) => submitted.Add(item: (line, result)),
            principal: Principal.Console
        );

        settling.Enqueue(line: "hold report");
        settling.Enqueue(line: "probe after");
        immediate.Enqueue(line: "hold plain");
        source.Collect();
        source.Collect();
        Assert.Empty(collection: settled);
        Assert.Equal(
            actual: submitted.Select(selector: static answer => answer.Line),
            expected: ["hold plain"]
        );

        held = false;
        source.Collect();
        Assert.Equal(
            actual: settled.Select(selector: static answer => (answer.Line, answer.Result.Output)),
            expected: [("hold report", "[hold: released]"), ("probe after", "")]
        );

        // A hold with no report answers with the line's own result, and with no line behind it the drain still reads it.
        settled.Clear();
        held = true;
        settling.Enqueue(line: "hold plain");
        source.Collect();
        Assert.Empty(collection: settled);
        held = false;
        source.Collect();
        Assert.Equal(
            actual: settled.Select(selector: static answer => (answer.Line, answer.Result.Output)),
            expected: [("hold plain", "[hold: armed]")]
        );

        // An answer already due ends the hold at the next drain: the report learns why, and a hold with no report
        // refuses by name.
        settled.Clear();
        held = true;
        settling.AnswerDeadline = new TextAnswerDeadline(
            budget: TimeSpan.Zero,
            clock: TimeProvider.System
        );
        settling.Enqueue(line: "hold report");
        settling.Enqueue(line: "hold plain");
        source.Collect();
        source.Collect();
        Assert.Equal(
            actual: settled.Select(selector: static answer => (answer.Line, answer.Result.IsError, answer.Result.Output)),
            expected: [
                ("hold report", true, "[hold: answer due]"),
                ("hold plain", true, "[wire.hold: 'hold plain' still held its session when this call's answer was due; the session no longer waits for it, so inspect state before any retry]"),
            ]
        );
    }
    // Law: a session that settles nothing (a piped script) still hears a refusing release report, which a held pick's
    // timeout relies on; a successful report and a hold with no report add no line.
    [Fact]
    public void AHoldInASessionThatSettlesNothingStillPublishesItsRefusal() {
        var held = true;
        var published = new List<(string Line, CommandResult Result)>();
        var source = new TextCommandSource(registry: new CommandRegistry(modules: [new HoldModule(held: () => held)]));
        using var piped = source.CreateSession(
            onResult: (line, result) => published.Add(item: (line, result)),
            principal: Principal.Console
        );

        piped.Enqueue(line: "hold refuse");
        source.Collect();
        Assert.Equal(
            actual: published.Select(selector: static answer => answer.Line),
            expected: ["hold refuse"]
        );

        held = false;
        source.Collect();
        Assert.Equal(
            actual: published.Select(selector: static answer => (answer.Line, answer.Result.IsError, answer.Result.Output)),
            expected: [("hold refuse", false, "[hold: armed]"), ("hold refuse", true, "[hold: refused]")]
        );

        published.Clear();
        held = true;
        piped.Enqueue(line: "hold report");
        piped.Enqueue(line: "hold plain");
        source.Collect();
        held = false;
        source.Collect();
        source.Collect();
        Assert.Equal(
            actual: published.Select(selector: static answer => answer.Line),
            expected: ["hold report", "hold plain"]
        );

        published.Clear();
        piped.AnswerDeadline = new TextAnswerDeadline(
            budget: TimeSpan.Zero,
            clock: TimeProvider.System
        );
        held = true;
        piped.Enqueue(line: "hold plain");
        source.Collect();
        source.Collect();
        Assert.Equal(
            actual: published.Select(selector: static answer => (answer.Line, answer.Result.IsError)),
            expected: [("hold plain", false), ("hold plain", true)]
        );
    }
    [Fact]
    public void APendingStdinAnswerCanPublishItsSuccessfulReleaseBeforeTheNextLine() {
        var held = true;
        var published = new List<(string Line, string Output)>();
        var source = new TextCommandSource(new CommandRegistry([new HoldModule(held: () => held), new ProbeModule()]));
        using var session = source.CreateSession(principal: Principal.Console,
            onResult: (line, result) => published.Add(item: (line, result.Output)));

        session.Enqueue(line: "hold publish");
        session.Enqueue(line: "probe after");
        source.Collect();
        Assert.Equal(actual: published, expected: [("hold publish", "[hold: armed]")]);
        held = false;
        source.Collect();
        Assert.Equal(actual: published, expected: [("hold publish", "[hold: armed]"), ("hold publish", "[hold: released]"), ("probe after", "")]);
    }

    // exit.host ends the host, as a launcher's quit does, counting each run.
    private sealed class ExitModule(Action exit) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.Verb(
                audience: CommandAudience.Anyone,
                name: "exit.host",
                description: "Ends the host, as the law counts.",
                valueKind: CommandValueKind.Digital,
                handler: _ => {
                    exit();

                    return CommandResult.None;
                },
                bindability: CommandBindability.Unbindable
            ) with { EndsHost = true };
        }
    }
    // hold report arms a hold that reports its release; hold plain arms one with no report.
    private sealed class HoldModule(Func<bool> held) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                name: "hold",
                description: "Holds the issuing session while the law's flag is set.",
                bindability: CommandBindability.Unbindable,
                handler: (context, args) => {
                    context.TextSession!.HoldWhile(
                        hold: held,
                        released: args[0].ToString() switch {
                            "refuse" => static _ => CommandResult.Error(output: "[hold: refused]"),
                            "report" or "publish" => static deadlinePassed => (deadlinePassed ? CommandResult.Error(output: "[hold: answer due]") : new CommandResult(Output: "[hold: released]")),
                            _ => null,
                        },
                        publishResult: args.Is(index: 0, value: "publish")
                    );

                    return new CommandResult(Output: "[hold: armed]");
                }
            );
        }
    }
    private sealed class IdentityModule(Action<CommandContext> observe) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                name: "identity",
                description: "Records the issuing session.",
                bindability: CommandBindability.Unbindable,
                handler: (context, _) => {
                    observe(context);
                    return CommandResult.None;
                }
            );
        }
    }
    private sealed class ConsolePrincipal : IPrincipalResolver {
        public Principal PrincipalOf(int slot) => Principal.Console;
    }
    private sealed class EmptyBindings : IInputBindings {
        public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) => null;
    }
    private sealed class DeferredModule : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                name: "sim.defer",
                description: "Folds into the tick's snapshot instead of running inline.",
                handler: static (_, _) => CommandResult.None,
                bindability: CommandBindability.Unbindable,
                routing: CommandRouting.Simulation
            );
        }
    }
    private sealed class GateModule(Action arm) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.Verb(
                audience: CommandAudience.Anyone,
                name: "step",
                description: "Arms the source's hold gate from inside the drain.",
                valueKind: CommandValueKind.Digital,
                handler: _ => {
                    arm();

                    return CommandResult.None;
                },
                bindability: CommandBindability.Unbindable
            );
        }
    }
    private sealed class ProbeModule : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                name: "probe",
                description: "Accepts any trailing tokens and does nothing.",
                handler: static (_, _) => CommandResult.None,
                bindability: CommandBindability.Unbindable
            );
        }
    }
}
