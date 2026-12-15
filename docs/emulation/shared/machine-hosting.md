# Machine hosting runtime

`Puck.Machines` supplies state serialization, fork ownership, and queued hosting
for the [Humble](../hgb/README.md), [Advanced](../agb/README.md) and
[Humble Gaming Deck](../hgd/README.md) emulators.
The hardware core owns its CPU, picture processing unit (PPU), audio processing
unit (APU), bus, and cartridge. The shared layer controls how an application
advances that core and consumes its outputs.

## Choose a hosting path

| Application need | Start here |
|---|---|
| Run a core on an application-owned thread | [Synchronous core hosting](#synchronous-core-hosting), then the [HGB](../hgb/embedding.md#quick-start) or [AGB](../agb/embedding.md#quick-start) example. |
| Submit work to a bounded background worker | [Queued screen-machine hosting](#queued-screen-machine-hosting). |
| Save a host and continue it later | [Durable checkpoints](#durable-checkpoints). |
| Explore a possible future or reduce display latency | [Forking a machine](#forking-a-machine) and [time travel](#rewind-runahead-and-fast-forward). |
| Connect running machines | [Cable-linked groups](#cable-linked-groups) and [serial link sessions](link-cables.md). |

The neutral interfaces live in `Puck.Abstractions.Machines`. `IMachineEngine` exposes
an engine id and descriptor; `CreateMachine` accepts structured configuration and
host-prepared assets, while `Create` accepts the engine’s option string. A runtime
reports availability independently of whether it has a display. Its `Advance` call
is synchronous; `IQueuedMachineRuntime` adds asynchronous submission. Video, audio,
input ports, feedback, hardware access, and time travel are optional capabilities.
The [machine contracts](../../../src/Puck.Abstractions/README.md) own their full API.

`QueuedMachineHost` exposes named `video` and `audio` capabilities and one
input port per seat through that contract. A host declares its ports' names in
seat order when it is constructed, up to `MachinePads.MaxSeats`; the bricks
declare the single port `controls`, and `Seats` lists the same ports in seat
order. A port takes the image a segment starts with and, optionally, changes at
offsets inside it (`IMachineInputPort.SetState`), so a press reaches the
machine on the native frame it happened in. `AccessHardware` marshals a
coherent inspection or a validated patch/bus operation to the owning worker or
coupled link. Successful state-changing accesses invalidate rewind history in the
same ordered work item; unavailable or unsupported hardware returns an explicit
status rather than a substitute zero.

## Forking a machine

The following sketch assumes a factory for your machine and configuration types.
The concrete core construction examples are linked above.

```csharp
using var instance = MyMachineFactory.Create(configuration, compose);

// A fork is an independent machine loaded with instance's current state.
// Stepping either machine afterward leaves the other untouched.
using MachineFork<MyMachine, MyConfiguration> fork = instance.Fork();

fork.Machine.RunCycles(cycles: 200);
```

`Fork()` reuses a bounded pool of parked siblings once warm: a disposed fork
returns its underlying sibling to the pool instead of tearing its container
down, and the next `Fork()` call rents it back and restores into it—a
restore using the retained scratch writer. A generation check on the rental
handle prevents a disposed handle from reaching a sibling that has since been
rented again. Dispose each fork before its source instance.

## Synchronous core hosting

`IQueuedMachineCore` also works in a host's own synchronous update loop.
Construct [AdvancedGamingBrickCore](../agb/embedding.md#quick-start)
or [HumbleGamingBrickCore](../hgb/embedding.md#quick-start)
with ROM bytes and explicit configuration. The name describes the adapter
contract; constructing a core starts no worker or rendering infrastructure.
A core's package brings its managed dependencies through NuGet, and it needs
no Puck application, DI registration, window, GPU backend, worker thread or
environment configuration.

- Keep stepping, input, output, snapshots and disposal on one owning thread.
  Separate cores can run concurrently. Keep supplied ROM/configuration buffers
  immutable for the lifetime of the core and its forks.
- Apply a `MachinePads` seat image before advancing; a single-port machine reads
  seat 0. `RunCycles` takes master-clock
  cycles (AGB CPU cycles, HGB LCD dots) and
  completes the instruction in flight, so a call can overshoot its budget.
  Carry fractional pacing remainders in a long-running host. HGB carries
  instruction overshoot internally; AGB callers subtract the previous
  call's overshoot from the next budget. AGB's rate is
  16,777,216 cycles/second; HGB's is 4,194,304 LCD dots/second in every model,
  CGB double speed included, and its `CycleRate` reports exactly that.
  `NativeFrameIndex` is
  based on the master clock and remains usable while the LCD is disabled.
- `Framebuffer` is a live, row-major `0x00RRGGBB` span: 240 × 160 for AGB,
  160 × 144 for HGB. Copy it before another thread uses it or the core advances.
  Alpha is absent; set it when uploading to a format that requires it.
- Call `ConfigureAudio` with the output rate, drain signed 16-bit interleaved
  stereo samples regularly into an even-sized buffer, and pass only the
  returned sample count to the audio device. The returned count includes
  left and right separately. Rate 0 disables output. Audio buffers are
  presentation state and are cleared on restore.
- `CaptureState`/`RestoreState` reuse a caller-owned buffer for **same-core**
  rewind. These raw bytes carry no identity guard; do not load them into a
  different ROM, model, BIOS or configuration. Use the machine's typed
  `Snapshot`/`Restore` API when identity validation is needed. Dispose each
  `CreateLookahead()` rental before disposing its source core.
- Omit `savePath` for in-memory operation and use the cartridge's export/import
  API for a custom save service. File-backed hosts should call `FlushSave`
  periodically; disposal performs a final flush. Optional file I/O failures
  are reported to standard error. `BatterySaveFile` owns the file lifecycle
  every core shares: the read, the atomic replacement (a failed write keeps the
  previous file and retries at the next flush), and the stale mark a restore
  sets because the disk does not rewind with emulated memory. A core supplies
  its save bytes and its own dirty test.

The `embedding` stage in each Post battery exercises this path without a
worker, graphics backend or audio device.

### Firmware and startup

`MachineBootMode.Cold` executes the selected firmware from reset.
`MachineBootMode.Fast` starts at the seeded cartridge handoff while retaining
that firmware's identity. On AGB the same BIOS continues serving software
interrupts and hardware interrupts; skipping the animation is not a substitute
for these services.

The screen engines share `cold`/`fast` tokens and a final `bios=<path>` option.
The path consumes the rest of the option string, so paths with spaces work;
matching surrounding double quotes are optional. `bios=puck` selects bundled
firmware. Machine-specific options, such as HGB's `cgb` revision token, precede the
path. The [HGB guide](../hgb/embedding.md#firmware-and-startup)
owns revision-specific startup behavior.

### Host-selected content admission

`GamingBrickContentPolicies.Puck()`, in `Puck.GamingBricks.Forge` beside the
cartridge document it names, creates an immutable policy that admits
arbitrary user-authored cartridges with the verified `puck.cartridge.v1` source
format. Authors do not need publisher approval for each cartridge. The generic
`MachineContentAdmissionPolicy` also supports open admission, other explicitly
trusted source formats, and exact executable SHA-256 approval. Hashes can be
exceptions to an authored-format policy or the sole admission rule for a strict
host.

The host chooses the policy; a cartridge or its metadata cannot change it.
The host must stamp the source format only after its trusted provider has
successfully parsed and compiled the source, then evaluate the exact pinned
source and executable bytes before mounting them. A renamed native ROM has no
verified source format. A filename, header, or caller-supplied hash is not proof
of admission. Keep the bytes immutable through use, and apply the current policy
when creating, replacing, or restoring content. Calling a core constructor
directly does not invoke this policy for an embedding application.

Auxiliary `AssetPath` fields have a separate, explicit `MachineAssetAdmission`
choice; the policy defaults to denying them. Hosts that permit native content
and explicit firmware can select
`MachineContentAdmissionPolicy.Open(MachineAssetAdmission.Allow)`. Firmware
selection, privileged hardware access, and configuration authority remain
separate permissions. Content admission neither establishes copyright status
nor prevents an authorized program from executing arbitrary instructions.

## Tick-to-cycle translation

Queued hosts consume the integer time domain defined by `Puck.Maths.FixedTickConversion`.
For a constant reported core frequency, their remainder accumulator computes:

$\text{cycles} = \left\lfloor \frac{\text{stepTicks} \times \text{CoreFrequency} + \text{remainder}}{\text{EngineTicksPerSecond}} \right\rfloor$
$\text{remainder} \leftarrow (\text{stepTicks} \times \text{CoreFrequency} + \text{remainder}) \bmod \text{EngineTicksPerSecond}$

Each budget rounds down and carries its fractional part into the next call.
The [synchronous contract](#synchronous-core-hosting) states the rate and overshoot
policy for each core. HGB consumes LCD-dot budgets even in CGB double speed and paces at the dot
rate; CPU T-cycles are a separate hardware domain.

## Queued screen-machine hosting

Machine state is simulation state that rules, bindings and replays read, so it
never depends on what a viewer can see. Which frame a display shows, whether
any display reads the machine at all, and where any camera points never reach
it. A world emulates every running machine on every tick unless the machine's
own declaration says when it runs.

Whether a machine runs is simulation state too, and a declaration has three
ways to say it. `WorldTick.GateMachines` decides all three after the rules
fold and the population advances, before the machines step, and a replay or a
restored checkpoint derives the same verdict, so nothing stores it. A machine
held back keeps its hardware state and costs no emulation; its clock stops, its
runtime stays allocated, and it resumes from the state it held.

- `running: false` stops it outright.
- `runsWhen` (a state condition, the one placement responses and portals read)
  advances it only on the ticks the condition holds. The gallery's handheld
  rentals (`worlds/gallery/building/rentals.puck`) gate a pool of one brick and
  one advanced brick for each seat's body on whether that body holds a rented
  device.
- `attention { within: <metres> }` advances it only on the ticks someone
  attends it: a participant holds a control application on a screen that shows
  it, or a body a human occupies stands within that distance of one of those
  screens. An optional `behind: <metres>` counts only a body before the
  screen's face or no farther than that behind its plane (the face looks along
  the screen's `right` crossed with its `up`), so a body on the far side of the
  wall a screen hangs on does not keep it running. An optional
  `region: <placement id>` names a place (a placement carrying a region
  facet, such as the room or the building the screens stand in), and counts
  only a body standing inside it, so a body outside the walls attends nothing
  at any distance; inside, `within` and `behind` decide. Inside is the
  region's own occupancy as the world-events feed sensed it that tick, the
  latches a rule's `region(...)` reads, and an engaged participant attends
  wherever its body stands. The distances are measured
  in the world's fixed-point coordinates from the screen's place, so a headless
  authority and a windowed one suspend and resume a machine on the same ticks.
  A cable link advances while anyone
  attends any member. The toybox's decks author it
  (`worlds/gallery/building/toybox.puck`);
  the decision
  holds why a suspended machine does not catch up, and
  `worlds/debug/machine-attention-tests.puck` reproduces a walk out of and back
  into a machine's reach.

`machine.state` reads each machine's `running` (whether the host advances it
now), its `attention` (`none`, `attended` or `unattended`) and the `segments`
it has completed, which stand still while it is held back.

### Segments run in parts

`MachineSegment.Run` is the one way a host executes an accepted segment, shared
by `QueuedMachineWorker` and `LinkedMachineGroup`. It turns the segment's ticks
into cycles through the host's phase and runs them in parts that end in two
places: where a seat's controller image changes, and where the machine
completes a frame (`ITimeTravelMachineCore.CyclesToFrameEnd`). The first is
what lets a press land inside a segment; the second is what lets the host copy
every native frame whole, since the handheld cores draw their framebuffer in
place.

Dividing a segment never changes where the machine ends up. The parts take
their budgets from the same phase, so they sum to the segment's budget, and a
core that measures each budget from where its clock stands
(`CarriesBudgetOvershoot` false, the Advanced core) is given each part less
what the part before it overran, so its last part ends at the instruction
boundary the undivided budget ends at. With no change inside a segment the
input is applied once, as a whole segment applies it. `QueuedMachineWorker.DividesSegments` off is
the reference: whole segments, each holding every seat's last image from its
start. The shared `queued-host-segment-parts` stage runs the same segments both
ways on every core and requires byte-identical checkpoints.

A rewind lands only where a segment ended (`MachineTimeTravel.Record`'s `lands`),
replaying the parts before it, so a rewound machine given the same future
segments re-traces the recorded ones.

### Video at the machine's rate

The worker keeps a short queue of complete frames (`FrameQueueLength`). Each
part that completes a frame stages it, stamped with the host clock position the
part ended at: the clock is whatever the host states for the segment
(`IQueuedMachineRuntime.SetSegmentClock`), or the machine's own running sum of
accepted ticks. A display asks for the frame due at the position it presents
(`IMachineVideoOutput.FrameDue` and `WriteFrame` with `dueTicks`): the newest
frame stamped at or before it. A 60 Hz machine in a 30 Hz world therefore shows
both frames of each segment, one display frame apart, and a display faster or
slower than the machine repeats or skips frames as any display must.

A display that names the frame it holds is kept in sequence: it gets the next
frame while that one is due within half a frame period either way. Without
that, a display whose rate is close to the machine's (60 Hz against 59.73)
would repeat one frame and skip the next for many frames in a row each time the
two clocks beat, because the frame boundary and the display's sampling instant
then sit within each other's jitter. In sequence, it repeats one frame each
time it has run a whole frame ahead and skips none. A display that has fallen
more than that behind gets the newest frame due.

In a World, `WorldMachineHost` stamps every machine's segments with one clock,
the sum of the steps it advanced. At each host step's collect it captures that
clock, with its running instances' outputs and faults, as one immutable record
(`WorldMachinePresentation`, through `IWorldMachineHost.CapturePresentation`),
and the frame reads only that record, from the machine table the collect
publishes (`WorldMachineTable`). A lookup copies the clock and the references to
its outputs, streams and faults together under the table's lock. Later collects
reuse the row storage while each reader retains its own value. The record answers
`WorldMachinePresentation.PresentedTicks`: a position that runs from the latest
step's start to its end over the host time one step takes.
`MachineVideoSourceUpload` reads it, declares the output's own rate, and tells
the render graph whether the frame due is one its region does not hold
(`IRenderGraphSourceUpload.HasNewImage`), so the source is converted on exactly
the presented frames that bring a new machine frame, at any display rate, and
an unchanged frame is never written again. Under lockstep the position is the
step's end, so every presented frame shows the completed tick.

`machine.state` counts it: `stagedFrames` rises once per native frame the
machine completes, and `shownFrames` once each time a display takes a frame
other than the one before it. `shownFrames` beside `nativeFrames` is about one
to one on a display at or above the machine's rate, when the screen is large
enough on the display that the screens' rate lever asks for it every frame.
`timedInputs` counts the controller changes the machine took inside its
segments. The `queued-host-segment-parts` stage drives the same path with no
display: a reader at 60 Hz positions takes every native frame of 96 segments
once.

While a runahead lookahead supplies the picture, the worker stages it once per
segment, since the lookahead advances once per segment.

`QueuedMachineHost` is the base class exposed to machine-specific adapters. A
concrete host has one main job: turn loaded content into an
`IQueuedMachineCore`. The base also answers `IMachineMemoryPeek` through the
worker and defaults the pending window to
`QueuedMachineWorker.DefaultMaximumPendingSteps` (8 segments).

The World uses asynchronous submission for ordinary presentation. With
`world.lockstep on`, `WorldMachineHost.SynchronousSteps` selects the existing
synchronous `Advance` path, so a tick finishes its machine work before a screen
reads the video frame. Without that boundary, two uploads at the same tick and
with the same source publication number can contain different native frames;
their screen-light reductions then illuminate the world differently too.

This adapter template assumes a `MyMachineCore` implementation of `IQueuedMachineCore`.

```csharp
using Puck.Machines;

sealed class MyMachineHost : QueuedMachineHost {
    public MyMachineHost(string? savePath = null)
        : base(
            width: 160,
            height: 144,
            maximumPendingSteps: 3,
            workerName: "my-machine",
            audioSampleRate: 48_000,
            savePath: savePath) { }

    protected override IQueuedMachineCore CreateCore(
        byte[] data,
        string? savePath) => new MyMachineCore(data, savePath);
}
```

The core adapter deliberately stays narrow. `IQueuedMachineCore` advances a
requested cycle budget, applies one held `MachinePads` seat image, exposes native-frame
progress and packed `0x00RRGGBB` pixels, drains presentation audio, reports
feedback, flushes its save, and captures/restores complete deterministic state.
Optional default methods expose coherent worker-thread memory access and live
reconfiguration.

`QueuedWorkerLifecycle<TWorkItem>` owns the thread, bounded FIFO, backpressure,
stop, drain, and fault lifecycle used by both the worker and `LinkedMachineGroup`.
The worker applies these policies:

- `Submit` enqueues asynchronously. When the finite pending window is full, the
  producer waits until capacity opens and receives
  `AcceptedAfterBackpressure`; work is never dropped or coalesced.
- The thread runs in the `Machine` scheduling class, below the threads that
  wait on it. A caller that waits for the worker (a drained step, a capacity
  wait, a marshaled peek, poke, time-travel command or checkpoint, a stop)
  lends the worker its own priority for the wait (`HostThreads.Reprioritize`),
  so a host whose processors are busy cannot starve the work its waiter holds
  still for. Work nobody waits for runs at the class.
- `IMachineRuntime.Advance` submits one segment and drains through a barrier
  before returning. Set optional input ports before advancing or submitting;
  submission captures every port's state, as one seat image with the changes
  scheduled inside the segment, before returning, and the ports then hold the
  image the segment ends with.
  A durable checkpoint carries each declared seat and refuses a host that
  declares a different number of them.
- A core reports its clock as a `MachineCycleRate`: a whole number of cycles
  every whole number of seconds, so a clock that is not a whole number of
  hertz (the NTSC NES master clock is 236,250,000 cycles every 11 seconds) is
  exact. Engine ticks become core cycles through
  `MachineCycleBudget.TakeCycleBudget`, a remainder-carrying integer
  conversion against `Puck.Maths.FixedTickConversion.TicksPerSecond`. A core may change its
  rate's cycles while it runs, but keeps its seconds, which set the
  scale of the carried phase; the conversion carries phase rather than
  accumulating drift. A rewind restores that phase with the core, and a durable
  checkpoint persists it with its scale and refuses a runtime whose clock has a
  different one.
- Pixels are repacked once per native frame the machine completes, at the
  frame's end. The synchronous path also stages the machine as it stands when
  the step returns, to preserve its contract.
- The lifecycle charges the host time from `TakeWork` returning a step to its
  `CompleteStep` to `StepBusyTime` (on `IQueuedMachineRuntime`); a lent core's
  step is charged to the link thread's lifecycle instead. `machine.state`
  echoes it as `busyMs`, beside `nativeFrames`, `stagedFrames`, `shownFrames`,
  `timedInputs` and `backpressure`: `busyMs`
  over the wall time between two reads is the share of real time the machine
  needs to keep pace. It is host diagnostics, never machine state.
- A consumer copies a frame under the frame lock, which the worker holds only
  to publish a frame it has finished writing: the slot it writes into is the
  one no reader can reach.
- Audio crosses through a host-owned ring, so a consumer never touches the
  core's execution thread. When full, the ring drops the oldest audio and keeps
  the newest emulated second. It is the same `StereoSampleRing` both cores
  buffer their own output in, so a host that stops draining finds the newest
  second at every stage.
- Dirty save flushing is debounced by native-frame transitions—300 native
  frames, roughly five seconds for the supported handheld cores—not by the
  number of host submissions.
- Load, eject, and disposal stop acceptance, drain already accepted history,
  join the worker, and then dispose the core. Device loss drops only the GPU
  upload object; CPU machine state survives.
- A worker exception stops acceptance, wakes waiters, and appears through
  `QueueFault`. Synchronous operations surface it as an
  `InvalidOperationException` with the worker failure as its inner exception.

These guarantees matter more than queue throughput: an accepted segment is
part of authoritative history and must execute exactly once, in order.

## State serialization and divergence

`StateWriter` and `StateReader` encode scalar widths little-endian and copy
`WriteRaw<T>` spans verbatim; bulk values retain their in-memory layout.
`StateWriter` is a `Puck.Assets.LittleEndianWriter`, the one growable
little-endian buffer `Puck.Networking.WireWriter` is also built on.
`Reset` reuses the writer’s backing buffer once its
capacity is sufficient. A component whose save and load mirror each other
lists its fields once, in a method generic over `IStateTransfer`, and runs
that list through `StateSaveTransfer` to save and `StateLoadTransfer` to load,
so the two directions cannot disagree about order or width. Each transfer
member names the width it moves, so retyping a field fails to compile instead
of silently changing the layout. `SnapshotSection` names each captured byte range;
`SnapshotDivergence` compares two `SnapshotImage` values and reports the first
differing section and byte offset. Every core builds its image through
`SnapshotCapture`, which writes the header and each component in order and records
the section table, and restores through `MachineSnapshot.RestoreInto`, which checks
the identity and that the restore consumed exactly the image; a core supplies only
its clock header, its component order and its identity.

A complete core snapshot includes registers, pipeline and scheduler state, bus
latches, timers, memory, and peripherals; the exact sections belong to each core.
Restoring it and replaying the same inputs and budgets reproduces the captured
machine state and deterministic outputs. HGB BESS import/export covers that
format’s modeled scope and is distinct from a complete machine snapshot. Typed
core snapshots validate identity; raw capture buffers follow the same-core
restriction in the synchronous contract.

`RationalRateAccumulator` supplies both audio output stages with an exact rational
emission cadence in integer arithmetic, and `StereoSampleRing` buffers what they
emit. Presentation resampling does not feed back into emulated state.

## Durable checkpoints

Queued hosts implement `IMachineCheckpointRuntime`. Capture joins the worker
queue after accepted steps and returns an owned, checksummed image of the core,
held input, fractional clock conversion, completed-step count, and playback
settings. Restore targets a host with identical firmware, cartridge, behavioral
options, and snapshot format: a fresh one, or the stepped host the image came
from, which a world's in-session history rewinds in place. Restore joins the
worker queue behind accepted steps like capture, and the completed-step count
lands on the captured one either way. Invalid checksums or content identities
refuse before changing the core. `TryValidateCheckpoint` makes the same checks
behind the same queue barrier and applies nothing, so a world's machine host
validates every machine's image before it restores any (a host restore applies
completely or changes nothing). Discard a fresh host if a core restore fails. Audio and uploaded pixels are presentation outputs rebuilt after
restore; queued audio from the retired host is not replayed.

Enabled rewind history and cores lent to a live link currently refuse capture.
Their history and shared medium need a complete persistence format before a
world using them can qualify for release management. All three Post batteries (Humble, Advanced and Deck) exercise
checkpoint restoration and matching continuation through `queued-host-time-travel`,
including nonzero fractional pacing, held input, and identity refusal. HGB core
snapshots also preserve the cumulative instruction budget: resetting it to the
completed clock would lose instruction overshoot and change continuation timing.

## Rewind, runahead, and fast-forward

`MachineTimeTravel<TInput>` is built over `ITimeTravelMachineCore<TInput>`, a
machine-neutral whole-state snapshot and lookahead interface. All operations
stay on the machine's single producer thread.

- *Rewind* stores a full keyframe at a fixed interval and records the input,
  exact cycle budget, and host accumulator phase for intervening frames. A
  rewind restores the nearest keyframe, deterministically replays to the target,
  restores the host conversion phase, and discards the abandoned future. A
  memory budget bounds the ring by evicting the oldest keyframe span.
- *Runahead* keeps one persistent, headless fork a configured number of native
  frames ahead on predicted held input. The fork supplies presentation pixels;
  the authoritative core remains tick-locked and is the only audio source.
- *Fast-forward* repeats the exact input/tick segment up to a capped factor and
  skips intermediate presentation staging. It does not multiply a core clock or
  replace several deterministic segments with one oversized step.

Rewinding also clears host audio from the abandoned future and republishes
feedback and pixels from the landing. Memory pokes or instruction-granular
advances that the frame-oriented replay log cannot reproduce invalidate stale
history rather than pretending it remains safe.

## Cable-linked groups

`LinkPacer` advances the machine furthest behind its cumulative target, one CPU
step at a time, breaking ties by cable position. SM83 pair sessions and native
GBA sessions share this interleave.

A *link* is an object that owns its members' cores. `LinkedMachineGroup` forms
one by quiescing each member's `QueuedMachineWorker` at a frame boundary
(`LendCore`) and lending its core to the group's single execution thread, where
an `IMachineGroupCore`—the medium plus its deterministic interleave—advances
every member through one shared cycle budget.

- *One publication path.* The group runs each segment through the same
  `MachineSegment.Run` a single worker does, and the members publish through
  their own workers: each part's completed frame (`PublishLentPart`), then the
  audio ring, feedback, and completed-step count (`PublishLentStep`) a host
  already reads. Nothing above the worker changes when a cable goes in, and a
  linked member keeps its native video rate.
- *Per-seat input.* `MachinePads` carries one `MachinePadState` per seat, in
  cable order, and is the held-input image the group's rewind ring replays. It
  is the same seat image a single multi-port machine uses, where a seat is a
  controller port instead of a member.
- *One unit for the queue.* `Submit` accepts exact (tick budget, seat inputs)
  segments up to a finite pending window and backpressures at capacity;
  `IMachineLink.Step` is the synchronous submit-and-drain path. A lent member's
  own `Advance`/`Submit` refuses work, and its peek/poke/reconfigure/flush marshal
  onto the link thread through `IMachineCoreLender`.
- *Coupled time travel.* One `MachineTimeTravel<MachinePads>` rides the group
  core, whose state image holds every member's snapshot **and** the medium's own
  pacing state, so a rewind lands the members and the interleave together and
  the resumed future matches the un-rewound run. Fast-forward repeats the exact
  segment for the whole group. Runahead is refused: a lookahead would have to
  fork every member and the medium, and a peer's future is not a function of
  held input.
- *Severing.* `Dispose` stops the group thread, disconnects the medium at once —
  an unfinished externally-clocked transfer stays pending, as an unplugged
  cable's does—and returns each core to its own worker with the group's
  tick-to-cycle accumulator phase, so the conversion carries no drift across the
  seam. Disposing a member while it is lent severs the link first; a second
  concurrent severing caller (typically another member disposing itself at the
  same instant) waits for the first to finish rather than observing a false
  "already severed" before the group thread has actually stopped. Every
  severing caller raises `SeverWaiting` immediately before it waits, so a
  caller can order work against severs that are known to be blocked.

Cross-process transport is out of scope here. The seam it would carry is the
group core's serializable state image plus each submitted segment; nothing in
this project reaches beyond the process.

## Core types

| Area | Types | Purpose |
|---|---|---|
| Serialization | `StateWriter`, `StateReader`, `IStateTransfer`, `StateSaveTransfer`, `StateLoadTransfer`, `SnapshotSection`, `SnapshotCapture`, `ISnapshotable`, `SnapshotImage` | Little-endian whole-state capture/restore |
| Divergence | `SnapshotDivergence` | Section-localized first-difference report |
| Fork lifecycle | `ISnapshotableMachine`, `MachineInstance<TMachine, TConfiguration>`, `MachineFork<TMachine, TConfiguration>`, `MachineInstancePool<TMachine, TConfiguration>` | Pooled, ABA-safe forked-instance rentals |
| Queued machines | `QueuedMachineHost`, `QueuedMachineWorker`, `IQueuedMachineCore`, `QueuedWorkerLifecycle<TWorkItem>`, `IQueuedWorkItem<TSelf>`, `MachineSegment`, `IMachineSegmentObserver` | Ordered off-thread emulation, segments run in parts, and a queue of complete native frames |
| Time travel | `MachineTimeTravel<TInput>`, `ITimeTravelMachineCore<TInput>`, `ITimeTravelLookahead<TInput>` | Bounded rewind, persistent runahead, and fast-forward |
| Cable links | `LinkedMachineGroup`, `IMachineGroupCore`, `IMachineCoreLender`, `MachinePads`, `LinkPacer`, `ILinkPacerParticipants` | Group-owned cores, per-seat input, the shared interleave, and coupled time travel |
| Rate conversion | `RationalRateAccumulator` | Drift-free integer rate conversion: both audio stages' sample cadence and the host's tick-to-cycle budgets |
| Audio output | `StereoSampleRing` | The drop-oldest stereo frame ring both cores and the queued worker buffer audio in |
| Contract proof | `QueuedHostContractProbe`, `QueuedHostProbeResult` | Shared observable checks for concrete queued hosts |

Each brick re-exposes the closed generics under its own bare name through a
`global using` alias (`MachineFork`/`MachineInstance` in `Puck.HumbleGamingBrick`,
`AgbMachineFork`/`AgbMachineInstance` in `Puck.AdvancedGamingBrick`)—see each
project's `GlobalUsings.cs`.

## Verification and further reading

The [shared test suite](../../../tests/Puck.Machines.Tests/README.md) owns its
run instructions. QueuedHostContractProbe exercises backpressure, frame and
audio publication, coherent hardware access, time travel, and whole frames written
into an uploaded source's region against real adapters. The [HGB Post battery](../../../src/Puck.HumbleGamingBrick.Post/README.md),
the [AGB Post battery](../../../src/Puck.AdvancedGamingBrick.Post/README.md) and
the [Deck Post battery](../../../src/Puck.HumbleGamingDeck.Post/README.md) use it;
their fork-determinism stages also exercise pooled instance ownership.

- [Shared emulation infrastructure](README.md) — related machine contracts.
- [Project map](../../project-map.md) — dependency ownership.
- [GamingBricks license](../../../src/Puck.Machines/LICENSE.md) — the shared legal terms.
