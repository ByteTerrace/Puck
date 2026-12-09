using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Puck.Abstractions.Pacing;
using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Hosting;
using Xunit;

namespace Puck.Launcher.Tests;

/// <summary>Control ingress remains live without an advancing simulation clock.</summary>
public sealed class HostLoopControlLawTests {
    private sealed class NoBindings : IInputBindings {
        public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) => null;
    }
    private sealed class ConsolePrincipal : IPrincipalResolver {
        public Principal PrincipalOf(int slot) => Principal.Console;
    }
    private sealed class HeldSimulation : IFixedStepSimulation {
        public bool AwaitsFrame => (Steps > 0);
        public uint RatePerSecond => 30;
        public int Steps { get; private set; }

        public bool HoldsClock(ulong withheldTicks) => AwaitsFrame;
        public void SettleOwedFrames() { }
        public void Step(in FixedStepContext context, in CommandSnapshot commands) => Steps++;
    }
    private sealed class ControlModule : ICommandModule {
        public int Calls { get; private set; }

        public IEnumerable<CommandDefinition> GetCommands() {
            yield return CommandDefinition.WithWireArgs(
                audience: CommandAudience.Anyone,
                name: "probe.control", description: "A presentation/control command that needs no tick.",
                bindability: CommandBindability.Unbindable,
                handler: (_, _) => { Calls++; return CommandResult.None; });
        }
    }
    private sealed class HeldRoot(ControlModule control, HeldSimulation simulation, bool hasSimulation) : IRenderRoot {
        public int Frames { get; private set; }
        public TextCommandSource Source { get; set; } = null!;

        public void Dispose() { }
        public RootFrame ProduceFrame(in FrameContext context) {
            Frames++;
            Assert.InRange(actual: Frames, low: 1, high: 2);
            Assert.Equal(expected: (hasSimulation ? 1 : 0), actual: simulation.Steps);
            if (Frames == 1) {
                // Arrives after the step drain: it must run during the held/no-pump iteration.
                Source.Enqueue(line: "probe.control");
            } else {
                Assert.Equal(expected: 1, actual: control.Calls);
                Source.Enqueue(line: "quit");
            }
            // An unfinished frame holds the completed tick in the real offscreen adapter.
            return new RootFrame(Surface: default, Render: FrameRender.Waiting(reason: "the capture's pipeline is still building"));
        }
    }

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public async Task ConsoleProgressesWhileFrameIsHeldOrNoSimulationExists(bool hasSimulation) {
        var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings { DisableDefaults = true });

        builder.Logging.ClearProviders();
        var control = new ControlModule();
        var simulation = new HeldSimulation();
        var root = new HeldRoot(control: control, hasSimulation: hasSimulation, simulation: simulation);

        builder.Services.AddSingleton<ICommandModule>(implementationInstance: control);
        builder.Services.AddSingleton<IRenderRoot>(implementationInstance: root);
        builder.Services.AddSingleton(implementationInstance: new OffscreenRenderOptions(height: 32, width: 32));
        if (hasSimulation) {
            builder.Services.AddSingleton<IPrincipalResolver, ConsolePrincipal>();
            builder.Services.AddSingleton(implementationInstance: simulation);
            builder.Services.AddFixedStepSimulation<HeldSimulation>(bindings: new NoBindings());
        }
        builder.Services.AddLauncherOffscreenTerminal();
        // The law owns ingress; do not open the test runner's stdin.
        for (var index = (builder.Services.Count - 1); (index >= 0); index--) {
            if ((builder.Services[index].ServiceType == typeof(IHostedService)) &&
                (builder.Services[index].ImplementationFactory is not null)) {
                builder.Services.RemoveAt(index: index);
            }
        }
        using var host = builder.Build();

        root.Source = host.Services.GetRequiredService<TextCommandSource>();
        await WindowedHostFixture.RunAsync(host: host);
        Assert.Equal(expected: 2, actual: root.Frames);
        Assert.Equal(expected: 1, actual: control.Calls);
    }
    private sealed class ManualTime : TimeProvider {
        private long m_timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => m_timestamp;
        public void Advance(TimeSpan elapsed) => m_timestamp += elapsed.Ticks;
    }

    private sealed class SliceSimulation(ManualTime time) : IFixedStepSimulation {
        private Action? m_wake;
        private bool m_started;
        private bool m_done;
        private long m_began;
        public uint RatePerSecond => 60;
        public bool AwaitsFrame => false;
        public bool StepExecuting => m_started && !m_done;
        public List<TimeSpan> Handoffs { get; } = [];
        public TerminalControl Terminal { get; set; } = null!;

        public void CompleteSlice() {
            if (!StepExecuting) { return; }
            m_done = true;
            m_wake?.Invoke();
        }
        public bool HoldsClock(ulong withheldTicks) => false;
        public void SettleOwedFrames() { }
        public void WakeOnStepProgress(Action? wake) => m_wake = wake;
        public void Step(in FixedStepContext context, in CommandSnapshot commands) => throw new NotSupportedException();

        public bool TryStep(in FixedStepContext context, in CommandSnapshot commands, WaitDeadline collectBy) {
            if (!m_started) {
                m_began = time.GetTimestamp();
                m_started = true;
                return false;
            }
            if (!m_done) { return false; }
            m_started = false;
            m_done = false;
            Handoffs.Add(time.GetElapsedTime(startingTimestamp: m_began));
            if (context.Tick == 0) {
                // The first wait service learns a collect cost above one period and leaves debt for the next tick.
                time.Advance(TimeSpan.FromMilliseconds(50));
            } else {
                Terminal.RequestExit();
            }
            return true;
        }
    }

    private sealed class SliceWaiter(ManualTime time, SliceSimulation simulation) : IPrecisionWaiter {
        public bool TryWait(TimeSpan duration) {
            time.Advance(duration);
            return true;
        }
        public bool TryWait(TimeSpan duration, WaitHandle wake, out bool woken) {
            simulation.CompleteSlice();
            woken = wake.WaitOne(millisecondsTimeout: 0);
            return woken || TryWait(duration);
        }
    }

    [Fact]
    public async Task OverdueHeadlessStepCollectsOnProgressDespiteAnOverPeriodEstimate() {
        var clock = new ManualTime();
        var simulation = new SliceSimulation(clock);
        var builder = Host.CreateApplicationBuilder(settings: new HostApplicationBuilderSettings { DisableDefaults = true });

        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<TimeProvider>(implementationInstance: clock);
        builder.Services.AddSingleton<IPrecisionWaiter>(implementationInstance: new SliceWaiter(clock, simulation));
        builder.Services.AddSingleton(implementationInstance: new LauncherOptions { ExitAfter = TimeSpan.FromSeconds(1) });
        builder.Services.AddSingleton<IPrincipalResolver, ConsolePrincipal>();
        builder.Services.AddSingleton(implementationInstance: simulation);
        builder.Services.AddFixedStepSimulation<SliceSimulation>(bindings: new NoBindings());
        builder.Services.AddLauncherHeadlessTerminal(readStandardInput: false);
        using var host = builder.Build();
        simulation.Terminal = host.Services.GetRequiredService<TerminalControl>();
        await WindowedHostFixture.RunAsync(host: host);

        Assert.Equal(expected: 2, actual: simulation.Handoffs.Count);
        // The fake worker says it is done as soon as the wait begins. No timer period should pass.
        Assert.Equal(expected: TimeSpan.Zero, actual: simulation.Handoffs[1]);
    }

    [Fact]
    public void RuntimeLockstepRetargetsTheRegisteredReplayPolicy() {
        var services = new ServiceCollection();

        services.AddLauncherTerminal();
        using var provider = services.BuildServiceProvider();
        var pacing = provider.GetRequiredService<HostPacing>();
        var presentation = provider.GetRequiredService<PresentPacingControl>();

        Assert.Same(expected: pacing, actual: presentation.HostPacing);
        Assert.False(condition: pacing.StepsOneTickPerFrame);
        presentation.SetTickLocked(locked: true);
        Assert.True(condition: pacing.StepsOneTickPerFrame);
        Assert.True(condition: presentation.ConvergesLighting);
        presentation.SetLightingConvergence(enabled: false);
        Assert.True(condition: pacing.StepsOneTickPerFrame);
        Assert.False(condition: presentation.ConvergesLighting);
        presentation.SetLightingConvergence(enabled: true);
        Assert.True(condition: presentation.ConvergesLighting);
        presentation.SetTickLocked(locked: false);
        Assert.False(condition: pacing.StepsOneTickPerFrame);
    }
}
