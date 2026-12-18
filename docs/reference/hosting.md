# Hosting and fixed-step simulation

Puck.Hosting is the shared host substrate between deterministic simulation and
presentation. A **host** owns the outer loop: it measures time, advances the
simulation in fixed steps, routes services and exclusive capabilities to its
render root, and publishes completed surfaces without letting GPU or capture
work become simulation state.

It depends on `Puck.Abstractions` for presentation, machine, capture, and GPU
contracts, on [Commands and input](commands.md) for fixed-step
input snapshots and console sessions, and on
[Dialect-agnostic wire substrate](networking.md) for bounded framing and local
capability authentication.

## Key features

- *One render root:* `IRenderRoot` produces the `Surface` a host presents and
  receives device-loss notifications without changing simulation state. The
  World's root is the render graph runtime's node, so everything a frame shows
  is an instance of that graph rather than a child of the root.
- *Deterministic fixed-step context:* `Puck.Maths.FixedTickConversion` provides an integer time
  base that divides common update rates exactly. `FrameContext` keeps
  authoritative simulation ticks separate from presentation-only wall time and
  interpolation.
- *Scoped host services:* inherited capabilities flow to descendants, while
  held capabilities such as terminal control and input focus form explicit,
  revocable ownership chains.
- *The terminal's console tape:* `ConsoleTape` records the console exchange
  (submitted lines, result echoes, panel visibility) into a bounded scrollback
  ring. `ConsoleTapeStore` stages edits under a short lock and materializes an
  immutable `ConsoleTapeFrame` history when a reader requests it. Hidden panel
  rendering skips history; diagnostic reads still receive it, and older
  snapshots remain unchanged. `ConsoleLineEditor` owns the prompt row's caret-addressed
  buffer and command history. Renderers read `IConsoleTapeSource`; the window
  host bridges keystrokes in (`ConsoleInputSink` in `Puck.Launcher`).
- *The host's output log:* `HostLog` keeps the newest lines the process wrote
  to stdout and stderr (4096 lines and 1,048,576 characters at most, the
  oldest evicted), each with the tick the host had completed when it was
  written. `HostLog.CaptureConsole` tees `Console.Out` and `Console.Error` into
  it, and `BufferedConsoleOutput` appends the refusals it writes past them;
  every terminal shape answers `host.log` from it, so an attachment reads
  announcements only the launching process otherwise sees.
- *Presentation observability:* frame capture, latest-value publication, and
  emitted light remain outside the simulation trajectory.
- *Source-watch debounce:* `DependencyWatch` polls comparable dependency facts
  at a bounded interval, reading them on the thread pool so the host pump only
  adopts their answers, and requests work after a quiet period. Refreshing the
  dependency set preserves pending edits, including a dependency changed while
  compilation was running. The caller supplies presentation timestamps; a
  source watch never changes simulation state directly.

## Engine diagnostics

Engine libraries report through `EngineDiagnostics` in `Puck.Abstractions`.
The Vulkan and Direct3D 12 backends already reference that contract assembly.
The process sink receives the source library and the message separately, so a
host can route or filter messages by source. By default it writes the existing
text to the current standard error stream, where `HostLog.CaptureConsole` can
still collect it.

Use `EngineDiagnostics.For(source)?.WriteLine(...)` to report. A disabled
destination is null, so conditional access skips message construction and
formatting. Update counters and other state before reporting. Hosts can set
the process sink before starting worker threads. Tests can use
`EngineDiagnostics.Capture` for a logical flow and the work it starts with its
execution context. A sink can receive calls from several threads. An explicit
per-instance writer still takes precedence for driver validation and other
streams whose callers supply a writer. Console commands continue to send their
answers to the console.

## The host boundary

The fixed-step simulation is authoritative. Rendering, capture, and GPU
upload observe or present its state; they do not decide what the state
becomes.

```mermaid
graph LR
    Input(["⌨️ Captured input"]) --> Commands["📋 CommandSnapshot"]
    Clock["⏱️ FixedTickConversion fixed-step clock"] --> Pump["🔁 Host pump"]
    Commands --> Pump
    Pump --> Simulation["🌍 Deterministic simulation"]
    Pump --> Context["🧭 FrameContext"]
    Context --> Root["🌳 IRenderRoot"]
    Simulation --> Root
    Root --> Surface["🖼️ Root Surface"]
    Surface --> Present["🖥️ Swapchain / capture"]
```

## Quick start: a render root

An `IRenderRoot` can return CPU pixels or a GPU image-view handle. This minimal
root produces a one-pixel CPU surface and has no device-owned resources to
release:

```csharp
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Presentation;
using Puck.Hosting;

sealed class StatusPixelRoot : IRenderRoot {
    private readonly byte[] pixels = [0x20, 0x80, 0xE0, 0xFF];

    public RootFrame ProduceFrame(in FrameContext context) => new(
        Render: FrameRender.Rendered,
        Surface: Surface.CpuPixels(
            pixels: pixels,
            width: 1,
            height: 1,
            format: GpuPixelFormat.R8G8B8A8Unorm));

    public void Dispose() { }
}
```

The outer host constructs one `FrameContext` per rendered frame. Its
`ElapsedTicks` advances only by completed fixed steps; its `AccumulatorTicks`
holds the fractional remainder used for interpolation:

```csharp
var context = new FrameContext(
    Host: HostContext.Empty,
    ElapsedTicks: elapsedTicks,
    DeltaTicks: stepsThisFrame * stepTicks,
    FrameDeltaTicks: wallTicks,
    AccumulatorTicks: accumulatorTicks,
    StepTicks: stepTicks,
    TargetWidth: width,
    TargetHeight: height);

RootFrame frame = root.ProduceFrame(context: in context);
```

A `RootFrame` carries the surface and whether it shows the frame asked for
(`FrameCompletion`): `Rendered`, `NotYetRenderable` with a reason (a pipeline
still building, a graph rebuilding, an input with no output for the frame), or
`Refused` with the refusal that stops it. A root that cannot render the frame
may still hand out an older frame's surface. The windowed host presents
whatever surface it gets; the offscreen host steps on only past a rendered or
refused frame (see [host pacing](#host-pacing)).

`RenderTicks` is `ElapsedTicks + AccumulatorTicks`, and
`InterpolationAlpha` is the remainder divided by `StepTicks`. The window host samples the
remainder once after collecting completed steps. It includes the time earned by
an outstanding step, bounded by the pump's catch-up budget. This lets a moving
body and its camera continue their last displacement while that step runs.
Neither value authorizes a simulation step.

The World render root passes that instant to the boot scene, routed seats,
neighbour projections and session views. Each stream maps it into its own
delivered interval. A remote stream corrects phase by at most 1/32 of a
snapshot interval per delivery. Lockstep and settled captures show the
delivered pose exactly. Snapshot arrival times serve delivery diagnostics.

## Host contexts and capability ownership

`IHostContext` exposes two deliberately different policies:

| Policy | Lookup | Propagation | Typical use |
|---|---|---|---|
| Inherited capability | `TryResolveCapability<T>` | Flows through descendant contexts | Shared services, registries, factories |
| Held capability | `HoldsCapability<T>` | Belongs to one holder; a child receives it only through a grant | Terminal control, input focus, exclusive authority |

`HostContext` stores both kinds.

`HeldCapabilityGrants` creates a delegation chain. Revoking an ancestor grant
invalidates every descendant lease, including a descendant grant described as
irrevocable from that descendant's point of view:

```csharp
var childGrants = new HeldCapabilityGrants();
ICapabilityTakeBack? takeBack = childGrants.Grant<ITerminalControl>(
    grantor: parentContext);

var childContext = new HostContext(
    capabilities: new Dictionary<Type, object>(),
    heldGrants: childGrants);

// Later: remove this delegation and every subgrant rooted in it.
takeBack?.Revoke();
```

Two standard held capabilities keep unrelated authority separate:

- `ITerminalControl` is the baton for requesting application exit.
- `IInputFocus` claims and releases individual input devices, or all devices,
  for the current holder.

Composition code can collect `HostCapabilityContribution` values before it
builds the root context. Each contribution states its runtime type, instance,
and whether the capability is held.

## Clocks and fixed-step timing

`FixedTickConversion.TicksPerSecond` (in `Puck.Maths`) is 50,400. Common simulation rates—including 24, 25,
30, 48, 50, 60, 72, 90, 120, 144, and 240 updates per second—divide that base
without a fractional tick. `FixedTickConversion.PerRate(rate)` returns the exact step
size and rejects a rate that does not divide the base.

Hosting uses several clocks because they answer different questions:

| Type | Question answered | Rule |
|---|---|---|
| `TickClock` | How much wall time elapsed since the previous host sample? | Converts a `TimeProvider`'s timestamps to engine ticks and carries the conversion remainder |
| `InputClock` | When did an input arrive? | Process-wide monotonic capture clock shared by input backends |
| `OsTimeCorrelator` | Where does a native 32-bit millisecond event stamp belong on the input timeline? | Handles wraparound and clamps the result to the observed engine-time window |
| `FrameContext` | What fixed-step instant is being presented? | Integer ticks are authoritative; seconds and interpolation are derived at the presentation seam |

`IFixedStepSimulation.RatePerSecond` must divide `FixedTickConversion.TicksPerSecond`
exactly. For each completed step, the launcher constructs a
`FixedStepContext`, builds and applies one `CommandSnapshot`, and then calls
`Step`. A windowed frame may contain zero, one, or several fixed steps; an
offscreen frame contains exactly one, or none when it composes an owed frame
again.

The fields most often confused in `FrameContext` have distinct meanings:

| Field | Meaning |
|---|---|
| `ElapsedTicks` | Simulation time after all completed steps |
| `DeltaTicks` | Whole fixed-step advancement performed for this rendered frame |
| `FrameDeltaTicks` | The interval the frame's presentation spans, for presentation and diagnostics only: the clamped wall interval on the windowed host, the simulation time the frame advanced offscreen |
| `AccumulatorTicks` | Unconsumed engine ticks, always less than one normal step |
| `StepTicks` | Fixed update period |
| `RenderTicks` | Interpolated presentation instant: elapsed plus accumulator |

## Host pacing

`Puck.Launcher` has three host loops, and each drives the one
`FixedStepPump`. They differ only in what decides when a step runs:

| Host | Time | Rule |
|---|---|---|
| Windowed | The wall clock, paced by the swap chain | Each frame hands `FixedStepPump.Advance` the wall interval it sampled, and the pump runs every whole step that interval covers. After a slow frame it catches up, composing one frame for several ticks, because a player's simulation keeps real time. A frame's catch-up stops once it has spent one step's period of wall time and owes the steps still due to the frames after it, so a stall is caught up over several frames and the World holds its rate. Only the time owed past a quarter second is shed and counted (`steps.shed`), so a tick that costs more than its period slows the World to one tick a frame instead of running ever further behind. `world.lockstep on` instead uses the offscreen one-step rule and holds an unfinished render's tick, for tick-exact captures. |
| Headless (`host.presentation: none`) | The wall clock, on a waitable-timer grid | The same `Advance` rule, with the same wall-time bound on each iteration's catch-up and the same quarter-second bound on the time owed. A headless authority serving remote clients keeps real time, because its peers send input and expect snapshots in real time; it renders nothing, so no frame needs a tick of its own. `--unpaced` takes one step an iteration through `TryStep` and waits for nothing. |
| Offscreen (`host.presentation: offscreen`) | Its tick count | Each iteration calls `FixedStepPump.TryStep`, which runs at most one step whatever the interval was, then composes the frame that step owes, and steps the next tick only once the root reports that frame rendered. Every tick has exactly one rendered frame, so the tick each frame shows is a function of the script, never of how long a frame took. |

The windowed host paces off its swap chain whenever the swap chain presents on
vertical blank (`host.presentMode: Vsync`) and the display refreshes at a
fixed signal; a variable-refresh display adds the timer (below). After each
present the loop waits until the swap chain's queue has room
(`ISwapChainPacing.TryWaitForFrame`), which the display makes on a vertical
blank, so each iteration starts on one and an interval `host.frames` reads is
present to present, aligned to vertical blank. Both backends keep one
presented frame queued behind the display, so a frame's CPU work overlaps the
previous frame's GPU work and each stage, not their sum, must fit a refresh:
Direct3D 12 waits on the swap chain's frame-latency waitable object at a
maximum frame latency of two, and Vulkan waits through `VK_KHR_present_wait`
on a FIFO swapchain until the present before the last is visible. Neither
spins. Vulkan's wait gives a present at most 50 ms; after four presents in a
row miss that bound (an occluded or remoted window, a capture layer) it only
polls and the timer paces, until a poll sees a present displayed. The wait
takes the swapchain under external synchronization, so it stays on the
presenting thread and every call has a bound.

The timer's wait is serviced (`HostWaits.Pace`). The pump thread sleeps on
the pacer's deadline and one wake event together, in one operating-system
wait on the high-resolution timer and the event (`IPrecisionWaiter.TryWait`
with a wake), and runs the work registered for it (`HostWaits.Serve`, a
`WaitService`) each time the event is set or the time a service asked for
comes, then sleeps again until the deadline. The renderer's background GPU
work registers one, so a job that completes between two frames is answered
and the next taken then, not at the next frame; a service that asks to run
again is run no sooner than `HostWaits.LeastServiceDelay`, so the wait never
spins. Direct3D 12's swap chain wait is serviced the same way: it sleeps on the
frame latency waitable and the wake event together (`HostWaits.PaceOn`), and
ends as soon as the display accepts the next frame. It runs services only
until the refresh the host expects the swap chain to accept the next frame on,
one render period after it accepted the last, and tries the waitable between
services, so no service holds a frame past its refresh. Vulkan's present wait
has no handle, so the door blocks on `vkWaitForPresentKHR` in slices of at most
`HostWaits.SlicedWakeLatency` and reads the wake between them
(`HostWaits.PaceOn` over `IWaitSlices`), with the same service deadline.
`host.frames` prints how much of each
iteration's wait the services took (`serviced=` on a listed iteration, and the
most in any wait and in a missed refresh on the header). On Direct3D 12,
`world.counters` reads what the display showed from its frame statistics:
`presentation.displayed`, `presentation.repeated-refreshes` (refreshes that
showed no new frame) and `presentation.repeated-with-frame-queued` (those
behind a frame the host had already presented, so the frame's GPU work or the
compositor was late rather than the host).

Presents retire only as the desktop compositor composes, so a display Windows
has powered off paces the window, not the frame. The compositor then retires
presents on a slow fallback: the frame-latency wait runs to its 100 ms bound,
or a queue submission waits behind the back buffer, and a World reads a few
frames a second at every stop while its GPU sits at idle clocks. The Windows
window therefore holds a `PowerRequestDisplayRequired` power request while it
is open, as a game's window does (pad input does not reset the display's idle
timer).

The rate follows the display. The host reads the active signal from the window
when it knows one (Windows reads its monitor, an X11 desktop reads the RandR
output covering the largest part of the window). Under Gamescope the window
leaves the signal unknown: when Gamescope runs more than one Xwayland server it
moves only Steam's server's output mode with the panel's refresh, so a game's
RandR mode can stay at its launch rate, and RandR never carries a frame limit.
With no window signal the host reads it from the presenter
(`DisplayTimingSources`): the Vulkan presenter reports the refresh cycle its
presentation engine shows frames at, `vkGetRefreshCycleDurationGOOGLE`, once the
engine has answered a cycle of its own, other than the one it answered as the
swapchain was created. Gamescope's WSI layer offers the extension on every
device and answers a constant 16,666,666 ns until its compositor sends the
window's cycle after a present, the panel's or the frame limiter's; it never
sends one to a swapchain that falls back to Xwayland. Mesa's Wayland WSI answers
zero until its first presentation feedback. A change to the reported cycle
re-resolves the pacing within about a second.

Automatic pacing (`host.targetHertz: 0`) holds the frame bar of the device
profile the process runs under (`world.device-profile`, its `frameBar`'s
`hertz`) where the profile authors one: on a fixed signal, the most refreshes a
present can wait for while it still presents at the bar's rate within one
percent, so a 45 Hz bar paces 45 Hz on a 45 Hz or 90 Hz panel, 60 Hz on a 60 Hz
panel and 48 Hz on a 144 Hz desktop; inside a verified variable-refresh range
the bar itself; and the bar by the timer where the signal is unknown. Without a
device bar automatic pacing presents on every refresh of the active signal. The
paced rate is the period the render scale's budget and the presentation's rated
updates read. An explicit target is capped at the signal, so a world authoring
60 Hz paces at 45 on a 45 Hz panel. `world.target` says what was asked and what
the window paces now, on which signal. With unknown timing and no device bar the
host asks the swap chain to wait one refresh and falls back to a 60 Hz
timer if the swap chain cannot pace. An explicit target
reaches it within one percent (30 Hz on a 60 Hz display presents every second
refresh); the timer then runs at the signal's own rate over that number. Direct3D 12 sets that number as its sync interval; Vulkan's FIFO has
none, so Vulkan paces off the swap chain only at one refresh a present. The
timer paces an explicit target no whole number of refreshes reaches, a tearing
or mailbox present mode and a device without present wait. An iteration
that presents nothing waits at least one fallback period after the work,
even during a throughput run. This keeps a minimized window servicing
input and background work. Genlock biases only the timer's deadline.

A display with a verified variable-refresh range (`VariableRefreshSupport.Supported`
with an advertised range) needs both. While variable refresh is engaged (a
window in front, on independent flip) the display shows each frame as it
arrives, up to the fastest rate the range reaches, which can exceed the desktop
signal, so the swap chain's queue never waits for a 60 Hz refresh
and only the timer can hold an explicit target. While the window is composed
(behind another window) the display refreshes at its fixed signal and the swap
chain waits on every refresh. The pacer therefore presents on every refresh
(or the whole number that reaches the target), waits on the swap chain, and
then waits on the timer's grid. The timer runs 0.1 percent ahead of the target
(`PresentPacingDecision.SwapChainTimerLead`), so a composed window's swap chain
wait always ends at or after the timer's deadline and the refresh paces it,
never the timer drifting behind a refresh whose true period is a few parts per
million shorter than the reported signal's. An explicit target is capped at the
range's maximum rather than the signal. Automatic pacing on such a display
targets the range's maximum less 3 Hz
(`PresentPacingPolicy.VariableRefreshCeilingGuardHertz`), never below the
signal: one frame per refresh at whatever rate the display refreshes, which is
the signal while composed and up to the range's ceiling while variable refresh
is engaged, with the guard keeping a frame inside the variable-refresh window
rather than at its edge. A range whose maximum the protocol leaves to the video
mode takes the signal as its ceiling.

The display log line names the choice (`swap chain refreshes per present`, 0
for the timer alone, and `timer bounds the swap chain`), and
`PresentPacingPolicyLawTests` holds the decision for each set of display facts.
Direct3D 12 keeps three back buffers at a maximum frame latency of two: a
composed window's on-screen buffer stays with the compositor until the next
frame is composed, and at two buffers the frame queued behind it has nothing to
draw into and misses the following refresh. Vulkan asks for one image more
than the surface's minimum. A composed Vulkan window's present wait returns up
to 2 ms either side of the refresh, so its intervals scatter around the period
without missing one.

NVIDIA's Vulkan driver engages variable refresh only for a swap chain created
while its window is in front: a World launched behind another window and then
brought forward stays composed at the signal until its swap chain is recreated
(a resize recreates it). Direct3D 12 engages it whenever the window comes to
the front.

A hidden or minimized window skips the swap chain. The host continues polling,
servicing commands and stepping simulation. It composes at most two offscreen
frames a second at the last visible extent so bakes, captures and readiness
can still advance. A tick-locked capture still holds each tick for its frame.
Restoring the window allows the next pump to present immediately. Windows
reports hiding and minimization, X11 reports unmapping and the window manager's
hidden state, and Wayland can report suspension starting with xdg-shell v6.
Losing focus by itself leaves the window running normally.

The window's size and place change while the World runs. `world.window`
(`WorldWindowCommandModule`) sizes the client area to a size or to a device
profile's frame bar, centres or moves the window, switches the frame-filling
mode, and reads where the window stands; an Operator sends it through
`puck_exec` like any verb. It reaches the window through one door,
`HostWindowPlacement`, which the window pump attaches its window to and which
admits only the thread that owns the window: console lines drain on that thread
in the host loop's control phase, so a placement call goes straight to the
windowing system (`INativeWindowPlacement`). A size change is the windowing
system's own resize, the one a drag of the window's edge makes: the window
reports it through `Width`, `Height` and `ResizeCount`, and the next frame's
`BeginFrame` rebuilds the swap chain at the new extent and the frame context
carries it to the render targets and the HUD, with no second resize path. A
Win32 window sizes from its client size with `AdjustWindowRectEx` and
`SetWindowPos`, raises its `WM_GETMINMAXINFO` tracking limit to the frame that
size needs (a client the size of its monitor needs a frame larger than the
monitor), and centres its visible frame (DWM's extended frame bounds) in the
monitor's work area (`MonitorFromWindow`, `GetMonitorInfo`). An X11 window sends
`ConfigureWindow` and reports the size its window manager grants from the next
pump; it has no fullscreen mode and centres on its root screen. A Wayland
compositor places its toplevels itself, so a Wayland window takes a size (the
swap chain sizes the surface) and refuses `move` and `center` by name.

The simulation's fixed tick is unchanged by this. The pump still hands
`FixedStepPump.Advance` the wall interval each iteration sampled and runs
every whole step it covers (up to one step's period of wall time a call), so a 30 Hz simulation steps on alternate 60 Hz
frames whichever pacer set the interval. The pacer moves when a tick runs,
never what it computes: a tick's state is a function of the state before it
and its `CommandSnapshot`. The offscreen host keeps one tick per produced
frame and a headless authority its waitable-timer grid; neither presents.

Offscreen, a slow frame (the first render, a rebuild, a hitch) delays the next
tick rather than bursting several ticks into one iteration. A frame the root
reports `NotYetRenderable` holds its tick: the host composes the same tick
again, steps none, and narrates the hold once on standard error
(`[offscreen] holding tick T until its frame renders: <reason>`), until the
root renders it. A cold pipeline build, a graph rebuilding at a new extent and
an input that produced nothing for the frame each hold the tick, so no frame
shows an older image for a newer tick. A `quit` the console queued behind a
mutation only a step applies releases the hold: no frame of the ticks that
remain is shown, so the host takes that step and the quit runs at the next
boundary (`TextCommandSource.AdministrativeExitAwaitsStep`); a quit behind a
tick wait or an owed capture still waits for it. A refused frame releases the tick, since
nothing the host does can render it; the root names the refusal. A refusal is
something only a change to what a build was made from retries: a node's
refused graph, or a package's refusal of its instance, such as an SDF
residency whose tables' build was refused. Each is reported as `Refused`, never
as a wait the host would hold forever.

Producers answer the same three ways (`FrameRender`): an external producer's
`Produce`, an uploaded source's `Write` and a World feed's `Publish` or `Write`
each return rendered, waiting with a reason, or refused with one. The rule is
that **a source waits only for what waiting can deliver**: it answers waiting
only while composing the same tick again can bring its image (a conversion
still building, a compositor's or a probe's first frame arriving on another
thread, a seat that may take a camera). A feed that ended or could not open (a
window or monitor that is gone, a probe whose ring cannot be provisioned)
refuses, and so does a source whose image is a function of the simulation with
none for this tick (a machine that is not running or has completed no frame),
since only a later tick can change it. Those are a feed's answers. An external
source instance (`WorldImageFeedProducer`) shows its capture fill wherever its
feed has no image, waiting or refused, and offscreen it shows the fill always
(`WorldCaptureGate.FillsFeed`), so an external source waits only for its fill
to convert and refuses only with a refused fill conversion: a minimized or
closed window, a camera opening or a probe starting never holds or refuses the
frame that shows it. A filled source publishes the fill without publishing its
live feed offscreen or under an armed capture. A capture's CPU tier answers from its
converted image rather than the pixels it captured, so a captured frame whose
conversion refuses refuses too. Camera CPU tiers forward the same conversion
answer. A captured CPU frame keeps converting when its source has no newer
frame; losing the source forgets its old image while submitted frames retain
their leases. A GPU capture answers from the current ring's published image,
so a replacement ring waits for its own first copy. An instance with no installed graph,
or an uploaded source whose opening or descriptor has no conversion graph,
also refuses the frame until its inputs change. Completion follows the
scheduled same-frame reads, including buffers, external producers and package
screen reads; an unshown input and a previous-frame read do not hold a tick.
A refusal takes precedence over an input still building. A device loss
holds the tick whose frame it lost. A script that waits N ticks has N rendered
frames behind it, and each frame reprojects from the frame of the tick before
it. A tick's first composition carries one step of `DeltaTicks` and
`FrameDeltaTicks`; composing it again, while its frame has not rendered or a
capture still owes it, advances nothing, so presentation moves once a tick
however many attempts its frame takes. `AccumulatorTicks` is always zero. The wall clock only keeps the loop from
running faster than the simulation's rate: the loop waits for its next period,
and an iteration already a period late starts the next one at once with no
steps owed. The interval an iteration measured decides no step. Whatever it
exceeds its one step by rebases the input pin, so input captured during a slow
frame is due in the next step, and while the host holds its clock for a capture
the interval is the host time the hold spends. A frame hold spends an owed
capture's hold budget as a withheld step does, and the capture is refused once
that budget is spent, while the frame hold itself continues until the frame
renders. An offscreen client of a remote
authority steps its own ticks the same way while the authority keeps its own
wall clock, so a client script reads what the authority did, never a tick count
of it.

All three hosts and their shared input capture clock read the same registered
`TimeProvider`, which defaults to the system clock. Device recovery uses it for
its reacquire budget and waits too. `OffscreenTickPacingLawTests` runs the real
loop over a manual clock whose frames cost seconds and holds every frame to one
tick, and a capture to the tick its frame composed; each law replays the same
frame costs through `Advance` as its red leg, and holds a tick its root cannot
render yet to one rendered frame, against one step an iteration as its red leg.
The World's root reports its completion from the render graph runtime
(`RenderGraphRuntime.Render`): the root's image shows the frame only when
the root rendered it and every instance it reads within the frame rendered it
too, or stands unchanged on purpose (a refresh divisor, an unchanged view, a
paused pipeline, including one held at time scale zero). A paused instance's
last image is its output for every frame until it is stepped or resumed, so
what reads it renders the frame over that image. `RenderGraphRuntimeLawTests`
holds a cold build and a producer that keeps its older output to it, and a root
reading a paused instance renders.

Each launcher host registers its pacing (`HostPacing`): `OneTickPerFrame`
for the offscreen host, `WallClock` for the windowed and headless hosts.
Whatever steps on a host's behalf reads it, so a fast-forwarding replay fork
advances one authority tick per host step under `OneTickPerFrame` and its
whole burst under `WallClock`. A burst ends early on the next tick a hook
must fire on: the host asks its one barrier query before the burst's first
tick (an armed `world.at` or schedule line, a `world.wait` release, a capture
row or a capture still owed its frame, the test run's export) and steps
`min(burst, barrier - completed tick)` ticks
(`WorldReplayTape.FastForwardBurstBefore`), so the console drain and the
frame that hook needs come before the tick after it. A non-boot world instance
steps on its own accumulator at its own rate, so it keeps its bursts, cut at
its own row's `world.wait` releases (`WorldInstance.NextBarrier`). The tape retains its cursor between steps, so the offscreen limit
changes pacing without dropping recorded input.

## Render lifecycle and publication

A host has one `IRenderRoot`, which produces one `RootFrame` a frame (a surface
and its completion) and is disposable. A root that owns device resources releases stale handles in
`OnDeviceLost` and rebuilds them on a later frame, and a root holding an armed
capture refuses it (`CaptureRequestSlot.RefuseForDeviceLoss`); device loss must
not advance or reset simulation. The World's root, `RenderGraphRuntimeNode`,
forwards the loss to its runtime, which releases every instance's node and
producer. The host disposes its root while the device is still alive, so the
root also disposes the services it is handed as holdings
(`RenderGraphRuntimeNode.Holdings`), such as the screen binder's camera feeds,
which the container would otherwise release after the device.

Both GPU hosts recover from a loss through one policy, `DeviceLossRecovery` in
`Puck.Launcher`. It writes a `[device-lost] reason 0x…` line to standard error,
naming the attempt, the frames the previous rebuild produced and what surfaced
the loss, drains what the device still runs, calls `OnDeviceLost` on the render root
while the lost device still exists, and then rebuilds the device in place
through an `IDeviceRebuild`. While the adapter is absent the rebuild is owed
(`DeviceLossRecovery.Pending`): the host polls it once an iteration, after its
control phase (`DeviceLossRecovery.Poll`), and renders nothing meanwhile, so the
window, the console and the control phase keep running. A poll backs off
through the wait door towards the next attempt, which comes 250 ms after the
last; on the pump that backoff is a slice the iteration's allowance clips. The
recovery gives up 10 seconds after the loss. The windowed host rebuilds through its presenter
(`PresenterDeviceRebuild`). The offscreen host rebuilds through the rebuild
the World's offscreen GPU activation registers: on Vulkan the presenter
rebuilds on the hidden window's surface, and on Direct3D 12 the device context
is recreated with no swap chain. A rebuilt device lost again before it has
produced `DeviceLossRecovery.StableFrames` frames continues the streak (an
invalid call the next frame repeats is one loss, not a recovered one), so more
than eight losses in one streak, a device that does not return in time, or a
host with nothing to rebuild through ends the run. On Direct3D 12 the
`[d3d12-dred]` record names the removal reason, and for `DXGI_ERROR_INVALID_CALL`
says that only the debug layer (`--debug-layers`) names the call; the windowed host closes, and the offscreen host faults.
A run that ends has still drained and released the render root first, so every
capture armed at the loss is refused by name rather than left unserved.
After recovery the offscreen host retries the completed step's frame with the
same frame context before it takes another step.

Only the operating system or the driver declares a device lost, never the time
a wait took. Every synchronous wait on a GPU fence (Direct3D 12, Vulkan, and a
Direct3D 11 producer's completion) goes through `GpuFenceWait.Until`, a device
wait through the wait door (`HostWaits.OnDevice`): it stands in `world.wait`,
is neither clipped nor charged to the pump's allowance, and the time it blocks
is the door's device-blocked count, which `host.frames` reads as the
iteration's blocked time. It
blocks a second at a time and then reads the device's removed state and the
fence: a removed Direct3D device's fence reads `UINT64_MAX` and
`GetDeviceRemovedReason` names the cause, and Vulkan answers
`VK_ERROR_DEVICE_LOST`. Windows' timeout detection removes a device whose work
stops making progress, so a device that is only slow (WARP under
`--software-gpu`, GPU-based validation under `--debug-layers full`, a long
bake) is waited for however long it takes. Each 30 seconds a wait is still
going, it writes one line:

```text
[gpu: thread 'Puck frame' has waited 30 s on d3d12 fence 0x… for value 412; it reads 411, unmoved for 30 s. The device reports no removal, so the wait goes on]
```

A queue waiting on a value nothing will signal (a deadlock in Puck's own
synchronization) leaves its fence unmoved just as one long submission does, and
the operating system removes the device for neither, so the line repeats until
someone stops the process. To tell the two apart, each stall line is followed by
its thread's witnesses (`GpuFenceWait.Witness`): every background GPU work
service (`SdfGpuWork`) that thread stepped, parked worlds' included, names each
job it still has on the queue:

```text
[sdf.gpu-work] in flight at a stalled wait: <service> slot=2 <category> <job> estimate=4.1ms allowance=unbounded on-queue submitted=212.4s-ago
```

An `on-queue` job submitted before the waited value is the queue's own work
standing ahead of it, a long submission; `allowance=unbounded` marks one a held
frame took with no time limit. When every job reads `finished`, or none is
named, while the fence stays unmoved, the queue is waiting on something else.

A teardown cannot wait forever on a device hung without being removed, so its
drain (`GpuTeardown.Drain`) bounds its own thread's fence waits by
`GpuTeardown.Deadline` and ends in one of three outcomes
(`GpuTeardownOutcome`): the device drained, or was proven lost, and what its
work read is released; or neither by the deadline, and the device and
everything its work may read are kept, unreleased, until the process exits
(`GpuTeardown.Keep`), with one `[gpu: teardown keeps …]` line each. The hosts'
teardown steps (`LauncherHostRun.DrainDevice`, `ReleaseUnlessKept`,
`DrainRetirement`), the presenters' deactivation, the device contexts'
disposal and the device-loss recovery's drain all take it; a recovery whose
lost device is kept ends the run rather than rebuild over it.

The queue itself says where it is when its device keeps breadcrumbs
(`GpuQueueBreadcrumbs`). Every command scope a recorder opens
(`IGpuRecorder.BeginDebugGroup`: a render-graph pass, a background job's
`gpu-work`, the residency's `upload`, `pose` and `shadows`) asks the queue to
write its label and sequence into a host-readable buffer as it begins, and
again as it closes once everything before has completed. Direct3D 12 writes them
with `WriteBufferImmediate` (`MARKER_IN`, `MARKER_OUT`), Vulkan with
`VK_AMD_buffer_marker` (top and bottom of the pipe). After the witnesses, a
stalled wait on any thread reads the buffer:

```text
[gpu: queue d3d12 direct began 'world/sdf.world$views' #48213 completed 'upload' #48207; 48230 scopes recorded]
```

Inside a pass or a job, each dispatch, copy and clear is a step of its own: both
backends' recorders open a nested scope around the command, a dispatch named by
the compute pipeline bound on the command buffer (its kernel, such as
`sdf-world-views-shade` or `sdf-mesh-bake-gradient`; a step of a kernel that
takes a push index shares the kernel's name and is told apart by its sequence)
and a copy or clear by what it is (`copy buffer`, `clear storage buffer`). A
step is recorded only where scopes are: breadcrumbs on the queue, or labelled
scopes on a device that names its objects, so it is the same
`BeginDebugGroup` door and costs a null check elsewhere. A step on a
breadcrumb queue is an execution barrier on Direct3D 12 (`MARKER_OUT` waits for
everything before it), so dispatches that would overlap run one after another
there; Vulkan's markers do not order the queue. The same step labels reach a
removal record: on Direct3D 12 the removal report's DRED contexts list each step
as a PIX event and its breadcrumb line follows, and Vulkan marks each as a
loss checkpoint:

```text
[gpu: queue d3d12 direct began 'sdf-world-views-shade' #48214 completed 'sdf-world-views-bins' #48209; 48230 scopes recorded]
```

The queue has started the scope it began and finished everything up to the one
it completed, so the work stuck is between the two: a single dispatch that never
ends sits inside the begun scope (the begun step names its kernel), and a queue
blocked by a wait on a fence
(`ID3D12CommandQueue::Wait`, a Vulkan semaphore) shows both scopes standing
still at a boundary. Equal sequences mean nothing begun is still running. A
render graph that reports a frame still in flight with no thread waiting on it
(`RenderGraphRuntime.InFlightReason`, which a capture's `partial(...)` reason
carries) appends the same line. The World turns breadcrumbs on with any
`--debug-layers` level and with `--software-gpu`, the devices on which a stuck
queue is never removed (`GpuDeviceOptions.Breadcrumbs`); each costs two small
buffer writes a scope, unmeasured on hardware, so they are off otherwise. A
device without the call says once, at creation, that its breadcrumbs are
unavailable. A removed Direct3D 12 device's report adds the line beside its
removal record.

The breadcrumbs are read only by a stalled wait, a removal report and an
in-flight frame's reason. A process that dies with no wait pending leaves them
unread: a native fail-fast inside the driver (heap corruption, `0xC0000374`,
or a fault in `ExecuteCommandLists`) bypasses every managed handler, so no
`ProcessExit` or unhandled-exception hook runs and no line is written. The
buffer is host memory that dies with the process. Recording the step that
crashed, rather than the work the queue was stuck at, is a different tool; none
is built.

The synchronous job doors that wait on CPU work
(`JobPool.Fork`, `JobPool.Join`, `JobPool.Settle`, `JobPool.Dispose`, `JobLane.Collect`, `StackLane.Run`) follow the same rule: they
return only once the work has finished, writing a `[jobs: …; waiting on]` line
each 30 seconds they wait. A device's release waits the same way for the
creations holding the device (`ReleaseGate.Close`, under
`DirectXDeviceContext.HoldDevice` and `IVulkanDeviceContext.HoldDevice`), writing
`[directx: …; waiting on]` or `[vulkan: …; waiting on]`.

On Direct3D 12 both hosts follow one retry rule, in
`DirectXDeviceContext.Recreate`: a rebuild that fails in Direct3D 12 itself,
the device's creation or the windowed host's new swap chain, has not got its
device back yet and is retried within the budget; any other failure ends the
recovery. Every call a removal can reach on a frame or capture path, the
command allocator, list and committed-resource creates included, answers
through `DirectXCommandCalls`, so a removed device surfaces as the neutral
device loss rather than a `COMException` the policy never sees. A surface
upload, readback or import stays on the device it first created its objects on
(`GpuDeviceOwnership`, the one rule both backends' holders use): its owner
releases it before the device goes, and a holder that outlives a loss refuses
the replacement device and its own late release by name.

The operator's `gpu.faults lose [<n>]` loses the device on the nth frame a GPU
host produces from then on, on a healthy GPU: each host counts its frames
against the faults inside the frame body the policy guards, and the armed frame
throws the device loss there, so the recovery runs exactly as for a real one.
The `device-loss` and `device-loss-windowed` canaries run it on both backends
with a capture armed at the loss. `gpu.faults remove [<n>]` removes the device
for real on its frame instead (`DeviceLossRecovery.CountFrame` reaches the
published device context's `IGpuDeviceRemoval`, which Direct3D 12 implements),
so the loss surfaces from the frame's own GPU calls and the backend writes its
removal record before the rebuild; on Vulkan it loses the device as `lose`
does.

`FrameCaptureController` owns an optional capture session, including its
engine-time cadence, frame indexing, budget, and capture-only fault isolation.
The launcher hands it the exact root surface and matching `FrameContext`
immediately before presentation. CPU-backed surfaces need no conversion; GPU
surfaces use the active presenter's optional readback capability. Capture
timestamps use authoritative `ElapsedTicks`, while cadence follows continuous
`RenderTicks` so it does not assume a fixed host presentation rate.

`ProduceFrame` must never wait for slow GPU object creation, because the same
thread drains the console and steps the simulation. `BackgroundBuild<T>` is how a
node moves that work off: it starts a build on the thread pool, the node polls
`TryTake` once per produced frame and installs the result at that frame
boundary, and until then it presents what it already has. A newer request
cancels the pending build with `Cancel`, and the discarded result is released
on the pool after the build and its cancellation callbacks finish. Callback
failures are observed along with detached build failures. Before the device
goes away, `CancelAndWait` blocks until both finish, so nothing is created on a
device being torn down. An owner with nothing to present until the build
finishes, such as an offscreen host producing its first frame, blocks on
`WaitFinished` between frames instead of producing empty ones: it takes
nothing, so the next `TryTake` sees the result or the failure as a polling
owner would. The SDF pipeline set's build and live shader-pipeline
compilations both use it.

A build that waits for other work is asynchronous: it starts through the
`Start` overload that takes a task, and awaits each wait, so a waiting build
holds no pool thread. A render node's graph build awaits each pass pipeline's
lease (`GpuBuildLease.WaitAsync`) and each package's `BuildAsync`; an SDF view's
passes await their residency's tables (`SdfWorldResidency.WaitReadyAsync`); a
kernel reload awaits its replacements. `GpuBuildCache` gives each build one of
its turns before it creates anything: at most its concurrency of builds create
at once, a build waiting for a turn holds no thread, and a cancel ends that
wait at once. A cold set of more pipelines than turns therefore occupies only
the threads whose creations are in the driver. A cancel runs the token's
callbacks on the thread pool, so a canceled build's continuation never runs on
the frame thread that canceled it. A compilation or a bake only works, so it
starts through the synchronous overload.

A node that samples an image another producer keeps writing, such as a camera
ring slot or a HUD frame, receives it as a `GpuImageLease`: an image-view
handle with an optional release callback and token. Its `Publication` identifies
the actual writing stream by object identity and one successful write by a
monotonic sequence. The producer supplies that pair with the acquired slot and
fence; another acquisition or a standing image keeps the pair, and a storage
handle or release token cannot replace it. The node holds each such
lease in a `LeaseRetireList` until a fence wait proves the submission that
sampled it has finished, then retires the list, which runs every release once
in the order the leases were held. A node with frames in flight keeps one list
per frame slot and moves each frame's list into its slot when it submits.
Every graph instance's `ShaderPipelineRenderNode` uses it: an SDF view's passes
take each screen's lease into their node's list, and the overlay package moves
its HUD frames' leases into its node's list.

`RenderGraphScheduler` decides which views render in a frame. Every view is a
`RenderGraphInstance`: a name, a refresh (a frame divisor or a rate in hertz),
the passes one render records, the instances it may read, and what its output
carries: an image, or a buffer such as a residency's sky environment map. Each read
carries a kind too, the same `ShaderPipelineResourceKind` a graph version
declares. `RenderGraphInstanceSet.TryCreate` validates a set and orders it so
every producer renders before the consumers that read it in the same frame,
whatever the read carries. A read of the instance's own output, or a read
declared previous-frame, takes the producer's last completed frame instead and
demands nothing of the producer. A
loop of same-frame reads is refused with `SameFrameCycle`, naming every
instance in the loop, and a read whose kind is not what its producer's output
carries is refused with `KindMismatch`, naming the consumer and the producer.
`Schedule` is a pure
function of the set, a `RenderGraphFrame`, and the previous frame's
`RenderGraphHistory`. The frame carries the display's extent and rate, the
instances the display shows (`RenderGraphRoot`), how much of each rendering
instance's image another instance's output covers (`RenderGraphFootprint`),
and the frame's pass-pixel budget:

- An instance renders only when the display or an instance rendering this frame
  shows it, and at most once a frame however many consumers read it.
- It renders at its largest footprint: the consumer's own extent times the
  fraction the producer covers. `RenderGraphExtent` rounds that up to one of
  sixteen steps in its power-of-two octave, and keeps the allocation through
  a shrink of less than an eighth.
- It renders only when its refresh is due. A consumer of an instance that is
  not due reads that instance's latest completed output and never waits for it.
- A root asks for its instance at most as often as its own refresh
  (`RenderGraphRoot.Refresh`, every frame unless set). An instance shown only by
  roots renders no more often than the most frequent root's refresh, nor its own,
  and on its first frame whatever either says. A consumer's same-frame read
  exempts the producer from that, since the consumer needs the frame.
- The instances the display does not show directly spend at most the budget,
  priced as passes times pixels. The stalest due instance goes first, so an
  instance the budget defers is first in line on the next frame.
- A buffer read has no footprint. A consumer that renders reads it, so the
  producer is demanded whenever a consumer is, renders at most once a frame
  before its same-frame readers, and renders at no extent for no pass-pixels.
  A root or footprint that names a buffer is refused.
- A source is an external instance whose package is `source.<producer id>`
  (`RenderGraphInstance.Source`), which reads nothing and carries its
  producer's settings. It is demanded as any shown producer is and renders at
  most once a frame, but at what its producer declares in the frame's
  `RenderGraphSourceState`: its cadence and its negotiated extent, never a
  refresh or a footprint. A static source renders once, a tick source at most
  once per completed simulation tick (`RenderGraphFrame.Tick`), and a rate
  source at most its rate, counted in presented frames at the display's rate
  (`RenderGraphFrame.DisplayHertz`, which a host takes from
  `FrameContext.DisplayHertz`, the rate its pacer targets). While the
  display's rate is unknown (zero, as offscreen) a rate source is refused: it
  does not render, and its row reads `RenderGraphInstanceStatus.Refused`. A
  source whose producer declares nothing or no extent does not render. An
  imported source still answers its availability when no extent or display
  cadence can be scheduled: an unopened feed refuses, and an external source
  with no image of its own, or any external source offscreen, answers as its
  capture fill does, rendering once the fill has converted.
  These rows read `IRenderGraphSourceProducer.Answer`, which produces no work;
  only scheduled rows call `Produce`. Repeated answers reuse their named diagnostics.
  The runtime declares an upload's state and a source producer's
  (`IRenderGraphSourceProducer.Descriptor`) itself, after the host's. Cadence is
  counted in ticks and frames, never the wall clock.
  `RenderGraphHistory.Withdraw` takes back a render the producer could not
  complete, so its cadence counts from its last completed frame.

The schedule lists every instance with its status, extent, divisor, passes and
price, the renders in order, and the frame and kind of the output each
rendering consumer reads. The caller owns it: `Schedule` fills a `RenderGraphSchedule`
created for the set, together with the history the next frame reads
(`RenderGraphSchedule.Next`). Scheduling into a schedule replaces everything it
held, and a refused frame leaves it unchanged. The next frame goes into another
schedule, because a schedule's own `Next` cannot be its input. A host that
alternates two schedules schedules a steady frame without allocating once their
read lists have grown to the frame's reads, and `RenderGraphFrame` is a value,
so describing each frame over the same root and footprint lists allocates
nothing either. The main view and the `views.graphs` panes render through it
(`RenderGraphRuntime` in `Puck.Shaders`), and so do the source instances the
screens show and the camera and session views, which an `sdf.world` view's
passes sample through the reads the runtime binds for them; screens themselves
render inside the SDF frame.

`RenderGraphHitWalk` follows a hit through nested instances. Each instance
reports, through `IRenderGraphHitScene`, the source placements in its world
(`Puck.Commands.SourceMapping`) and the camera it renders from. `Walk` casts a
ray into an instance's world and meets the nearest surface placement. When that
placement shows another instance's output, the walk casts a new ray through the
producer's camera from the hit's point on the image, and repeats in the
producer's world. `WalkDisplay` starts from the topmost pane under a display
point, or, where no pane holds it, from the view the display itself shows when
that view is no pane (a lone view covering the whole display). A walk continues through at most the limit of
screens it is given, which is normally `RenderGraphInstanceSet.NestingDepth`; entering a pane's instance from the
display passes through no screen and counts nothing. A set's nesting depth is declared by whoever composes it (a World
from its boot document's `views.nestingDepth`), 3 when it declares none, from 0 through
`RenderGraphInstanceSet.MaxNestingDepth`, 8; a set declaring another depth is refused as `NestingDepthInvalid`. It is
never read off the reads, so two views reading each other's previous frames, or two portals facing each other, end at
it.
It ends on a producer's pixels, on an instance's world, off a source, at the
limit, on an image the showing instance does not read, or at an instance with
no camera. Every step maps in fixed point, so the same inputs walk the same
path on every run. A World host walks its runtime's live instance set from the
pane mappings it publishes each frame, with each view's seat camera; each view's world producer and each camera view reports
the screens standing in the boot world, so the walk continues from a pane through
a screen into its source, or into the view the screen films; any other instance
reports none, so a ray cast into it ends on its world.

`PublishBuffer<T>` (in `Puck.Abstractions`, below every host) is the one
handoff for latest-state values, copied by assignment or, for an image too
large to copy, filled and read in place. Writers serialize on one lock and fill
a slot no reader holds; a reader enters the published slot with one atomic add,
so it never sees a torn value, never waits on a writer and never spins.
It is not a FIFO and retains no history, so use it only when skipping obsolete
intermediate publications is correct.

## Core types

| Area | Types | Purpose |
|---|---|---|
| Render root | `IRenderRoot` | The surface a host presents each frame, and its device-loss and teardown lifecycle |
| Fixed-step time | `TickClock`, `FrameContext`, `FixedStepContext`, `IFixedStepSimulation` | Integer simulation time and presentation context |
| Input time | `InputClock`, `OsTimeCorrelator` | Monotonic capture timestamps and native event correlation |
| Host scope | `IHostContext`, `HostContext`, `HostCapabilityContribution` | Inherited services and exclusive held capabilities |
| Delegation | `HeldCapabilityGrants`, `ICapabilityTakeBack`, `IHeldCapabilityLeaseSource` | Revocable held-capability chains |
| Standard authority | `ITerminalControl`, `IInputFocus` | Exit ownership and device focus |
| Observation | `FrameCaptureController` | Capture sessions |
| Background work | `BackgroundBuild<T>` | A candidate built as a one-unit `Bake` or `Lighting` job on the engine's job pool (`TaskJob<T>`) and installed at a frame boundary |
| Sampled images | `GpuImageLease`, `LeaseRetireList` | An image a submission samples, released once that submission retires |
| View scheduling | `RenderGraphInstance`, `RenderGraphInstanceSet`, `RenderGraphScheduler`, `RenderGraphExtent`, `RenderGraphSourceState` | Which views and sources render in a frame, at what extent, rate or cadence, and price |
| Nested hits | `RenderGraphHitWalk`, `IRenderGraphHitScene`, `RenderGraphHitPath` | Where a pick through views that show other views lands |
| Child processes (`Puck.Abstractions`) | `ChildProcess`, `ChildProcessResult` | Tool runs and driven companions started from an argument vector |
| Adapter telemetry | `IAdapterTelemetry`, `AdapterTelemetry`, `AdapterTelemetryRecorder`, `AdapterTelemetrySummary` | A graphics adapter's clocks, power, utilization, performance state and clock events, read through the provider the machine has (NVML today), recorded on a timer and summarized over a span; absent hardware or library reads unknown |

`ChildProcess` starts the tools that the CLI, the shader compiler and the
emulator diagnostics run. `RunAsync` takes an argument
vector, never a shell expression. It reads both captured streams while the child
runs, so a child that fills a pipe buffer on either stream still runs to exit, and
it returns only after both reads finish, so the tail of the output is never lost.
A read ends only when every process holding the pipe has closed it. A process the
child started with inherited handles, such as a build node or a compiler server,
can hold it long after the child exits. Once the child exits, the reads therefore
get `ExitDrainGrace` to finish on the run's clock. Release cancels the pending byte
read, consumes a snapshot of the bytes still buffered in the pipe, and presents EOF
to the text decoder. This preserves output even when a reader has not been scheduled
before the grace expires, including a final line without a newline.
`OpenOutputReader` and `DrainAfterExitAsync` apply the same bound to a caller that
pumps its own streams, whether its pumps return text or nothing (a log copy, a
forwarder, a readiness observer). Every driven companion ends its reads through
them: the operator adapter's started Worlds and its worker's error forwarder,
the harness's `WorldProcess` and the canary's authority companion. Caller
cancellation ends the grace early and still joins the pumps before disposing
their streams.
The run is bounded by an optional timeout on a caller-supplied `TimeProvider` and
by cancellation. Either bound kills the whole process tree and drains both
streams. A timeout is reported as `TimedOut` in the result, while cancellation
throws `OperationCanceledException`. `StartRedirected` starts a companion that
the caller drives itself. That caller owns all three redirected streams and must
drain every output stream it keeps open.

`AdapterTelemetry.Open` names no vendor above its provider list: it tries each
provider in turn, matches the adapter the renderer names (or reads the busiest),
and returns a reader whose every field is unknown, with the reason, when none opens.
A reading never throws. The NVML provider loads `nvml.dll` or `libnvidia-ml.so.1` at
run time and binds each entry point by name, so an older driver loses only the fields
its missing entry points would read. `AdapterTelemetryRecorder` reads on its own
timer so a frame thread never waits on the driver, and `AdapterTelemetrySummary`
judges a span: the adapter's graphics clock held below its ceiling while loaded, with
no power or thermal clock event to explain it, is what a profiler's clock lock looks
like. The benchmark's conditions use it.

Extension discovery and its load contexts (`PuckExtensionDiscovery`,
`PuckExtensionLoadContext`) and the `HostedControl` contribution also live in
this project; [Extensions](extensions.md) explains them.

The machine-neutral queued-host substrate (`QueuedMachineWorker`,
`IQueuedMachineCore`, `MachineTimeTravel<TInput>`, `QueuedHostContractProbe`)
lives in [Machine hosting runtime](../emulation/shared/machine-hosting.md), which depends
on this project.

## Local console attachment

`LocalControlServer` attaches a trusted operator to a running host's existing
console and capture seams. The host supplies its `TextCommandSource` and a short
capture-arming delegate; `ConsoleControlSession` orders both through the ordinary
command pump. `LocalControlClient` owns one ordered attachment. There is no MCP,
World, GPU-backend or cloud dependency here; the optional
`Puck.Mcp` extension supplies stdio and authenticated HTTP tools.

The opt-in endpoint binds only IPv4 loopback, admits at most four connections
including handshakes, and uses Networking's user-only Windows/Linux x64
local endpoint capability. It publishes its attachment file in the user's
temporary directory, where an adapter following the newest World looks, unless
the host names another directory. The file carries, beside the secret, what the
host publishes about itself: its incarnation id (the attachment id a client can
name), its process id and start time, and what it runs (`LocalEndpointInfo`,
read through `LocalControlClient.Endpoint` and `LocalControlServer.Info`). A
reader can tell that the host is gone from its process id and start time
(`LocalEndpointInfo.IsHostRunning`) without connecting, so a file a killed host
left behind is recognizable. The descriptor revision changes whenever its members
do, or a request gains a member or value the revision before would refuse. A
reader refuses another revision before it connects
(`LocalEndpointRevisionException`), naming both revisions and the host, since
the two were built from different sources.
Creating an instance starts the listener; the host owns its disposal.
An in-process extension can use `IControlSessionHost` instead. `DescribeAsync`
returns the identity's admitted command help and renderer availability without
opening a session. Targets remain fixed for each session; the host closes their
ingress at retirement. This interface introduces no MCP dependency into the host.

### Wire and lifetime

Private messages use Networking's `WireFrame` grammar:
`[u32 following-length][u8 kind][UTF-8 JSON]`. The length counts the kind plus
payload; kinds are 0 for capability authentication, 1 for requests and 2 for
responses. Operation JSON is source-generated. Unknown or duplicate members,
missing required fields, invalid nulls and depth beyond eight are refused.
The client also validates response identity, status, output and image placement;
an authenticated peer cannot silently change those result semantics.
Request IDs increase strictly from one within a connection. Duplicate/out-of-order
IDs close it. Nothing is replayed after a disconnect; a later connection can ask
what a request [came to](#outcomes).
Client-side admission refusals carry ID zero and do not advance that sequence.

| Boundary | Limit |
|---|---|
| Connections, including authentication | 4 |
| Authentication | 5 seconds |
| Admitted work | 1 operation per connection |
| Request JSON payload | 16 KiB |
| Console line | 8192 UTF-16 code units, also subject to encoded frame limit |
| Console output | 1048576 UTF-16 code units, delivered whole; longer output is cut with a marker |
| Completed PNG | 16 MiB |
| Response JSON payload | 24 MiB |
| Request deadline | 1–3600000 milliseconds, client default 30000. A keyed operation accepts `-1` for no deadline. |

Every deadline runs on a `TimeProvider`, the system clock unless one is passed.
The clock given to `LocalControlClient.ConnectAsync` bounds connecting and
authenticating, then each call on that attachment. The clock given to
`LocalControlServer` bounds each connection's authentication and each request,
and the clock given to `ConsoleControlSession` bounds each request it runs. No
deadline on either side reads wall time on its own, so a test can drive every
one of them from a clock it advances.

Call serially. An additional frame while an operation waits closes and cancels
that ingress. One bounded read observes disconnect during the wait. Oversized
frames, partial EOF, invalid authentication and expired deadlines close the
connection. Blank/comment-only lines and literal multiline batches are refused
before the unbounded text source.

Console errors preserve `IsError`, `Output` and `ClearTranscript`. Empty output is
conservatively `submitted`; even `completed` is a console handler result, not a
new authoritative mutation receipt. Output longer than the console-output limit
is cut by `ControlResponse.Bounded` to a head ending in a marker that names the
full length, with `Truncated` set and the status, error flag and transcript
request kept: a long answer is a completed read, never an unknown outcome.
`ConsoleControlSession` and the server both apply it, so any session's long
answer crosses the wire that way. JSON escapes a code unit to at most six bytes,
so the longest output encodes to 6 MiB, inside the response payload limit. Cancellation disposes only this text session:
queued work is refused, but already-dispatched commands may have effects, which
the request's outcome reports.
The server enforces deadlines even when a supplied session ignores cancellation,
disposes the session once, and observes late task failures. An invalid host result
or unexpected operation failure reports `unknown`, with no automatic retry.
Direct `ConsoleControlSession` callers also get one-operation admission and
deadlines; disposing it cancels an accepted capture wait promptly.

A `ConsoleControlSession` settles each line, and its simulation lines are due
in the next step that takes input, as stdin's are. A line that holds the
session (`world.wait`, a shader reload, a pipeline wait) answers when its hold
ends, so the call waits out the hold and the next call runs at once. Only a call with a deadline
sets the session's `AnswerDeadline` to the request deadline less a tenth of
it, at most `ConsoleControlSession.AnswerMargin` (two seconds), which leaves
the answer time to travel back. A verb can refuse a hold that cannot end by
then (`world.wait <ticks>` compares its ticks at the world's rate), and a hold
still standing when it passes ends with a refusal that names it. Either way
the answer arrives inside the request deadline and the attachment stays open.
The margin cannot cover a pump stalled for longer than it, such as a frame that
takes seconds; that call still ends at its deadline, and its outcome says what
each line came to.
A request is one operation, so its deadline is the operation's own, up to an
hour: a caller that stops waiting sooner (the Operator adapter's call window,
[waiting for an operation](../../src/Puck.Mcp/README.md#waiting-for-an-operation))
keeps the connection and the operation, and the answer arrives when the hold ends.

Captures arm through `TextCommandSession.InvokeAsync`, then await the exact
`FrameCaptureRequest.Completion` off the pump. A settled capture whose
`ControlCapture.Tick` is set first queues `world.wait until <tick>` in the
session, so the capture behind it arms in the drain right after that tick
completes; a refused wait, or a tick already passed (the arming host's
`FrameCaptureRequest.StateTick` differs), fails the capture rather than
answering with another tick. The answer reports the host's
`FrameCaptureRequest.StateStamp`, the tick and state hashes the still is held
at. Cancellation after arming leaves
the capture alive, with a cleanup continuation owning its unique, user-only temporary directory
until completion. Successful reads and failed captures also clean that path.
A process crash can leave a temporary artifact; crash recovery is not promised.
Headless hosts retain exec but refuse capture. Existing synchronous console
handlers and GPU readback retain their pump cost.

### Outcomes

A request can carry a `key`, its caller's own name for it (1–64 ASCII letters,
digits and hyphens). The server keeps a keyed exec or capture's outcome from its
admission until its caller has read the answer, which that caller's next request
proves, and holds the 16 newest. Any later connection can send
`{"operation":"outcome","key":"<key>"}` to read it. Reading spends nothing.

Closing a session decides every line (`IControlOutcome`, `ControlScript`). Lines
the pump had not taken never run (`TextCommandSession.Close` counts them). A line
whose hold the close ended settles as a refusal in the next drain. A line that
waits for a tick or an authority's verdict settles when that arrives. The answer
waits for the last line as long as the request's `timeoutMilliseconds` allows,
then names what is still in flight with status `unknown`. `unknown` also answers
a key the host does not hold. A capture cut short is withdrawn and refused, since
it changes nothing.

A connection opens its console session with its first exec or capture, so one
that only asks for an outcome takes no place in the console.

Disposal closes connections and removes discovery. It does not stop World,
cancel recordings or issue an implicit gameplay action.
