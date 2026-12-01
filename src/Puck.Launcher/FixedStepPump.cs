using Puck.Abstractions.Waiting;
using Puck.Commands;
using Puck.Hosting;
using Puck.Maths;

namespace Puck.Launcher;

/// <summary>
/// The shared deterministic fixed-step pump every host loop drives: the windowed run loop
/// (<c>LauncherWindowHostedService</c>), the headless tick host (<c>HeadlessTickHostedService</c>) and the offscreen
/// host (<c>OffscreenTickHostedService</c>). It owns the input→simulation contract in one place — the host's console
/// drain → <c>InputRouter.SnapshotForTick</c> → <c>CommandRegistry.ApplySnapshot</c> → <c>IFixedStepSimulation.Step</c>,
/// in that EXACT order, every step — so a boot-shape swap can never reorder it. Draining before every step, not once
/// per host frame, is what makes console work exact against ticks: a line held behind a tick wait runs between the step
/// that released it and the next.
/// </summary>
/// <remarks><para>It has two ways to be driven, one per pacing rule. A host paced to the wall clock (a window's present
/// cadence, or a headless waitable-timer loop) hands <see cref="Advance"/> the wall interval it sampled, and the pump
/// turns it into every whole step now due, several after a slow host frame, for at most one step's period of wall
/// time a call, owing the rest to the calls after it. A host whose time is its own iteration count
/// (the offscreen host, one step per produced frame, and an unpaced headless run) calls <see cref="TryStep"/>, which runs
/// at most one step whatever the interval was. Not thread-safe: driven from one pump thread per boot shape, same as the
/// state it wraps.</para>
/// <para>The two differ in what they do about a simulation that executes its step on a thread of its own.
/// <see cref="TryStep"/> waits for the step, since its host shows exactly that tick. <see cref="Advance"/> waits for
/// none: it hands a step over and returns while it executes, so its host goes on to produce a frame beside it, and the
/// steps still due behind it follow when it is collected: after the frame (<see cref="ContinueBurst"/>, which runs the
/// control phase before each step it begins, from the iteration's own input capture) or in the host's next call. Only
/// a step that will owe the host a frame (<see cref="IFixedStepSimulation.NextStepOwesFrame"/>) is waited for, for no
/// longer than the pump's wait allowance. <see cref="Resume"/> collects the step in progress and begins none, for a
/// host's pacing wait. A step is counted by the call that collected it.</para>
/// <para><b><see cref="Advance"/> is safe across a change of <c>stepTicks</c> between calls</b> (e.g. a portal
/// crossing into a differently-rated world, per the four-world charter's "no restart" contract) — a design necessity
/// once the simulation rate stops being <c>SimulationRate</c>'s compile-time constant. <see cref="ElapsedTicks"/> and
/// <see cref="AccumulatorTicks"/> are already expressed in engine ticks, the rate-independent unit, so they need no
/// special handling. <see cref="FixedStepContext.Tick"/> is a step ORDINAL — "the zero-based simulation tick being
/// advanced" per its own doc, i.e. how many steps this pump has run, never a time coordinate — so it is tracked as
/// its own monotonic counter rather than re-derived from <c>ElapsedTicks / stepTicks</c>, which silently assumes
/// <c>stepTicks</c> never changed. This makes the pump's OWN bookkeeping correct across a rate change; it does not
/// make a tick number a shared coordinate ACROSS worlds running different rates at once — <c>WorldInstanceHost</c>'s
/// own "Per-instance scheduling" remark now advances each non-boot instance on its OWN authored <c>simulation.rateHz</c>,
/// banking this pump's master-timeline delta (the boot-derived cadence it drives) into each instance's own accumulator
/// and stepping it on its own width, so every instance keeps its own tick ordinal. This pump drives only that master
/// cadence they bank against, never one rate they all share.</para></remarks>
public sealed class FixedStepPump {
    // What the gate before a step decided.
    private enum StepGate {
        Steps,
        RateChanged,
        Withheld,
    }

    private readonly Action<bool>? m_beforeStep;
    private readonly bool m_holdsClock;
    private readonly InputRouter m_inputRouter;
    private readonly Func<bool>? m_mayStep;
    private readonly CommandRegistry m_registry;
    private readonly IFixedStepSimulation m_simulation;
    private readonly IInputClock? m_wallClock;
    private readonly HostFrameTimeline? m_timeline;

    private bool m_iterationDrained;
    private ulong m_accumulatorTicks;
    private ulong m_completedStepCount;
    private FixedStepContext m_pendingContext;
    private CommandSnapshot m_pendingCommands;
    // Whether the step in progress will owe the host a frame when it completes, read as it began: such a step is
    // waited for however it is resumed.
    private bool m_pendingOwesFrame;

    /// <summary>Whether this pump has applied the input for a tick still in progress.</summary>
    public bool StepPending => m_pendingContext.StepTicks != 0;
    /// <summary>Gets whether the simulation stands at a tick boundary: no step is in progress, or the one in progress can
    /// no longer finish (<see cref="IFixedStepSimulation.StepInterrupted"/>). Console work runs only here, so no line
    /// reads or writes a tick that is half stepped.</summary>
    public bool AtTickBoundary => !StepPending || m_simulation.StepInterrupted;
    private ulong m_elapsedTicks;

    /// <summary>Initializes the pump over one simulation/router/registry triple and wires the Simulation-phase console
    /// drain — the ONE place either boot shape registers it, so neither can wire it differently.</summary>
    /// <param name="simulation">The fixed-step simulation this pump steps.</param>
    /// <param name="inputRouter">The per-tick command mixer this pump snapshots.</param>
    /// <param name="registry">The command registry Simulation-phase entries apply through.</param>
    /// <param name="captureOriginTicks">The input clock's tick origin at pump construction — the pin newly captured
    /// input is measured against (see <see cref="CaptureOriginTicks"/>).</param>
    /// <param name="beforeStep">Runs immediately before every step, ahead of its input snapshot — the host's control
    /// phase, so a line released by the step just completed (a <c>world.wait</c> deadline) runs before the next step
    /// rather than after the rest of a catch-up burst. Its argument is <see cref="AtTickBoundary"/>: before a step that
    /// resumes one still in progress it is <see langword="false"/>, and the host drains no console line then.
    /// <see langword="null"/> drains nothing between steps.</param>
    /// <param name="mayStep">Asked after <paramref name="beforeStep"/> and before every step; <see langword="false"/>
    /// ends this call's stepping and discards the whole steps still due (see <see cref="Advance"/>).
    /// <see langword="null"/> always steps.</param>
    /// <param name="holdsClock">Whether this pump holds its clock for owed frames: before every step it asks
    /// <see cref="IFixedStepSimulation.HoldsClock"/>, and a step the simulation holds is withheld (see
    /// <see cref="Advance"/>). Windowed and offscreen hosts hold; a headless host does not.</param>
    /// <param name="wallClock">The wall clock, in engine ticks, a catch-up burst of <see cref="Advance"/> is bounded
    /// by: once a burst has spent one step's period of wall time, the call ends and the steps still due stay owed.
    /// <see langword="null"/> bounds a burst by simulated time alone.</param>
    /// <param name="timeline">The host's tick-cost and shed-step recorder, or null for an unobserved pump.</param>
    /// <exception cref="ArgumentNullException"><paramref name="simulation"/>, <paramref name="inputRouter"/> or
    /// <paramref name="registry"/> is <see langword="null"/>.</exception>
    public FixedStepPump(IFixedStepSimulation simulation, InputRouter inputRouter, CommandRegistry registry, ulong captureOriginTicks, Action<bool>? beforeStep = null, Func<bool>? mayStep = null, bool holdsClock = true, IInputClock? wallClock = null, HostFrameTimeline? timeline = null) {
        ArgumentNullException.ThrowIfNull(argument: simulation);
        ArgumentNullException.ThrowIfNull(argument: inputRouter);
        ArgumentNullException.ThrowIfNull(argument: registry);

        m_simulation = simulation;
        m_inputRouter = inputRouter;
        m_registry = registry;
        m_beforeStep = beforeStep;
        m_holdsClock = holdsClock;
        m_mayStep = mayStep;
        m_wallClock = wallClock;
        m_timeline = timeline;
        CaptureOriginTicks = captureOriginTicks;

        // The console text door's OWN sink — bound to the Console principal when the router built it (InputRouter's
        // own documented rule), so wiring it here cannot choose what a submitted line acts as.
        m_registry.RouteSimulationTo(sink: m_inputRouter.ConsoleTextSink);
    }

    /// <summary>The sub-step remainder held since the last whole step, used only for scheduling due steps. A step in
    /// progress has not left it: its width is spent when it completes.</summary>
    public ulong AccumulatorTicks => m_accumulatorTicks;
    /// <summary>Gets the remainder less the step in progress (<see cref="StepPending"/>): the time still owed a step
    /// that has not begun, which decides whether the next call begins one.</summary>
    public ulong UnbegunTicks => (m_accumulatorTicks - Math.Min(m_accumulatorTicks, m_pendingContext.StepTicks));
    /// <summary>The input clock's tick origin newly captured input is measured against — rebased by every host
    /// interval the pump does not step (the steps <see cref="Advance"/> sheds past its bound, discards or withholds,
    /// and whatever an interval handed to
    /// <see cref="TryStep"/> exceeds its one step by), so newly captured input stays due now rather than waiting out
    /// host time the simulation never steps.</summary>
    public ulong CaptureOriginTicks { get; private set; }
    /// <summary>The exact engine time this pump has advanced the simulation by.</summary>
    public ulong ElapsedTicks => m_elapsedTicks;

    /// <summary>Runs the iteration's control phase even when no step is due. The first step reuses it; later steps in a
    /// catch-up burst still run it before each input snapshot.</summary>
    public void BeginIteration() {
        RunControlPhase();
        m_iterationDrained = true;
    }

    private void RunControlPhase() {
        var atBoundary = AtTickBoundary;
        var window = atBoundary ? m_simulation.TickBoundary : null;

        window?.Open(drain: !StepPending);
        try {
            m_beforeStep?.Invoke(atBoundary);
        } finally {
            window?.Close();
        }
    }
    /// <summary>Creates the pump every launcher host loop drives: it drains the console before every step, holds the
    /// first step until piped standard input no longer can hold it, stops stepping once <c>quit</c> has run, and bounds
    /// a catch-up burst by the wall time <paramref name="inputClock"/> reads.</summary>
    /// <param name="simulation">The registered fixed-step simulation, or <see langword="null"/> when none is.</param>
    /// <param name="inputRouter">The router registered with <paramref name="simulation"/>.</param>
    /// <param name="registry">The command registry.</param>
    /// <param name="inputClock">The input clock whose current reading pins the capture origin, and the wall clock a
    /// burst is bounded by.</param>
    /// <param name="textSource">The console text source, whose administrative session can release the first step.</param>
    /// <param name="controlPhase">The host loop's control phase, run before every step with
    /// <see cref="AtTickBoundary"/>: at a boundary it drains <paramref name="textSource"/> and flushes the console
    /// output.</param>
    /// <param name="terminal">The terminal whose exit request stops stepping.</param>
    /// <param name="inputBacklog">The standard-input backlog the first step is held on.</param>
    /// <param name="holdsClock">Whether the pump holds its clock for owed frames, as windowed and offscreen hosts
    /// do.</param>
    /// <param name="timeline">The host's tick-cost and shed-step recorder, or null for an unobserved pump.</param>
    /// <returns>The pump, or <see langword="null"/> when no simulation is registered.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="registry"/>, <paramref name="inputClock"/>,
    /// <paramref name="textSource"/>, <paramref name="controlPhase"/>, <paramref name="terminal"/>, or
    /// <paramref name="inputBacklog"/> is <see langword="null"/>.</exception>
    /// <remarks>The first step waits until the standard-input backlog is released (input ended, failed, is a
    /// terminal, or its writer had written nothing when first read) or the administrative session cannot progress
    /// without a step (<see cref="TextCommandSource.AdministrativeSessionAwaitsStep"/>). Either way every line ahead
    /// of that point has run, however the writer chunked the pipe. The release is sampled before the drain: the reader
    /// releases only after queuing every line it read, so a release seen before the drain is a release whose lines the
    /// drain takes. Once one step has run, the gate never holds again.</remarks>
    public static FixedStepPump? CreateHosted(IFixedStepSimulation? simulation, InputRouter? inputRouter, CommandRegistry registry, IInputClock inputClock, TextCommandSource textSource, Action<bool> controlPhase, TerminalControl terminal, StandardInputBacklog inputBacklog, bool holdsClock, HostFrameTimeline? timeline = null) {
        ArgumentNullException.ThrowIfNull(argument: registry);
        ArgumentNullException.ThrowIfNull(argument: inputClock);
        ArgumentNullException.ThrowIfNull(argument: textSource);
        ArgumentNullException.ThrowIfNull(argument: controlPhase);
        ArgumentNullException.ThrowIfNull(argument: terminal);
        ArgumentNullException.ThrowIfNull(argument: inputBacklog);

        if (
            (simulation is null) ||
            (inputRouter is null)
        ) {
            return null;
        }

        var inputReleased = false;
        var started = false;

        return new FixedStepPump(
            beforeStep: atBoundary => {
                inputReleased = !inputBacklog.IsHolding;
                controlPhase(atBoundary);
            },
            captureOriginTicks: inputClock.NowTicks,
            holdsClock: holdsClock,
            inputRouter: inputRouter,
            mayStep: () => {
                started = (started || inputReleased || textSource.AdministrativeSessionAwaitsStep);

                return (started && !terminal.IsExitRequested);
            },
            registry: registry,
            simulation: simulation,
            wallClock: inputClock,
            timeline: timeline
        );
    }
    /// <summary>Consumes one sampled wall-clock delta: accumulates it, sheds the whole steps the time owed holds past
    /// <paramref name="maxFrameTicks"/> (rebasing <see cref="CaptureOriginTicks"/> by them and counting them as shed),
    /// and runs the whole <paramref name="stepTicks"/>-sized steps now due — drain, snapshot, apply, step, in that
    /// order, every time.</summary>
    /// <param name="deltaTicks">The sampled wall-clock delta since the previous call, in engine ticks.</param>
    /// <param name="maxFrameTicks">The most time the pump keeps owed to catch up, beyond the step in progress, in engine
    /// ticks: the bound past which a runaway frame or a stall is shed rather than stepped.</param>
    /// <param name="stepTicks">The step size in engine ticks for steps run by THIS call. May differ from the value
    /// a previous call used (see remarks) — the pump's own bookkeeping stays correct either way.</param>
    /// <returns>The number of whole steps run.</returns>
    /// <remarks><para>The steps of one call are taken one at a time with the console drain before each, so a catch-up
    /// burst is indistinguishable, command for command, from the same steps taken one per call: a session released
    /// by step N runs its next line before step N+1 steps.</para>
    /// <para>A step the host may not take (<c>mayStep</c> answers <see langword="false"/>: its boot input is not yet
    /// read, or it is exiting) ends the call, and the whole steps still due are discarded rather than owed. The
    /// capture pin is rebased by them exactly as for a clamped frame, so nothing bursts when stepping resumes.</para>
    /// <para>A drain may change the simulation's own rate (a <c>world.load</c> of a differently-rated document).
    /// The call then stops without discarding anything, so the host resolves the new step width before the time
    /// already accumulated is spent.</para>
    /// <para>A step after which the simulation <see cref="IFixedStepSimulation.AwaitsFrame"/> also ends the call
    /// without discarding anything, so the host composes the frame that step owes before the next step runs.</para>
    /// <para>A pump that holds its clock asks <see cref="IFixedStepSimulation.HoldsClock"/> before every step, after
    /// the drain and the <c>mayStep</c> gate. A held step ends the call and discards the whole steps still due, with
    /// the capture pin rebased, exactly as a gated one does: the time spent waiting for the frame is never stepped,
    /// so the simulation neither passes the tick the frame must show nor bursts once the frame is served.</para>
    /// <para>A pump given a wall clock also bounds each call by what its steps cost: once the steps of one call have
    /// taken one step's period of wall time on this thread, or the steps of the burst have taken one step's period to
    /// execute on the simulation's own thread (read from the timeline's tick lane), the call ends and the steps still
    /// due stay owed, for the next call to go on with. A call always takes its first due step. So while a step costs
    /// less than its period the World catches up a slow frame or a stall over the iterations after it and holds its
    /// rate, each iteration spending at most a period on it; once a step costs more, the time owed grows to
    /// <paramref name="maxFrameTicks"/> and what passes it is shed: the World runs slower than real time instead of
    /// running ever further behind, and every step it never takes is counted. What a step computes from its state and
    /// its snapshot is unchanged; only how much simulated time a slow frame catches up is.</para></remarks>
    public int Advance(ulong deltaTicks, ulong maxFrameTicks, ulong stepTicks) {
        m_accumulatorTicks += deltaTicks;

        // The host time shed past the bound is never stepped, but a holding pump still withholds it: a capture's hold
        // budget is spent in host time, so a slow frame charges its whole interval, never only the part kept.
        var dropped = ShedPast(boundTicks: maxFrameTicks, stepTicks: stepTicks);

        var stepCount = 0;
        var ratePerSecond = m_simulation.RatePerSecond;
        var burstStartTicks = (m_wallClock?.NowTicks ?? 0UL);

        while (StepPending || (m_accumulatorTicks >= stepTicks)) {
            var heldTicks = ((m_accumulatorTicks / stepTicks) * stepTicks);
            var gate = Gate(
                ratePerSecond: ratePerSecond,
                withheldTicks: (heldTicks + dropped)
            );

            dropped = 0UL;

            if (gate == StepGate.RateChanged) {
                m_burstCostTicks = 0UL;
                break;
            }

            if (gate == StepGate.Withheld) {
                CaptureOriginTicks += heldTicks;
                m_accumulatorTicks -= heldTicks;
                m_burstCostTicks = 0UL;

                break;
            }

            var width = StepPending ? m_pendingContext.StepTicks : stepTicks;

            // No step is waited for: one left executing ends the call, and the steps due behind it begin once it is
            // collected, since the next step's input needs its results.
            if (!Step(collection: StepCollection.Polls, stepTicks: width)) { break; }
            stepCount++;

            var spent = (m_wallClock?.NowTicks ?? burstStartTicks) - burstStartTicks;

            if (!FinishPacedStep(width: width, stepTicks: stepTicks, rate: ratePerSecond, spent: spent)) { break; }
        }

        return stepCount;
    }
    /// <summary>Collects the step in progress and goes on with the steps the iteration's interval made due behind it,
    /// each begun as <see cref="Advance"/> begins one: after the control phase and from the iteration's own input
    /// capture. It samples no new interval, so it takes only steps that were already due when the iteration's step
    /// section ran. A host calls it after it produces its frame, so a burst's later steps execute beside the next
    /// frame instead of holding this one.</summary>
    /// <param name="stepTicks">The step size the iteration resolved, in engine ticks.</param>
    /// <returns>The number of whole steps collected.</returns>
    public int ContinueBurst(ulong stepTicks) => (StepPending ? Advance(deltaTicks: 0UL, maxFrameTicks: ulong.MaxValue, stepTicks: stepTicks) : 0);
    /// <summary>Runs at most one <paramref name="stepTicks"/>-sized step — drain, snapshot, apply, step — whatever host
    /// interval preceded the call: the pacing of a host whose time is its own iteration count, never the wall clock, so
    /// a slow host iteration (a first render, a rebuild, a hitch) is followed by one step, not a catch-up burst.
    /// <para>The pump keeps no accumulator on this path (<see cref="AccumulatorTicks"/> stays zero), so a frame a host
    /// composes after it presents exactly the tick the step completed. Whatever an interval exceeds its one step by is
    /// host time the simulation never steps, and rebases the capture pin before the step snapshots its input, so input
    /// captured during a slow iteration is due in the step after it.</para></summary>
    /// <param name="intervalTicks">The host interval since the previous call, in engine ticks. It decides no step: it
    /// rebases <see cref="CaptureOriginTicks"/> by whatever of it is not stepped, and is the host time a holding pump
    /// withholds when the simulation holds its clock.</param>
    /// <param name="stepTicks">The step size in engine ticks. May differ from the value a previous call used.</param>
    /// <returns><see langword="true"/> when the step ran; <see langword="false"/> when the host may not step
    /// (<c>mayStep</c>), the drain changed the simulation's rate, or a holding pump's simulation withheld the
    /// step.</returns>
    public bool TryStep(ulong intervalTicks, ulong stepTicks) {
        if (StepPending) {
            CaptureOriginTicks += intervalTicks;
            _ = Gate(ratePerSecond: m_simulation.RatePerSecond, withheldTicks: intervalTicks);
            return Step(collection: StepCollection.Waits, stepTicks: m_pendingContext.StepTicks);
        }
        var unstepped = ((intervalTicks > stepTicks)
            ? (intervalTicks - stepTicks)
            : 0UL);

        CaptureOriginTicks += unstepped;

        if (Gate(
            ratePerSecond: m_simulation.RatePerSecond,
            withheldTicks: intervalTicks
        ) != StepGate.Steps) {
            CaptureOriginTicks += (intervalTicks - unstepped);

            return false;
        }

        return Step(collection: StepCollection.Waits, stepTicks: stepTicks);
    }
    /// <summary>Spends a host interval without stepping, for a host that holds its tick while the tick's frame has not
    /// rendered: the simulation steps none of that time, so it rebases <see cref="CaptureOriginTicks"/> by all of it,
    /// and input captured meanwhile is due in the step after the hold. A pump that holds its clock also hands the
    /// interval to <see cref="IFixedStepSimulation.HoldsClock"/>, the one place a capture's hold is decided and charged,
    /// so a capture owed a frame spends its hold budget during a frame hold exactly as during a withheld step, and is
    /// refused once the budget is spent; the frame hold itself continues until the frame renders.</summary>
    /// <param name="intervalTicks">The host interval since the previous call, in engine ticks.</param>
    public void Hold(ulong intervalTicks) {
        CaptureOriginTicks += intervalTicks;

        if (m_holdsClock) {
            _ = m_simulation.HoldsClock(withheldTicks: intervalTicks);
        }
    }

    // Drains the console before a step, then decides whether the step runs: it does not when the drain changed the
    // simulation's rate (read before the drain as ratePerSecond), when the host may not step, or when a holding pump's
    // simulation withholds it, spending withheldTicks of host time.
    private StepGate Gate(uint ratePerSecond, ulong withheldTicks) {
        if (m_iterationDrained) { m_iterationDrained = false; } else { RunControlPhase(); }

        if (StepPending) { return StepGate.Steps; }

        if (m_simulation.RatePerSecond != ratePerSecond) {
            return StepGate.RateChanged;
        }

        return ((
            !(m_mayStep?.Invoke() ?? true) ||
            (m_holdsClock && m_simulation.HoldsClock(withheldTicks: withheldTicks))
        )
            ? StepGate.Withheld
            : StepGate.Steps
        );
    }
    /// <summary>Resumes the step in progress without waiting for it: collects what the simulation's own thread has
    /// finished and hands over what follows in the same step. It starts no new step, so it closes no input: a host
    /// calls it after it produces its frame and from its pacing wait, where no input capture or console drain has
    /// run.</summary>
    /// <param name="waitsForFrame">Whether a step that will owe the host a frame
    /// (<see cref="IFixedStepSimulation.NextStepOwesFrame"/>) is waited for, up to the pump's allowance; <see langword="false"/>
    /// for a caller inside a time it was handed (a serviced wait), which never blocks.</param>
    /// <returns><see langword="true"/> when the step in progress completed; <see langword="false"/> when none is in
    /// progress or it is still pending.</returns>
    public bool Resume(bool waitsForFrame = true) {
        if (!StepPending) {
            return false;
        }

        var width = m_pendingContext.StepTicks;
        var rate = m_simulation.RatePerSecond;

        if (!Step(collection: (waitsForFrame ? StepCollection.Polls : StepCollection.Peeks), stepTicks: width)) {
            return false;
        }
        _ = FinishPacedStep(width: width, stepTicks: width, rate: rate, spent: 0UL);

        return true;
    }

    // A burst spans only outstanding whole steps. Both ways of collecting a paced step settle that debt here so
    // a step collected while the host sleeps cannot charge a later, unrelated burst.
    private bool FinishPacedStep(ulong width, ulong stepTicks, uint rate, ulong spent) {
        m_accumulatorTicks -= Math.Min(m_accumulatorTicks, width);
        if ((m_accumulatorTicks < stepTicks) || (m_simulation.RatePerSecond != rate)) {
            m_burstCostTicks = 0UL;
            return false;
        }
        // A burst is steps completed back to back. A host that collects each step an iteration after it began (the step
        // executes beside the next frame) always owes the next step when it collects one, so the time still owed cannot
        // tell a burst from a host keeping pace: a step completed a whole period of wall time after the one before it
        // was taken in pace, and begins no burst's cost. Without that, cheap steps taken in pace add up to a period and
        // end a call that had all the time in the world to run the next.
        if (m_wallClock is { } clock) {
            var now = clock.NowTicks;

            if ((now - m_lastFinishTicks) >= stepTicks) {
                m_burstCostTicks = 0UL;
            }
            m_lastFinishTicks = now;
        }
        m_burstCostTicks += m_lastStepCostTicks;
        // A captured tick must get its frame before the host may spend or discard more due steps.
        if (m_simulation.AwaitsFrame) { return false; }
        if ((m_wallClock is null) || ((spent < stepTicks) && (m_burstCostTicks < stepTicks))) { return true; }

        // The burst has spent its period: the call ends and the steps still due stay owed, so the next iteration goes on
        // catching up with a period of its own. Only time owed past the bound is ever shed (ShedPast), which is what
        // keeps a World whose steps cost more than their period from running ever further behind.
        m_burstCostTicks = 0UL;

        return false;
    }
    // Sheds the whole steps the time owed holds past boundTicks, beyond the step in progress: what no catch-up will
    // run, rebasing the capture pin by them so input captured meanwhile stays due now, and counting them on the timeline,
    // so every step a host never takes is counted. The phase within a step is kept. Answers the host time shed.
    private ulong ShedPast(ulong boundTicks, ulong stepTicks) {
        var owed = UnbegunTicks;

        if (owed <= boundTicks) { return 0UL; }

        var shed = Math.Min(val1: (((owed - boundTicks) + (stepTicks - 1UL)) / stepTicks), val2: (owed / stepTicks));
        var shedTicks = (shed * stepTicks);

        m_timeline?.NoteShed(steps: shed);
        CaptureOriginTicks += shedTicks;
        m_accumulatorTicks -= shedTicks;

        return shedTicks;
    }

    /// <summary>Waits for the step in progress and completes it, as the host's run ends: a step left executing beside
    /// the last frame is collected before the host tears down, so every step that began has run its whole order of
    /// events and nothing still executes against what teardown frees, and no authority is left holding a tick that
    /// teardown would wait on. A step held on a dependency is resumed until it completes: each call blocks on the
    /// dependency up to its own deadline, and a tick held past its stall budget freezes its authority, so the waits
    /// end. A step that can no longer finish (<see cref="IFixedStepSimulation.StepInterrupted"/>), or whose slice is
    /// still executing past the stall budget (<see cref="IFixedStepSimulation.StepExecuting"/>), is left as it is.
    /// The calling thread must no longer hold an iteration's pump allowance, which would clip each wait and turn the
    /// resumption into a spin.</summary>
    /// <returns><see langword="true"/> when no step is left in progress.</returns>
    public bool Settle() {
        while (StepPending) {
            if (m_simulation.StepInterrupted) {
                return false;
            }

            var width = m_pendingContext.StepTicks;

            if (Step(collection: StepCollection.Waits, stepTicks: width)) {
                m_accumulatorTicks -= Math.Min(m_accumulatorTicks, width);
            } else if (m_simulation.StepExecuting) {
                return false;
            }
        }

        return true;
    }

    // How long this thread waits for a step the simulation executes on another.
    private enum StepCollection {
        // Until the step completes, up to the simulation's own stall budget: a host that shows exactly this tick.
        Waits,
        // No longer than the pump's wait allowance, after which the step stays in progress and the host goes on.
        WaitsAllowance,
        // Not at all: the step is left executing unless it will owe the host a frame, which is waited for as
        // WaitsAllowance does.
        Polls,
        // Not at all, whether or not the step owes the host a frame.
        Peeks,
    }

    // What the steps of the open burst cost, in engine ticks: the simulation thread's execution time where it reports
    // one, and this thread's time inside the simulation otherwise. Zero without a timeline.
    private ulong m_burstCostTicks;
    // The wall clock, in engine ticks, at which the last step that left time owed completed.
    private ulong m_lastFinishTicks;
    // What the step last completed cost, in the same unit.
    private ulong m_lastStepCostTicks;

    // Apply input once, then retain the same coordinates and commands until the simulation completes. The
    // simulation's boundary window is open for the whole call, and drains deferred submissions only when the call
    // starts a step.
    private bool Step(ulong stepTicks, StepCollection collection) {
        var started = m_timeline?.Time.GetTimestamp() ?? 0L;
        var window = m_simulation.TickBoundary;

        window?.Open(drain: !StepPending);
        try {
            if (!StepPending) {
                var stepElapsedTicks = m_elapsedTicks + stepTicks;
                var windowEndTick = CaptureOriginTicks + stepElapsedTicks;
                using (HostFrameWork.Measure(HostFrameWorkPart.TickCommandSnapshot)) {
                    m_pendingCommands = m_inputRouter.SnapshotForTick(tick: m_completedStepCount, windowEndTick: windowEndTick,
                        windowStartTick: windowEndTick - stepTicks);
                    m_registry.ApplySnapshot(snapshot: in m_pendingCommands);
                }
                m_pendingContext = new FixedStepContext(ElapsedTicks: stepElapsedTicks, StepTicks: stepTicks, Tick: m_completedStepCount);
                m_pendingOwesFrame = m_simulation.NextStepOwesFrame;
            }
            if ((collection == StepCollection.Polls) && m_pendingOwesFrame) { collection = StepCollection.WaitsAllowance; }

            var completed = (collection switch {
                StepCollection.Polls or StepCollection.Peeks => m_simulation.TryStep(in m_pendingContext, in m_pendingCommands, default(WaitDeadline)),
                StepCollection.WaitsAllowance => m_simulation.TryStep(in m_pendingContext, in m_pendingCommands, WaitDeadline.In(budget: (HostWaits.PumpAllowance ?? WaitDeadline.SynchronousBudget))),
                _ => m_simulation.TryStep(in m_pendingContext, in m_pendingCommands),
            });

            // Summed over every call a step held across wait slices takes, so the lane reports the whole tick.
            if (m_timeline is { } open) {
                m_stepExecutedTicks += open.TakeExecutedTicks();
                m_stepPumpTicks += (open.Time.GetTimestamp() - started);
            }
            if (!completed) { return false; }
            m_elapsedTicks = m_pendingContext.ElapsedTicks;
            m_completedStepCount++;
            m_pendingContext = default;
            m_pendingCommands = default;
            m_pendingOwesFrame = false;
        } finally {
            window?.Close();
        }
        if (m_timeline is { } timeline) {
            var cost = ((m_stepExecutedTicks > 0L) ? m_stepExecutedTicks : m_stepPumpTicks);

            m_lastStepCostTicks = (ulong)Math.Max(val1: 0L, val2: (long)((cost * (double)FixedTickConversion.TicksPerSecond) / timeline.Time.TimestampFrequency));
            timeline.NoteTick(ticks: cost);
            m_stepExecutedTicks = 0L;
            m_stepPumpTicks = 0L;
        }
        return true;
    }

    // The open step's cost for the timeline's tick lane, in the timeline's clock ticks: what a step thread reported
    // executing, which is the tick's own cost apart from this thread's prepare and collect, and the time this thread
    // spent inside the simulation, which is the tick's cost for a simulation that runs its tick here.
    private long m_stepExecutedTicks;
    private long m_stepPumpTicks;
}
