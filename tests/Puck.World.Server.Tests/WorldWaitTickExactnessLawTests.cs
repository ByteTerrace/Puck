using Puck.Commands;
using Puck.Hosting;
using Puck.Launcher;

using Puck.Maths;
using Puck.World.Protocol;
using Xunit;

namespace Puck.World.Server.Tests;

/// <summary>The real <c>world.wait</c> verb driven through the real <see cref="FixedStepPump"/>, the way every host loop
/// drives it: the console drains before every step, so a line held behind a wait runs right after the tick that
/// releases it, even when every step arrives in one catch-up burst. Each law carries its control — the same script
/// without the per-step drain, or through a session whose simulation lines are stamped with wall time, lands late.</summary>
public sealed class WorldWaitTickExactnessLawTests {
    private const ulong StepTicks = (FixedTickConversion.TicksPerSecond / 30UL);

    private sealed class NoBindings : IInputBindings {
        public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) => null;
    }
    private sealed class ConsolePrincipal : IPrincipalResolver {
        public Principal PrincipalOf(int slot) => Principal.Console;
    }
    // The wall clock far ahead of the simulation, as it is throughout a catch-up burst.
    private sealed class AheadClock : IInputClock {
        public ulong NowTicks => (StepTicks * 1_000UL);
    }
    // Publishes each completed tick to the wait gate at the end of its step, as WorldHostStep does.
    private sealed class TickPublishingSimulation(WorldConsoleWaitGate gate) : IFixedStepSimulation {
        public bool AwaitsFrame => false;

        public bool HoldsClock(ulong withheldTicks) => false;
        public void SettleOwedFrames() { }

        public ulong Completed { get; private set; }
        public uint RatePerSecond => 30U;

        public void Step(in FixedStepContext context, in CommandSnapshot commands) {
            Completed++;
            gate.PublishTick(tick: Completed);
        }
    }
    // probe.read answers at once with the ticks completed so far; probe.write applies with a tick's input, so it
    // records the ticks completed before the step that consumes it.
    private sealed class ProbeModule(Func<ulong> completed, List<string> log) : ICommandModule {
        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                bindability: CommandBindability.Unbindable,
                description: "Records the completed tick count.",
                handler: (_, _) => {
                    log.Add(item: $"read@{completed()}");

                    return CommandResult.None;
                },
                name: "probe.read"
            );
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                bindability: CommandBindability.Unbindable,
                description: "Records the completed tick count when its tick applies.",
                handler: (_, _) => {
                    log.Add(item: $"write@{completed()}");

                    return CommandResult.None;
                },
                name: "probe.write",
                routing: CommandRouting.Simulation
            );
        }
    }
    private sealed class Host : IDisposable {
        private readonly HostRow m_row;

        public Host(bool drainBeforeEveryStep) {
            m_row = HostRow.Build(
                definition: Fixtures.BuildDocument(),
                name: "boot"
            );

            var gate = new WorldConsoleWaitGate();

            Simulation = new TickPublishingSimulation(gate: gate);

            var registry = new CommandRegistry(modules: [
                new WorldWaitCommandModule(
                    authority: new FixedAuthority(instance: m_row.Instance),
                    gates: new FixedGate(gate: gate)
                ),
                new ProbeModule(
                    completed: () => Simulation.Completed,
                    log: Log
                ),
            ]);

            Router = new InputRouter(
                bindings: new NoBindings(),
                clock: new AheadClock(),
                principalResolver: new ConsolePrincipal(),
                registry: registry
            );
            Source = new TextCommandSource(registry: registry);
            Pump = new FixedStepPump(
                beforeStep: (drainBeforeEveryStep
                    ? _ => Source.Collect()
                    : null
                ),
                captureOriginTicks: 0UL,
                inputRouter: Router,
                registry: registry,
                simulation: Simulation
            );
        }

        public List<string> Log { get; } = [];

        public long Read(Puck.Abstractions.Counting.WorkKind kind) {
            Assert.True(m_row.Instance.Server.DisclosureWorkSource.TryRead(kind, out var value));
            return value;
        }
        public FixedStepPump Pump { get; }
        public InputRouter Router { get; }
        public TickPublishingSimulation Simulation { get; }
        public TextCommandSource Source { get; }

        // One host-loop iteration: the loop's own drain, then one Advance that owes every step at once.
        public void Burst(ulong steps) {
            Source.Collect();
            _ = Pump.Advance(
                deltaTicks: (steps * StepTicks),
                maxFrameTicks: ulong.MaxValue,
                stepTicks: StepTicks
            );
        }
        public void Dispose() {
            Router.Dispose();
            m_row.Dispose();
        }
    }

    [Theory]
    [InlineData(WorldDisclosureTier.Replica)]
    [InlineData(WorldDisclosureTier.Presentation)]
    [InlineData(WorldDisclosureTier.Frames)]
    public void AClockReadFollowsLiveAdmissionAndTheDisclosureCeiling(WorldDisclosureTier tier) {
        var allowed = true;
        var definition = new WorldDefinition(Simulation: new WorldSimulationDefaults(RateHz: 240));
        var view = new WorldRecipientView(definition: () => definition,
            arena: () => throw new InvalidOperationException("A clock read visited the arena."),
            recipient: Principal.Console, ceiling: tier, observes: () => allowed, images: new WorldDisclosureImages(),
            authority: "test", time: static () => default);
        var withheld = WorldProjection.Undisclosed.SimulationRateHz;
        var expected = tier == WorldDisclosureTier.Frames ? withheld : 240;
        Assert.Equal(expected, view.SimulationRateHz);
        using (view.Admit()) {
            allowed = false;
            Assert.Equal(expected, view.SimulationRateHz);
        }
        Assert.Equal(withheld, view.SimulationRateHz);
        allowed = true;
        definition = definition with { Simulation = new WorldSimulationDefaults(RateHz: 0) };
        Assert.Equal(tier == WorldDisclosureTier.Frames ? withheld : 0, view.SimulationRateHz);
    }

    [Fact]
    public void WaitingForTicksDoesNotMaterializeADisclosedDocument() {
        using var host = new Host(drainBeforeEveryStep: true);
        var documents = host.Read(WorldDisclosureImages.DefinitionCompositions);
        var rows = host.Read(WorldDisclosureImages.RowImages);
        host.Source.Enqueue(line: "world.wait 3");
        host.Source.Enqueue(line: "probe.read");
        host.Burst(steps: 5UL);
        Assert.Equal(["read@3"], host.Log);
        Assert.Equal(documents, host.Read(WorldDisclosureImages.DefinitionCompositions));
        Assert.Equal(rows, host.Read(WorldDisclosureImages.RowImages));
    }

    [Fact]
    public void AReadAfterAWaitLandsOnTheReleaseTickInsideOneBurst() {
        using var host = new Host(drainBeforeEveryStep: true);

        host.Source.Enqueue(line: "world.wait 20");
        host.Source.Enqueue(line: "probe.read");
        host.Source.Enqueue(line: "world.wait 10");
        host.Source.Enqueue(line: "probe.read");
        host.Burst(steps: 60UL);

        Assert.Equal(
            expected: ["read@20", "read@30"],
            actual: host.Log
        );
        Assert.Equal(
            expected: 60UL,
            actual: host.Simulation.Completed
        );
    }
    [Fact]
    public void ControlWithoutTheStepDrainTheReadLandsAtTheBurstsEnd() {
        using var host = new Host(drainBeforeEveryStep: false);

        host.Source.Enqueue(line: "world.wait 20");
        host.Source.Enqueue(line: "probe.read");
        host.Burst(steps: 60UL);
        host.Source.Collect();

        Assert.Equal(
            expected: ["read@60"],
            actual: host.Log
        );
    }
    [Fact]
    public void ASimulationLineAfterAWaitAppliesInTheNextStepInsideOneBurst() {
        using var host = new Host(drainBeforeEveryStep: true);

        host.Source.Enqueue(line: "world.wait 20");
        host.Source.Enqueue(line: "probe.write");
        host.Burst(steps: 60UL);

        Assert.Equal(
            expected: ["write@20"],
            actual: host.Log
        );
    }
    [Fact]
    public void ControlASessionStampedWithWallTimeMissesEveryStepOfTheBurst() {
        using var host = new Host(drainBeforeEveryStep: true);
        using var session = host.Source.CreateSession(
            principal: Principal.Console,
            simulationSink: host.Router.ConsoleTextSink
        );

        session.Enqueue(line: "world.wait 20");
        session.Enqueue(line: "probe.write");
        host.Burst(steps: 60UL);

        Assert.Empty(collection: host.Log);
    }
    [Fact]
    public void LinesQueuedBeforeTheFirstStepRunBeforeIt() {
        using var host = new Host(drainBeforeEveryStep: true);

        host.Source.Enqueue(line: "probe.read");
        host.Source.Enqueue(line: "probe.write");
        host.Burst(steps: 5UL);

        Assert.Equal(
            expected: ["read@0", "write@0"],
            actual: host.Log
        );
    }
}
