---
name: input
description: "Maps Puck input: channels, inputModes, sub-tick ingress, tap/hold/chords/sequences (inputPatterns), bindings and overlays, the always-active plane, devices, haptics. Grammar: puck-dsl."
---

# Input

A map of how a physical press becomes authoritative semantic input and what
judges it. Input has two layers, and most mistakes come from picking the wrong
one:

- **The host's physical layer.** `Puck.Input` reads devices and window events;
  `Puck.Commands`' `InputRouter` resolves each source through the composed
  binding profile (pages, chords, toggles, wheels, activators) per seat. It is
  presentation-side: it never decides a rule, and its gesture state is not
  replayed authority.
- **The authority's semantic layer.** `WorldInputRuntime` and one
  `WorldInputOwner` per admitted seat or session hold modes, epochs, timed
  event history and pattern matches. Rules read it; checkpoints, hashes and
  replay carry it.

[Input channels](../../../docs/decisions/input-channels.md) owns the model and
its reasoning; [commands](../../../docs/reference/commands.md) and
[device input](../../../docs/reference/input.md) are the human references;
[references/bindings.md](references/bindings.md) holds the binding composition
contracts. When this file and the code disagree, the code wins and this file
is corrected in the same change.

## Find the owner by what you need

| You need | Owner | Read |
|---|---|---|
| Name an action and give it a shape (button, axis, relative look, text) | `channels` rows → `WorldChannel`, `WorldChannelTable`; `ChannelShape` (`PlayerIntent.cs`); motion `ChannelRole`; shared names in `worlds/standard/inputs.puck` | [semantic names](../../../docs/decisions/input-channels.md#semantic-names-and-typed-values) |
| Decide which actions are live while walking, flying, seated or engaged, and what survives a switch | `inputModes` → `WorldInputModes`, `WorldInputCatalog` (one `WorldInputMapping` per allowed tuple), `WorldInputSelector`, `WorldInputOwner.Switch`; the standard's engagement family is `worlds/standard/contexts/modes.puck`, and the old debug world's policy that listed it is prior art in `experimental/debug-world/input-modes.puck` | [modes](../../../docs/decisions/input-channels.md#modes-are-simulation-state), [switching](../../../docs/decisions/input-channels.md#switching-releases-input) |
| The time of a press inside a tick, several presses per tick, typed text | `WorldInputProducer` → `WorldInputBatch` → `WorldInputRuntime.TryAdmit` → `WorldInputOwner.TryAdmit`; `WorldInputInterval`; `inputHistory` (`WorldInputHistory`) | [sub-tick time](../../../docs/decisions/input-channels.md#sub-tick-time-and-clocks) |
| Tell a tap from a hold; a double tap, a fighting motion, a simultaneous press, a buffered attack, a rhythm note | `inputPatterns` (`WorldInputPattern`, compiled by `CompiledWorldInputPattern.Compile`), matched by `WorldInputOwner.TryMatch`, read by `inputMatch`, consumed by `consumeInput` | [below](#press-release-tap-hold-chords-sequences-and-rhythm) |
| Drive a seat's controls from a program each tick, as a player at a pad would (a benchmark route) | `seatPrograms` rows (`WorldSeatProgram`: `move`, `turn`, `hold`, `pulse`, `tap`) evaluated by `WorldSeatDriver` in the tick-complete hook (`WorldTickScript.Ticked`) and submitted through the seat's ingress (`WorldTickScript.SubmitSeat`); `routes` rows say where to go. The driver is the seat's client: it reads only what the seat's authority delivered (`WorldSeatSenses`), in process or remote | [the benchmark plan](../../../docs/plans/benchmark.md#the-route-is-places-played-by-an-authored-seat-program-stage-4) |
| Map a key or button to an action or command; pages, chords, autorun toggles, wheels | `bindingOverlays` → `WorldBindingComposer.Compose` → `BindingProfile.Compile` → `PagedInputBindings` inside `InputRouter`, composed per seat by `WorldSeatBindings`; the standard's rows in `worlds/standard/controls.puck` |
| Give a seat different controls by context (on foot, piloting a craft, swimming, at a tabletop, at a terminal) and switch between them | one binding group a context, selected by a binding overlay's `contexts` rows (`BindingContextDefinition`: a family, a state, a group; the first matching row wins), over a family the engine publishes (`WorldContextFamilies`: `engagement` reads `tabletop` at a board and `body` while the seat drives another body), a `state:<row>` family keyed by the seat's body, or a seat mode; the standard's sets are `worlds/standard/contexts/` (`onFootControls`, `pilotControls`, `swimPlay`, `tabletopControls`, `terminalPlay`), listed by `controls.puck` | [bindings.md](references/bindings.md), [the standard's contexts](../../../worlds/standard/README.md#contexts), [commands: bindings](../../../docs/reference/commands.md#bindings) |
| A console toggle that works across pages | `IAlwaysActiveInputBindings`, implemented by `TerminalInputBindings` (`Puck.Launcher`) | [below](#the-always-active-plane-and-reserved-gestures) |
| Read a controller, keyboard or mouse; rumble, lights, adaptive triggers | `Puck.Input` (`GamepadManager`, `InputArbiter`, `GamepadCaptureSource`, `WindowInputMapper`, `InputSources`, `IGamepadOutput`); OS transports in `Puck.Platform.Windows` | [device input](../../../docs/reference/input.md) |
| A machine's buttons while a seat is engaged | the route's kit `pad` map (`WorldKit`, `WorldPadElement`) | [engagement](../puck-world/references/engagement.md) (`puck-world`) |
| Tap and drag on a diegetic surface (a console's glass, a screen's face): where the pointer lands, which named region and row, and the press | the seat's pointer ray (`PlayerIntent.SourceRay`, cast from the mouse by `WorldPointerRayCapture`; a seat whose view draws from its own first-person eye casts it and its mouse contacts through the view's centre, the reticle, `WorldSeatView.AimsByEye`, which the frame presenter publishes with the camera; a view a framing row, a screen or a board took over casts from the cursor even in first person) mapped through a placement's `pointer` surface or a `Simulation` screen, hit-tested against its `regions`, read by `pointer(<seat>\|any, <surface>, x\|y\|on\|region\|row\|press, …)`; the press is the standard's `tap` channel | [engagement](../puck-world/references/engagement.md#worldscreenrouteinput--where-a-pointer-hit-on-the-screen-goes) |
| Light the keyboard's keys from the world: the next key to press, the keys a page binds, a flash on an event | `keyLights` (`WorldKeyLightSection`) → `WorldKeyLightDirector` → `LightLegendComposer` → `LampLegendDriver` → `ILampArrayDeviceSource`; read-back `lights.state` | [dynamic lighting](../../../docs/reference/input.md#dynamic-lighting) |
| A press that lands on a pointer surface belongs to it until release (pointer capture), so a drag on a console never orbits the camera | the host's `pointer` context family (`WorldContextFamilies.Pointer`, published by `WorldPointerRayCapture` over `WorldPointerSurfaces.Lands`, frozen while a pointer button is held) and the standard's `pointerCapture` overlay row (`worlds/standard/contexts/terminal.puck`), whose group's page inherits the resting page | [engagement](../puck-world/references/engagement.md#worldscreenrouteinput--where-a-pointer-hit-on-the-screen-goes) |
| Walk up to a thing, press the context button, and have the seat's inputs and camera go to it until it steps back (a console, a cabinet, a handheld) | the standard's terminal context (`worlds/standard/contexts/terminal.puck`). A desk view is `terminalPlay` and `terminalFamily`: rules on `interact`/`cancel` over `$players`, a `terminal` body register for the input family, a `state:terminalAt` context row for the binding group, a `views.framings` row whose `selectProgram` picks the terminal's camera by `state.terminalAt.$body` (`terminalCamera` writes one from how much of the view the screen fills); the gallery's displays are the worked use. A full view is a screen row's `terminalRoute()`, engaged by the engine's authored route input | [engagement](../puck-world/references/engagement.md#worldscreenrouteinput--where-a-pointer-hit-on-the-screen-goes) |
| A finger, pen tip or mouse click on an in-world screen (the player's touchscreen used as the game's own) | `WindowInputQueue.EnqueueContact` numbers each OS contact; `touch.contact<n>` and `pen.tip` bind it; `WorldContacts` (written by `WorldPointerSink` and `world.view.touch`) → `WorldPointerRayCapture` casts it through the seat's view → `SeatController.AddContact` → `WorldInputBatch.Contacts` → `WorldInputOwner.ContactsAt` → `forEach: contacts(<screen>|<placement>)` (any surface `pointer(…)` names, resolved by `WorldFactsVocabulary.PointerSurfaceOf`) and `contact(each, …)`, including `region`/`row <id>` (`WorldContactIteration`); `source.contact` queues one as a world ray, headless (`worlds/debug/touch-tests.puck`) | [touch](../../../docs/decisions/input-channels.md#touch-is-diegetic), [device input](../../../docs/reference/input.md#touch-and-pen-contacts) |
| Walk up to someone, talk, and pick what to say from a list (a steward, a shopkeeper) | the standard's conversation (`worlds/standard/contexts/conversation.puck`): `conversationPlay` rules over `$players` on `interact`, a `conversationStep` channel, `confirm` and `cancel`; a `conversation` body register selects `conversationFamily()`, a `state:conversationWith` context row the `conversation` binding group; what a speaker says is world state keyed by speaker (`conversationSaid`), shown on a sign, and a choice's `sets` and `action` ride the firing that says it | the gallery's stewards ([gallery.md](../../../worlds/gallery/README.md#ways-back-to-normal-size)) |
| A game played by typing words | the standard's `typingPlay` and `typingFamily` (`worlds/standard/typing.puck`): a `Text` channel judged a character at a time against words authored as strings (`scalars(text)`) | [the old debug world's press, prior art](../../../experimental/debug-world/press.md) |
| A hidden typed command line on an engaged terminal's own screen that runs only that terminal's commands | the standard's terminal console (`terminalPlay(console: …)`, `terminalConsoleFamily`, `worlds/standard/contexts/terminal-console.puck`): the backtick opens the terminal's console, a `Text` channel builds the line in the terminal's `Text` cell (`addState` edits its end), Enter looks it up in the authored command table and posts the command's action to that terminal's mailbox (`terminalAction`), which the world's rules carry into the cells its screen writes. The state is keyed by terminal, so the screen's terminal mode (a placement `respond` on `terminalConsoleOpen`) shows it to every onlooker, never a HUD ([the ruling](../../../docs/decisions/play.md#in-world-consoles)) | the gallery displays (`worlds/gallery/shape-station.puck`'s `galleryConsole`; `shapes.puck`'s `terminalScreenPaints`) |

## Semantic channels and typed values

- A world declares each action once in `channels`; modules, bindings, kits,
  rules, engagement maps and grants name it. The standard's shared vocabulary
  is `worlds/standard/inputs.puck`; a module's own action stays with the module
  (`worlds/standard/noclip.puck`'s `noclip`) and a world-specific one in the
  world (the debug world's `suit.puck`). Different meanings get
  different names: chess uses the shared `confirm` and `cancel`, independently
  of a machine's `select`. The engine
  knows only the motion roles (`ChannelRole`), never a genre's vocabulary.
- Each active input owner has 32 numeric slots (Q48.16 levels, or Q32.32
  `Relative` displacement) and 64 packed buttons, budgeted per allowed mode
  tuple; target registers have their own reach mask and spend none of it.
  `Text` is event-only and takes no slot.
- Resolve names through `WorldChannelTable` or the owner's published mapping. A
  declaration index is not a storage address, and a slot may hold different
  actions in different tuples. Read relative input with the table's checked
  `ReadRelative`, never a held-level reader.
- `Relative` input (mouse look) shares the numeric bank as Q32.32
  displacement: the host accumulates samples and drains them once per routed
  tick, rules read a Q48.16 projection whose fractional residue stays in
  authority state, and it is never kept across a switch, toggled, or used by an
  activator. Binding compilation must receive the routed channel shapes.

- **A seat in one token is `seat<n>`** (1-based, case-insensitive, `seat1`..`seat4`), parsed once by
  `PrincipalTokens.TryParseSeat`: principals and grantees, `world.hud seat<n>`, `audio.listener` and a scenario's
  `seat1:` labels. A grant subject `seat:<n>` is a different grammar (a `kind:value` subject, zero-based); a
  keyword argument (`screen.source ... seat <n>`) and a HUD binding path (`seat.<n>.position.x`) keep their own
  shapes.

## Modes and what survives a switch

- A family's selector reads authoritative state only: `ActiveKit`,
  `Engagement`, `BodyState` (a finite or range-partitioned register) or
  `SeatState` (`WorldInputModeSelectorKind`). Never a binding page, the camera
  layout or wall time. `player.mode` changes a `SeatState` family through
  `WorldCommand.SelectInputState`. Every family with a possession state also
  takes that authority path, even without an `inputModes` selector; the authority
  composes or dissolves the application and publishes the seat state together.
- The live set is the global names plus every selected, unsuspended state's
  names. `suspendedBy` suppresses a family by another's selection;
  `combinations` restricts the allowed tuples, checked on every transition.
- **A switch releases by default.** A family's `transitions` row keeps named
  actions (`conditionalKeep` adds tuple-conditioned ones); with several changed
  families an action must be kept by every one, so an engagement row with an
  empty keep wins. The barrier (`WorldInputOwner.Switch`) advances the epoch,
  consumes the edge that caused it, and admits fresh input from the next tick;
  a kept hold continues with no new press.
- A source the barrier released waits for neutral before it can act again, and
  the router reports a button's edge once. A seat whose registry is rebuilt
  (every crossing) misses a release the router dispatched elsewhere, so each
  tick the seat reports neutral for every waiting button its router reports up
  (`WorldSeatInput.AcknowledgeReleasedButtons`, from `WorldClient.SynchronizeInput`);
  a button held through a portal then works on its next press.
- A binding page or `contexts` row changes which binding group a seat uses,
  never simulation eligibility. Install the barrier with the firing's commit,
  before another rule reads channels ([bindings.md](references/bindings.md)).

## Timed ingress and sub-tick time

- The host quantizes each device event once to a simulation interval and a
  Q48.16 offset (`WorldInputInterval`) on the 50,400 Hz engine clock
  (`FixedTickConversion`). No wall clock reaches simulation.
- Producers send `Press`, `Release`, `AxisSample` and `Text` events; the
  authority derives `AxisCrossing` from `inputHistory.crossings` (thresholds,
  hysteresis, an optional `facingState`) and records `Cancel` for a reset hold
  (`WorldInputEventKind`).
- `inputHistory` sizes retention, ring capacity, events per step, lateness,
  calibration and the judged clock (`Capture` or `Admission`). An overflowing
  batch is refused whole and resets the owner into a new epoch; history is
  never truncated. A remote seat's packets that arrive bunched (a stalled link
  delivering a burst) are not overflow: `WorldTick.ApplyFederatedIntents`
  admits what the owner has room for (`WorldInputOwner.Room`) and holds the
  rest, in order, for later ticks (`world.tick.federated-carried`). A client
  seat adopts a new owner at its authority (a re-admitted traveller is a new
  peer generation, numbering epochs from one) by its publication's owner,
  body and generation (`WorldSeatInput.OwnerIncarnation`), never refusing it
  as older. Size it for the rate and sample density
  ([bindings.md](references/bindings.md)). A `forEach: $inputEvents:<owner>`
  rule binds only the step's events and is priced at `maximumEventsPerStep`
  plus the terminal cancellations (`WorldInputIteration.StepCapacity`); a read
  through `each` costs one record. A rule reading a literal owner's events or
  holds is scheduled on that owner's input version, so the due list leaves it
  alone on a tick the owner's history did not change (`WorldRuleHost.TryInputScope`).
- In a scenario, `seat1: player.signal <source> press at:<seconds>` places a
  press at a sub-tick offset; `keyboard.text` commits text as ordered Unicode
  scalar events.
- Calibration is a per-owner signed offset in seconds that the judgement adds
  to a press's captured time. `player.calibrate <seconds> [seat]` (bindable,
  and a scenario step) submits `WorldCommand.CalibrateInput`; the authority
  bounds it by `inputHistory.calibrationLimitSeconds` (zero when unauthored)
  and applies it at an epoch boundary. A refusal narrates on `input.refused`.

## Press, release, tap, hold, chords, sequences and rhythm

Pick the layer by who must agree on the answer:

| You want | Use | Not |
|---|---|---|
| A gesture the simulation judges, replays and consumes once: tap versus hold, double tap, a motion, a buffered attack, a note | an `inputPatterns` row, read with `inputMatch(owner, pattern)` and claimed with `consumeInput` | a binding activator, a chord row or `BindingChordTracker` held state, which are host-only and not authority |
| The newest edge of an action, its time or its age | `inputEdge`, `inputTime`, `inputAge(owner, name, kind, occurrence)` | comparing two tick images, which loses a press and release inside one tick |
| How long the current hold has lasted, including across a kept switch | `inputHeldSince`, `inputHeldPress`, guarded by a current held level | |
| A page or command while modifiers are held (trigger pages) | chord rows: `held` is a set, `chord` an ordered sequence ([bindings.md](references/bindings.md)) | |
| A host-side tap code that fires a command | `BindingActivatorDefinition` with `Mode: Tapped` and `TimeoutTicks` (engine ticks), tracked by `RowActivatorTracker` | |
| An action latched on (autorun, autofly) | a `mode: Toggle` entry or chord row on the channel | a new command or state register |

The pattern contract (`WorldInputPattern.cs`, `WorldInputOwner.Patterns.cs`):

- A row has ordered `steps` (a channel, an event kind, an optional raw value,
  crossing or `simultaneousGroup`, tolerance and tick gaps),
  `maximumDurationSeconds`, `maximumGapSeconds`, optional `bufferTicks`,
  `held` (binary actions that must be down now) and `consumptionGroup`.
  `Compile` refuses more than 64 rows, a row outside 1 to 16 steps, a duration
  beyond retention, a kind that disagrees with the channel's shape, and
  overlapping or non-contiguous simultaneous predicates.
- Matching reads only the current epoch, picks the earliest-ending match, then
  the latest start, then the lowest event ids. Within one consumption group an
  earlier row has priority: its match removes those events from later rows'
  candidates. A read never consumes; `consumeInput` claims the range only when
  the firing commits (the arm in `WorldRuleHost.Arms.cs` preflights
  `TryMatch`), and a refused firing claims nothing. Claims and cursors are in
  the checkpoint and hash.
- `worlds/debug/input-pattern-tests.puck` is the worked example: a crossing
  motion consumed by a rule, and a `bufferTicks` attack whose rule adds an
  `inputAge` guard.
- **Tap versus hold.** The tap is a pattern of a press then a release within a
  window shorter than the hold; the hold and the tap share one
  `consumptionGroup` so one press cannot be both.
  A pattern step matches events only, so no step means "still held after N
  seconds": today the duration goes in the rule (a press pattern whose `held`
  names the action, plus an `inputAge` guard like the buffered example's), not
  in the pattern's data. That composition is an inference from the matcher's
  code, not a run scenario.

## Bindings and overlays

- Layers compose base first: the engine's build layer
  (`WorldEditorBindings.Layer`), each world `bindingOverlays` row in order
  (a `when` gate that fails skips it), the seat profile's `bindings`, then
  live rebinds. `BindingProfile.Compile` is the one compiler; never copy it.
- An overlay replaces only the pages it declares; everything else stays the
  player's ([the owner's ruling](../../../docs/decisions/input-channels.md#an-overlay-replaces-only-what-it-declares)).
- Concrete designs (bar layouts, wheels, trigger pages, keys) are standard
  data: `worlds/standard/controls.puck` (`bar`, `play-wheel`, `pad-pages`, and
  the context sets it lists from `worlds/standard/contexts/`), `pad-kit.puck`'s
  modifiers; the debug world set refines them in `worlds/gallery/set-controls.puck`
  and the old debug world in `experimental/debug-world/controls.puck` (prior art). None belongs in engine code.
- `BindingVocabularyCheck.Validate` and `puck compile --validate` refuse an
  unknown source, an unknown or unbindable command and a mismatched value kind.
- Live surface: `player.bind`, `player.bindings` (leads with the group
  derivation), `player.signal`, `world.affordances`, `body.rig`,
  `body.channels`, `world.binding-bar`. `player.signal` drives the same binding
  path a device does, headless included.
- The router delivers every edge it synthesizes (an impulse's inactive twin, a
  cancellation from focus loss, reload or a map change) on the next tick
  ([commands](../../../docs/reference/commands.md#quick-start)).

## The standard's controls are a minimal base

The standard's binds are the owner's blank slate ([the decision](../../../docs/decisions/input-channels.md#the-standards-controls-are-a-minimal-base)):
the keyboard binds WASD, Left Shift and Space, and the standard sets `seatDefaults.consoleToggle` to backtick; the pad binds
each context's neutral page; every modifier page (`pad-lt`, `pad-rt`, the debug world's `pad-lt-rt` and `pad-rt-lt`, the
instrument's) is defined with no entries; the play wheel is one ring on LB. A feature without a bind is pressed from
the console: `body.press <channel>` presses any channel, and each bound command is a verb. A new bind goes into the
standard's data (`worlds/standard/`), never into a world's own overlay for a standard feature.

## The always-active plane and reserved gestures

- `InputRouter` asks `IAlwaysActiveInputBindings` for a source the seat's
  active page leaves unbound. `TerminalInputBindings.Resolve` reads the source
  named by the routed world's `seatDefaults.consoleToggle`. A context whose page binds
  the backtick takes it while it holds: the standard's terminal console
  (`worlds/standard/contexts/terminal-console.puck`) opens on it at an engaged
  terminal, and the developer console opens everywhere else. While the console
  holds terminal focus, signals enter through `InputRouter.CaptureFocusExempt`:
  the page is never asked, only commands declaring
  `CommandInputScope.FocusExempt` dispatch and only the plane answers presses,
  so the backtick always closes it.
- Host-reserved gestures outside the binding profile: Control+Alt+Escape
  returns keyboard focus from a passthrough source (`SourceFocus`), and Escape
  closes an open console (`ConsoleInputSink`).
- The menu is no reserved gesture: the pad's Menu (`gamepad.start`), Escape and
  I are ordinary rows of the standard's menu overlay (`worlds/standard/menu.puck`,
  `menuPlay`). An engaged machine reads the pad's Menu button as its Start (the
  seat's mode offers `start` there and not `menu`), and holding it for `hold`
  opens the menu through a rule over the `start` level and a deadline cell, not a
  pattern. The machine still receives the hold's Start press: withholding it
  needs a held-for-time pattern term and the matcher on the seat's own host
  (step H4b of [the hub plan](../../../docs/plans/hub-and-saves.md#11-menu-routing)).
  Whether a menu pauses the world is the world's pause policy
  (step H6, [gap 10](../../../docs/plans/hub-and-saves.md#10-pause-is-a-world-policy);
  [play decisions](../../../docs/decisions/play.md#the-game)).

## Devices and haptics

- Physical sticks pass from driver calibration through the routed definition's
  `seatDefaults.leftStick` and `seatDefaults.rightStick` at capture. The neutral
  response adds no deadzone or curve. The standard chooses a radial response.
  Device assignment is controlled by `seatDefaults.deviceSeating`; the standard
  binds the picker with a normal `player.profile.step` axis, separate from move.
- Acquisition feeds `GamepadManager`; `InputArbiter` drains it once per host
  frame; `GamepadCaptureSource` appends timestamped `InputSignal`s to the
  router; `WindowInputMapper` maps keys, text and mouse. Source ids come from
  `InputSources` and resolve case-insensitively (`InputSourceVocabulary`).
- An agent's World passes `--devices none`: no pad opens and every OS event is
  dropped before a seat (`WorldWindowInputFilters.ConsumesEveryEvent`), while
  scripted input still drives it
  ([the ruling](../puck-world/references/running.md#an-agents-world-opens-no-physical-device)).
  Never inject real input to test.
- **Keyboard lamps are painted from the document.** `WorldKeyLightDirector`
  (`Puck.World.Client`) builds each local seat's `LightLegendState` every fixed
  step from its routed world's `keyLights` rows and the seat's active
  `BindingPageView`. A row's scalars (`lit`, `available`, `character`,
  `flashSignal`) read through the seat's `WorldStateLease`, so one keyed `$body`
  reads the seat's body as a haptic row's does. It composes the legend onto a
  reference board for `lights.state`, and
  publishes the keyboard-holding seat's legend to `LampLegendDriver`
  (`Puck.Input.Lighting`). The driver owns the device loop on its own thread:
  it opens `Win32LampArrayDeviceSource` at the first published legend, never
  on the pump, and is registered only by a boot that opens physical devices,
  so an agent's World paints legends and writes no lamp. A lamp check needs
  `--devices all` and a keyboard that exposes a HID LampArray.
- Output goes through `IGamepadOutput` (capability-gated; rumble is finite by
  contract). `WorldHapticDirector` evaluates world-authored `haptics` rows
  (`WorldHapticRow`) per local seat against each seat's routed
  `WorldStateMirror` (including `$body` keys via `WorldStateLease.Scalar`,
  bound to the body `WorldSeatBodies` names for the seat) and
  drives the seat's assigned pad via `PlayerRoster.TryGetSeatDevice` and
  `GamepadManager.TryGetOutput`; `haptics.state` echoes per-seat status.
  The haptic, key light and highlight directors share `WorldSignalEdges`
  (`Puck.World.Client`): one reading per row id, reporting `Changed` or `Rose`
  against the last, and a row's first reading only seeds it.
  Protocol work consults several independent sources and cites each
  (AGENTS.md); hardware evidence and owed runs are in
  [device input](../../../docs/reference/input.md#limits-and-hardware-evidence).

## Where each contract is enforced

| Contract | Enforced by |
|---|---|
| Names, shapes and the 32/64 budget per allowed tuple | `WorldInputCatalog` compilation and `WorldDefinitionValidator.Channels.cs`, `.Modes.cs` |
| A selector reads only finite authoritative state | the closed `WorldInputModeSelectorKind` and `WorldInputSelector`'s partition proof |
| A switch releases what no keep set names, and consumes its edge | `WorldInputOwner.Switch`, the one barrier door |
| A stale-epoch or malformed batch is refused atomically | `WorldInputOwner.TryAdmit` |
| A pattern is bounded and well-formed | `CompiledWorldInputPattern.Compile` |
| Consumption happens only on a committed firing | the `consumeInput` arm in `WorldRuleHost.Arms.cs` |
| A binding names known sources and bindable commands | `BindingVocabularyCheck` |
| Same input, same state | history, holds and claims in `WorldInputOwner.Checkpoint.cs`; `puck test --reproduce` |
| World `haptics` rows | `WorldDefinitionValidator.Haptics.cs` (unique ids, unit intensities, positive duration within `WorldHapticCapacity.MaxDurationSeconds`, `mode`/`signal` agreement, seat tokens) and `WorldValueDomainGuard` |
| A contact's lift follows its touch; a stale touch never reaches a later tick | `WindowInputQueue.EnqueueContact` (numbering), `WorldContacts.Record` (per-seat live set), `WorldPointerRayCapture.CaptureContacts` (sends moves and lift only after the touch; an uncastable lift becomes a cancel), `WorldInputOwner.ContactsAt` (one tick's contacts) |
| A mouse message the system made from pen or touch is not a second click | `Win32NativeWindow.IsMouseFromContact` and the raw-mouse check in `HandleRawMouse` (`MI_WP_SIGNATURE`) |
| A press keeps the pointer context it landed in until release | `WorldPointerRayCapture.PublishPointer`, which skips a seat holding any pointer button |

## Open gaps

- **A hold completes with no closing event.** A pattern stage is satisfied
  only by an event, so a hold of N seconds cannot be pattern data; a term
  satisfied by time with the action still held (or a tick event closing the
  stage) is step H4b of [the hub plan](../../../docs/plans/hub-and-saves.md#11-menu-routing).
- **The matcher runs only in the authority.** `WorldInputOwner` lives in
  `Puck.World.Server` and only `WorldRuleHost` calls `TryMatch`; the
  always-active plane runs no matcher, so a remote authority decides every
  pattern. Running the one matcher on the seat's own host over its local events
  is the same step H4b.
- **Cartridge rumble is unwired.** `WorldHapticDirector` drives
  `IGamepadOutput.Rumble` from authored `haptics` rows
  (`worlds/standard/instrument.puck` pulses on the beat), while a cartridge's
  `IFeedbackMachine.MotorLevel` still has no consumer. Keep it: an unreached
  capability is wired, not deleted.
- **The lamp loop has not met a lamp array.** `LampLegendDriver` and the
  `keyLights` path are verified on the reference board only.
- The chat exhibit, the in-world computer's typing tutor, the owed hardware
  runs and the decision's raw-slot wording are in
  [the input packet](../../../docs/plans/open-items.md#input-channels).

## Verify

The scenarios and sweeps boot a World, so the lead runs them; a lane names them
in a verification request. Fixtures based on the debug world
(`input-debug-tests.puck`, `press-tests.puck`, the `input-genre-debug` plan's
source) are held while the gallery ruling stands (AGENTS.md).

- Scenarios: `puck test worlds/debug/input-pattern-tests.puck --jobs 1` and
  the other `worlds/debug/input-*-tests.puck`; add `--reproduce` for a timing,
  history or continuity change. Typed text end to end is
  `worlds/debug/typing-tests.puck` (the standard's play alone).
- Genre sweeps: `puck sweep --plan worlds/debug/<plan>.sweep.json --world
  <source>` with the plans the
  [genre check](../../../docs/decisions/input-channels.md#genre-check) lists.
- Unit suites: `tests/Puck.World.Server.Tests/InputPatternTests.cs`,
  `tests/Puck.Commands.Tests`, `tests/Puck.Input.Tests`.
- Look-alike: the document's `patterns` section (`CompiledPatterns`, the
  `$match` operand, `world.match`) matches words over board cells, not input
  history.

## Route adjacent work

| Skill | Route there for |
|---|---|
| `puck-world` | Running and verifying a World, engagement and kit `pad` maps, the seat camera's input feel (`seatCameraFeel`), rules and grants. |
| `puck-dsl` | `.puck` grammar, `let`/`for`, compile and lint verbs, PUCKnnn diagnostics. |
| `gaming-bricks` | An emulated machine's own pad registers and input timing inside the core. |
| `platform` | The OS side of a device: window messages, Raw Input, pointer lock, HID and Xbox transports, lamp arrays. |
| `maths-usage` | Fixed-point types for offsets, calibration and judgement windows. |
| `verification` | Leases, the private CLI copy, flaky versus failing scenarios. |
