using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Pacing;
using Puck.Abstractions.Presentation;
using Puck.Abstractions.Waiting;
using Puck.Abstractions.Windowing;
using Puck.Commands;
using Puck.Hosting;
using Puck.Input;

namespace Puck.Launcher;

/// <summary>Native window input, frame production, device recovery and display pacing for the shared host loop.</summary>
public sealed class WindowHostPresentation {
    private readonly IHostApplicationLifetime m_applicationLifetime;
    private readonly BufferedConsoleOutput m_bufferedOutput;
    private readonly FrameCaptureController? m_capture;
    private readonly ExternalClockRegistry m_externalClocks;
    private readonly GpuCreationFaults? m_faults;
    private readonly GpuFrameCapture? m_gpuCapture;
    private readonly IInputClock m_inputClock;
    private readonly InputRouter? m_inputRouter;
    private readonly ILogger<WindowHostPresentation> m_logger;
    private readonly LauncherOptions m_options;
    private readonly PresentPacingControl m_presentPacing;
    private readonly IPresentSurfaceReadback? m_presentReadback;
    private readonly ISurfacePresenter m_presenter;
    private readonly IRenderRoot m_root;
    private readonly IHostContext m_rootHostContext;
    private readonly IFixedStepSimulation? m_simulation;
    private readonly TerminalControl m_terminal;
    private readonly TimeProvider m_time;
    private readonly HostFrameTimeline m_timeline;
    private readonly HostWaitScreen m_waitScreen;
    private readonly INativeWindowFactory m_windowFactory;
    private readonly HostWindowPlacement m_windowPlacement;
    // Whether a produced surface asked to replace what the display shows (Surface.ReplacesShown) and no presenter has yet
    // put a frame on the swapchain since: every surface handed to the presenter carries the request until one does, so a
    // minimized window, a device loss or a skipped present never lets the request lapse. The presenter, handed such a
    // surface, presents it or a cleared frame (ISurfacePresenter.Present).
    private bool m_replacementOwed;

    public WindowHostPresentation(
        IHostApplicationLifetime applicationLifetime,
        BufferedConsoleOutput bufferedOutput,
        ExternalClockRegistry externalClocks,
        IInputClock inputClock,
        ILogger<WindowHostPresentation> logger,
        LauncherOptions options,
        PresentPacingControl presentPacing,
        ISurfacePresenter presenter,
        IRenderRoot root,
        IHostContext rootHostContext,
        IEnumerable<InputRouter> inputRouters,
        IEnumerable<IFixedStepSimulation> simulations,
        IEnumerable<FrameCaptureController> captureControllers,
        TerminalControl terminal,
        INativeWindowFactory windowFactory,
        HostWindowPlacement windowPlacement,
        IEnumerable<GpuCreationFaults> faults,
        IEnumerable<GpuFrameCapture> gpuCaptures,
        TimeProvider time,
        HostFrameTimeline timeline,
        HostWaitScreen waitScreen
    ) {
        ArgumentNullException.ThrowIfNull(applicationLifetime);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentNullException.ThrowIfNull(waitScreen);
        ArgumentNullException.ThrowIfNull(bufferedOutput);
        ArgumentNullException.ThrowIfNull(captureControllers);
        ArgumentNullException.ThrowIfNull(externalClocks);
        ArgumentNullException.ThrowIfNull(faults);
        ArgumentNullException.ThrowIfNull(gpuCaptures);
        ArgumentNullException.ThrowIfNull(inputClock);
        ArgumentNullException.ThrowIfNull(inputRouters);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(presentPacing);
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(rootHostContext);
        ArgumentNullException.ThrowIfNull(terminal);
        ArgumentNullException.ThrowIfNull(windowFactory);
        ArgumentNullException.ThrowIfNull(windowPlacement);

        m_applicationLifetime = applicationLifetime;
        m_bufferedOutput = bufferedOutput;
        m_capture = LauncherHostLoop.SingleOrDefault(
            items: captureControllers,
            name: nameof(FrameCaptureController),
            hostDescription: "windowed host"
        );
        m_externalClocks = externalClocks;
        m_faults = LauncherHostLoop.SingleOrDefault(
            items: faults,
            name: nameof(GpuCreationFaults),
            hostDescription: "windowed host"
        );
        m_gpuCapture = LauncherHostLoop.SingleOrDefault(
            items: gpuCaptures,
            name: nameof(GpuFrameCapture),
            hostDescription: "windowed host"
        );
        m_inputClock = inputClock;
        m_inputRouter = LauncherHostLoop.SingleOrDefault(
            items: inputRouters,
            name: nameof(InputRouter),
            hostDescription: "launcher"
        );
        m_logger = logger;
        m_options = options;
        m_presentPacing = presentPacing;
        m_presenter = presenter;
        m_presentReadback = (presenter as IPresentSurfaceReadback);
        m_root = root;
        m_rootHostContext = rootHostContext;
        m_time = time;
        m_timeline = timeline;
        m_waitScreen = waitScreen;
        m_simulation = LauncherHostLoop.SingleOrDefault(
            items: simulations,
            name: nameof(IFixedStepSimulation),
            hostDescription: "launcher"
        );
        m_terminal = terminal;
        m_windowFactory = windowFactory;
        m_windowPlacement = windowPlacement;
    }

    // GENLOCK election watch: when plural rhythm sources are registered with no election to break the tie, nothing
    // forwards to the pacer (the registry never picks an arbitrary winner) — announce it, with the ids, so the operator
    // can name one. The registry exposes the condition structurally (generation + contention flag), so this is a cheap
    // per-frame check that logs only when the election actually changes; the registry itself stays log-free.
    private void NoteExternalClockContention(ref int observedElectionGeneration) {
        var generation = m_externalClocks.ElectionGeneration;

        if (generation == observedElectionGeneration) {
            return;
        }

        observedElectionGeneration = generation;

        if (m_externalClocks.IsContended) {
            var sourceIds = m_externalClocks.SourceIds;

            m_logger.LogWarning(
                message: "Genlock: {Count} rhythm sources are registered ({SourceIds}) with no genlock election; the pacer free-runs until one is named.",
                sourceIds.Count,
                string.Join(
                    separator: ", ",
                    values: sourceIds
                )
            );
        }
    }
    // The timer's period in stopwatch ticks, the presented rate the pacing targets in whole frames a second,
    // which the frame context carries to the render graph's rate sources, the display refreshes each
    // present waits for when the swap chain paces the loop (zero when the timer does), whether the timer also paces
    // an iteration whose swap chain already had room, and the grid presented frames land on (zero for none).
    private (long Period, int Hertz, uint Refreshes, bool TimerBoundsSwapChain, double GridHertz) ResolveRenderPeriod(DisplayTimingSnapshot displayTiming, long frequency, double requestedHertz, bool unbounded) {
        // Automatic pacing holds the frame bar of the device profile the process runs under, where one applies.
        var deviceHertz = (m_presentPacing.DeviceBar?.Hertz ?? 0d);
        var decision = PresentPacingPolicy.Resolve(
            deviceHertz: deviceHertz,
            requestedHertz: requestedHertz,
            timing: displayTiming,
            unbounded: unbounded
        );
        var grid = PresentPacingPolicy.GridHertz(decision: decision, timing: displayTiming);
        // A throughput run removes the wait. Keep the display's ordinary budget for lighting and render scale.
        var paced = (unbounded
            ? PresentPacingPolicy.Resolve(deviceHertz: deviceHertz, requestedHertz: requestedHertz, timing: displayTiming)
            : decision);
        var budget = paced.TargetHertz;

        m_presentPacing.Publish(reading: new PresentPacingReading(Decision: paced, Timing: displayTiming));
        if (m_logger.IsEnabled(logLevel: LogLevel.Information)) {
            m_logger.LogInformation(
                "Display pacing: signal {Signal}; VRR {Support}, range {Range}, source {Source}; device frame bar {Device}; target {Target:0.###} Hz ({Basis}); swap chain refreshes per present {Refreshes} (0 paces by timer); timer bounds the swap chain {TimerBounds}; rated updates hold by {Grid}.",
                (displayTiming.Signal.IsKnown
                ? $"{displayTiming.Signal.Hertz:0.###} Hz"
                : "unknown"),
                displayTiming.VariableRefresh.Support,
                ((displayTiming.VariableRefresh.Range is { } range)
                ? $"{range.MinimumHertz:0.###}-{((range.MaximumHertz is { } maximum)
                    ? $"{maximum:0.###}"
                    : "mode-max")} Hz"
                : "unknown"),
                displayTiming.VariableRefresh.Source,
                ((m_presentPacing.DeviceBar is { } bar) ? $"{bar.Hertz:0.###} Hz ({bar.Profile})" : "none"),
                decision.TargetHertz,
                decision.Basis,
                decision.RefreshesPerPresent,
                decision.TimerBoundsSwapChain,
                ((grid > 0d)
                ? $"whole refreshes of {grid:0.###} Hz"
                : "presentation time")
            );
        }

        return (
            decision.ToPeriodTicks(frequency: frequency),
            ((int)Math.Round(a: budget)),
            decision.RefreshesPerPresent,
            decision.TimerBoundsSwapChain,
            grid
        );
    }

    // The time from now within which the swap chain's wait may run the pump thread's background work: until one render
    // period past the timestamp the swap chain last accepted a frame at, when it is expected to accept the next; one 60 Hz
    // period from now while no period is known.
    private TimeSpan ServiceWindow(long acceptedAt, long frequency, long renderPeriod) {
        if (renderPeriod <= 0L) { return TimeSpan.FromSeconds(value: (1.0 / 60.0)); }

        var left = ((acceptedAt + renderPeriod) - m_time.GetTimestamp());

        return ((left > 0L) ? TimeSpan.FromSeconds(value: (left / ((double)frequency))) : TimeSpan.Zero);
    }

    public void Run(HostLoop loop, CancellationToken stoppingToken) {
        try {
            using var window = m_windowFactory.Create();
            Puck.Abstractions.ProcessClock.Mark(name: "window");
            var activated = false;
            Exception? fault = null;

            try {
                if (window is not IWindowInputSource inputSource) {
                    throw new InvalidOperationException(message: "The launcher requires a window that can provide input.");
                }

                try {
                    m_presenter.Activate(
                        binding: window.CreateSurfaceBinding(),
                        height: window.Height,
                        width: window.Width
                    );
                } catch (Exception exception) {
                    throw new PresenterActivationException(innerException: exception);
                }

                activated = true;
                Puck.Abstractions.ProcessClock.Mark(name: "presenter");

                // The extent the frame is composed at: the window's client area, or while the window has none (minimized,
                // where WM_SIZE reports 0x0) the last one it had, for occasional offscreen frames (see the frame
                // body below). Read before Show, which a launch that starts minimized makes 0x0 at once.
                var renderWidth = window.Width;
                var renderHeight = window.Height;

                var openedAt = m_time.GetTimestamp();

                // Mapping can expose a client before its swap chain's first present. Supply the same pixels
                // for the native background, then present them normally at the final client size.
                var opening = m_waitScreen.Open(height: renderHeight, openedAt: openedAt, root: m_root, width: renderWidth);
                window.Show(opening: opening);
                // Console lines drain on this thread, so a placement verb reaches the window through this door and its
                // resize arrives in window.Width/Height below exactly as a drag of the window's edge does.
                m_windowPlacement.Attach(window: window);
                // The window's first frame is the wait screen, before the root produces one, which on a first start waits
                // for its pipelines and shapes; a device lost meanwhile is found and recovered by the first frame below.
                bool CanPresent() => (window.IsOpen && window.IsVisible && (window.Width > 0) && (window.Height > 0));

                var opened = false;
                void PresentOpening() {
                    if (opened || !CanPresent()) { return; }
                    opened = true;
                    if (m_logger.IsEnabled(logLevel: LogLevel.Information)) {
                        m_logger.LogInformation(
                            "Opened native window \"{Title}\" ({Width}x{Height}); hosting the primary engine.",
                            window.Title,
                            window.Width,
                            window.Height
                        );
                    }
                    try {
                        m_presenter.BeginFrame(height: window.Height, width: window.Width);
                        var first = ((opening.Width == window.Width) && (opening.Height == window.Height))
                            ? opening
                            : m_waitScreen.Open(height: window.Height, openedAt: openedAt, root: m_root, width: window.Width);

                        if (m_presenter.Present(surface: first)) { m_waitScreen.Presented(surface: first); }
                    } catch (DeviceLostException) {
                    } finally {
                        opening = default;
                    }
                }

                PresentOpening();

                var frequency = m_time.TimestampFrequency;
                var nextHiddenFrame = 0L;
                var skippedSteps = 0UL;
                var skippedTicks = 0UL;
                // Display-aware presentation pacing. Active signal timing and explicit VRR capabilities are independent
                // facts. Refresh the signal and range when the window reports a display or topology change.
                // The window knows its monitor's signal on Windows; under Gamescope only the presenter's presentation
                // engine knows the panel's (DisplayTimingSources).
                var displayTimingInfo = DisplayTimingSources.Of(presenter: m_presenter, window: window);
                var displayTiming = (displayTimingInfo?.QueryDisplayTiming() ?? DisplayTimingSnapshot.Unknown);
                var displayConfigurationVersion = (displayTimingInfo?.DisplayConfigurationVersion ?? 0UL);
                const int DisplayTimingRetryLimit = 8;
                var displayTimingRetryAttemptsRemaining = (((displayTimingInfo is not null) && !displayTiming.IsKnown)
                    ? DisplayTimingRetryLimit
                    : 0
                );
                var nextDisplayTimingRetryTimestamp = 0L;
                // An optional HELD root capability that sees every raw event. Mouse events can have two projections:
                // this observer updates presentation state, while WindowInputMapper independently feeds their
                // relative motion/buttons/wheel into command bindings. Resolved once: contributions never change.
                _ = m_rootHostContext.HoldsCapability<IWindowInputObserver>(capability: out var windowInputObserver);
                // An optional HELD root capability offered every raw event before the observer: an event it consumes
                // (a key a focused passthrough source takes, for one) reaches neither the observer nor the router.
                _ = m_rootHostContext.HoldsCapability<IWindowInputFilter>(capability: out var windowInputFilter);
                // An optional HELD root capability read after each batch of events: whether a drag locks the pointer, and
                // whether the system cursor shows where the game's would (NativeWindowOptions.HideMouseCursor hides it).
                _ = m_rootHostContext.HoldsCapability<IWindowCursorPolicy>(capability: out var cursorPolicy);
                var windowCursor = (window as INativeWindowCursor);
                // Physical truth for edge-reported window controls. Each frame reasserts held keys and mouse buttons
                // in original press order, allowing a freshly-installed profile or modality to recover continuous
                // channels without synthesizing a Started edge.
                var heldDigitalInput = new HeldDigitalInputState();
                // Closed-loop present timing (VK_KHR_present_wait): the presenter confirms each present and reports the
                // instant it was confirmed. The pacer observes this rhythm — reporting the measured display interval
                // (delta between consecutive confirmed presents) — but does not re-anchor the render deadline to the
                // confirmation timestamp: for Vulkan that timestamp is the CPU instant vkWaitForPresentKHR returned
                // inside this frame's Present call (after produce ran), so anchoring to it would serialize produce and
                // the pacer wait, capping ~120 Hz runs near ~100 FPS. The deadline instead advances on an absolute slot
                // grid (see the pacer block below), letting produce + GPU work overlap the wait. Render-side only —
                // never touches the sim.
                var presentTiming = (m_presenter as IPresentTimingFeedback);
                var lastObservedPresentCount = 0u;
                var previousPresentTimestamp = 0L;
                var presentSampleCounter = 0;
                // Opt-in through LauncherOptions.LogPresentTiming: periodically log the
                // measured present interval — proof the closed loop is live and what the real display cadence is. Off
                // by default so a shipped run isn't noisy.
                var logPresentTiming = m_options.LogPresentTiming;
                // Swap-chain pacing: a presenter whose swap chain presents on vertical blank paces the loop itself. After
                // each present the loop waits until the swap chain's queue has room, which the display makes on a
                // vertical blank, so each iteration starts on one and its interval is present to present, with no timer
                // whose wake-up can land late. The timer below paces an iteration the swap chain does not (an explicit
                // target no whole number of refreshes reaches, a tearing or mailbox present mode, a frame with nothing
                // presented), and runs after the swap chain's wait on a variable-refresh display, which shows a frame
                // as it arrives while variable refresh is engaged, so its queue never waits for a refresh then.
                var swapPacing = (m_presenter as ISwapChainPacing);
                // Genlock (latency phase-align): when an external frame producer (a live camera) publishes arrival
                // timestamps, the aligner biases the render deadline toward them with a light PI filter on the phase
                // error, so the frame that samples a fresh arrival starts (and presents) as soon after it as possible —
                // full VRR rate preserved, the fixed-step sim untouched. Silent with no publisher;
                // LauncherOptions.GenlockEnabled disables it. It biases the timer's deadline only: a swap-chain-paced
                // iteration starts on the vertical blank, which nothing can move.
                var genlock = new GenlockPhaseAligner(
                    clock: m_externalClocks.PacerClock,
                    enabled: m_options.GenlockEnabled,
                    logger: m_logger,
                    logPhase: logPresentTiming
                );
                // Starts behind any possible registry state so the first loop iteration always evaluates (and, when
                // sources registered before the loop, announces) the current election.
                var observedElectionGeneration = -1;
                var fallbackPeriod = PresentPacingPolicy.Fallback.ToPeriodTicks(frequency: frequency);
                var presentPacingVersion = m_presentPacing.Version;
                var unbounded = false;
                var timingChanged = false;
                var (renderPeriod, displayHertz, refreshesPerPresent, timerBoundsSwapChain, gridHertz) = ResolveRenderPeriod(
                    displayTiming: displayTiming, frequency: frequency, requestedHertz: m_presentPacing.TargetHertz, unbounded: unbounded);
                var startTimestamp = m_time.GetTimestamp();
                var nextRenderDeadline = startTimestamp;
                var deviceLoss = new DeviceLossRecovery(
                    logger: m_logger,
                    root: m_root,
                    rootHostContext: m_rootHostContext,
                    time: m_time,
                    writeLine: m_bufferedOutput.WriteErrorLine
                );

                var presented = false;

                loop.Run(
                    stoppingToken: stoppingToken,
                    isOpen: () => window.IsOpen,
                    captureInput: hostFrame => {
                        // A pending step can keep this iteration from reaching produce.
                        presented = false;
                        window.PollEvents();
                        if (!opened) { PresentOpening(); }

                        // PollEvents may have processed a display change. Immediately discard both old-monitor facts, then
                        // make bounded retries because Windows topology queries can be transiently unavailable mid-change.
                        if (
                            (displayTimingInfo is not null) &&
                            (displayTimingInfo.DisplayConfigurationVersion != displayConfigurationVersion)
                        ) {
                            displayConfigurationVersion = displayTimingInfo.DisplayConfigurationVersion;
                            displayTiming = DisplayTimingSnapshot.Unknown;
                            timingChanged = true;
                            displayTimingRetryAttemptsRemaining = DisplayTimingRetryLimit;
                            nextDisplayTimingRetryTimestamp = 0L;
                        }

                        if (
                            (displayTimingInfo is not null) &&
                            (displayTimingRetryAttemptsRemaining > 0) &&
                            (m_time.GetTimestamp() >= nextDisplayTimingRetryTimestamp)
                        ) {
                            var requeriedTiming = displayTimingInfo.QueryDisplayTiming();

                            --displayTimingRetryAttemptsRemaining;
                            displayTiming = requeriedTiming;
                            timingChanged = true;

                            if (requeriedTiming.IsKnown) {
                                displayTimingRetryAttemptsRemaining = 0;
                            } else {
                                nextDisplayTimingRetryTimestamp = (m_time.GetTimestamp() + (frequency / 10L));
                            }
                        }

                        // GENLOCK election watch: announce (once per election change) when plural rhythm sources are
                        // registered with no election, so the resulting silent free-run is visible to the operator.
                        NoteExternalClockContention(observedElectionGeneration: ref observedElectionGeneration);

                        while (inputSource.TryDequeueInput(inputEvent: out var windowInput)) {
                            if (windowInputFilter?.Intercept(inputEvent: in windowInput) == true) {
                                continue;
                            }

                            var hasInputFocus = m_rootHostContext.HoldsCapability<IInputFocus>(capability: out var inputFocus);
                            var wasInputActive = (hasInputFocus && inputFocus.IsActiveFor(deviceId: windowInput.DeviceId));

                            // Hand the RAW event the filter left to the window input observer, unconditionally (not focus-gated):
                            // it captures presentation/session-only state (pointer drag, a console's typed keystrokes)
                            // that never touches CaptureTick/CommandSnapshot below — the focus gate a few lines down is
                            // what stops a captured keystroke from ALSO driving the avatar or firing a bound command
                            // (see IWindowInputObserver's doc comment).
                            windowInputObserver?.Observe(inputEvent: in windowInput);

                            if (windowInput.Kind == WindowInputKind.FocusLost) {
                                // OS WINDOW focus loss (Alt-Tab, click-away) — distinct from the IInputFocus/TerminalControl
                                // check above, which is engine-terminal focus and never fires from an OS-level Alt-Tab.
                                // WindowInputMapper has no case for this kind; it must never reach it.
                                heldDigitalInput.Clear();
                                m_inputRouter?.ReleaseHeld();
                                continue;
                            }

                            if (!WindowInputMapper.HasSignal(inputEvent: in windowInput)) {
                                // The absolute cursor position, its leaving the window and a contact's motion reach
                                // only the observer above. The other shapes below have a command projection in addition.
                                continue;
                            }

                            // Stamp at the pump: the wndproc dispatched these during PollEvents above, so capture
                            // time ≈ now. Monotonic and sufficient to attribute the input to a fixed-step tick;
                            // per-event OS-event-time (GetMessageTime via OsTimeCorrelator) is a later refinement.
                            var signal = WindowInputMapper.ToInputSignal(inputEvent: in windowInput) with {
                                CaptureTick = m_inputClock.NowTicks,
                            };

                            heldDigitalInput.Observe(
                                frameKey: hostFrame,
                                signal: in signal
                            );
                            var isInputActive = (hasInputFocus && inputFocus.IsActiveFor(deviceId: signal.DeviceId));

                            if (
                                wasInputActive &&
                                isInputActive
                            ) {
                                // The router is the ONLY door physical input has. Its predecessor had a second, frame-driven
                                // branch for a root with no router — that path produced no tick, no recording, and no
                                // stamped principal, so it was deleted with the sources facet rather than secured. A root
                                // without an InputRouter is therefore a root with no bound input at all, BY DESIGN; the
                                // constructor above already refuses a simulation registered without one.
                                m_inputRouter?.Capture(signal: in signal);
                            } else {
                                // A released device still reaches the terminal plane containing commands such as
                                // `console`, which must be able to restore the very focus that ordinary bindings require.
                                // Requiring focus on BOTH sides of raw observation keeps a close gesture suppressed even
                                // though that observer restores focus, and suppresses the first event that associates a
                                // new text device with an already-open seat session. The router filters this path by the
                                // destination's declared input scope and resolves only the host-owned always-active plane.
                                m_inputRouter?.CaptureFocusExempt(signal: in signal);
                            }
                        }

                        if (
                            (windowCursor is not null) &&
                            (cursorPolicy is not null)
                        ) {
                            windowCursor.ShowsSystemCursor = cursorPolicy.ShowsSystemCursor;
                            windowCursor.LocksPointer = cursorPolicy.LocksPointer;

                            if (cursorPolicy.TryTakeWarp(
                                x: out var warpX,
                                y: out var warpY
                            )) {
                                _ = windowCursor.WarpPointer(
                                    x: warpX,
                                    y: warpY
                                );
                            }
                        }

                        // Reassert after the whole raw batch: a release in this frame has already removed its control,
                        // and every surviving control is emitted in physical first-down order. Re-resolve focus now so
                        // a menu/terminal close in the event batch can make held channels live immediately.
                        if (heldDigitalInput.Count > 0) {
                            var heldCaptureTick = m_inputClock.NowTicks;
                            var heldHasInputFocus = m_rootHostContext.HoldsCapability<IInputFocus>(capability: out var heldInputFocus);

                            for (var heldIndex = 0; (heldIndex < heldDigitalInput.Count); heldIndex++) {
                                if (!heldDigitalInput.TryReassert(
                                    captureTick: heldCaptureTick,
                                    frameKey: hostFrame,
                                    index: heldIndex,
                                    signal: out var heldSignal
                                )) {
                                    continue;
                                }

                                if (
                                    heldHasInputFocus &&
                                    heldInputFocus.IsActiveFor(deviceId: heldSignal.DeviceId)
                                ) {
                                    m_inputRouter?.Capture(signal: in heldSignal);
                                } else {
                                    m_inputRouter?.CaptureFocusExempt(signal: in heldSignal);
                                }
                            }
                        }

                    },
                    produce: iteration => {
                        var tickLocked = iteration.TickLocked;
                        var stepTicks = iteration.StepTicks;
                        var holdingTick = false;
                        var presents = CanPresent();
                        var fixedSteps = (skippedSteps + ((ulong)iteration.Steps));
                        var deltaTicks = (skippedTicks + iteration.IntervalTicks);

                        // Keep the control and simulation pump at its ordinary cadence. Two offscreen frames per
                        // second keep bakes, captures and readiness progressing. A locked tick still owes its frame.
                        if (!presents && !deviceLoss.Pending && (m_time.GetTimestamp() < nextHiddenFrame)) {
                            skippedSteps = fixedSteps;
                            skippedTicks = deltaTicks;
                            return (tickLocked && iteration.HasSimulation);
                        }
                        skippedSteps = skippedTicks = 0UL;
                        nextHiddenFrame = (presents ? 0L : (m_time.GetTimestamp() + (frequency / 2L)));

                        // A command or a measured play can switch the mode during this iteration. Latch the same decision for
                        // the frame's rate sources and the wait, restarting the grid as soon as pacing resumes.
                        var throughput = (presents && !tickLocked && m_presentPacing.Unbounded);
                        if (timingChanged || (throughput != unbounded) || (m_presentPacing.Version != presentPacingVersion)) {
                            timingChanged = false;
                            presentPacingVersion = m_presentPacing.Version;
                            unbounded = throughput;
                            (renderPeriod, displayHertz, refreshesPerPresent, timerBoundsSwapChain, gridHertz) = ResolveRenderPeriod(
                                displayTiming: displayTiming, frequency: frequency, requestedHertz: m_presentPacing.TargetHertz, unbounded: unbounded);
                            nextRenderDeadline = m_time.GetTimestamp();
                        }

                        if (presents) {
                            renderWidth = window.Width;
                            renderHeight = window.Height;
                        }

                        var width = renderWidth;
                        var height = renderHeight;

                        // A lost device whose adapter is absent owes its rebuild: each iteration polls it after the
                        // control phase and renders nothing until it lands, so the window, the console and the control
                        // phase run on meanwhile. The tick a locked host lost its frame on stays held.
                        if (deviceLoss.Pending) {
                            if (deviceLoss.Poll() == DeviceRecoveryStep.GaveUp) {
                                return ShutDownAfterLoss();
                            }

                            return (tickLocked && iteration.HasSimulation);
                        }

                        // The frame body (present-side GPU work) can surface a device-lost error (DXGI_ERROR_DEVICE_REMOVED /
                        // VK_ERROR_DEVICE_LOST) at BeginFrame's wait-for-idle, the render root's own submit, or Present, all
                        // translated to a neutral DeviceLostException at the backend boundary. Catch it here, recover the
                        // device + resources, and resume. The fixed-step sim above is already advanced for this tick and is
                        // not touched — a recovery that burns several wall-clock frames is absorbed by the maxFrameTicks
                        // clamp, so a recorded run produces identical sim ticks regardless of recovery hitches.
                        try {
                            // The operator's gpu.faults lose or remove: the armed frame loses or removes the device here, and
                            // recovers through the same policy a real loss does.
                            DeviceLossRecovery.CountFrame(faults: m_faults, rootHostContext: m_rootHostContext);
                            m_timeline.NoteMemoryService(service: DeviceMemoryReadings.Refresh(rootHostContext: m_rootHostContext));

                            // BeginFrame recreates presentation resources when the size changed and waits for the frame queue
                            // to accept another present. The render root keeps its own frames in flight, as the offscreen
                            // host relies on, so an iteration that presents nothing skips it.
                            if (presents) {
                                m_presenter.BeginFrame(
                                    height: height,
                                    width: width
                                );
                            }

                            m_timeline.Mark(phase: HostFramePhase.Begin);
                            // The operator's gpu.capture brackets the frame's GPU work and its present.
                            m_gpuCapture?.BeginFrame();

                            if (
                                (width > 0) &&
                                (height > 0)
                            ) {
                                var frameContext = new FrameContext(
                                    AccumulatorTicks: iteration.AccumulatorTicks,
                                    DeltaTicks: (fixedSteps * stepTicks),
                                    DisplayHertz: displayHertz,
                                    ElapsedTicks: iteration.ElapsedTicks,
                                    FrameDeltaTicks: PresentPacingControl.FrameDeltaOf(simulates: iteration.HasSimulation, steppedTicks: (fixedSteps * stepTicks), tickLocked: tickLocked, wallTicks: deltaTicks),
                                    GridHertz: PresentPacingControl.GridOf(displayGridHertz: gridHertz, simulates: iteration.HasSimulation, stepTicks: stepTicks, tickLocked: tickLocked),
                                    Host: m_rootHostContext,
                                    StepTicks: stepTicks,
                                    StepsNext: iteration.StepsNext,
                                    Tick: iteration.Tick,
                                    TargetHeight: height,
                                    TargetWidth: width
                                ) { UnboundedPresentation = unbounded };
                                // A locked tick owes a rendered frame before the next tick may advance.
                                var produced = m_timeline.Produce(root: m_root, context: in frameContext);
                                // What the display shows: the root's surface while its frames show a current
                                // image, else the wait screen (HostWaitScreen), which replaces whatever stood before it.
                                // A replacement still owed redraws a standing wait screen at once.
                                var owed = (m_replacementOwed || produced.Surface.ReplacesShown);
                                var shown = (presents
                                    ? m_waitScreen.Choose(height: height, produced: in produced, replace: owed, root: m_root, width: width)
                                    : produced.Surface);
                                var surface = (owed ? shown.ReplacingShown() : shown);

                                m_replacementOwed = owed;

                                holdingTick = (tickLocked && HostLoop.HoldsTick(hasSimulation: iteration.HasSimulation, completion: produced.Render.Completion));

                                m_timeline.Mark(phase: HostFramePhase.Produce);

                                // Pace on the clock the root rendered with, so a capture and the graph share one render clock.
                                var renderedContext = (produced.Context ?? frameContext);

                                m_capture?.Capture(
                                    context: in renderedContext,
                                    readback: m_presentReadback,
                                    surface: produced.Surface
                                );

                                // The presenter's one answer, whether a frame reached the swap chain, settles both the
                                // replacement still owed and whether the swap chain has a present to pace (wait below).
                                if (presents) {
                                    presented = m_presenter.Present(surface: surface);
                                    if (presented) {
                                        m_replacementOwed = false;
                                        m_waitScreen.Presented(surface: surface);
                                    }
                                }

                                m_timeline.Mark(phase: HostFramePhase.Present);
                            }

                            m_gpuCapture?.EndFrame();
                            deviceLoss.NoteFrameProduced();
                        } catch (DeviceLostException deviceLost) {
                            holdingTick = (tickLocked && iteration.HasSimulation);
                            // The rebuild re-binds the swap chain at the extent the window had at the loss; a resize while
                            // the adapter is absent reaches the first frame after it, whose BeginFrame resizes.
                            if (deviceLoss.Begin(
                                deviceLost: deviceLost,
                                rebuild: ((m_presenter is IDeviceLostRecoverable recoverable)
                                    ? new PresenterDeviceRebuild(
                                        Binding: window.CreateSurfaceBinding(),
                                        Height: height,
                                        Presenter: recoverable,
                                        Width: width
                                    )
                                    : null
                                )
                            ) == DeviceRecoveryStep.GaveUp) {
                                return ShutDownAfterLoss();
                            }

                            // Skip this frame's present-timing/pacing work; an iteration renders again once the device is
                            // rebuilt, now or after a later poll.
                            return holdingTick;
                        }

                        return holdingTick;

                        // Unrecoverable (no device within the budget, a presenter that cannot recover, or too many losses
                        // in a row). Shut down cleanly rather than crashing: close the window and break to the normal
                        // teardown. The teardown drains tolerate the already-lost device, so no exception escapes.
                        bool ShutDownAfterLoss() {
                            m_logger.LogWarning(message: "Shutting down after an unrecoverable graphics device loss.");
                            window.Close();
                            window.PollEvents();

                            return false;
                        }
                    },
                    wait: () => {
                        // The closed loop stays observed, not authoritative: when the presenter confirms a new present, the
                        // measured display interval (delta between confirmed presents) is reported, but the confirmation
                        // timestamp moves no deadline (see the presentTiming remarks above). When no present-timing
                        // capability is present this block is a no-op.
                        if (presentTiming is not null) {
                            var sample = presentTiming.LastPresentTiming;

                            if (
                                sample.IsAvailable &&
                                (sample.PresentCount != lastObservedPresentCount)
                            ) {
                                lastObservedPresentCount = sample.PresentCount;

                                // Diagnostic: the measured display-present interval between confirmed presents — throttled
                                // so it isn't noisy, and only when opted in. This is the at-a-glance "closed loop is live".
                                if (
                                    logPresentTiming &&
                                    (previousPresentTimestamp > 0L) &&
                                    (0 == (++presentSampleCounter % 120)) &&
                                    m_logger.IsEnabled(logLevel: LogLevel.Information)
                                ) {
                                    var intervalMilliseconds = ((((double)(sample.PresentTimestampTicks - previousPresentTimestamp)) * 1000.0) / frequency);

                                    if (intervalMilliseconds > 0.0) {
                                        m_logger.LogInformation(
                                            "Closed-loop present timing live: measured interval {Interval:0.00} ms ({Hertz:0.#} Hz).",
                                            intervalMilliseconds,
                                            (1000.0 / intervalMilliseconds)
                                        );
                                    }
                                }

                                previousPresentTimestamp = sample.PresentTimestampTicks;
                            }
                        }

                        // On a variable-refresh display the timer's grid still runs after the swap chain's wait. Its period
                        // leads the target slightly (PresentPacingDecision.SwapChainTimerLead), so where the display
                        // refreshes at its fixed signal the wait ends at or after each grid point and the timer adds nothing,
                        // and where it shows frames as they arrive the wait ends at once and the grid holds the target.
                        // An iteration that presented nothing (a minimized window, or a surface the presenter skipped) has
                        // no present for the swap chain to pace.
                        // The wait services background work only until the refresh the swap chain is expected to accept the
                        // next frame on, one period after it accepted this one, so no service holds the frame past it. The
                        // job pool's pacer window ends there too: its workers start no background unit within one unit
                        // bound of it.
                        if (presented && (refreshesPerPresent > 0U) && (swapPacing is not null)) {
                            var acceptPeriod = ((renderPeriod > 0L) ? renderPeriod : (frequency / 60L));

                            loop.OpenPacerWait(deadlineTimestamp: (((renderPeriod > 0L) ? nextRenderDeadline : m_time.GetTimestamp()) + acceptPeriod), periodTicks: acceptPeriod);
                        }
                        if (!presented) {
                            // A refused frame has no queue backpressure, even during a throughput recording.
                            // Leave time for other work after composition and service the pump during the wait.
                            nextRenderDeadline = Math.Max(m_time.GetTimestamp() + fallbackPeriod, nextRenderDeadline + renderPeriod);
                            loop.OpenPacerWait(deadlineTimestamp: nextRenderDeadline, periodTicks: ((renderPeriod > 0L) ? renderPeriod : fallbackPeriod));
                            HostWaits.Pace(deadlineTimestamp: nextRenderDeadline, precisionWaiter: loop.PrecisionWaiter, time: m_time);
                            m_timeline.Mark(phase: HostFramePhase.Wait);
                        } else if (
                            (refreshesPerPresent > 0U) &&
                            (swapPacing is not null) &&
                            swapPacing.TryWaitForFrame(refreshesPerPresent: refreshesPerPresent, serviceFor: ServiceWindow(acceptedAt: nextRenderDeadline, frequency: frequency, renderPeriod: renderPeriod)) &&
                            !timerBoundsSwapChain
                        ) {
                            // The swap chain paced this iteration: the next one starts on a vertical blank. The timer's grid
                            // restarts here, so an iteration the timer paces later waits one period from the last frame shown
                            // rather than from a stale slot.
                            nextRenderDeadline = m_time.GetTimestamp();
                            m_timeline.Mark(phase: HostFramePhase.Wait);
                        } else if (renderPeriod > 0L) {
                            // Grid-anchored pacing. The render deadline advances by exactly renderPeriod from the previous
                            // deadline — an absolute present-slot grid — not from when produce/present finished this frame.
                            // That lets this frame's produce + GPU work overlap the wait for the next slot: the wait is
                            // only the slack between the fixed grid point and however long produce ran, so the
                            // loop-to-loop interval is the slot itself (renderPeriod), not produce + slot.
                            //
                            // Advance to the next grid slot. GENLOCK biases the slot toward the latest external arrival (see
                            // GenlockPhaseAligner) when one publishes; a no-op with no publisher or a stale feed.
                            nextRenderDeadline = genlock.Apply(
                                deadline: (nextRenderDeadline + renderPeriod),
                                frequency: frequency,
                                renderPeriod: renderPeriod
                            );

                            var nowTimestamp = m_time.GetTimestamp();

                            // The slot is the job pool's pacer deadline; a frame past it opens a window already closed.
                            loop.OpenPacerWait(deadlineTimestamp: nextRenderDeadline, periodTicks: renderPeriod);
                            // CATCH-UP: a frame that overran its slot (GPU-bound, or a one-off hitch) is already more than a
                            // full slot past the next grid point. Re-origin the grid at now — jump to the next slot — instead
                            // of accumulating the missed slots as debt (which would burst several presents back-to-back to
                            // "catch up"). A GPU-bound frame therefore never waits: its interval is its own GPU time, unchanged.
                            if ((nowTimestamp - nextRenderDeadline) > renderPeriod) {
                                nextRenderDeadline = nowTimestamp;
                            } else {
                                // Serviced: background work that completes before the slot is taken up in this wait.
                                HostWaits.Pace(
                                    deadlineTimestamp: nextRenderDeadline,
                                    precisionWaiter: loop.PrecisionWaiter,
                                    time: m_time
                                );

                                if (nextRenderDeadline > nowTimestamp) {
                                    m_timeline.NoteLate(ticks: (m_time.GetTimestamp() - nextRenderDeadline));
                                }
                            }

                            m_timeline.Mark(phase: HostFramePhase.Wait);
                        }
                    }
                );

                if (window.IsOpen) {
                    window.Close();
                    window.PollEvents();
                }

                m_logger.LogInformation("Native window closed; shutting the host down.");
            } catch (Exception exception) {
                fault = exception;

                throw;
            } finally {
                m_windowPlacement.Detach();
                LauncherHostRun.RunTeardown(
                    fault,
                    m_logger,
                    // Flush any buffered echo tail before teardown so the final lines a scripted run emits (e.g. right
                    // before an --exit-after shutdown, or the frame a quit/exit verb lands) are never lost.
                    ("flush output", m_bufferedOutput.Flush),
                    // Before the render root goes: a capture still owed a frame is decided while the chain that would
                    // have served it is alive, never refused by the disposal of a node still holding it.
                    ("settle owed frames", () => m_simulation?.SettleOwedFrames()),
                    // Before the render root and the device go: every background job is cancelled, the job pool runs to
                    // quiescence, and every result channel is drained on this, the frame thread, so no job's result
                    // reaches what the steps below dispose.
                    ("settle jobs", loop.SettleJobs),
                    // The loop's final Present submitted GPU work that the NEXT frame's BeginFrame would normally
                    // wait on — but there is no next frame. Drain the device here so node/presenter teardown below
                    // can't destroy resources still referenced by that last in-flight frame. A presenter that never
                    // activated submitted nothing, so there is nothing to drain. The drain is bounded by the teardown's
                    // deadline (GpuTeardown): a device neither drained nor proven lost by then keeps the root and the
                    // presenter with it, unreleased, until the process exits.
                    ("drain device", () => {
                        if (activated) {
                            _ = LauncherHostRun.DrainDevice(rootHostContext: m_rootHostContext);
                        }
                    }
                ),
                    ("dispose render root", () => LauncherHostRun.ReleaseUnlessKept(closure: m_root, owner: "the render root", release: m_root.Dispose, rootHostContext: m_rootHostContext)),
                    ("drain device retirement", () => LauncherHostRun.DrainRetirement(rootHostContext: m_rootHostContext)),
                    ("dispose presenter", () => LauncherHostRun.ReleaseUnlessKept(closure: m_presenter, owner: "the presenter", release: m_presenter.Dispose, rootHostContext: m_rootHostContext))
                );
            }
        } finally {
            m_applicationLifetime.StopApplication();
        }
    }

}
