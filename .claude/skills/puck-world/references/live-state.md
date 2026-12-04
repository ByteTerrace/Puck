# Live state reads and writes

How a running World's state is read, written, disclosed and delivered, and the
authored pieces that ride on it. [The skill](../SKILL.md) routes here.

**Body delivery.** The recipient view supplies the body policy. A publication shares its spatial index, and the federation receiver acknowledges the stamped image it reconstructed. See [body interest and acknowledgements](../../../../docs/decisions/worlds-and-federation.md#body-interest-and-acknowledgements).

**The write boundary.** `WorldRecipientView.Admits` decides from declared policy before any
recipient mutation or guard reads state; seats are recipients too. The mutation adapter and shared
guard check live in `Puck.World.Protocol/Protocol/WorldRecipientMutations.cs`; the server's complete
admission, composition, addon bind and typed write doors use that policy. Whole-document load,
reload, reset and undo are authority-only at apply and operator-only on the console.
See [mutations](mutations.md). The predicate admits a mutation's declared write
footprint (its rows, their domains, the rows keyed over them, an incoming declaration's names, a
placement's parent chain and dealt templates), never a current member
([decision 3](../../../../docs/plans/disclosure.md#3-a-writer-that-cannot-read-a-row-whole-cannot-write-it)).
A recipient's state write into a bound row is validated only as far as the written row reaches,
never against units it does not name ([checkpoint](../../../../docs/plans/disclosure.md#bound-write-validation-checkpoint)).
A row's `cellVisibility` reserves per-cell policies even when empty and makes every recipient's
write to the row undisclosed; a public row an observation or a seat writes declares neither it nor
`visibility {}`.

**Durable addon state.** `IWorldAddonHost` stages guest checkpoint decoding before
authority adoption. Persistence, recording and history capture the same live
memory and retained pinned module sources; arming never restarts guests. The silo
recovery tail contains external edits only, never guest-derived mutations. Changed
deployment modules reconcile after old guest memory has recovered under its old
pin. A host epoch timeout freezes the affected authority and refuses a checkpoint
of its incomplete tick; it is not a timing-dependent simulated fault. See
[`WorldAddonRuntime`'s contract](../../../../src/Puck.World.Addons/README.md#durable-guest-state).

**The standard is authored, and organized by context** (AGENTS.md, "The Puck
standard is authored"). `worlds/standard/standard.puck` composes the optional
controls and skin; each context's controls, camera and rules live in
`worlds/standard/contexts/` (on foot, piloting, swimming, at a tabletop, at a
terminal). The debug world set (the debug world, the garden, the night field,
the moon) refines the standard in `worlds/gallery/set-controls.puck`, and the
old debug world's console commands refined that in `experimental/debug-world/controls.puck` (prior art). Avatar tuning and rig animation live in the avatar
document. Authors override rows by id in the importing document's own body, or
replace or omit the package through the composition path; never copy a second
standard into a world. [The package README](../../../../worlds/standard/README.md)
owns the import and override examples.

**Replay one scope while the world lives on.** An authored `replays` row names its
document rows, stable body ordinals, input principals, control row and timed
input program. `WorldScopedReplayRuntime` captures its starting arena columns and
body continuations and the rule/interaction latches of compiled writers to those
rows or bodies (plus their rule-group progress), records accepted addressed mutations plus body commands and
intents, and compares every replayed tick with that live recording. It uses
`StateArena.CaptureScope`/`RestoreScope` and `AddRowTo`, and the population's
existing continuation codecs: exporting and reloading cell values alone loses
ring/draw cursors. Its derived tape belongs to the authority checkpoint and
authoritative hash. `replay.scope` is operator read-back and next-tick control;
it never invokes `world.load` or masks other seats. The first completed drive
derives the tape, later drives verify it. Field, vector, timed and pool rows need
a wider continuation boundary and are refused, as do decision rules and undo or
partially owned rule groups. Body-effect ownership walks nested arms, literal body
keys and compiled placement domains. Shared or unbounded live body targets in a
selected continuation are refused; a standalone level rule carries no edge latch.
Scope restoration validates the complete row/body
inventory before mutation; starting images are privately copied and digested.
Persisted tapes must have a complete expected hash sequence or a consistent
active recording, with ordered, scoped inputs. Hot scope observers enumerate
`ScopedReplaySpan`; an inactive scope must allocate zero bytes per steady tick,
and a warmed active scope hash must allocate zero bytes. Keep closure-bearing
rebinding in the slow method after the compiled-array identity check.
Scope rules must read local facts: `physics(quiescent, "<scope>")` restricts
the existing census to that scope's bodies. The second argument can also name a
keyed placement roster (a game station's holodeck chess reads its pieces' rest
as `physics(quiescent, "pieceCode")`); its cell values do not filter
membership. A state row and replay scope sharing that name are ambiguous and
refused. Both selections require rigid bodies to rest uncarried, while the
global `physics(quiescent)` couples a table to unrelated rigid bodies. The
control cells and the open exhibit are in
[replay](replay.md#scoped-live-replays).

**A board's tokens can be a holodeck.** `worlds/standard/holodeck.puck` is a
pool of bodies a game materializes while it is shown and releases when it is
not: each body an inhabited placement whose count is a cell over a one-sample
disc (`WorldPlacementInhabit.StandsOneBody`, so `placement:<id>` names it for a
pose or a read, or no body while released), admitted by its pool's one shared
cell (`WorldPlacementInhabit.Pool`, which `WorldPopulation.ReconcileInhabitCounts`
reads as a count of zero while it is zero), so a game shown or put away is one
write through the pool's door (`holodeckShow`), one body is asked for or
released through its own (`holodeckSet`), and a body is posed once it exists
(`holodeckStands`), its pose mark folding in the pool's showing (`holodeckMark`). Every
admission starts its body's producer state from `BodyProducerState.Fresh`
(`WorldPopulation.SeedInhabitantProducer`, `ActivateSimulated`): a checkpoint
carries only active slots, so anything an admission kept from its slot's
earlier occupant would differ after a restore and break `--reproduce`. A
materialized body takes the population's highest free slot, so a pool never
renumbers a fixed-count inhabitant; a world that numbers bodies below a deck
from it keeps that deck at a fixed count (`patienceStationCards(holodeck:
false)`). A game station's chess pieces and cards are the worked pools
([game-station.md](../../../../worlds/gallery/game-station.md)).

**A look's `transition` plays a form change on screen.** `WorldFormTransition`
(`arrive`, `leave`, `switches`) holds `WorldFormEffect`s; the standard's
`form-transition.puck` chooses their values. The client plays them in one place,
`WorldFormEffects` and `WorldFormPieces`: the stamp pool across a form switch
(`WorldCreationInstances.Transitions.cs`; the outgoing form lingers, drawn
beside the new one, until its leave has played) and the rigid copies across a
body arriving or leaving (`WorldRigidAssets.Transitions.cs`; a departed body
leaves a remnant copy that names no body). Presentation only: seeds come from
the body, nothing reaches state, and a shed piece's bounces read the static
query field (`IWorldStampSource.StaticField`). The renderer side is the
rendering skill's form bands and motes.

**Machines a scenario does not read stand still.** A fixture none of whose
claims reads a machine imports `stopped-machines`
(prior art in `experimental/debug-world/stopped-machines.puck`, which names the gallery's toybox and
rental machines too): every device stays mounted and engageable but the host
does not advance it, so the scenario does not pay for emulating cartridges it
never reads (emulation and continuation hashing are most of such a scenario's
tick cost). A fixture that reads some machines stops the rest by name (the held
`machine-debugger-tests.puck` is the pattern), and a machine added to the debug
world is added to that fragment. A machine that runs only while some state
holds (a rented handheld) authors `runsWhen`, a state condition the tick decides
before the machines step (`WorldTick.GateMachines`), rather than a rule toggling
`running` through a document edit; `worlds/gallery/rentals-tests.puck` reads one start
and stop. A machine that should run only while someone can see or play it
authors `attention { within: <metres>, behind: <metres>, region: <place> }`:
the same door suspends it on every tick no body a human occupies stands within
that distance of a screen that shows it (on the side the screen faces, where
`behind` is authored, and inside the named place's region, where `region` is)
and no participant is engaged on one, and resumes it from the state it held
(`WorldTick`'s `MachineAttended`;
[machine hosting](../../../../docs/emulation/shared/machine-hosting.md#queued-screen-machine-hosting)).
`machine.state` reads `attention=attended|unattended|none`, and a suspended
machine's `segments` stand still; `machine-attention-tests.puck` reads a walk out
of and back into one's reach. The toybox's decks and the range's televisions
author it, so a check that reads one of them stands a seat's body before its
screen first.

The arena is the live gameplay store. `WorldServer.Definition` holds declarations
and seeds; use `ExportDefinition()` only at an explicit snapshot/edit boundary.
Runtime value readers use `WorldStateReader` bound to the live arena, and
publication carries journal changes without rebuilding document rows. A
client-side sink never holds the server's bound document: it adopts each
delivery through `WorldDocumentStateView.Adopt`, which binds every state-bound
value to the cells that sink was delivered. Rules,
bound addon batches and host cell commands share the grant-checked transaction.
Every untrusted read and delivery checks `WorldStateDisclosure` again; caching
a bound address never caches permission. Responses, deals and tenure are
placement projections. Checkpoints snapshot arena columns directly.

`WorldDisclosureImages` can carry an audience's projection across a holding-only
placement change. The definition records the preceding source and the changed
ordinals. The recipient still has to pass the live row checks, and a projected
placement section is recomposed when its restricted inputs can affect the result.
Placement identity reuses each unchanged row's canonical digest.

A row's image for an audience is read from the store and the audience's mask
alone (`WorldDisclosureImages.Pass`, over the one walk
`WorldStateDisclosure.VisitRow`), through a key only
`WorldDisclosureImages.Audience` makes for a view, and
`WorldDisclosureImages.Reading` is the one door that asks an audience for a
kept mask
([the image invariant](../../../../docs/plans/disclosure.md#5-a-delta-is-a-difference-of-views-owned-by-the-stream)).
A steady tick takes a row's digest and builds no image. Inside an open journal
scope the table reads the store as it stands and keeps nothing
(`WorldDisclosureImages.Settled`): a new kept reading owes that guard. A new
input to whether a cell is readable owes a witness in `Reading`, and a new
field on a stored cell owes a line in `StateArena.WriteCell`, which
`DisclosureImageLawTests` checks against what a recipient is handed.
