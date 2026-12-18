# Commands and input

A single command surface for simulations that advance in fixed steps. A
**command** is a named action such as `jump` or `look`, and its **value** says
how strongly or in which direction the action is active. Keyboard, mouse,
gamepad, console text, authored interface controls, and replayed input can
therefore reach the same handler without teaching that handler where the action
came from.

Each simulation step receives one `CommandSnapshot`: an ordered collection of
commands grouped by logical player slot. Given the same ordered captured input,
`InputRouter` produces the same snapshot. The host is still responsible for
running one snapshot per step and for keeping command handlers and simulation
code deterministic.

Start with [Quick start](#quick-start) to route one key press. Then read
[Values](#values), [Maps](#maps), and [Bindings](#bindings) for device input, or
[Who can dispatch a command](#who-can-dispatch-a-command) for text sessions,
authority, ordering, and refusal behavior. The [core types](#core-types) table
provides a map of the API.

For live replay control, `replay.scope [<name> [capture|drive|cancel|reset]]`
reads or requests an authored scope without replacing the running world.
It is an operator command; requests enter the ordinary mutation pipeline.
Whole-session `replay.drive` replaces the session's boot image instead.
The [state and replay reference](state/worlds.md#hashes-checkpoints-and-replay)
describes the scope's control cells and hash verdicts.

## How input becomes a command

There are two public routes to a handler: the fixed-step router and submitted
text. Both choose the acting principal before anything dispatches.

Device signals and authored interface activations enter `InputRouter`, which
orders them per slot, stamps the principal the host resolves for that slot, and
emits one `CommandSnapshot`. The host's fixed-step pump applies that snapshot to
`CommandRegistry` for map-gated dispatch, then hands the same snapshot to the
simulation's `Step`. A submitted line, from administrative stdin or from a
seat's own text session, instead reaches `CommandRegistry.Submit`: an
`Immediate` command parses and runs there as the stamped principal, while a
`Simulation` command is resolved to the command it names and queued through that
principal's sink into the router, so it dispatches on a tick exactly as a bound
press does. That queueing is what wiring a sink buys: a host that never calls
`RouteSimulationTo` and hands its seats no session sink has no lane to queue
into, and its `Simulation` lines run inline like immediate ones.

```mermaid
graph LR
    Signals(["⌨️🖱️🎮 Device signals"]) --> Router
    Presentation(["🧭 Authored interface activation"]) --> Router
    Console(["⌨️ Administrative stdin"]) --> Submit
    SeatText(["⌨️ Seat text session"]) --> Submit
    Submit(["submitted line"]) -->|"Immediate: parse + run as stamped principal"| Handler
    Submit -->|"Simulation, sink wired: resolve the command it names,<br/>queue through that principal's sink<br/>(parsed at apply time; a quoted verb<br/>also parses at submit)"| Router
    Submit -->|"Simulation, no sink wired: run inline"| Handler
    Router(["🎚️ InputRouter<br/>orders commands per slot and<br/>stamps the host-resolved principal"]) --> Snapshot(["📋 CommandSnapshot"])
    Snapshot --> Pump(["⏱️ Host fixed-step pump"])
    Pump -->|"ApplySnapshot"| Apply(["🗄️ CommandRegistry<br/>map-gated dispatch"])
    Apply --> Handler(["🎯 handler(CommandContext)"])
    Pump -->|"Step(in FixedStepContext, in CommandSnapshot)"| Simulation(["🌍 Simulation"])
```

For a simulation that owns the final state, the loop is fixed-step: producers
capture whenever input arrives, and the host pulls one snapshot per host-owned
tick. Before each tick the host drains submitted text
(`TextCommandSource.Collect`). Then it calls `SnapshotForTick`, receives the
ordered per-slot snapshot, applies it to the registry, and steps the
simulation, in that order, once:

```mermaid
sequenceDiagram
    participant P as Producers
    participant R as InputRouter
    participant H as Host fixed-step pump
    participant G as CommandRegistry
    participant S as Simulation
    loop every fixed tick
        P->>R: Capture(signal…)
        H->>G: drain submitted text (Collect)
        H->>R: SnapshotForTick(tick, windowEndTick)
        R-->>H: ordered per-slot snapshot
        H->>G: ApplySnapshot — map-gated dispatch
        H->>S: Step(in FixedStepContext, in CommandSnapshot)
    end
```

Keep two questions separate: *which simulation slot changes?* and *who is
acting through it?* `CommandContext.Slot` answers the
first, while `CommandContext.Principal` answers the second. `DeviceId` is only a
live, local annotation used for work such as rumble or device assignment; it is
not part of the deterministic identity that recordings reproduce.

## Quick start

This example follows one key press into a handler. Use a console project
referencing Puck.Commands; the final simulation-interface example also needs
Puck.Hosting. Define one command per action, whatever drives it:

```csharp
using Puck.Commands;

sealed class GameplayModule : ICommandModule {
    public IEnumerable<CommandDefinition> GetCommands() {
        yield return CommandDefinition.Verb(
            name: "jump",
            description: "Makes the avatar jump.",
            valueKind: CommandValueKind.Digital,
            handler: context => {
                // context.Value, context.Phase, context.Slot, context.Principal
                return CommandResult.None;
            },
            bindability: CommandBindability.Bindable,
            map: "Gameplay");
    }
}

// The simplest binding resolver: one flat table shared by every slot.
sealed class FlatBindings : IInputBindings {
    public IReadOnlyList<CommandBinding>? Resolve(int slot, string source) =>
        (source == "Keyboard.Space") ? [new CommandBinding(Command: "jump")] : null;
}

// This simple host says that logical slot N belongs to local seat N.
sealed class LocalRoster : IPrincipalResolver {
    public Principal PrincipalOf(int slot) => Principal.Seat(slot: slot);
}
```

Wire the registry and router, then produce one snapshot per fixed tick:

```csharp
var registry = new CommandRegistry(modules: [new GameplayModule()]);

// Bindings answer what each source drives; the principal resolver answers who acts.
using var router = new InputRouter(
    registry: registry,
    bindings: new FlatBindings(),
    principalResolver: new LocalRoster());

// Modality belongs to a logical player slot. Global remains active implicitly.
router.SetActiveMaps(slot: 0, maps: ["Gameplay"]);

// Queue simulation-class console lines with the other fixed-step input.
registry.RouteSimulationTo(sink: router.ConsoleTextSink);

// Per frame: producers capture raw signals ...
router.Capture(signal: new InputSignal(
    Source: "Keyboard.Space",
    DeviceId: default,
    Value: CommandValue.Digital(active: true),
    Phase: CommandPhase.Started));

// ... and the host pulls exactly one snapshot per fixed tick and applies it.
var snapshot = router.SnapshotForTick(tick: 1UL, windowEndTick: 1UL);

registry.ApplySnapshot(snapshot: in snapshot);

// Console entry point (not map-gated), dispatched as Principal.Console.
CommandResult help = registry.Submit(line: "help");
```

The pump itself is the host's job. `ByteTerrace.Puck.Hosting` publishes the seam
a simulation implements, so a host that owns its own accumulator can drive the
loop above without taking anything else from this repository:

```csharp
using Puck.Commands;
using Puck.Hosting;

sealed class GameSimulation : IFixedStepSimulation {
    // Must divide FixedTickConversion.TicksPerSecond exactly; the host reads it to size a step.
    public uint RatePerSecond => 60U;

    public void Step(in FixedStepContext context, in CommandSnapshot commands) {
        // Advance authoritative state exactly once. The host already applied commands.
    }
}
```

`InputRouter` carries held input between ticks, and the host releases it on focus
loss. Bound input always passes through an `InputRouter`; without one, a
composition root cannot dispatch a binding.

Two rules the loop depends on are enforced rather than merely documented. A
snapshot is produced once per host-owned tick, in non-decreasing tick order: a
tick behind the one the router last answered is a mis-wired pump, and it is
refused with `ArgumentOutOfRangeException` on the first frame instead of quietly
producing nonsense. And a snapshot's buffers are BORROWED from the router and
retired by its next `SnapshotForTick`; reading a retained snapshot afterward
throws `InvalidOperationException` rather than answering with the newer tick's
contents under the old tick number. Copy what you need to keep.

The reference host lives in this repository rather than in a package.
`Puck.Launcher` owns the accumulator, capture windows, console-injection wiring,
snapshot application, catch-up, the interpolation remainder, and the
apply-before-step order; it is a composition root for Puck's own executables and
is not published, so read it as a worked example of the loop, not as a
dependency to take.

Every edge the router synthesizes rather than captures (a transient impulse's
inactive twin, and every deterministic cancellation from focus loss, a
disconnect, a binding reload, or a map transition) is delivered on the tick
after the one that caused it. That delay comes from drain ORDER rather than from
any clock stamp: `SnapshotForTick` drains the owed edges at its top, before the
tick's own due signals, so anything synthesized during a fold is visible only to
the next call. A catch-up of N steps therefore cannot stretch the gap between an
input's active and inactive edge.

An X or Y component source such as `gamepad.leftStick.x` supplies a single
axis to an `Axis1D` command or a numeric input channel.

The always-active plane (`IAlwaysActiveInputBindings`) can open the host
console on the source named by `seatDefaults.consoleToggle`. It answers only
when the seat's active page leaves that source unbound, so a page that binds one of its
sources (an engaged terminal's console on the backtick) takes it while that
page is active. A device whose terminal focus is released captures through
`CaptureFocusExempt`. Only commands declaring `CommandInputScope.FocusExempt`
may dispatch, and only the plane answers, so a typed key cannot press a
gameplay page's binding. A RELEASE is still forwarded through
the page resolver, because that resolver holds the chord tracker, the press
latches, and the armed command rows; a release those never observe would leave a
page flipped and a row armed until the console closes.

The resolver, not the router, is where that press is refused. The signal arrives
with `pressesWithheld` set on `IInputBindings.Resolve`, which tells a stateful
resolver to arm nothing and start nothing: it delivers what the release owes,
such as an armed row's completion, and leaves every shorter row that the break
happens to satisfy unarmed. A row armed under withheld presses would owe a
completion for a command that never started, and could not fire again until it
produced one. An inactive CONTINUOUS sample is a separate question, answered the
same way: a stick sitting at centre reports every frame and is the device
reporting rather than a release, so it is forwarded only when
`IInputBindings.HoldsSource` says the resolver is holding that source down. A
flat resolver holds nothing, answers `false` by default, and never sees one.
The paged resolver reads such a sample as a RELEASE, exactly as it reads a
`Completed` or `Canceled` edge, so an analog chord member returning to rest is
released rather than left held for the life of the slot's state.

Edge-reported controls may stream digital `Active` reassertions while physically
held. Reassertions rebuild modifier/page state and recover continuous channel
destinations, but never fire ordinary commands, toggles, or activator gestures.
An analog producer marks deltas/impulses `Transient`; a transient channel value
is active for one tick and receives its inactive edge on the next tick instead
of becoming a stranded stick sample.

## Values

`CommandValue` packs every shape into one `Vector4`, so the value is small,
cheap to copy, and does not allocate. Each `CommandDefinition` declares one
`CommandValueKind`, and every binding for that command should send the declared
kind. A producer may change from a keyboard to a gamepad without changing the
command's value shape.

| Kind | Components used | Typical use |
|------|-----------------|-------------|
| `Digital` | `X` (0/1) | press/release actions (`jump`, `quit`) |
| `Axis1D` | `X` | scalar, conventionally −1…1 |
| `Axis2D` | `X, Y` | movement, or a raw look delta |
| `Axis3D` | `X, Y, Z` | motion sensors (gyro, accel) |
| `Orientation` | `X, Y, Z, W` | fused absolute orientation (unit quaternion) |

```csharp
using System.Numerics;

var move = CommandValue.Axis(value: new Vector2(x: 1f, y: 0f)); // Axis2D
bool held = move.IsActive;        // any non-zero component
Vector2 v = move.AsAxis2D;        // read it back in its kind
```

## Maps

A command map is a static category on a command definition. The input router
holds an independent active-map set for each logical player slot, so one player
can drive a vehicle while another remains on foot and a third uses a planning
surface. `SetActiveMaps` replaces the slot's complete set atomically. Supplying
both gameplay and menu maps creates an overlay; supplying only menu creates a
modal replacement.

`CommandMaps.Global` is implicit for every slot and is the default map for a
definition. Removing a map deterministically cancels that slot's affected
holds and resets that slot's binding tracker so streamed held controls can
re-establish only continuous state through the newly active maps. Text
commands remain outside player modality; their stamped principal and the
handler's authority checks decide what they may do.

A map exists because a command declared it, and `SetActiveMaps` refuses a name no
registration claimed. Two more definitions in the quick start's `GameplayModule`
are what make the maps below nameable:

```csharp
// In GetCommands, alongside "jump": the same Verb call, with a different map.
yield return CommandDefinition.Verb(/* "steer", … */ map: "Vehicle");
yield return CommandDefinition.Verb(/* "menu.confirm", … */ map: "Menu");

// Then, on the host thread:
router.SetActiveMaps(slot: 0, maps: ["Gameplay"]);
router.SetActiveMaps(slot: 1, maps: ["Vehicle"]);
router.SetActiveMaps(slot: 2, maps: ["Gameplay", "Menu"]); // an overlay

bool driving = router.IsMapActive(slot: 1, map: "Vehicle");
```

## Bindings

For an ordinary command destination, leave `CommandBinding.Value` `null` to
pass the input's value through, as when a mouse delta drives `look`. Set it to a
constant when a digital key should drive a fixed `move` axis. Channel
destinations use the separate `ChannelScale` path described in the generated
API reference.

A command that stays on while its input is down declares itself HELD, through
the `held:` parameter on `CommandDefinition.Verb` and `WithWireArgs`, and a
handler for one reads `context.Phase` to tell the two edges apart: it is active
on `Started` and `Active`, and released on `Completed` and `Canceled`. What that
declaration buys an author is that a plain binding entry, one carrying no
`activateOn`, delivers BOTH edges, exactly as a channel destination does. So a
crouch or an aim is bound once, and nobody authors a release twin beside it;
only an explicit `activateOn` narrows the entry back to a single edge.

One physical input may bind to commands in several maps; only commands active
for the source's resolved slot enter its snapshot, so mode changes do not
rewrite the binding table or affect another player.
`PagedInputBindings` adds named pages, modifier keys, multi-key chords, and
radial selection wheels.

**The paged-binding layer is optional.** Most of the exported surface is it: the
`Binding*` document model, the `Compiled*` profile shapes it compiles into, and
the `BindingWheel*` view and geometry types a radial presenter reads. A host that
implements `IInputBindings` as a flat table needs none of them, so what
IntelliSense lists is not the API you have to learn. The core types table below
is.

A wheel's sector decision (`BindingWheelGeometry`) reads the same on every
machine: the angle comes from `Puck.Maths`' fixed-point `FixedQ4816.Atan2` and
every other step is an exactly-rounded IEEE operation, because the sector a
commit dispatches enters the deterministic command lane. The sector rule is
half-open and identical in every quadrant: sector `k` is centred `k +
SectorOffset` sectors clockwise of twelve o'clock and sweeps from half a sector
before that centre, so a direction lying exactly on a seam selects the sector
CLOCKWISE of the seam. The reading is quantised, so that promise holds to within
one and a half steps of the Q16 angle grid (2.3e-5 rad); inside that band of a
seam, the clockwise sector is selected too. A wheel with no sectors selects
nothing, so `SelectAxis`, `SelectDirection` and `SelectSpatial` each refuse a
`sectorCount` of zero or less with `ArgumentOutOfRangeException` before any
policy runs. `BindingWheelGrace` holds the selection-grace window separately,
counted on engine ticks the caller supplies rather than on a clock of its own.

Modifier ids compare case-insensitively, so a chord member that differs from a
declared modifier only in case resolves to that modifier, and two modifiers
whose ids differ only in case are refused at compile. Physical source ids
compare the same way, in `Puck.Input`'s `InputSourceVocabulary` and in the
compiled page tables alike, so a row authored `"Gamepad.ButtonSouth"` presses
and releases exactly as the canonical spelling does.

A binding document has exactly one JSON spelling.
`BindingProfileJsonContext` is the sanctioned entry point for reading and
writing one from this package, and every bespoke spelling in the graph is
declared at the type rather than on a context: `CommandValue` and `ChannelRef`
carry their own converters, and every enum, `CommandValue`'s own `kind` among
them, is written and read by exact declared member name, with a numeric token
refused. That is why a profile written from this package and the same profile
written as a section of a `Puck.World` document are the same bytes rather than
two shapes a reader has to guess between. Reads are strict in both directions: a
member the model does not have is refused by name, and so is a member the model
requires and the document omits.

`BindingSessionPlan.FromPage` builds a guided rebinding session from one page,
walking that page's EFFECTIVE entries: a page carrying `inherits` presents its
own overrides plus everything it merely keeps, flattened by the same
inheritance walk `BindingProfile.Compile` runs rather than a second copy of it.
A document `Compile` refuses (an `inherits` naming a page in another group, a
cycle) is therefore refused here too. It reserves every source that drives page
selection, declared modifiers and raw chord members alike, because capturing one
would break page selection for the whole profile.

`BindingVocabularyCheck.Validate(document, lookups)` validates a document
against the live vocabularies and returns a `BindingVocabularyReport`: every
refusal line the document earned, in document order, or none at all. The
vocabularies arrive as one `BindingVocabularyLookups`, each lookup
independently optional, so a caller with no registry keeps the physical checks
and a caller with no channel table keeps the command ones. A report is the whole
answer rather than a delta, so the check appends to nothing the caller already
holds, and a default-constructed one reads clean rather than throwing: `Errors`
answers an empty array for the report an initializer never reached.

On the command half it refuses an unknown command, a command not declared
`Bindable`, a value whose kind differs from the command's declaration, and
authored text bound to a command that accepts no wire arguments. The registry's
own `help`, `wire.ack` and `wire.errors` are refused by that second rule rather
than the first: they are ordinary registrations declared `Unbindable`, so a row
naming one is answered by what the verb is rather than by calling a verb the
registry dispatches unknown. On the physical half it refuses, by name, a source
the caller's control catalog cannot resolve in any of the four places a document
can name one: a page entry's `sources`, an activator step, a declared modifier's
own `sources`, and a chord row's `held`/`chord` member that names no declared
modifier. All four compile into a control that never signals, which is the class
of typo this gate exists to turn loud.

The check is a host responsibility rather than an `InputRouter` runtime check.
`Puck.World` routes its documents through it and supplies command metadata when
its live registry is available; another host obtains the same guarantee by
supplying its registry before accepting authored bindings. Bindability validation limits which commands a profile can name. Handlers
still enforce the principal’s authority for the operation.

## Who can dispatch a command

`CommandRegistry.BuildHelpText` and `TextCommandSource.DescribeCommands` can
filter help by registered command metadata. A remote host can disclose its
admitted vocabulary from the same registry used for dispatch; filtering help
does not itself authorize execution.

A host may supply `authorize` when creating a text session. The registry checks the canonical command metadata on the pump before parsing or dispatch, using current policy rather than enqueue-time policy. This guard bounds the session's verb surface; mutation handlers must still enforce the stamped principal's domain grants.

Two public paths reach a handler:

1. **Fixed-step input.** `InputRouter.Capture` accepts device-style signals,
   refusing one that names no source, while `InputRouter.Activate` accepts a
   command activation produced by an authored interface for a non-negative slot.
   `InputRouter.Sustain` holds a host-produced value on a slot's lane: every
   snapshot carries it, phase `Active`, whatever the slot's active maps, until
   `EndSustain` ends it, a later call replaces the value, or the slot resolver
   reports the slot vacated (`IInputSlotResolver.SlotVacated`), so a catch-up
   burst of several ticks carries it on each and a slot's next occupant starts
   with none. `SnapshotForTick` groups all three by
   logical slot. For each slot,
   `IPrincipalResolver.PrincipalOf(slot)` supplies the actor that the
   host currently recognizes there; the router does not guess that a slot
   belongs to a local seat.
2. **Submitted text.** `CommandRegistry.Submit` runs an immediate command as
   `Principal.Console`. A command declared `CommandRouting.Simulation`
   defers instead, but only once a sink is wired for it: either the registry's
   own through `RouteSimulationTo`, or the one a `TextCommandSession` carries. A
   wired line enters the router through that sink and runs when the host applies
   its fixed-step snapshot. With no sink, there is nowhere to defer to and the
   line dispatches inline like an immediate one, so a host that wants the
   deferral must wire the sink; the quick start's
   `registry.RouteSimulationTo(sink: router.ConsoleTextSink)` is that call. For
   a deferred line whose verb token stands on its own, `Submit` resolves it by
   that leading verb alone and the line's own parse happens once, when its tick
   applies. A line the parser must unquote to name its verb
   (`"sim.record" payload`) is routed after that parse instead, so it costs one
   extra parse; what a line is never allowed to cost is running a `Simulation`
   handler inline once its lane exists. Resolving that leading verb reads the
   line through an allocation-free tokenizer bounded at 64 whitespace tokens; a
   longer line falls through to the full parse and reaches the same handler by
   the slower road.

Six properties of the submitted line are worth stating outright, because a
scripted driver depends on them:

- **A line that names no command is refused, not ignored.** A blank or
  whitespace-only line answers `[wire.reject: a blank line names no command]`
  and is counted, because `wire.errors` promises to say whether a submitted line
  silently no-opped and a blank line is the purest no-op there is. An unknown
  verb leads with the sentence that answers the question, the
  `wire.reject: unknown command '…'` line, rather than with System.CommandLine's
  "Required command was not provided", which is about its own grammar and not
  about the line. The line then answers the guess (`CommandNearestVerbs`) from
  what the verbs `help` lists for the session say about themselves: their
  names, the forms they declare and their purpose, the opening clause of their
  description. Each verb it names comes with its grammar and that purpose, so
  the caller can tell which one it was after:

  ```text
  [wire.reject: unknown command 'world.pause' — nearest: world.rate pause [instance:<name>] (reads an instance's completed ticks, rate and state, or pauses and resumes it); `help <verb>` describes one]
  ```

  Nearest first, a verb answers when it is:

  1. the same name in another number (`world.rows` → `world.row`) or a
     spelling correction (`world.wiat` → `world.wait`), answered alone;
  2. named for the words: a verb the written name goes on past
     (`world.row.get` → `world.row <path> <key>`), a verb whose name continues
     the written one (`world.state.cell` → `world.state.cell.set`), is the same
     words in another order (`world.state.body` → `body.state`), matches a
     multiword name under another namespace (`world.state.cell.toggle` →
     `player.state.cell.toggle`), holds the
     words in the written namespace (`world.instances` →
     `world.instance.status`), leads a form with the word (`world.pause` →
     `world.rate pause`), uses the whole phrase in its purpose (`world.step` →
     `world.wait`, which says “the world steps”), or is a whole namespace of
     that name (`world.bodies` → `body.*`);
  3. about the words in the written namespace: it leads a form with an argument
     of that name (`world.tick` → `world.wait <ticks>`), or opens its purpose
     with them (`world.journal` → `world.status`);
  4. the same words under another namespace (`host.window` → `world.window`).

  Corrections require one edit or a swap of adjacent letters, at least four
  letters in the mistyped segment, and no match for the words as written
  beyond a shorter parent. Thus `world.clock` finds `world.timeline`, which
  reports clocks, and `world.next` finds `gallery.next`. When nothing in the
  written namespace fits, every namespace is searched (`world.teleport` →
  `body.pose`, which teleports a body). A name shared by too many other
  namespaces stays ambiguous even on that second search.

  Only the nearest and what stands one step behind it are named, at most four. A
  clause many verbs take (`[instance:<name>]`) or a word many purposes hold is
  no evidence for any of them. When nothing is near, the line says that no verb
  is named for the guess or says it does it, and which `help` lists them. A verb
  the wired catalog holds but this host does not register (`world.detail` in a
  headless World) is answered as that, with its forms. `help <prefix>` that
  matches nothing answers the same way. A guess that finds the wrong verb, or
  none, is corrected where the right verb describes itself: its name, its forms
  or its description's first clause.
- **An `@`-prefixed argument is an ordinary token.** System.CommandLine's
  response-file expansion is switched off for both of the registry's parse
  sites, so a submitted line never reads the filesystem and never depends on the
  working directory.
- **Command identity is case-insensitive end to end.** A binding row naming
  `Player.Move`, the interned id it resolves to, and the line built from that
  spelling all reach the same handler. System.CommandLine itself matches
  case-sensitively, so the full parse substitutes the canonical spelling for the
  leading verb rather than the registry narrowing to match the parser.
- **A handler that throws never propagates out of `Submit` or `ApplySnapshot`.**
  The escaped exception becomes an `IsError` result naming it, counted by
  `wire.errors`. Where that result goes differs by path: on `ApplySnapshot` it
  reaches every registered `ICommandObserver`, which is the only report a pushed
  activation has, while `Submit` returns it to the caller who submitted the line
  and notifies no observer. A host cannot watch `Submit` faults through an
  observer; it reads them from the returned `CommandResult`.
  The boundary is the ENTRY rather than
  the handler, so it also contains what the registry's own decoding of a
  submitted line raises; an observer gets a boundary of its own, one per
  observer, so a broken sink cannot silence the sinks after it. The rest of the
  tick's entries still run, and each entry's read-after-write barrier releases
  whether its body completed or threw. The single exception is an
  `OperationCanceledException`, which a handler raises by observing the HOST's
  cancellation token: that is a signal to the caller rather than a verdict about
  a command, so it propagates unchanged and uncounted, leaving the tick's
  remaining entries unapplied, which is what a requested shutdown asks for.
  `ApplySnapshot` still releases the read-after-write barrier of every entry it
  abandons behind the one that raised, so the owning `TextCommandSession` can
  drain again rather than waiting forever on a submission no later tick reaches.
- **A deferred line's argument errors arrive a tick late.** Because a
  Simulation-class line whose verb stands alone is not parsed at submit, a
  malformed argument SHAPE is counted into `wire.errors` AND published to
  observers as an error when its tick applies, rather than answered by
  `Submit`'s return value. A handler-level refusal, such as an unparsable inline
  JSON row, always ran at apply time and still echoes there.
- **`wire.errors` counts the lines its CALLER submitted**, not the calls the
  registry made. A handler may submit lines of its own (a macro verb, such as
  the registry's own `run` running a
  [document-authored command](#document-authored-commands)), and those
  reach the count only through the verdict that handler returns: a macro that
  propagates a nested refusal as an error contributes exactly one refusal
  however deeply it nested, and a macro that swallows one and answers success
  contributes nothing. That is the question the number answers, so a macro verb
  that must not hide a failure has to propagate it. The nesting itself is
  bounded at eight: a chain that submits deeper is refused with
  `[wire.reject: command submission nested more than 8 deep — '<line>' refused]`,
  so an accidental cycle answers as an ordinary error rather than overflowing
  the stack and taking the session with it. An `ICommandObserver` that throws
  while being told about a dispatch is not one of those lines either. It is a
  reporting surface that broke rather than a line anybody refused, so it is
  counted on its own and reported beside the refusals as a trailing
  `| <n> observer faults` segment, named only when there have been some;
  `[wire.errors: 0 rejected]` stays the whole answer for a run that refused
  nothing. Three broken sinks watching one bound gamepad press, a line no
  caller submitted at all, therefore add nothing to the refused count. The same
  rule holds for a refusal a host reports a tick late through
  `NoteDeferredRejection`: the World and the silo count only the refusals of
  lines the console registered through its row's console link, never a remote
  peer's refused envelope, a rule's or addon's refusal, a rebuild's grant
  replay, or anything the host submitted through the row's bare transport,
  such as the silo's reload. A codec refusal on a console link counts once.

Read-after-write ordering across submitted lines is a `TextCommandSession`
guarantee rather than a `Submit` one: `TextCommandSource.Collect` holds that
session's following non-Simulation line until its pending Simulation submission
has applied, and each session's hold is independent of every other session's.

An Operator control call (`puck_exec`) may submit a newline-separated script,
up to 8192 characters total and 64 nonblank, noncomment lines. The complete
script queues on the ordinary command pump before its first line runs. This
settling session holds each line until its predecessor answers, including an
authority verdict or a `world.wait` release; successive Simulation lines apply
on adjacent ticks. Scripts continue after refusals and report each command's
status and output with its one-based source line number in `commands`. A
single output budget is shared across the script. An explicit `timeoutMs` covers the whole
script. Omit it on the local Operator to wait until completion or cancellation.
Cancelling the operation discards queued lines without undoing dispatched work.
Every line a settling session took still settles after it closes, so its caller
can learn [what each one came to](hosting.md#outcomes).
Native JSON object or array output is available as `data` alongside the text,
including for individual script lines; truncated output has null data.

For absolute ticks, `world.at` retains its schedule forms. `world.at --json`
reads the current completed `tick`, `pending` and `ran` arrays; each line
carries `tick`, `command`, `status` and `output`. This makes scheduled outcomes
readable without splitting the transcript. A multiline `puck_exec` handles
ordered command/wait/read sequences; `world.at` can pin multiple commands to
one tick and scripts to a fixed timeline.

A host runs that drain before every fixed step, not once per frame. When the
host is behind and runs several steps in one frame, each step still gets its
own drain. So a line that a step unblocks, such as the line after a tick wait,
runs before the next step. It does not wait for the rest of the batch. The
administrative session, the one that reads process stdin, marks its
`Simulation` lines as due in the next step that takes input
(`TextCommandSession.DueNextTick`). Otherwise the capture clock would decide:
that clock is wall time, and a host that is running behind would pick up the
line a varying number of steps later. A control attachment's session
(`ConsoleControlSession`) is scripted the same way and sets it too. A session created without
`dueNextTick`, such as a seat's own text session, keeps capture-clock timing.

A launcher host (`FixedStepPump.CreateHosted`) also holds its first step while
a piped script is still arriving. It takes that step as soon as one of these
is true:

- The administrative session can't go on without a step
  (`TextCommandSource.AdministrativeSessionAwaitsStep`). Its `world.wait` is
  counting down, or its next line is a read waiting for a `Simulation` line to
  apply.
- Standard input has ended, or a read from it failed.
- Standard input is an interactive terminal.
- The pipe was still empty when the host first read it. An editor or a
  supervising process can hold a pipe open without writing to it.

A session runs its lines in order, so when it stops to wait for a step, every
line before that point has already run. The lines of a piped script up to its
first wait therefore run before the first step, however the writer splits them
into chunks. An empty pipe after the first byte doesn't release the hold: the
host can't tell a writer that is pausing from one that has finished. As a
result, a script with no wait, sent through a pipe that stays open, doesn't
step until the pipe closes. A writer whose first byte arrives after the host's
first read counts as silent, so its lines may land after the first step. Once
the host has taken one step, the hold never applies again.

The terminal's `quit` verb ends the host. It runs only after the work queued
ahead of it in its session. Once it has run, the host takes no further step.

The drain skips blank lines and lines whose first non-whitespace character
is `#`, so scripts can carry comments. An immediate handler receives its
issuing `CommandContext.TextSession` on both text parsing paths. It can call
`HoldWhile` to hold only that session's later work; other sessions continue
draining. The drain reads every armed hold once per drain, whether or not a
line waits behind it, so a hold's release report runs as the hold ends.
Direct registry calls and replayed snapshots have no text session. Nothing
holds every session at once: a hold always belongs to one session.

`TextCommandSession.InvokeAsync` queues a short host operation behind that
session's preceding commands, mutation barriers, and holds. The operation
runs inside the session's scope on the command pump; its task continuations
run asynchronously. This lets a worker request a render capture in command
order without accessing render state from the worker. Delegates must not
block on I/O or wait for the pump. Cancellation skips work that has not
started; once it starts, its result or exception remains the outcome.
Disposing a session refuses queued operations and closes text ingress.
Already injected simulation commands retain their execution semantics.

The line result callback still reports synchronous submission results.
A Simulation-routed line can return `CommandResult.None` before its handler
runs, and a handler can enqueue a later world mutation. Neither this callback
nor a queued host operation is an authoritative per-mutation acceptance
receipt.

The addon pump (`Puck.World.Addons`' `AddonSimulationPump`) is not a third
`Puck.Commands` path. `Puck.World.Addons` reads its typed submissions and turns
them directly into world intents under the addon's mounted identity.

The public API prevents callers from inventing another path. A handler needs a
`CommandContext`, whose constructor is internal, and
`CommandRegistry.Definitions` returns non-invokable `CommandMetadata` as an
`ImmutableArray<CommandMetadata>`, since an `IReadOnlyList` over the backing
array would be one cast away from being rewritten (`CommandRegistry.Maps`
returns an `ImmutableArray<string>` for the same reason).
`ApplySnapshot` remains public because the host loop lives in another assembly,
but `CommandEntry`, `CommandLane`, and `CommandSnapshot` are internal to
construct and public only to read. The only snapshot a caller can create
directly is an empty one, which dispatches nothing. A snapshot another
registry's router built is refused with `ArgumentException` before any entry is
examined, so a host that mixed two registries learns it at the call site rather
than through a half-applied tick.

## Document-authored commands

A world document composes console commands from existing verbs in its
`commands` section, so a safe operation needs no C# verb. Each row is a
namespaced name, help text, typed parameters and the console lines it runs:

```text
commands [
  {
    name: "debug.go"
    help: "Poses a body at one of the debug world's places."
    parameters [
      { name: "place", kind: Spawn, default: "stage" }
      { name: "body", kind: Body, default: "0" }
    ]
    lines [
      "body.pose spawn:{place} {body}"
      "view.override camera auto"
      "view.override layout play"
    ]
  }
]
```

- **Names.** Two or more dot-separated segments (`debug.go`, `gallery.show`),
  each a letter then letters, digits, `-` or `_`. A name is matched ignoring
  case, is unique within the document, and never takes a registered verb's or
  alias's name. `commands` is a keyed list (by `name`), so each imported
  document authors its own rows and a defaults import's rows are refined by name.
- **Parameters** are positional, in declared order, at most 16. A parameter
  with a `default` (written as it would be typed, as a string) is optional; a
  required one never follows an optional one, and every parameter appears in
  some line. Kinds: `Text` (any one token, the default kind), `Number`,
  `Integer`, `Choice` (one of its `values`, matched ignoring case and
  substituted as declared), `Body` (a body index, 0 to 4095) and `Spawn` (one
  of the document's `spawnPoints` ids, matched ignoring case). An argument is
  one plain token: no whitespace and no quotes.
- **Lines** are console lines, at most 32. `{name}` substitutes a parameter's
  argument, and `{{` and `}}` stand for literal braces, so an inline JSON row
  writes `{{"key": {value}}}`. The first token, the verb, is always literal, so
  no argument chooses which verb a line reaches and no argument adds a line.
  A line may call another authored command; a chain that loops is refused.

The registry answers an authored command beside the engine's verbs: `help` and
`help --names` list its name, `help <prefix>` lists it with its usage (its
synopsis), `help --full` with its usage and the lines it
runs, `CommandRegistry.Definitions` and `TryGetMetadata` describe it (a
bindable, Simulation-routed verb taking wire arguments), and a binding row or
wheel sector names it like any verb, with or without `text` arguments. The
registry's own verb `run` dispatches every authored command: `run debug.go
chess` is the same as `debug.go chess`. Each authored command interns an id of
its own past the registered ones the first time it is resolved, and keeps it
for the registry's lifetime, so a bound press carries that id and the command's
name in its line, and two keys bound to two authored commands are two buttons.
An authored id belongs to the `Global` map.

Safety is data, enforced twice. When a document validates against a live
registry (boot's post-build admission, `world.reload`, `world.load`), a
command taking an engine verb's name, a line calling a verb a binding may not
name (an `Operator`- or `Host`-audience verb, or one declared `Unbindable` such as
`quit`, `world.save` and `storage.*`), a line calling nothing registered, and
a loop through the set are refused by name. When a line runs, its verb is
checked against the same rule and against the calling session's `authorize`
policy before it is submitted.

The generated console verb catalog (`WorldConsoleVerbCatalog`, written by
[`puck generate verbs`](cli.md#puck-generate-verbsconsole-verb-catalog)) holds every verb any
boot shape registers, headless and rendered. A live registry reads it
(`CommandRegistry.UseVerbCatalog`): a line naming a verb this boot shape
lacks but another registers (`world.slice` exists only
in a rendered World) passes validation, judged by the catalog's facts, and is
refused by name when it runs in a host without it (`[world.slice: not
available in this host — another boot shape (a rendered World) registers
it]`), so a headless boot (`puck test`, CI) admits a document whose commands
reach a rendered World's verbs. A verb no shape registers stays refused at
validation. A binding row or wheel sector gets the same treatment: against a live
registry a command only another shape registers is judged by the catalog's facts
(bindable, accepts `text`, value kind) and the headless boot drops that entry from
the seat's composition with a narrated line; where no World runs the catalog
answers alone, so a typo'd or unbindable command in a binding document is refused
by `puck compile`. Where no World runs (`puck compile`, the silo's
admission), the catalog stands in for the registry and refuses the same
things. Names, parameters, defaults and templates are checked everywhere. The
catalog is generated: after adding, renaming or changing the bindability or
audience of a verb, run `puck generate verbs` (it boots a headless and a windowed World
over `worlds/official`, a GPU leg; `--headless-only` refreshes the headless verbs and keeps the rest).

An authored command runs with exactly its caller's authority. `run` is
Simulation-routed, so a typed line folds into the tick lane like any
Simulation verb, and when its tick applies, each expanded line is submitted
in order under the caller's principal, slot and session policy, with the
arguments substituted. Each expanded line runs inline on that tick through the
ordinary registry path: wire parse, audience check and handler, with a
Simulation verb dispatched as the `Started` edge its own queued injection
would carry. The first refused line stops the command, which answers
`[<name>: line <n> '<line>' refused — <refusal>]`, counted once by
`wire.errors`; otherwise the command answers its lines' output joined, or
`[<name>: ran <n> lines]`. Nested lines count against the same eight-deep
submission bound every re-entrant submission shares. What reaches the world
server is whatever the expanded lines submitted, so `replay.record` and
`replay.verify` see an authored command exactly as they see those lines typed.

The World compiles the live document's rows (`WorldConsoleCommands.For`) and
the registry reads them on every lookup (`CommandRegistry.UseAuthoredCommands`),
so a reload, load or undo that swaps the document changes the set with it. The
source is keyed by the slot of the line being resolved: the World answers the
boot document's set on every slot, and the silo answers each row's own live
document on the slot its session is bound to (`WorldSiloApplication.RowCommands`),
so two rows never hear each other's commands and the administrative session
hears none.

## Pointing at a displayed source

A source such as an emulator, a captured window or another view can be shown on
a screen in the world or in a pane on the display. `SourceMapping` is the one
record of how it is shown: hits map through it, the SDF screen shading draws
every screen from it, and nothing ever reads a mapping back from the GPU. It holds the
chain from the place it is shown to the source's pixels:

- the placement: a `SourcePlacement.Surface` face frame in the world, or a
  `SourcePlacement.Pane` rectangle on the display;
- an optional `SourceWarp` pass the face is drawn through, such as a CRT
  screen's bezel. A warp either declares its exact inverse (`SourceWarpInverse.Affine`)
  or it cannot be an input path, though it still draws;
- a `SourceUvLayout`, one of the eight rotations and reflections;
- a `SourceFit` that stretches, letterboxes or fills the face with the crop;
- the crop, a `SourcePixelRect` of the source.

`MapRay` meets a surface with a `SourceRay`, and `MapDisplayPoint` finds a
display point on a pane. Both run the chain in `Puck.Maths` fixed point, with
every float quantized once, so the same mapping and input give a bit-identical
`SourceHit` on every run and machine. The hit reports what the point landed on
(the source, off the face, a bezel, a letterbox bar, or a warp with no inverse)
and the point in source pixels. `SourceRay.Through` casts the ray a camera casts
through a point of its image, which is how a hit on another view continues into
that view's world (`RenderGraphHitWalk` in `Puck.Hosting`).

A mapped point goes to one `SourceDestination`:

| Destination | What reaches it |
|---|---|
| `Presentation` | Hover and highlight. `ISourcePicker` is the seam, and a host may answer it by GPU picking because nothing reaches state. `SourcePanePicker` answers it on the CPU from published pane mappings: the topmost pane under the point, by `SourcePanes.Topmost`, the last in drawing order whose face holds it. |
| `Simulation` | A pointer ray, named by the `source.pointer.origin` and `source.pointer.direction` Axis3D commands (`SourcePointerCommands`), quantized by `CommandValueQuantization.QuantizeAxis3D` and mapped from document data. A World server integrates seat intents, not command snapshots, so a seat folds the two commands into its `PlayerIntent.SourceRay`, the intent carries the ray through the wire and the replay tape, and the server maps it through the screen row, or a placement's pointer surface (`WorldPointerSurface`), in the tick for the `$pointer:` rule read, which also hit-tests the surface's named regions. On a windowed World host, `WorldPointerRayCapture` casts the OS pointer through its seat's camera with `SourceRay.Through` each host frame and holds both commands on that seat's lane with `InputRouter.Sustain`, so every tick of the frame carries the ray. `TryValidate` refuses a pane here, because a pane's aspect ratio depends on the host's display. |
| `Passthrough` | An external window on the host. A window capture shows the window's whole frame, so `SourcePassthrough.ToClient` scales a source pixel into the captured frame and takes off the client area's offset inside it, giving the client point in physical pixels, in the window's own coordinates (divided by its DPI scale), and whether it lies inside the client area. Only a source whose `SourceOpener` is the local user may take this destination, and `TryValidate` refuses it by name for a source a document opened. `SourcePassthroughRouter` in `Puck.Input` delivers the input ([Device input](input.md#keyboard-focus-and-passthrough-sources)). |

`SourceHandle` names the source shown by its render-graph instance: a source
instance a registered producer supplies, whose hit ends at its pixels, or a
rendered instance, whose hit continues into its camera. It is the instance's
identity (`RenderGraphInstance.Handle`), so two sources of one producer opened
with different settings are two handles.

A World host publishes a mapping for every pane its render graph's root draws:
each shown view of the world and each `views.graphs` pane a layout slot places,
in drawing order, showing the instance's whole image at the extent it last
rendered at. A lone view covering the whole display is no pane at any render
scale: the display is that view, so a display point there
picks no pane and hovers nothing, and the host keeps the view's whole-display
mapping apart (`WorldViewGraphHost.DisplayView`). The host hands the panes to
its `SourcePanePicker`, and a pipeline pane's pointer maps through its pane's
mapping. The hit walk starts from the topmost pane under a point, or, where no
pane holds it, from the lone view beneath them, so a point on the world walks
through its camera into screens and portals.
`world.view.panes` echoes each mapping and, given a display point, what the
picker and the walk answer there, down to the walk's last hit.

The picker answers hover, the `Presentation` destination, on the CPU. Each
frame the drawn cursor's feed asks it which pane lies under the pointer's
display point, whenever the pointer rests on the window, is not steering the
camera, and the world's cursor policy shows it, whether or not the pointer
sits inside its own seat's viewport. The overlay outlines the hovered pane's
rect in the accent hue, the cursor's hover label names the pane when no HUD
panel is under it, and `world.view.panes` ends with the hovered pane
(`hovered=pane<i> <kind>:<instance> pixel <x>,<y>`, or `hovered=none`). A
letterbox bar or a pane the layout does not show hovers nothing, and nothing
the hover decides reaches simulation state. Build mode and a passthrough pane
also pick the geometry under the pointer on the GPU, one visibility pixel at a
time; the hover label then names the placement the pick
answered and the pixel it answered at (see
[presentation picking](../rendering/sdf/frame-rendering.md#presentation-picking)).

Every screen in the world publishes a mapping too. The World's screen binder
builds each row's mapping through `WorldScreenMappings.Of`, whose picture fills
the face whatever screen material draws it, and names it by the instance its
source is: a
producer, machine or probe source by its source instance
(`source$<producer>$<digest>`, from `WorldSourceInstances`), a view by its
camera's registration and a session by its screen's session view. A view's and
a session's extent is document data, and a source instance's is the running
image's. `WorldScreenMappingSet` holds them, republishing a steady frame's
mappings without allocating. A live presentation source bound with
`screen.source` over a row publishes the bound source's mapping, and
`screen.source <index> row` returns the screen to its row's source. A screen
showing no image or text, or an image whose extent is not known yet, publishes
none. `world.screens` prints each screen's mapping in the line
`world.view.panes` prints for a pane, or why it has none. Each view's world
producer reports the screens as the placements standing in its world, so the
walk continues from a view's pane through a screen: it ends on a producer
source's pixel, or, for a screen showing another view, continues into that view
through the camera it films from. The SDF screen shading draws each screen from
the mapping it publishes (`SourceMapping.Draw`, the chain in single precision),
and a screen that publishes none shades as unbound glass.

A pane the local user opens with the World's `source.passthrough` publishes
its mapping with the `Passthrough` destination and the local-user opener, and
the windowed World host routes its pointer and keys to the captured window
through `SourcePassthroughRouter`. Delivery to a window is Windows-only
(`Win32PassthroughWindow`).

## Camera bloom

`world.bloom` reports the last rendered views' effective scatter, output-relative
radius, cutoff, quality, mip sizes and bypass reasons. A write echoes the requested
setting immediately; effective values follow on the next rendered frame.
`world.bloom on|off|auto|toggle`
sets the session enable override; `auto` restores the authored world/camera choice.
`world.bloom quality off|low|high|auto [view]` overrides one view, or all views when
omitted; `auto` returns to the quality preset. `world.bloom scale <0..1> [seat]`
sets a zero-based seat's independent accessibility scale (seat 0 by default).
Zero disables that player's bloom. These are render session levers under the
acting principal's render grant. `world.debug-view bloom` shows the scatter alone;
all other diagnostic views bypass it. The [frame handbook](../rendering/sdf/frame-rendering.md#camera-bloom)
describes authoring, endpoint eligibility and the exposed-HDR cutoff option.

## Edit loops

`world.iteration` reads how long each edit took to show in the running World
(`WorldIterationClock`). Every loop is timed from the edit to the first
produced frame that finds each of six stages true:

| Stage | The frame that first finds |
|---|---|
| `first` | nothing more than that a frame was produced: for the boot, the process started, composed its renderer and produced its first frame |
| `frame` | the edited document (or a reloaded kernel) rendered with the program its content calls for: a look value shows |
| `shaded` | every shading program the frame runs drawn with its own kernel: an edited or added shading program's look shows once the specialization that holds it publishes, and until then it draws as a material with no program (`SdfWorldResidency.ShadesWhole`) |
| `shown` | every mesh group showing its current form: its own geometry at some tier, or, while a finer tier of its own still bakes or lands, a mesh of its own shape at another tier (its floor, or the stand-in of a predecessor of the same shape); no stand-in from before the edit and no hole: a changed form shows whole, and an optional refinement in flight holds nothing |
| `meshes` | the bakes settled at their demanded detail and standing in the mesh region, the fact `world.wait residency` waits on |
| `lit` | the irradiance volume no longer tracing or relighting: the settled frame |

After the stages, a line counts the frames presented since the edit, the
composition's `builds` (programs that derived a field) and `appearances`
(rebuilds that took the held program's field with a new appearance: a colour,
a material value or a shade parameter packs and builds none; an exposure or a
light edit is neither), the `worst-frame` (the longest wait between produced
frames from the edit until `shaded`; the wait before the first frame a World
ever produces is the boot's `first` stage, not a held frame), and the source
work from the edit to the
settled frame, as the `world.boot` ledger counts it: `compiles`,
`compositions`, `composition-members` (the root members compositions merged
from their layers), `reload-rows-merged`, `documents-read` and `validations`.
Work a loop running beside it does is counted too.

The boot is a loop timed from process start, so a restart and a cold boot
read the same way. `world.reload` (by hand, or from `world.watch` once its
quiet period ends) and `world.shaders.reload` each begin a loop, and so does a
hot-reload edit: the first frame after the runtime applies a C# update
(`CodeRevision`) begins a `hot-reload` loop timed from the update's
application, whose `frame` stage holds once the composition has emitted under
the new code (`SdfCompositionFrameSource.BuiltCodeRevision`).
`world.iteration begin <name>` begins one for the edit on the next line, such
as a `world.row.set`, and a reload that follows it joins it. A newer loop
supersedes one still open. A settled loop prints `[world.iteration] <line>` on
stderr, so `host.log category world.iteration` reads every loop a World has
run, and `world.wait iteration <seconds>` holds a script until the latest loop
settles. A host with no renderer reaches no frame and says so.

Each piped `world.reload` waits for every addressed world. A changed source gets its verdict from the authority. An explicit reload whose sources all match their installed revisions reports that they are unchanged. While `world.watch` is on, a manual reload consumes the saves it reads. A later save during that read or an import still stale in a sibling world remains eligible for automatic reload.

Changing only `bodies.reconnectGraceSeconds` validates the new duration against the same 0 to 600 second range as admission. The authority updates the grace period for future disconnects and keeps existing parking deadlines, including an indefinite park at a zero simulation rate. Undo and redo follow the same rule.

The reload cost trace on stderr gives elapsed times through the authority's verdict and the process's managed allocation in bytes during that interval. The allocation total includes concurrent ticks and background publication. The load phase also reports the reload worker's allocation for composition, deserialization and preparation. The work counters distinguish a full compile or composition from individual declarations lowered and emitted again or members recomposed.

After boot, the player shares compiled documents and composed images within one load or reload. When that input pass ends, the next load can reopen verified cache entries. Source builds retain the images for incremental editing. Compact serialization can write to a byte sink, and the creation reader completes missing shape fields directly from the input cursor.

## Field views

Two debug views show the field itself, evaluated at every render pixel through
the field interpreter the mesh bake samples, over the whole resident world:
every placement, every body where it stands and every copy of a template where
it is placed. One field pass serves both (`SdfWorldPackage.WithField`,
`passes/sdf-world-field.comp.hlsl`). It is in a view's graph only while one of
the views shows, so with both off nothing is evaluated, uploaded or allocated.
The composite lays the pass's colours over the view after its image meter, so a
field view never moves the exposure, and like every display-referred overlay
it passes the view's tone curve.

The field is the union of field entries (`SdfFieldEntries`): each placed copy's
template walked in the copy's frame, and every other object of the program in
world space. Each 16 by 16 pixel tile keeps the entries whose bounding spheres
may answer one of its points, and each query walks only those, skipping an
entry whose sphere cannot beat the best answer so far. Where no shape's bound
reaches, the field reads the bound, which the gradient reading shows blue. A
copy drawn from an authored mesh has no field and takes no part.

### Proximity view

`world.debug-view proximity [<tolerance-mm>] [bodies] [band <m>]` dims the
scene and rings every visible surface with its distance to the nearest other
object's field. Rings fall every `band` metres (five centimetres unless given)
in the warm distance palette and fade out past eight bands, with a white line
where two objects touch. Contacts, near misses and intersections read as rings
wrapping across walls, piers and props: rings that close on a white line are a
contact, rings that circle a point and stop short are a near miss.

A surface another object's solid lies inside of glows, magenta just past the
tolerance to yellow at five centimetres deeper. The pass marches the pixel's ray
on into the surface's own object and reads the intersection field, the larger
of the two objects' distances; where it falls below the tolerance (three
millimetres unless given, `0` shows every one) the two solids overlap there. A
branch through a display station, a pier haunch through a wall or a button sunk
into a panel glows; a foot on a floor reads as a contact line. The shapes of one
placed creation are one object (`SdfMeshDraw.ObjectKey`), so a creation's own
unions never ring. Bodies (the seat's character and every moving rigid copy,
with what rides them) take part only with `bodies`. The answer echoes the
tolerance, the bodies setting and the band.

### Live slicing plane

`world.slice` writes a cut through the field to a PNG; `world.slice.live`
draws a slicing plane through the field over every view of the World's own
residency, so an author can walk around a creation and read its field where it
stands, the way an SDF artist sees it:

```text
world.slice.live camera [<distance-m>] [options]
world.slice.live eye [<height-m>] [options]
world.slice.live pointer [x|y|z] [options]
world.slice.live <x|y|z> <offset> [options]
world.slice.live <placement|near> <x|y|z> [offset <m>] [options]
world.slice.live off
```

The options are `bands <m>`, `mode distance|gradient|both` and
`opacity <0..1>`.

- `camera` faces each view, `distance` metres ahead of the eye (two unless
  given), so it sweeps through the world as the camera moves.
- `eye` is horizontal at the eye's height, plus `height` metres.
- `pointer` passes through the surface under the pointer (two metres along its
  ray over the sky), facing the view, or normal to the axis named. It keeps its
  last point while the pointer is off the view.
- `<x|y|z> <offset>` is the fixed plane where that coordinate is `offset`.
- The placement form passes through a placement's position, plus `offset`
  along the axis, with bands a tenth of 1.25 times its creation's reach.
  `near` names the placement of the spawn point nearest the calling seat's
  body, as `world.slice.save near` does.

`bands` is the band spacing in metres (0.1 unless given). `mode` picks the
reading:

- `distance` (the default): warm bands outside and cool bands inside, darkening
  toward the surface, with a white surface line. Bands that bunch, spread or
  kink show where a min or max breaks the interior or exterior distance.
- `gradient`: the gradient's magnitude from four tetrahedral taps, white within
  two percent of one (an exact distance), blue below it (a bound, which
  underestimates) and red above it (an overestimate), with the surface black.
- `both`: the distance on the view's left half and the gradient on its right.

`opacity` (0.85 unless given) is how much the plane covers where it lies in
front of a surface; behind a surface it keeps a fifth of that, enough to place
the plane by. With `off` and no proximity view, nothing is evaluated, uploaded
or drawn.

## Scene diagnostics

Scene diagnostics are operator commands: their authority-wide counters,
revisions and causal findings are not recipient observations.

`world.map [<file.png>] [pixels:<n>] [field:<row>] [bounds:<minX,minZ,maxX,maxZ>] [scatter:off]`
draws the running world from above, the map `puck map` draws from the
documents, with every live body over it, from the same cached ground heights. It
draws on two workers beside the frame and answers at once; `world.map status` reads the last map's size, the
seconds it took and its legend. `world.map trail on` samples each live body's
drawn position four times a second, so the next map draws the trail each has
walked; `trail off` stops and forgets.

Run `world.debug-view report colliders --json` or
`world.debug-view report contacts --json` to inspect a world without enabling
an overlay. `report all` evaluates both categories. These commands also work
headless.

`world.debug-view report coincident [<tolerance-mm>]` finds surfaces that
z-fight. It scans every drawn static mesh for two draws whose surfaces lie on
one another facing the same way, within the tolerance (2 mm by default). It
needs a windowed or offscreen World with its bakes settled. Each finding names
both creations, the area they share, a witness point on it, and each draw's
piece and tier. `coincident-surfaces` findings are authoring overlaps between
two creations, such as a trim's face lying in a wall's cut. `goto <id>` frames
the witness. `piece-seam-duplicates` findings are two pieces of one baked
mesh holding the same triangles: they draw twice but don't fight, and the
bake's chunking owns them. `report all` leaves this scan out. Each finding names its snapshot, tick, view, subject and revision;
its expected relation, separation in metres, precision components and
witness; its first/last seen ticks and resolved state; and its authored stamp,
creation, node and operation. The report carries tested/eligible counts and
explicit skipped reasons. `coverage.comparisons` gives red, clean and unknown
sample counts for each attempted comparison; these count witnesses, while the
banner counts clustered causes. Missing evaluation is **unknown**, never a zero.
`coverage.excluded` names, with its count, what the host cannot compare by
construction and why: a headless host composes no renderer, so its rendered-mesh
comparisons are excluded rather than unknown, and an excluded comparison leaves
coverage complete. A windowed or offscreen World makes them.

The colliders report reads each collider's boundary witnesses against the
authored field. A witness's separation is the field's own reading there, scaled
by the evaluator's certified step scale: exact in sign and never more than the
distance to the authored surface, so a red finding is one the field proves. A
witness inside another collider, a field collider included, is buried and not
compared. Reports evaluate captured authority inputs on workers; the overlay
polls them and the console holds only its issuing session. Witness reads use
at most half the processors. The existing text-session hold releases at
`TextAnswerDeadline`, naming that deadline if analysis is unfinished; stdin
uses a five-second fallback and prints pending followed by its final answer.
The following console line can then run. An unfinished report has unknown
coverage and is never retained as a completed audit. Completed witness reads
are kept for the next request against the same collider set and authored field;
edits invalidate those reads. Each view has at most one outstanding analysis.
Mesh scenes stay under an acquired claim until the worker exits; findings are
published on the host thread against the captured snapshot's tick and revision.
The free-space check uses the solver's padded world bounds, then one certified
field interval enclosing the candidate ball centres. Only an inconclusive
interval needs scalar point reads; sign tests never evaluate gradient taps.

`world.debug-view colliders` or `world.debug-view contacts` keeps the beauty
image and adds at most sixteen causal pins, exterior marks and support calipers.
The banner counts severities and reports pin overflow, including badges that
cannot fit beside their witnesses without covering evidence or another badge.
In-view badges have short direct leaders. Leaders and marks are
clipped out of conservative evidence footprints with an untouched moat.
Occluded witnesses become hollow after asynchronous depth readback; off-screen
witnesses dock at the viewport edge. `focus` desaturates other context while
preserving its luminance. Protection uses exact witness rectangles; if more
than 512 intersect the viewport, marks conservatively protect the overflow
and focus leaves the context unchanged. `pins-only` omits contours and calipers. `off` clears
the diagnostic presentation. The primary view is the default scope; a nested
view must first become the explicitly isolated primary presentation.

Use `world.view.pick <view-or-instance> finding <id>` for a pin's retained
causal record, including while that diagnostic view is off or another is active.
Run `world.debug-view report` first if no findings have been collected.
`primary` resolves to the first seat's current rendered instance (`world`
before presentation); an explicit render instance name is also accepted.
The coordinate form is `world.view.pick [<view-or-instance>] <x> <y>`,
with normalized coordinates; without a view it addresses the presented world
view (what `primary` names), so `world.view.pick 0.5 0.15` asks what lies at a
pixel of the view on screen. `world.view.panes` names that view as `view
instance:<name>` when one view covers the display. In a text session it holds the call until a
rendered frame answers (a paused World still renders), then answers in place of
`pending`; the call's answer deadline ends the hold with a line saying the pick
went unanswered. The answer names what the pixel's mesh or program
instance draws: `body=<index>` for a body's stamp and `placement=<id>` for a
placement, whether the pixel is a baked mesh the frame drew from a group (a
chunked group's chunks included) or a portal-straddle copy, or a mesh the host
drew itself; `prototype=<id>` names the creation it was stamped from and
`materialName=<prototype>.palette[<slot>]` the palette entry it hit (`none` for
either when the pixel belongs to no registered stamp, such as the group of the
program's segments no instance owns). A screen's face adds `screen=<index>`.
`world.patrol <x0> <z0> <x1> <z1> <step> [yawDegrees|-] [settleTicks] [y|-] [x,y/x,y]` walks
body 0 over a grid of its current level (or of the level whose floor `y` names) and
picks the centre of the first seat's rendered view at each point. When the centre misses,
it also picks the viewport coordinates in `views.patrolSamples` or the coordinates supplied in the last argument.
The command arms one `world.at` script (pose,
settle, pick, read), answers with the tick it ends at, and `world.patrol` alone then
reads back a summary (points where no pick names `body:0`, points whose centre an
exhibit occludes, points whose frames stalled or hitched, the worst host work in one
iteration against 16.7 ms) and a line per point off the body, occluded or hitched
(host work past 33.4 ms); `world.patrol all` lists every point. It needs a rendered
seat view;
`world.patrol stop` drops every armed line.
`world.debug-view goto <id>` moves the operator
camera toward the witness; it never moves the body. Changed structured reports
are debounced under `world.debug-view.colliders` and
`world.debug-view.contacts` in `host.log`.

The collider audit samples compiled primitive boundaries in both signed
directions against the authored solid union. This is a finite witness audit,
not a proof over every point of the surface. Collision-versus-field findings
stay separate from field-versus-baked-mesh findings. Rendered comparisons
require the same delivered document version, a settled bake and matching retained draw
records. Correspondence is certified by a bounded nearest-triangle search over
the retained scene, including edges, vertices and zero-distance witnesses.
The search radius is `4 × (collision/arithmetic precision + largest scene bake
half diagonal)`. This radius
bounds coverage, not acceptable error; the budget includes only the returned
triangle's own contour cell half diagonal. Collider/mesh separation is unsigned
Euclidean distance. A distant ray hit or a missing local nearest point is
unknown, never red or clean. A witness no ball of the returned triangle's half
diagonal can reach from free space (`WorldDiagnosticGeometry.OpensOnto`) lies in
a seam or crevice its solids enclose, such as the fillet groove along an edge
where three boxes meet; the contour closes over it, so it is counted `enclosed`,
neither red nor clean. The authored-field comparison is independent.
Opaque solids participate in that contract; transmissive geometry does not
become a missing opaque surface. An attached solid is audited at the carrier
pose the solver last sampled: its colliders against the authored field with the
row placed at that same pose. Its draws are dynamic, outside the static trace
scene, so its mesh comparison is unknown in a rendered host. Providers without a
retained witness are reported as unknown. A body without a collider runs no
contact solve and is not a contacts subject. Contacts use the actual analytic
support push and loaded rigid-manifold anchor. A hover requires settled normal
velocity and a gap beyond contact skin and precision; ground-snap reach is
reported separately. A drawn contact check requires an exact presented solver
tick and a certified nearest walkable surface at its retained solver support;
interpolation or missing correspondence stays unknown.

With a diagnostic view on, a capture of the synthesized overlaid root writes
`name.png` (annotated), `name.raw.png` (the retained beauty image before HUD and
diagnostic marks), and `name.report.json`. Both pixel arrays and the report are
retained before asynchronous encoding. A custom authored render root must
provide an equivalent beauty source to support these companion files.

The windowed integration check compares a held frame with `off`, default,
`focus` and `pins-only`: flagged footprints must remain byte-identical, including
glass, fog, exposure and temporal resolve. Capture the studio dais near
`47.5, -48.7`, a deliberate box/round-solid mismatch, a grounded contact and an
occluded/off-screen witness; verify overflow, calipers, camera-only navigation
and the PNG/JSON triplet. This is a GPU check, separate from the headless audit.

## Camera tracks

`world.view.trace` is the one presentation observer. While it is armed, the
frame presenter offers it every composed frame, and it keeps the first frame
presenting each tick in a preallocated entry: clock, interpolation and view
signatures, and the composed camera of one seat. Nothing in the observation
depends on lockstep; a headless World composes no frames and records none.

| Form | Effect |
|---|---|
| `begin now <seconds> [player <n>]` | Arms from the tick the World is at for that many seconds of simulation time (at most 65 536 ticks). The ticks are counted on the client the frames present, so no tick arithmetic can miss the window. |
| `begin <firstTick> <lastTick> [measureFirstTick] [player <n>]` | Arms an absolute inclusive window. The answer names the tick the World is at. |
| `mark [<label>]` | Flags the next observed tick as a key the author picked, with an optional label. |
| `status` | Reads whether it is armed, the ticks observed, how many frames were offered and the tick of the latest, against the window. An armed window that no frame reached shows as no frames offered, or as offered ticks outside the window. |
| `end` | Stops observing and keeps the snapshot. |
| `write <path>` | Publishes the snapshot atomically as one `puck.presentation.trace.v1` document (`--json` answers the same text). |

The document (schema `src/Puck.World.Schema/Schemas/puck.presentation.trace.v1.schema.json`,
checked by `puck generate schema --check`) carries the coverage (missing, duplicate and
out-of-order ticks), and one sample per observed tick: the signatures, `seconds`
since arming on the presentation's monotonic clock, `alphaBits` (the
interpolation fraction as float bits), the optional `mark`, and `camera`. A camera holds `eye`, `forward`, `up` and
`target` in world metres, `fieldOfView` in radians (vertical), `view`
(`first` or `third`), `source` (`seat`, `framing` or `override`), and the
`camera` and `framing` names when one holds. It is the view
`world.view.camera` reads. A tick is observed by the first frame that presents
it, so a frame slower than the tick leaves that tick missing, and a frame rate
above the tick rate gives one pose per tick; `alphaBits` is the interpolation
fraction that frame presented. `capture.start` arms the same
observation over a recording and writes it as `<video path>.camera.json`
([recording](recording.md#camera-track)).

## Core types

This table is the conceptual map. The
[generated API reference](https://byteterrace.com/reference/) owns the complete
member-by-member surface.

| Type | Role |
|------|------|
| `CommandRegistry` | The immutable command catalog and dispatch hub. Aggregates modules and its own three verbs, interns command and map metadata, and dispatches snapshots and text lines. |
| `CommandForms` | One verb's argument forms, declared once (`CommandForms.Of(verb, form, ...)`): its `Spelling` is what the verb's description contains (the definition refuses one that lacks it), `Usages` is the grammar help publishes (the only source of a verb's grammar; no description is parsed), and `Refuse` is the only grammar refusal, naming the form nearest the words typed (every form when no word was typed). A word spelled `key=value` whose key is a literal word of the form is answered with the clause's spelling (`host.log match=wall` → `write 'match wall'`). `CommandResult.IsGrammar` marks it; a value refusal is `CommandResult.Error`. |
| `CommandDefinition` | Named, typed, invokable command—the shared identity behind every way it can be driven. Its identity-bearing members (`Name`, `TextCommand`, `Description`, `Map`) are readable but settable only inside the assembly, so a `with` expression cannot split a command's dispatch identity from its text identity. Build one through `Verb` or `WithWireArgs`, which refuse a null handler, name, or description at the registration rather than at the first dispatch. |
| `ICommandModule` | Unit of composition: contributes a set of `CommandDefinition`s. |
| `CommandContext` | Per-invocation state handed to a handler (value, phase, logical slot, stamped principal, local device, parse result, text, registry). Internal to construct. |
| `Principal` / `PrincipalKind` | Who is acting: the one identity a dispatch, and every world submission after it, carries — `Console`, `Seat`, `Addon`, `Peer`, `Session` (an unembodied joined session), or `World` (a world's own authored program). The default, `Unspecified`, is no identity, and a context refuses it. |
| `IPrincipalResolver` | The host's answer to *who is acting through slot N*, which the router stamps onto that slot's commands. |
| `CommandBindability` | Whether a binding document may name a command. Required at every registration; `Unspecified` is refused by name. |
| `CommandAudience` | Who a command answers, declared by every registration (the factories take no default and the registry refuses `Unspecified` by name): `Anyone` (whose answer to a recipient derives only from that recipient's view), `Local` (`Console` or a `Seat`, for a verb that touches the machine it runs on, such as writing local files) or `Operator` (the addressed world’s live `WorldGrants.IsOperator` predicate, including effective `Operate/all` holds), and `Host` (`Console` alone, for host resources and process lifetime). The registry refuses every principal the audience does not admit (`CommandAudienceExtensions.Admits`) at its dispatch boundary, before the handler runs, whichever door the line or press arrived through: `[<verb>: refused — an operator verb; seat2 is not the operator]`. An authored command may call a `Local` verb, never an `Operator` or `Host` one. |
| `CommandMetadata` | The public read-only face of a registration, the registry's own three verbs included—what `Definitions` returns. Its nine members are the name, value kind, routing, bindability, input scope, map, whether the command is a held verb, whether it accepts wire arguments, and its audience; the vocabulary gate reads the wire-argument member to decide whether a binding row may carry authored text. |
| `CommandResult` | What a handler returns for the transcript (output text + optional clear). |
| `CommandValue` / `CommandValueKind` | The per-frame value, tagged with its shape, packed into a `Vector4`. |
| `CommandPhase` | Transition the activation represents: `Started`, `Active`, `Completed`, `Canceled`. |
| `CommandMaps` | Well-known static map names; `CommandMaps.Global` is active for every slot. |
| `InputSignal` | A raw input keyed by a physical source id, *before* binding; distinguishes persistent samples, digital held-state reassertions, and transient impulses. |
| `CommandBinding` | Binds an input source id to a command (constant or pass-through value). |
| `IInputBindings` / `PagedInputBindings` | The slot-aware binding boundary, and the stateful chord/page/wheel implementation of it. |
| `CommandInjectionSink` | The read-only public face of the console sink used to queue simulation-class submitted text under `Principal.Console`. |
| `TextCommandSource` | Queue and per-frame pump for command lines through the registry's text path. |
| `InputRouter` | Owns each slot's active maps, captures timestamped physical signals and pre-resolved injections, then emits ordered per-tick, per-slot snapshots. Disposable: a host that replaces a router must dispose the old one, or it keeps mutating its held tables on every binding reload and device disconnect. |
| `CommandEcho` | The bracketed `[verb: key=value …]` echo grammar a read-back or mutation verb writes, defined once rather than hand-spelled per verb. `Field` routes its value through `Quote`, and `SpliceTag(text, prefix, value)` quotes only the VALUE, because the tag's declared literal prefix has to stay readable to the readers that test for it. Either way a reserved character inside a value cannot end the token, the segment, the envelope, or the line. `Quote` emits a value verbatim unless it carries whitespace, a backslash, or one of the grammar's own delimiters, and otherwise as a double-quoted run in which a backslash doubles, newline, carriage return and tab take their short spellings, and every other control character, both Unicode line and paragraph separators, and an interior quote ride as `\uXXXX`. One encoding serves two readers, which is why an interior quote rides as `\u0022` rather than `\"` and a value carrying a backslash is always quoted: the console's resubmit splitter knows quoted runs and no escapes at all, so once it has stripped the run every backslash left is unambiguously an escape for `Unescape` to invert. `Unquote` is the exact inverse of `Quote` for a token already in hand, and `TryReadToken` is what a driver reading a whole echo line wants instead. |
| `ConsoleRecord` | The framing a host writes one result or narration to a line-oriented stream with: the first line at column zero, every further non-empty line indented by `ContinuationIndent` (two spaces). `IsContinuation` is the reader's side, so a driver that sees only lines tells one multi-line answer from two back-to-back answers of the same verb. `Puck.Launcher`'s `BufferedConsoleOutput` and the World's narration sink write through it. |
| `CommandSnapshot` / `CommandLane` / `CommandEntry` | Canonical deterministic input for one fixed tick, built and applied within it—ephemeral, never itself persisted, with local device identities excluded from its deterministic content. |
| `SourceMapping` / `SourceHit` / `SourceDestination` | The published chain from where a source is shown to its pixels, a point mapped through it in fixed point, and where that point goes. |

## Design notes

- **One identity, many drivers.** A `CommandDefinition` is resolved both when
  a console line is parsed and when a source dispatches a signal for its
  `Name`, so the same action needs only one definition.
- **Names and aliases are claimed, not shared.** The registry's constructor
  throws if two modules register the same command name or alias, or if either
  collides with a built-in (`help`, `run`, `wire.ack`, `wire.errors`). A non-`Global`
  map is deliberately shared: it is how several modules participate in one
  application mode, so there is no analogous guard over map names.
- **Snapshot dispatch is gated, `Submit` is not.** Bound activation respects
  command maps; submitted text remains available regardless of the active map.
- **Handlers read their principal, never construct one.** `context.Principal`
  is the identity selected by the router or text path. Constructing a different
  principal inside a handler would discard that attribution.
- **Unknown / inactive is silent.** A signal naming an unknown command, or one
  whose map is inactive, is ignored without error.
- **The registry's own three verbs are ordinary registrations.** `help`,
  `wire.ack` and `wire.errors` are `CommandDefinition`s the registry yields
  before it reads a module's, declared `Unbindable` and `Immediate`. So
  `TryGetId` and `TryGetMetadata` answer for them, `Definitions` is the whole
  dispatchable catalogue rather than the catalogue minus three, and the `help`
  listing covers every command (names on bare `help` and `help --names`,
  synopses on `help <prefix>`, full descriptions on `help --full`) including its
  own. A synopsis is a description's first sentence, at most 200 characters,
  ending in ` ...` when words were left out.
- **`wire.ack` sets how loud an accepted line is.** `wire.ack on`, the default,
  echoes every accepted command; `wire.ack quiet` drops the bare success
  acknowledgements, and only those. A verb opts into being droppable by
  declaring `CommandDefinition.AcknowledgementOnly`, which says its success
  output acknowledges a side effect rather than answering a question. An error
  is never suppressed, and neither is the output of a verb that answers with
  data, so a scripted driver quiets the noise without losing a refusal or a
  read-back. Given no argument the verb reports the current mode. A wire-native
  handler can read `WireArgs.Echo` and skip building a string the registry would
  drop anyway.
- **Thread-safety.** `InputRouter.Capture` accepts signals from device I/O
  threads while the fixed-step thread builds snapshots; it refuses a signal that
  names no source, and past `InputRouter.MaxCapturedSignals` (4096) it drops the
  OLDEST queued signal and counts it in `InputRouter.DroppedCaptureCount`, so a
  producer stamping capture ticks the host loop never reaches cannot grow the
  queue forever. The injection door has the same bound and the same counter,
  `InputRouter.MaxCapturedInjections` and `InputRouter.DroppedInjectionCount`,
  for the same reason. Both counters are zero for a well-behaved producer; a
  non-zero one means a diverged clock base or a pump that has stopped advancing.
  `TextCommandSource`'s queue likewise permits a background
  producer while the frame thread collects. `CommandRegistry`,
  `SnapshotForTick`, and the remaining mutable router operations are driven from
  the host's single fixed-step thread.
  `PagedInputBindings` mutates only on that thread as well; `ViewFor` and
  `WheelFor` are its two cross-thread readers, and both are non-mutating reads
  answered from the currently-loaded compiled profile, so a reader can never
  create slot state or observe a page row left over from a profile a `Reload`
  has replaced.
- **Lifetime.** `InputRouter` is `IDisposable`. `Dispose` detaches it from the
  binding-reload and device-slot edges it subscribed to at construction and is
  pump-thread-only, called after the producers have stopped. A router owned for
  the process lifetime needs no explicit call, since the container that resolved
  it disposes it with the host. Afterward every door refuses with
  `ObjectDisposedException`—`Capture`, `CaptureFocusExempt`, `Activate`, `Sustain`, `EndSustain`, the
  `ConsoleTextSink`'s injection path, and `SnapshotForTick`—so a producer
  still holding a replaced router learns it is stale instead of quietly
  re-populating tables nothing will read.

Text sessions can supply `onSettled` to receive the final result of each command.
A simulation command answers when its snapshot applies; a handler that returns
`CommandResult.Settling` answers when its authority supplies the verdict. Such a
session holds every subsequent command and host operation until that verdict,
while other sessions keep draining. A line whose handler holds the session
(`HoldWhile`) answers when the hold ends, with the hold's release report, so
a caller awaiting the answer waits out the hold rather than finding it in front
of its next command. A session's `AnswerDeadline`, which a control attachment
sets only for a request with a deadline, bounds a hold armed under it: a verb can refuse
a hold that cannot end in time, and a hold still standing when the deadline
passes ends with a refusal instead of with the caller's transport. Sessions
using only `onResult` retain their submit-time batching. Quiet acknowledgements suppress text without discarding
pending settlements. Result callback failures are isolated and counted by
`TextCommandSession.ResultCallbackFaults`.

A command abandoned by tick cancellation, input overflow, or router disposal
receives a refusal and releases its session barrier. Cancellation of a command
that has already started does not prove it made no changes; inspect state before
retrying. World mutation commands use their typed authority completion, including
ingress refusals, rather than correlating console echoes across worlds.

## Deployment and verification

Native AOT and trimming are worth checking before a publish.
`BindingProfileJsonContext` is a source-generated `System.Text.Json` context
over `BindingProfileDocument` and every row, converted leaf, and enum beneath
it, so saving and reloading a player's controller mapping reaches no reflection
of this project's making, and this assembly builds under the repository's AOT
and trim analyzers. `ByteTerrace.Puck.Assets` still declares itself not
AOT-compatible, for its own reflection-based document path; those warnings are
assembly-scoped, and nothing on the binding graph reaches that path, but the
package cannot promise for what it depends on what it can promise for itself.

The [command test suite](../../tests/Puck.Commands.Tests/README.md) owns the
coverage map and run instructions. The [project map](../project-map.md) and
[project declaration](../../src/Puck.Commands/Puck.Commands.csproj) own dependency
information; [release guidance](../contributing.md) owns package publication.

See the [generated API reference](https://byteterrace.com/reference/) for full
member docs.

## Further reading

- [Reference](README.md) — related library and schema contracts.
- [State and rules](state.md) — evaluating rules after input dispatch.
- [Deterministic numerics](maths.md) — representing simulation values.
