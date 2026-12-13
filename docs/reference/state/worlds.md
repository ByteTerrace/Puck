# State in Puck.World

Puck.World is the largest host of the state engine. A world document declares
its state and rules, the authoritative server evaluates them over an arena
every tick, and clients receive what changed. This article follows that path
end to end: how a world declares state, which world-only facts and effects the
server registers, how a rule's write reaches everyone else, how search and the
console fit in, and how you verify a change. It's for world authors who want to
know what their `state` section does at run time, and for developers working
in `Puck.World.Server` and `Puck.World.Schema`.

## How a tick moves state

A tick takes input, runs the rules over the arena, publishes what moved into
the installed document, and delivers it to clients.

```mermaid
flowchart LR
    A["Queued input:<br/>submissions and intents"] --> B["Mutations drain<br/>at the tick boundary"]
    B --> C["Bodies advance;<br/>events collected"]
    C --> D["Rules, groups, and<br/>interactions fire over the arena"]
    D --> E["PublishArena installs<br/>the rows that moved"]
    E --> F["Search jobs step;<br/>a landing installs"]
    F --> G["Delivery to clients"]
```

1. Console commands, addon writes, and peer submissions queue in the ordered
   domain and drain in order at the start of the step. Each one runs through
   the ordinary mutation pipeline: admission, composition, whole-document
   validation, capacity checks, and the journal.
2. Bodies advance and the step collects this tick's events, so a rule that
   reads a region's occupancy sees the settled positions.
3. `WorldRuleHost.EvaluateWorldRules` evaluates the ungrouped rules in document
   order, then the rule groups, then the interactions, all over the server's
   `StateArena`. Each firing is its own journal scope.
4. `WorldServer.PublishArena` installs the rows whose version moved into the
   installed document and settles every consumer that keeps a copy.
5. The search jobs advance over the settled position. A finished job's outputs
   install through the same mutation pipeline as a console write.
6. A tick that moved anything delivers once to the connected clients.

The rest of the article explains each of those steps.

## Declare state in a world

A world's `state` section is where rows, topologies, records, and pools live.
The fragment below is a complete world that compiles and validates. It carries
the running example: an Int slot `coins`, a keyed row `pieceCell` over a board
topology, an ordered pile `hand`, and a `units` pool whose record has an `hp`
field.

```puck
schema: "puck.world.definition.v1"
documentId: "parlor-state"

state {
  lattices [
    grid(name: "table", origin: [0, 0, 0], cellSize: 1, width: 4, depth: 4, wrap: None)
  ]

  record Unit {
    hp: Int bounds(0..20) = 10
  }
  pool units of Unit capacity(4) = [{ hp: 10 }]

  world {
    slot coins = 3 bounds(0..99)

    row {
      name: "board"
      kind: "Int"
      domain: cellsOf(topology: table)
    }

    table pieceCell bounds(-1..15) {
      knight = 0
      rook = 5
    }

    table cards capacity(3) {
      ace = 0
      king = 1
      queen = 2
    }

    pile hand of cards capacity(3) {
      ace
      king
    }
  }
}

rule "pay-for-a-card" {
  when coins >= 3
  mode: Edge
  coins = coins - 3
}
```

`.puck` compiles to the world's JSON document, which is the wire form every
shipped world stores. The declaration forms (`slot`, `table`, `pile`, `grid`,
`row`, `record`, `pool`) and every field they accept are described in the
[world schema guide](../../../src/Puck.World.Schema/README.md#the-state-documentgenre-neutral-game-state-one-cell-substrate)
and the generated [world vocabulary](../world-vocabulary.md). What the rows
mean is covered by [Rows, cells, and values](data-model.md) and
[Records, pools, and handles](records-and-pools.md).

### Lanes

The state section has three **lanes**, and each row belongs to one of them:

| Lane | Declared in | Holds |
|---|---|---|
| Document | `state.world` | The world's own rows. They're addressable by name (`state:<name>`) and mutable through `world.row.set` and `world.state.cell.set`. |
| Participant | `state.body` | Per-body counters and timers, compiled into each body's bounded arrays. They're ephemeral: they belong to the body. |
| Identity | `state.identity` | Per-body counters and timers synchronized with the owned identity's own document, so they persist with the player. |

The participant and identity lanes together may declare at most 128 slots
(`StateCapacity.MaxBodySlots`), because the server allocates fixed arrays of
that length for every body. The catalog records each row's lane, and a
processor resolves `(lane, name)` once to a handle.

### World rows and rules

`WorldStateRow` is the engine's `StateRow` plus the traits only a world reads:

- `gatesDrive` marks a keyed row whose cell for each body (keyed by the body's
  0-based entity index) is checked every tick before that body's drive or
  action intents are admitted. A nonzero cell refuses them until it reads zero
  again.
- `field` marks a row over its named physical field topology, served by the physics
  host (see [Rows the server owns](#rows-the-server-owns)).
- `verdict` and `witness` mark the rows a `.puck` `test` block lowers to. Only a
  rule's own effect may write them.

`WorldRule` is the engine's `Rule` plus an optional `decision`. Both wrappers
forward the base record's constructor fields, so a world row or rule carries
everything the engine's own type does and the engine evaluates it the same way.

## The world's registered families

Puck.World extends the rule compiler the way any host does (see
[Host and extend the state engine](hosting.md)):

- **`WorldFactsVocabulary.Instance`** is the `RuleVocabulary` every world
  compile shares. Its operand family answers the reserved world channels:
  `$population`, `$physics:quiescent` (optionally scoped to a keyed placement
  roster or a replay scope's stable bodies), `$region:`, `$influence:`, `$machine:`,
  `$argmax:`, `$argmin:`, `$distance:`, `$los:`, `$upright:`, `$fact:`,
  `$bodyPosition:`, `$kinematics:`, `$engaged:`, `$bodyState:`, `$identity:`, `$record:`, `$recordFind:`, `$recordCount:`, `$recordFree:`, `$inGroup:`, `$bodyIndex:`, `$nav:`, `$producer:`, `$carry:`, `$parked:`, `$link:`, `$channel:`, `$pointer:`, `$nearest:`,
  `$clock:`, `$curvePoint:`, `$curveDirection:`, `$curveLength:`, `$curveStation:`, `$board:cellOf:`, and the seated-seat reads `$board:engaged:`,
  `$board:pointer:` and `$board:side:` (a seat at an engageable tabletop, the
  [Schema README](../../../src/Puck.World.Schema/README.md#discrete-boards-cards-and-turns)).
  `principal(<body>)` answers text, the principal a body stands for as the
  token a row's audience names it by (`seat1`, or a peer's), or the empty text
  when no body answers. Only a text copy reads it: a game writes a chair's
  holder (`principal(chair, <board>, <side>)`, the standard tabletop context's
  `chairPrincipal`) into the audience row (`readersFrom`) of the hand that
  chair plays, so the hand reads to whoever sits there. It rests for a literal
  body or a chair's holder, waking when someone sits down, stands up or takes
  the body.
  `bodyState(each, fuel)` reads one of a
  body's action-state slots (declared in `state.body` or `state.identity`, the
  slots a kit's `compareState` and a hold's `spend` use) as the body's step
  left it this tick: a counter's value, or a timer's remaining seconds. A slot
  the world does not declare is refused with
  `WorldRuleRefusal.BodyStateMalformed`. A look's render lane reads the same
  slot of the body wearing it as `bodyState($body, fuel)`, from the value each
  snapshot entry carries. `bodyPosition(each, y)` reads one world axis (`x`,
  `y` or `z`) of the body's live position in metres, as fixed point, and `0`
  for a reference resolving to no live body; any other axis is refused with
  `WorldRuleRefusal.BodyPositionMalformed`. A gate over it with a `pose`
  effect recovers a body that falls out of the world, as the debug valley's
  `fall-recovery` rule does over the standard's depths
  (`worlds/standard/recovery.puck`), choosing the spawn by where the body fell.
  `curvePoint(road, y, d)` reads one world axis of the point a `curves` row
  reaches `d` metres along it, `curveDirection(road, x, d)` one axis of the
  unit tangent there, `curveLength(road)` the row's whole length, and
  `curveStation(road, 3)` the distance at which it passes its authored point or
  knot number 3 (counted from 0, fixed when the rule compiles), so a rule can
  time what it does by the places the curve was authored through, each in
  fixed point through the row's one compiled form, the sampler the camera
  `path` op and the producer's `curve` target read. The distance is any
  fixed-point expression, measured along the three-dimensional curve, and comes
  last because only a channel's final argument may be an expression; outside
  `[0, curveLength(road)]` it clamps to an open curve's ends and wraps round a
  closed one. The curve is named by its row name and resolved when the rule
  compiles; an unknown row, a row that does not compile, an axis other than
  `x`, `y` or `z`, or a missing distance is refused with
  `WorldRuleRefusal.CurveMalformed`.
  `kinematics(each, stepUps)` reads one of the witnesses the body's own
  contact phase keeps (`WorldKinematicsWitness`, named as
  `WorldKinematicsVocabulary` spells them): a count as an integer, a time in
  seconds or a length in metres as fixed point, `0` for no live body; any other
  name is refused with `WorldRuleRefusal.KinematicsMalformed`. The current
  runs (`airborne`, `stuck`) and the latest `depth` say what the last step
  left, the rest are totals and high-water marks over the body's life; the
  witness rides the body's motion section, so a checkpoint carries it and a
  refused sweep restores it. `worlds/debug/tree-walk-tests.puck` latches them
  as a route walks the gallery tree.
  `engaged(each, 0)` reads `1` while the body's participant holds a control
  application onto screen 0, captured or mirrored, and `0` otherwise or for no
  live body; a screen index the document declares no screen at is refused with
  `WorldRuleRefusal.EngagedMalformed`. The gallery's toybox rules
  (`toybox-cartridge-<station>` in `worlds/gallery/building/rentals.puck`) read
  it to swap the cartridge a player holds into the console they engage.
  `forEach: strikes()` sweeps the tick's strike meetings: a kit action's
  `strike(name:, radius:, from:, to:, activeSeconds:, startupSeconds:, arc:,
  yawDegrees:, curve:)` effect starts a strike the body holds (one at a time, a
  new one replacing it), and the authority's strike stage, after the bodies'
  step and before the rules, reports where each strike's sphere first meets
  another body, rigid props included, each body once and every body in its reach
  ([strikes](../physics.md#strikes)). A rigid body whose kit authors a `strike`
  is a striker too while it flies faster than that strike's speed: a prop thrown
  or knocked flying meets bodies as its strike's name, its thrower the striker.
  Every meeting of a tick is taken against
  the poses before any rule writes, so two bodies striking each other in one
  tick both report, and the sweep binds them in the order striking body, strike
  name, struck body. `strike(each, striker)` and `strike(each, struck)` read the
  two bodies' indices (the striker of a thrown prop's meeting is its thrower, or
  the prop itself when nothing threw it), `strike(each, body)` the body that met
  (the striker for a kit's strike, the prop for a thrown one), `strike(each, tick)` the tick, `strike(each, time)` the
  fraction of it at the first touch, `strike(each, angle)` the signed degrees
  from the struck body's facing to where it was met (0 from the front, positive
  from its left, 180 from behind), `strike(each, speed)` the strike's speed
  relative to the struck body in metres a second, and `strike(each, name, jab)`
  `1` when the meeting's strike is named `jab` (a name no kit's action starts and
  no rigid kit flies with is refused). Inside the sweep, `strike:striker`,
  `strike:struck` and `strike:body` are body references (`applyRigidImpulse(key:
  strike:struck, headingKey: strike:striker, …)` throws a struck prop along the
  striker's facing, and the striker is the prop's thrower while it flies), and an
  effect's `key: strike(each, struck)` names the body as `bodyIndex` does (a
  `planarImpulse` pushing the struck body; its `headingKey: strike(each, striker)`
  turns the push by the striker's facing in place of the struck body's own, so a
  hit pushes away from the striker whichever way the struck body faces). A misspelt read, reference or sweep
  is refused with `WorldRuleRefusal.StrikeMalformed`; `worlds/debug/labs/strikes.puck`
  proves each.
  `fired(each, guard, tick)` and `fired(each, guard, time)` read when the press
  action the body's kit binds to the channel `guard` last fired: the authority
  tick, and the fraction of that tick at the press's judged time inside it
  ([input](../input.md#when-a-press-acts)), in the coordinates `strike(each, tick)`
  and `strike(each, time)` read a meeting in. A rule grades a timed press against a
  meeting by subtracting one from the other, in ticks:
  `(strike(each, tick) - fired(strike, struck, guard, tick)) + (strike(each, time) -
  fired(strike, struck, guard, time))` is how long before the contact the struck
  body's guard fired. The firing rides the body's action section, so checkpoints,
  replays, rewinds and a client's prediction of its own body carry it. A body whose
  action has not fired, or no live body, reads tick `-1` and time `0`; a channel
  the document does not declare is refused with `WorldRuleRefusal.FiredMalformed`.
  The standard's fighting kit grades its guard this way
  (`worlds/standard/fighting/`, proven in `worlds/debug/labs/fighting-kit.puck`).
  Its key family answers `$pair:`. Its effect arms cover body motion and
  impulses (`setVerticalVelocity`, `scaleVerticalVelocity`, `planarImpulse`,
  `applyRigidImpulse`), carrying (`carryBody(key:, targetKey:)` picks a body up
  by the relationship `body.carry` begins, a walker as well as a rigid prop, and
  `releaseCarried(key:, launch:, launchSeconds:)` lets it go and launches it in
  one operation: the carrier's velocity plus `launch` in the carrier's frame, a
  walker's planar part riding as an overlay for `launchSeconds`, with no launch
  the plain release; either refuses whole with
  `WorldRuleEffectRefusal.CarryRefused`, so a refused throw leaves the body held),
  `startTimer`, `designate`, `emitCue`,
  `pose` and `poseCell`, `paintField`, placement and HUD panel upserts and
  removals, `editState`, `setIdentityFact`, `setBodyState`, `holdProducer` and
  `releaseProducer`, and `save`. `editState(key: $each, state: lampWarmth, value:
  0.4)` writes a numeric row's cell (its slot, or `cell:`) as an edit by the
  principal that drives the named body, not as the world's own write: the
  authority's grants judge it as that principal's (a guest needs a Mutate over
  `section:State` narrowed to `UpsertStateCell` and an Edit over the row),
  `world.undo` by that principal takes it back, and a refused edit leaves the
  cell as it stood. The standard look tool (`lookTuning`) nudges a world's look
  values with it. `holdProducer(key: $each)` stands the named
  body's producer down until `releaseProducer(key: $each)`, and
  `producer(each, held|possessed|down)` reads why it stands down
  ([the schema reference](../../../src/Puck.World.Schema/README.md#a-producer-stands-down-holds-and-possession)).
  `carry(each, carrying)` and `carry(each, carriedBy)` read the carry itself
  (`carryBody`, `releaseCarried`, `body.carry`): the index of the body the named
  body carries, or of the body carrying it, and `-1` for none or no live body,
  from the firing that changes it onward, so a rule reads who holds what rather
  than keeping it in a register; a kit's gate reads the same relationship as the
  `Carrying` and `Carried` facts. `setBodyState(key:
  0, state: "suit", expression: 1 - bodyState(body, 0, suit))` writes a
  `state.body` Counter of the body it names, the register a kit's own
  `setState` writes; the register crosses to another world with the body, and
  a kit's action refuses the effect by name. An inhabited placement's body is
  named by the placement, since the census decides its slot: a read spells
  `bodyState(placement, lamp, suit)` and an effect's key
  `bodyIndex(placement, lamp)` (any body reference read through `bodyIndex`,
  compiled as the expression key of that one read in
  `WorldFactsCompileContext.ResolveBodyAddress`), which reads -1 while the
  placement has no inhabitant, so a rule gates its write on
  `bodyIndex(placement, lamp) >= 0`.
  The body-motion effects —
  `setVerticalVelocity`, `scaleVerticalVelocity`, `planarImpulse`, `timedMove` and
  `designate` — are one operation in a kit's action and in a rule: a kit's
  action acts on its own body, and a rule names the body with `key`
  (`WorldBodyEffects` is the one check both scopes lower through). A rule's
  `designate` fills the register with a body (`kind: Body`, `targetKey`), clears
  it (`kind: Clear`), or fills it with a world point (`kind: Point`): the same
  point designation `body.designate <register> at:x,y,z` makes, through
  `WorldDocument.ApplyDesignationCore`, which a producer program's `designated`
  or `navigated` target walks to. The point is a literal `position`, a
  `placement`'s document position read when the rule fires (plus `position` or
  the expressions as an offset), or the fixed-point expressions `pointX`,
  `pointY` and `pointZ` evaluated when it fires (`bodyPosition(…)` and state
  rows make a point from live state). Its predicate arms `held`, `now`,
  `recently`, and `timerElapsed` belong to body programs; a rule that uses one
  is refused with `RuleRefusal.PredicateKindInadmissible`. `pose` and
  `poseCell` teleport: the client snaps the body, its contact state is
  dropped, and it arrives at rest unless the effect authors
  `keepVelocity: true`, which carries its velocity through the jump in world
  axes. Every arrival (a rule's pose, a console pose, a spawn-point pose, a
  reconnect, a transfer's set-down and a board's refusal) goes through one door
  (`WorldPopulation.PoseArrival`), which also restarts the body's motion and
  steering cadences and drops what its producer and navigation held where it
  was, so a body set down somewhere behaves as one admitted there; a portal's
  mapped arrival then sets the velocity it carried. A `poseCell` teleport stands the body at `rollDegrees`,
  `pitchDegrees` (a creation authored on its edge, a playing card, lies flat at
  90 or -90) and optional `yawDegrees` (relative to the pose's `frame` or the
  anchored topology's yaw; omitted keeps the body's own yaw); a body keeps a
  pitch only under a motion program that runs `ResolveDriveFrame`, within its
  kit's `turn.maxPitch`, or as a rigid body. `poseCell(…, glide: true)` instead moves the body as continuous
  motion, keeping its attitude, velocity and contact state, so a client
  interpolates it; a rule that steps a body along a topology every tick (the
  debug world's lift car) glides it.
- **`WorldFactsCompileContext`** is the derived compile context. It carries the
  world definition, resolves body references, anchors topologies in a
  placement's frame, and prices reads that scan the population at its capacity.
- **`IWorldFacts`** is the facet. Every world operand derives from
  `OperandFact<IWorldFacts>` and every world effect from
  `EffectFact<IWorldFacts>`, so a rule that reads a body names `IWorldFacts` in
  its needs.
- **`CompiledWorldFactsRule`** extends `CompiledRule` with a decision or an
  interaction, and overrides `CollectReads`, `CollectWrites`, and
  `CostBreakdown` so every analysis sees them.

`WorldJsonVocabulary.Extend` installs the registered arms, and the
`WorldFieldTopology` case of `LatticeTopology`, into the document serializer.

## The rule host

`WorldRuleHost` is the server's rule host. It implements `IStateReader`,
`IEffectHost`, `IArenaTransformHost`, `IArenaUndoHost`, `IRuleOwner`,
`IRuleRefusalSink`, and `IWorldFacts`, and it holds one `RuleEvaluator`, a latch
for rules, and a separate latch for interactions.

Every compiled rule, group trigger, and decision is admitted against this host
once, when the rules are installed. Each gameplay batch also checks the live
Edit grants at commit. As an
`IRuleOwner`, the host claims interactions and decisions and runs each
evaluation back through `RuleEvaluator.EvaluateOnce`, binding pool carriers into
lexical instance registers for the duration. As an `IRuleRefusalSink`, it
narrates the first refusal of each category on the `world.rule` channel;
`world.rule.failures` reads the exact running counts.

## Where a rule's write lands

During rule evaluation, every state effect writes the arena inside its own
firing's journal scope, and every rule reads through the same arena. One
firing is committed on success and rewound on the first refusal. Effects that
leave the arena come in two kinds:

- A **transactional arm** (`EffectNeeds.Transactional`), such as a placement or
  HUD panel upsert or removal, composes with the firing's other document rows
  into one `WorldMutation.Batch`. `WorldDocument.TryPrepareMutation` runs every
  gate that can refuse it while the firing can still rewind, and
  `WorldDocument.CommitInstall` installs it after the commit and refuses nothing.
- A **delivered arm** (`EffectNeeds.Irreversible` alone), such as a cue, a pose,
  a body motion, a rigid impulse, a field paint, or a save, is preflighted before
  the commit and fired after it. A failed delivery is counted and undoes
  nothing.

The firing sequence and each arm's promise are explained in
[Rules and firing](rules.md).

### Publication

The arena is the live gameplay store. `StateReader` reads its columns;
`WorldStateReader` binds the world projection to that same store. A definition
holds declarations and seeds. `WorldServer.ExportDefinition()` materializes
cells only at an explicit export or edit boundary.

`WorldServer.PublishArena` reads the journal's changed-row flags, publishes
committed changes to snapshot mirrors,
marks delivery pending, and calls `WorldDocument.ReconcileStateConsumers`.
Bound document values read the arena, so a state write does not serialize and
rehydrate the definition each tick. Responses, deals and contribution tenure
install placement projections rather than placement mutations. Tenure
deadlines live in `contributionTenure` state.

`ReconcileStateConsumers` is the same routine a value mutation ends in. It
brings every consumer that keeps its own copy of a state value up to date: the
grant table's drive gates, the field lattice's input, each body's scale, and
the cell-driven inhabit counts. A new consumer belongs there too, so it doesn't
depend on where a value came from. For the reasoning, see decision D4a in
State and the authoring language: decisions.

Row versions also drive the rule scheduler: a rule whose read rows haven't
moved keeps its closed verdict (see
[Rule analysis, scheduling, and work budgets](analysis.md)).

### Delivery to clients

A tick that moved anything delivers once. A value-only change delivers through
`DeliverState`; a change to a row's shape delivers through `DeliverDefinition`.
What a peer receives depends on the **disclosure tier** its admission entry
grants:

| Tier | What the peer receives |
|---|---|
| `replica` | Declarations with disclosed state, followed by recipient-checked arena changes. |
| `presentation` (the default) | A projection document with no `state` section. Every `state.<row>` binding is resolved to its value by the authority, and state observations are composed per recipient through `WorldStateDisclosure`, so a hidden cell or zone isn't sent to a reader its visibility doesn't admit. A placement dealt from a hidden cell crosses as the deal would deal it from the reader's own rows: the template's own prototype for a hidden variant, nothing for a hidden dealt cell. A placement whose `respond` conditions read a hidden cell shows the first entry that holds over what the reader may read (its own cells and the field lattice), or its authored prototype. The observations become plain state rows in the document a remote client rebuilds. |
| `frames` | No document at all. |

The [world schema guide](../../../src/Puck.World.Schema/README.md#the-egress-documentswhat-leaves-an-authority)
owns the projection's exact member list.

## Rows the server owns

A row carrying the physical `field` trait is **host-owned**: the arena holds its
descriptor and no cells, its named region's physics field lattice serves its values through
`IWorldFacts.TryReadHostOwnedCell` and `TryReadHostOwnedSlot`, and no rule
writes it directly (a `paintField` effect goes through the host). Literal and
computed cell keys both read the live lattice, bounded by that region's cell
count. Puck.World derives the mark when it builds the state section; it has
no wire form.

Because the arena stores nothing for these rows, the arena's hash skips them.
The server folds them into the world hash as a separate component,
`HostOwnedRows`, through the field lattice's own `AppendStateHash`, and the
state export writes them under `fields`, with region and field identities.

## Records, pools, and carriers

A world keeps its pool declarations and their snapshots in `state`. The rows a
pool generates are runtime storage: they're never authored, named by a rule, or
serialized as ordinary rows.

### Carriers

An interaction binds a pool instance to a body through `properties.carriers`.
A carrier names a pool, an enum field of its record, and one binding per enum
member: a named single-inhabitant placement, a zero-based local seat, or neither
for an explicitly detached instance. The validator enforces these rules:

- Every enum member has one binding. A missing or duplicate binding is refused,
  and so is a binding that names both a placement and a seat.
- The field is an enum field with no advance trait.
- A seat is one of the world's local seats, and a placement declares a single
  inhabitant.
- A pool that takes part in a body interaction has one carrier declaration.

The paddleball world carries its ball and paddles this way:

```puck
properties {
  names []
  carriers [
    { pool: paddleballBalls, field: body, bindings [{ member: Detached }, { member: Ball, placement: paddleballBall }] }
    { pool: paddleballPaddles, field: body, bindings [{ member: Detached }, { member: East, placement: paddleballPaddleEast }, { member: West, placement: paddleballPaddleWest }] }
  ]
}
```

This fragment assumes the `paddleballBalls` and `paddleballPaddles` pools and their enum
fields from `experimental/src/Puck.World/Assets/worlds/games/paddleball.puck`.

The field and mapping compile once, and live reads use ordinals. A placement
binding follows the population's current body assignment, so a physical body
index never enters pool state. Several instances may share one body; each is a
separate interaction participant with its own evaluation budget. Interaction
geometry uses the carried bodies, while `left.field` and `right.field` address
the instances' records. Releasing an instance removes its carrier, and
reclaiming the slot resolves the new lifetime's own field value.

### Owned identity records

An owned identity holds a record store: every pool and pair pool its own
document declares, at any capacity. `identity.travel` gives a pool its travel
class; a pool it does not name stays home:

```puck
identity {
  id: "traveller"
  name: "Traveller"
  color: "#FFFFFF"
  moveSpeedState: moveSpeed
  turnSpeedState: turnSpeed
  travel [{ pool: marks, class: Crossing }]
}

state {
  record Note { text: Text = "" }
  record Mark { kind: Int bounds(0..255) = 0 }
  pool notes of Note capacity(512)
  pool marks of Mark capacity(256)
}
```

A `Home` pool (the menu's notes) stays with the account: a world on the
account's host writes it through the owned identity a seat drives under, and no
projection carries it. A `Crossing` pool (marks, items, quest progress) travels
in the identity's projection to every world it enters, with the pair pools that
join two crossing pools and the declarations they depend on
(`WorldIdentityRecords.Select`); its owner adopts what a colocated traveller
carried home. The standard's template, `worlds/standard/identity.puck`, is the
worked store.

An instance is named by its pool, slot and generation: a claim takes the lowest
free slot, a release advances the slot's generation, and a reference to a
released lifetime reads absent, so the arena's append-only key table never grows
with what players make. A world's rules write the store with
`claimIdentityRecord`, `claimIdentityPair`, `setIdentityRecord` and
`releaseIdentityRecord` (`WorldIdentityRecordEffect`). Each lands in a stage
over the addressed body's identity (`WorldIdentityStage`), which the firing's
journal rewinds and its commit installs through the account's one door,
`WorldOwnedWorlds.TryCommit`, under the writer the executing world's package
names (`WorldIdentityWriter`): a package writes a shared pool or one it
qualifies with its own name (`<package>$<pool>`), never another package's or a
name the template lists in `identity.homeScoped`. A field's expression is read
in fixed point, so a Fixed field keeps its fraction and an Int field refuses a
value with one. `WorldIdentity.TryReadRecord` and `CountRecords` read the store
as it stands.

A rule reads the store of the identity a body drives under through four reserved
channels, one operand (`IdentityRecordOperand`):

| Spelling | Reads |
|---|---|
| `record(body, 0, marks, $each, x)`, `record(each, marks, 0, world, debug)` | a field of the live instance in a slot, a literal or `$each` (the swept key read as a slot index), a text field compared with the trailing text |
| `recordFind(each, quests, quest, lanternLit, step)` | a field of the lowest live instance whose key field holds the literal, or its slot (`-1` for none) with no field named |
| `recordCount(each, quests)`, `recordCount(each, quests, status, 2)` | the live instances, or those whose key field holds the literal |
| `recordFree(each, questShares)` | the slot the next claim takes, or `-1` |

A field reads in fixed point: an integer as itself, a fixed-point value exactly,
a flag as `0` or `1`, and a text field compared with the trailing text as `1`
or `0`. A field read is absent for a body under no identity, an empty slot, or a
pool or field the store does not hold, so a rule writes `?? 0` where it wants a
number; a count of nothing reads `0`. A match's literal is read as the key
field's own kind, so a text field matches text and an integer field a number
(`WorldIdentityRecordLiteral`). The standard's marks (`worlds/standard/marks.puck`)
read a character's marks with `record`, and its quests read theirs with
`recordFind`. A pool and its fields live on the identity's document, which a
world's compile cannot read, so they are checked as names when the rule compiles
and against the store when it runs. A field read is priced at 16 units; a read
that walks a pool's live instances (a match, a filtered count, the free slot) at
`WorldIdentityRecords.StoreWalkWork`, the bound the record effects use. The host
versions each read for a literal body or the one `$each` binds by
the identity the body drives under and that identity's revision
(`WorldRuleHost`'s identity source), which every installed stage and fact
write moves, so a rule judged by change wakes when a record it reads moves, the
firing that wrote it included. A record effect's text field can also hold the id
of the identity another body drives under (`{ field: "recipient", identityOf:
$each }`), which is how a sharer's journal names who a quest went to.

`inGroup(each, fellowship)` reads `1` while the principal holding a body (a
local seat's, a remote participant's) holds a membership row in a group of the
world's `groups` section (`GroupMemberOperand`), versioned by the group's row
and the live bodies. `bodyIndex(each)` reads the index a body reference names,
so a rule compares two bodies (`bodyIndex(each) != sharer.from`).

The standard's quests (`worlds/standard/quests.puck`) are written over these
reads: a quest is a record in the character's `quests` pool, a chain a list of
parts each open to a character who finished the part before it, and a share
offers a chain to a group's members, each joining at the farthest part it
qualifies for, with the sharer's `questShares` pool recording who accepted,
completed or did not qualify.

A replay reads the account as it stood when the replay began:
`WorldReplayProbe` swaps its authority onto a copy of the account taken at its
start (`WorldOwnedWorlds.CreateReplayCopy`) for the replay and back after, so a
rule that read a record the recording later wrote reads it as the recording did.
A traveller arriving in another world, of this process or another, lands as the
projection its commit carried, never bound to the account's owned identity
(`WorldTransferEscrow.ArrivingProfile`): a seat that stayed home may hold that
identity, and a destination's write to it would reach home's state at a tick home
recorded no input for. What the destination writes rides the projection and
reaches the owned identity only through home's adoption when the traveller comes
back, so a destination's rules read a traveller's crossing pools, never its home
pools. A re-drive of a recorded home adoption or seat switch binds through one
door (`WorldTransferEscrow.TryBindReplayed`), and the identity it binds projects
exactly what the tape recorded (`WorldIdentity.TryCarryExactly`), or the door
refuses: a saved tape is verified over a copy taken when it is verified, which
holds what the account gained after the recording, and none of that may reach
the re-drive. Which object it binds decides only who shares it: over a replay's
account copy the copy's own identity, which every seat under the id shares as
live; over a live account one detached identity per id. Where the account's
identity differed from the tape before the binding, the door narrates the
drift (`WorldReplaySnapshot.ReportAdoptionDrift`).

None of a world's other rows travel, so unselected state stays private to the
world that owns it. A world's image never holds an owned identity: the account
is an identity's only truth, so a restore, a history seek or a replay never
rolls a character back.

## Search in a world

A world's `search` section declares jobs (`WorldSearchSection`,
`WorldSearchRow`, and the `WorldSearchShape` cases). `WorldSearchCompilation`
turns each row into a `SearchPlan`: it reads the document's placements and
topologies to fill in what a row leaves implicit (a job over a tabletop board
takes its `turn`, `verdict`, and accepting value from the board binding), prices
the job, compiles its score, and scopes its judge with `JudgeRules`. The search
runtime and what a job produces are covered in [Search](search.md).

`WorldServer` rebuilds its `ArenaSearch` with the rules on every install. Each
job's judge is a `RuleArenaSearchJudge` over an `ArenaSearchEffectHost` on the
server's own arena, admitted at install. Jobs step right after the rules and the
board enforcement pass, so a job judges the position this tick's rules settled.

When a job lands, the server translates its `ArenaSearchWrite`s into ordinary
mutations under the `World` principal. `ArenaSearchWrite.Cell` becomes a
`WorldMutation.UpsertStateCell`, and `ArenaSearchWrite.ClearBoard` becomes a
board-clear state transform. Several writes fold into one `WorldMutation.Batch`.
They install through the same validated pipeline as a console write and deliver
with the same tick.

### The chess opponent

A game station's holodeck chess ([`worlds/standard/games/chess/station.puck`](../../../worlds/standard/games/chess/station.puck), over the rules library
[`worlds/standard/games/chess/rules.puck`](../../../worlds/standard/games/chess/rules.puck),
[notes](../../../worlds/gallery/game-station.md)) plays the side whose chair stands empty, Black against a person in the near chair. Each station's `chessComputerSide` slot (`chessComputerSide0` for the first) chooses the computer's side from the console:

```text
world.state.cell.set chessComputerSide0 $value 0
```

Use `0` for an opponent playing White, `1` for Black, or `-1` to turn it off.
Here's how the opponent plays:

1. `chess-computer-enable` sets `chessComputerEnabled` only when it's the
   opponent's turn, the game has started, the physics is quiescent, the board
   has settled with no collisions, the last move was judged legal (or nothing
   moved), and the game hasn't reached the move-count or repetition draw limit.
2. `chess-computer-revision` bumps `chessComputerRevision` whenever a piece's
   square or code changes, waking only for the pieces that moved, and
   `chess-computer-revision-metadata` whenever the turn, castling rights, en
   passant square or draw counters do; the search runs only on a settled board.
3. The station's search job (`chessComputerSearch-<station>`) searches one ply.
   Its one shape is a `relocate` with `moves` (`chessMoves`): each piece kind's
   steps, jumps and slides for the side to move, so the job judges only the
   squares a piece could reach, a few dozen from the opening rather than all
   2,048 token and cell pairs. Its judge is the game's own legality rules;
   `chess-computer-evaluate` scores material, central occupation, and pawn
   progress only when `search(ply) > 0`.
4. `chess-computer-request` accepts the answer only when
   `chessComputerBestOf`'s `revision` equals `chessComputerRevision`, then the
   apply rules move the physical pieces with `poseCell`.
   Castling moves both pieces, en passant removes the right pawn, captured
   pieces are placed beside the board, and a promotion becomes a queen.

The opponent is a basic one. It searches one ply, so it doesn't anticipate the
reply, and it never considers underpromotion. A promoted pawn keeps its pawn
model; `pieceCode` carries its new queen identity.

## Read and change state from the console

Every verb below is an ordinary console command, so it's subject to the acting
principal's grants and can be scripted through stdin.

| Verb | What it does |
|---|---|
| `world.state [row] [key]` | Reads the live state section as the caller's visibility shows it: every row, one row and its cells, or one cell. A row naming an enum prints each value by its member's name. |
| `world.state.cell.set <row> <key> <value> [add]` | Upserts one cell of a declared row. A slot's key is `$value`. On a text row, everything after the key is the text. On a row naming an enum, the value may be a member's name. |
| `world.state.cell.remove <row> <key>` | Removes one cell from a declared row. |
| `world.state.transform <transform-json>` | Applies one atomic state transform, checking edit authority over every row it touches. |
| `world.state.act <phase-row> <sequence> <transform-json>` | Submits a phase-guarded state operation, refusing stale, ineligible, ready, or expired actions. |
| `world.state.observe` | Reads the state observations the calling principal may see. Hidden cells and identities are omitted. |
| `world.observe <principal>` | Composes the observations a named principal would see. The console may name anyone, to inspect another seat's disclosure; any other caller may name only itself. |
| `world.state.similar <row> <key> <table> [top]` | Ranks the cells of a vector row by similarity to a query vector, through the caller's visibility. |
| `world.state.hash [capture\|pose\|world\|authoritative]` | Reads a live deterministic state hash for one scope (see below). |
| `world.row.set state <row-json>` | Declares or re-declares a whole row. `world.row.remove` removes one. |
| `world.generate <row> [key ...]` | Redraws a draw site. |
| `player.state.cell.set <player> <row> <key> <value> [add]` | Upserts a cell at the authority where the player's body currently lives. |
| `player.state.cell.toggle <row> <key> <a> <b> [...]` | Cycles a cell through authored values for the acting seat. |
| `identity.facts [player]`, `identity.fact.set <key> <value> [player]` | Reads or writes the integer facts an owned identity carries. |
| `world.search` | Lists every search job's progress. |
| `world.rule.trace <rule> [evaluations]` | Captures a rule's next evaluations, from 1 to 256, and reads them back. |
| `world.rule.hazards [top]`, `world.budget.rules [top \| --why <rule> \| --spent [top]]`, `world.rule.failures` | Read the analyses described in [Rule analysis, scheduling, and work budgets](analysis.md) and the refusal counts. |
| `world.tables`, `world.patterns`, `world.topologies`, `world.topology`, `world.match` | Echo tables, compiled patterns, and topologies, and walk one word through a pattern. |
| `world.undo [n]`, `world.redo [n]` | Undoes the acting principal's own last n edits (source edits whose reload it submitted, and mutations it submitted) by replaying the journal without them (an undone set of a state cell replays as the write putting back what the cell held as it applied, where the replay lost it, such as a rule's runtime write; never a cell that moves with time), and redoes them in place until its next edit; the World's own entries are replayed, never undone, and a later edit by another principal on a row the step would change refuses it by name. Bindable, and any principal may run them: a step is admitted as submitting its edits again would be, and undoing a source edit also needs the operator. `world.status` reports the acting principal's `undo` and `redo` depths. |
| `world.history … [instance:<name>]` | Records a running world's recent past and travels through it: seek, step, branch, diff, and replay an edit earlier (see [below](#travel-through-recorded-time)). |

Read-backs land on stdout; refusals, mutation echoes and host log lines land on
stderr.

Every verb reads state as its caller may see it. The console reads the whole
document. A seat's own console, a bound input, an addon or a peer reads through
its visibility: `world.state`, `world.row state`, `world.tabletop` and
`world.hud.template` show only the cells the caller may read, and a direct read of
a withheld cell is refused by name, the same way whether the cell is withheld or
absent. `world.match` walks the caller's disclosed rows and dependencies through
the same pattern evaluator; its answer cannot reveal omitted membership. The evaluation
diagnostics (`world.rule.trace`, `world.rule.failures`, `world.search`,
`world.decisions`, `world.responses`, `world.rules`, `world.verdicts`) print values
the rules computed, so they answer the console alone. The local HUD is not filtered
yet: it draws the operator's view of the local screen. The owner ruled that a local
screen draws as its seats see the world, with the operator keeping the full view. The
[World guide](../../../src/Puck.World/README.md) covers running a world and
scripting it through stdin.

Similarity query lookup and candidate enumeration use that same disclosed view:
an existing hidden query key answers exactly like a missing key. `Omit` never
prints a withheld count. Arena byte totals and `world.state.hash` are operator
diagnostics because they can reveal changes in undisclosed state.
State summaries enumerate authored rows, as named lookups do; generated pool
storage remains internal.
Restricted readback always omits storage reservations and row cursor metadata,
including when no cell is currently hidden, so the formatting cannot distinguish
an empty hidden inventory from a nonempty one.

## Hashes, checkpoints, and replay

A whole-session tape is authority data. Its starting checkpoint includes hidden cells, and its inputs include the private words the authority needed to decide each recorded tick, including a firing that later refused. Only the authority or its operator may hold or export this file. Keep it with the authority's private state. A player or spectator replay must contain only the observations delivered to that recipient.

An authored `replays` row records and replays a selected scope while the rest of
the world continues. It names document rows, stable bodies and input principals,
its control row, duration, and a timed numeric input program. The first completed
drive derives a tape through the live mutation door; later drives restore only
its starting rows and bodies, feed the recorded inputs through the same doors,
and compare every resulting scope hash. State rows include their storage
continuation, and bodies include the population continuation codec's state.
Growing a selected keyed row does not invalidate its starting image: restoration
reinstalls the captured reservation through the full snapshot relayout path,
including an empty row captured with no explicit capacity. Unrelated rows keep
their live reservations and contents. A refused restore ends the drive; it never
leaves an active recording or replay waiting indefinitely.
Compiled row write sets and body-effect targets also select rule and interaction
edge latches and the progress of groups writing those rows or bodies; restoring
a table leaves other rules' continuations live. Body ownership includes nested
arms, literal body keys and compiled placement domains. Shared or unbounded live
body targets in a selected continuation are refused. A standalone level rule
carries no edge latch. A rule group must own its complete write set. Decision
continuations and undo groups require a wider boundary and are refused.
The scope's rules must use local facts: `physics(quiescent, "<scope>")` restricts
the resting census to that scope's bodies. The population-wide predicate cannot
prove that one table reproduced independently of another.
The derived tape is checkpointed and hashed with the authority. No expected
hashes or binary tapes are authored or committed.
Starting images are privately copied and their actual contents enter that hash.
Admission validates the exact declared row/body inventory, complete stored
columns, tape length, cursors and ordered addressed inputs before installing a
scoped continuation; an invalid tape is refused by scope name.

`replay.scope [<name> [capture|drive|cancel|reset]]` is operator read-back and
next-tick control. Its Int control row has `request`, `status`, `cursor`, and
`completed`: requests 4 capture once, 1 drive, and 2/3 cancel and restore; statuses
0 idle, 1 recording, 2 replaying, 3 recorded, 4 MATCH, -1 MISMATCH/refused (the scope still
holds its start) and -2 holding no start (a capture request returns it to 0).
The first mismatch names its relative tick and both hashes, without replacing
the original expectation. Idle detection and loop timing remain ordinary world
rules. The debug world holds no authored example since its chess table, whose idle demonstration was one, was
retired for the game station's holodeck chess. Field, vector, timed and pool rows require a wider continuation
boundary and are refused by this initial scope implementation.

`world.state.hash` reads one of four scopes:

| Scope | Covers |
|---|---|
| `capture` (default) | The population digest, then every authored `state.world` cell's live value and clock. It matches the hash in capture manifests. |
| `pose` | Every active body's pose, rigid residue, and carry relationship. |
| `world` | The arena's contents, the host-owned rows, the state declaration, and the topologies. |
| `authoritative` | Everything in `world` and `pose`, plus the rule and interaction latches, rule-group progress, decisions, board enforcement, body and identity action state, every body's simulation continuation (the checkpoint's field codecs: velocities, integration remainders, channel timers, carried input; rendered color and rig are excluded), navigation, flock perception, search progress, and scoped replay continuations. |

The authoritative scope is built from a fixed, ordered list of named components
(`WorldStateHashComposition`), so what a hash covers changes only by a
deliberate edit to that list. Rule scheduling caches are never part of any hash.

A checkpoint snapshots arena columns, admitted reservations and key names;
it does not rebuild gameplay state from exported document rows. Opaque machines
and native cores keep their own snapshot owners. Search progress rides through
`ArenaSearch.Capture`. The replay tape records each tick's intent submissions and
authority inputs, stamps the simulation rate in its header, and notes each pause or
resume of the rate lever. It reproduces the authoritative trajectory. A recording
armed before the world's first step starts from the document's boot image. One
armed later starts from a checkpoint taken at the arm, so it re-drives cleanly
from its first tick. That checkpoint leaves out the owned identity documents, so
a seat's identity travels as its projection. Mounted addon guests restart from
their pinned modules only after capture succeeds, so MCP can arm after boot
without claiming to checkpoint guest memory. A refused arm preserves them.
When a guest restart refuses or the live state is one no checkpoint can capture
(a stepped machine without checkpoint support, a coupled link or rewind
history, an engagement in flight, or an edit not yet applied),
`replay.record` refuses by name (`StartNotCheckpointable`). A matching replay proves the hashed
authoritative state; the document, the grant table, and the HUD are outside that
hash. The world-level rules for transfer,
determinism, and replay are in [Worlds and federation](../../overview.md),
and the tape format is in the
[server guide](../../../src/Puck.World.Server/README.md#deterministic-replay-worldreplaytapecs-worldreplaytapedrivecs-worldreplaysnapshotcs).

## Travel through recorded time

`world.history` keeps a bounded record of a running world's recent past and moves
that world through it. It is off until switched on. The forms that move the
timeline for a seat (`step`, `scrub`, `resume`, `branch`) are bindable, and the
build page binds them. Each one is checked when it runs, under the principal of
the seat that pressed it. That seat must hold `control` over the `history`
grant subject, either directly (`world.grant control history seat2`) or through
the `control all` grant every seat starts with. A seat without it is refused by
name (`seat2 cannot control history (no grant names it)`). `row` answers
anyone. Every other form answers the operator only, because it prints the
values the rules computed or administers the history.

| Form | What it does |
|---|---|
| `world.history on [<seconds> [<MiB>]]` | Starts recording a window reaching `<seconds>` behind the newest tick (60 unless named), with a keyframe every simulated second, within a memory ceiling (64 MiB unless named) that evicts earlier only when the window does not fit it. The next tick captures the first keyframe; a history already on takes the new window and ceiling. |
| `world.history off` | Stops recording and releases everything it held. |
| `world.history` or `world.history status` | Echoes the window (oldest and newest tick), the cursor, the keyframe spacing, the bytes held against the ceiling split into keyframes, input and branches, and the counted cost: ticks recorded, hash folds, keyframes captured, deferred and evicted, seeks, ticks re-simulated, and restores. |
| `world.history row` | Echoes what the scrubber row draws: the window, the cursor, the keyframe ticks (at most 32, sampled evenly) and each kept branch as a fork, from its fork tick to its head. |
| `world.history seek <tick>` | Moves the live world to any tick in the window, backward or forward, and proves the result against the authoritative hash recorded there. A seek behind the newest tick pauses the world. |
| `world.history step <±n>` | Seeks relative to the cursor. |
| `world.history scrub <0..1>` | Seeks to that fraction of the window: 0 is the oldest tick, 1 the newest, rounded to the nearest tick. |
| `world.history resume` | Continues live input from the cursor. The recorded future behind it is discarded when the next tick lands. |
| `world.history branch <name>` | Continues live input from the cursor and keeps the recorded future as a named branch instead of discarding it. |
| `world.history switch <name>` | Re-enters a kept branch. The live world moves to the branch's fork, and the future recorded after the fork is kept as a branch under the same name in its place. The branch's ticks are then re-simulated through the live world, each one checked against the hash the branch recorded. Switching twice returns to where the first switch started. |
| `world.history save <name> <tape>` | Writes a kept branch as a `.puckreplay` tape. The tape starts from the keyframe before the fork and carries the recorded ticks from there to the fork, then the branch's own ticks. It names its fork (`forked from 'world.history'` and how many ticks it copied from the timeline), and the verb reports the tape's re-drive verdict. `replay.verify <tape>` reads the same verdict from the file. |
| `world.history diff <a> <b> [--json]` | Re-simulates both ticks in an isolated copy and prints which bodies, cells, fields and hash components changed, with values. `--json` prints every change with exact raw values. |
| `world.history replay-edit <n>` | Takes the document edits made at the cursor, applies them `n` ticks earlier in an isolated copy, and reports the first tick the world would have diverged, with the diff there. |
| `world.history.drag` | The scrubber row's pointer, a held verb that the build page binds to the left mouse button. While it is held over the row, it seeks to the tick under the pressing seat's pointer, as `scrub` does. A press off the row does nothing. |

A seat that builds draws the window as a scrubber row along the lower edge of
its view, on the editor overlay. The bar is the window, each keyframe is a tick
on it, each kept branch is a fork raised above it, and the cursor is a taller
mark labelled with its tick. The row draws nothing that `world.history row`
does not echo, and the pointer reads the same rectangle the overlay draws.

The history records a full checkpoint (a keyframe) between an eighth of a
second and four seconds of simulation apart, and each tick's input and authoritative hash in between. A
seek restores the nearest keyframe at or before its target and re-simulates the
recorded input, so every tick it reaches is checked against the hash the live
run recorded; a disagreement is reported by tick and the verb fails. Machine
cores are outside the authoritative hash: a keyframe restores them exactly, along
with the memo that decides when a memory binding next writes to them, but a seek
does not compare them, and when the world has stepped a machine its verdict says
so.
Consecutive keyframes share every region that did not change, so a keyframe
costs what changed since the last one; the spacing balances that cost against
input bytes, and the oldest keyframe span is dropped when the budget fills. A tick that captures no keyframe
allocates nothing; `world.history status` echoes what the keyframes and the
input cost in the running world.

The history refuses by name what it cannot rewind: a seek while `replay.record`
captures the timeline or `replay.drive` holds it, while input typed since the
cursor's tick has not run, across a crossing, an arrival or a remote peer in the
window, and while a remote occupant, a transfer obligation or an engagement
depends on the timeline. A keyframe cannot be captured while an addon guest has
run or a screen operation has applied. A live neighbour linked through an
adjacency is re-read as it stands now, so seam contact with a neighbour that has
moved since shows up as a reported divergence. A session another world observes
this one through does not refuse: the restore cuts the session's stream, so its
viewer drops what the replaced timeline showed and draws the restored world only
under a fresh proof. A session opening or ending inside the window does refuse.

Each running world keeps its own history. Every form takes a trailing
`instance:<name>` that addresses another running world's history instead of the
console's own, and its answer carries the same tag
(`world.history on instance:shown`, then `world.history seek 120 instance:shown`).
A history is off until switched on and holds nothing while off; each one switched
on holds at most its own memory ceiling. `world.history.drag` takes no instance,
because the scrubber row a view draws is its own world's. The boot world's HUD can
show its history: the `history.cursor` binding reads the cursor
tick and gauges its place in the window, and `history.window` reads the
window's ends and gauges how far it has filled toward its length. The server guide's
[in-session history](../../../src/Puck.World.Server/README.md#in-session-history-worldhistorycs-worldreplaytapecapturecs)
section describes the mechanism.

## Verify world state behavior

Verify a change to world state behavior by running the real `Puck.World`
executable. The state canary scripts under
`experimental/tests/Puck.World.Canaries/` are quarantined and are not selected
by `puck canary`. They describe stdin checks of the executable's output.
State baselines record each game's canonical state export after a fixed input
sequence. For `.puck` `test` blocks, `puck test` runs scheduled worlds with verdict rows.
[Verify state changes](testing.md) explains when to use each one and how to
run it.

## Limitations

- Change deliveries follow commit and publication. Reads answer directly from
  the live arena, including the open transaction during speculation.
- A delivered arm can't be rolled back with its firing.
- A search judge can't read world-only facts, so a rule that needs one is left
  out of the judge or refuses the job.
- A rule writes an identity's records but reads none yet: a gate on a record
  waits for a record operand, and reads go through facts meanwhile.
- A projection carries only an identity's crossing pools.
- A `presentation` peer never receives the `state` section itself, only resolved
  values and the observations its visibility admits.

## Key types

| Type | Project | Purpose |
|---|---|---|
| `WorldStateSection`, `WorldStateRow` | `Puck.World.Schema` | The world's state section and its row type. |
| `WorldRule` | `Puck.World.Schema` | A world rule, with an optional decision. |
| `WorldFactsVocabulary`, `WorldFactsCompileContext`, `IWorldFacts` | `Puck.World.Schema` | The registered world families, compile context, and facet. |
| `CompiledWorldFactsRule` | `Puck.World.Schema` | A compiled rule carrying a decision or interaction. |
| `WorldPoolBodyCarrier`, `WorldPoolBodyBinding` | `Puck.World.Schema` | A pool's enum-to-body mapping. |
| `WorldIdentity`, `WorldIdentityRecords` | `Puck.World.Schema` | An owned identity and its selected records. |
| `WorldSearchSection`, `WorldSearchRow`, `WorldSearchShape`, `WorldSearchCompilation` | `Puck.World.Schema` | The `search` section and its planner. |
| `WorldStateDisclosure`, `WorldProjection` | `Puck.World.Schema` | What a peer below the replica tier may see. |
| `WorldRuleHost` | `Puck.World.Server` | The server's rule host. |
| `WorldServer` | `Puck.World.Server` | The tick, the arena, publication, and search. |
| `WorldStateHashComposition` | `Puck.World.Server` | The named, ordered hash components. |
| `WorldStateExport` | `Puck.World.Server` | The canonical state export used by baselines and schedules. |

## Next steps

- [Search](search.md): what a world's search jobs can do.
- [Rules and firing](rules.md): the firing sequence the world host takes part in.
- [Host and extend the state engine](hosting.md): the interfaces `WorldRuleHost`
  implements.

## See also

- [World schema guide](../../../src/Puck.World.Schema/README.md)
- [Server guide: rule effects land on the arena](../../../src/Puck.World.Server/README.md#rule-effects-land-on-the-arena-worldrulehostcs-worldserverarenacs-worldrulehostarmscs)
- [Worlds and federation](../../overview.md)
- [Capture and recording pipeline](../recording.md), for video capture of a
  running world, which is separate from the replay tape
