---
name: state
description: "Maps Puck's state and rule engine (Puck.State, .Rules, .Search, .Topology, .Vectors, .Generators): arena, journal scopes, undo, hashing, rule compiler, faults, transforms, search, draws."
---

# State

A map of the engine beneath every world's `state`, `rules` and `search`
sections. It has two layers, and most mistakes come from building in the wrong
one:

- **The libraries.** `Puck.State` (model, catalog, `StateArena`, expressions),
  `Puck.State.Topology`, `.Generators` and `.Vectors` above it, `Puck.State.Rules`
  (compiler, evaluator, transforms, analysis) and `Puck.State.Search` on top.
  They know no bodies, cameras or networks; a host teaches them its concepts.
- **The World host.** `WorldRuleHost` (the facts, effects and decisions only a
  world has), `WorldArenaHost`, `WorldServer.PublishArena`, the disclosure
  views and `WorldAuthorityCheckpointCodec`, all in `Puck.World.Server` and
  `Puck.World.Schema`.

[State and rules](../../../docs/reference/state.md) is the human manual (its
pages under `docs/reference/state/` are organised by task);
[the state decisions](../../../docs/decisions/state-and-language.md) hold the
reasoning. This file names the one home of each capability and the contracts
that bite. When it and the code disagree, the code wins and this file is
corrected in the same change.

## Find the owner by what you need

| You need | Owner | Read |
|---|---|---|
| Declare rows, cells, kinds, domains, enums; compile names to handles | `StateRow`, `CellValue`, `StateCatalog` (handles and descriptors) | [data model](../../../docs/reference/state/data-model.md) |
| A value that refills, eases, cycles, caps or stays hidden from some readers | row traits on `StateRow` (`StateDynamics`, `StateCycle`, `StateVisibility`) | [traits](../../../docs/reference/state/traits.md) |
| A clock that runs on another clock, its pace a polynomial in the parent's phase | `StateAdvance.By` and `Rate`, read through `IStateClockCells` (the arena, a document's rows); `StateCatalog.NestedClocks` names what a parent's write settles. Its closed-form curve (`TryValueCurve`, what projection anchors send) is bounded by `StateAdvance.MaxCurveCoefficients` and `MaxCurveCoefficientBits`, checked before each composition; `WorldClockAnchor.MaxCurveCoefficients` is that constant. A curve is answered only for a parent the exact read never caps (`BuildsOn` at the epoch, `BuildsOnThrough` over the span), and coefficient text is length-checked before parsing (`Rational.TryParseBounded`). The exact read is bounded by `StateAdvance.MaxExactValueBits` at run time and `MaxExactDegree` in the validator (`ValidateNestedAdvances`) | [run a clock on another clock](../../../docs/reference/state/traits.md#run-a-clock-on-another-clock) |
| A clock per key that a rule slows or speeds (a timer inside a time dilation field), read in closed form with no per-tick rule | rows, not a nested clock (which refuses keyed and pooled cells): the target's `timeBase`, `timeAnchor` and `timeRate` over the advancing `timeNow`, rebased when the rate changes, in the standard's `time-field.puck` (`timeLocal`, `timeFields`) | [time-field.puck](../../../worlds/standard/time-field.puck) |
| Bounded sets of typed instances, claims, generations, pair pools | `StatePool` and the arena's pool storage (`StateArena.Pools.cs`) | [records and pools](../../../docs/reference/state/records-and-pools.md) |
| Count by a computed integer key in O(1) (`row[key] += n`, `row[key]`, `row = 0`), a repetition or visit count | a `StateDomain.Tally` row; `StateTally` owns its table, probe walk and reset, `TallyOperand`/`TallyAddEffect`/`TallyResetEffect` compile to it. A keyed row keyed by computed integers is not one: its key names intern into the arena's append-only `CellKeyTable` forever | [tally](../../../docs/reference/state/data-model.md#tally) |
| Maintain a rolling aggregate over the last N entries or T ticks in O(1) amortised time (`push row = expr`, `row` / `row.count` / `row.min` / `row.max` / `row.sum` / `row.mean`, `row = 0`) | a `StateDomain.Window` row (`WindowMonoid`: `Sum`, `Min`, `Max`, `MinMax`, `Summary`); `StateWindow` stores its two-stack buffer inside the arena over `Puck.Maths` `SlidingAggregate` (`ISlidingAggregateStore<T>`), so undo, hashing, checkpoints and replay cover it; timed windows (`Ticks > 0`) set `ArenaRowLayout.VariesWithTime` and wake via `StateArena.NextLiveChange`; `WindowOperand`/`WindowPushEffect`/`WindowResetEffect` compile to it | [window](../../../docs/reference/state/data-model.md#window), [chance.puck](../../../worlds/debug/labs/chance.puck) |
| Hash a tuple of integers to one deterministic key | the `hash(a, b, …)` expression (`ExpressionOp.Hash`, a `ProbeHash` fold of both words) | [expressions](../../../docs/reference/state/expressions.md) |
| Exact discrete chance odds (`odds`, `bagOdds`), display fractions (`simplestFraction`, `simplestRatio`), and Schwartz–Zippel multiset fingerprints (`fingerprint`, `fingerprintAdd`/`Remove`/`Union`) | `StateGeneratorDistribution` (Puck.State), `OddsOperand`/`BagOddsOperand`/`FingerprintOperand` (`Operands.Chance.cs`), `ExpressionOp.SimplestFraction`/`SimplestRatio`/`FingerprintAdd`/`Remove`/`Union` (`ExpressionArithmetic.Functions.cs`), backed by `GeneratingFunction`, `SimplestRational` and `MultisetFingerprint` in `Puck.Maths` | [odds.puck](../../../worlds/debug/labs/odds.puck), [chance.puck](../../../worlds/debug/labs/chance.puck) |
| Store, read and write cells; nest savepoints; take a change back | `StateArena` with `ArenaJournal`: `StateArena.Commit`, `StateArena.Rewind` | [arena](../../../docs/reference/state/arena.md#journal-scopes) |
| Prove a row unchanged, or invalidate a cache derived from it | `StateArena.RowVersion` (content) versus `RowGeneration` (any mutation); `RowStructureVersion` proves the same cells in the same order whatever their values; `StateArena.RowContent` when a row changed and changed back must read as unmoved | [row versions](../../../docs/reference/state/arena.md#row-versions-and-generations) |
| Keep a product, sum or distribution over a row's numbers in work proportional to what changed | `ArenaRowMirror` (the change door, the open scopes and pending keys, else a walk; rebuilds on a new arena or a traited row) handing an `IArenaRowFold` only removals and additions; `ArenaRowAggregate` publishes the answer for lock-free reads. `bagOdds` keeps a `BagDrawAccumulator`, `fingerprint` a `MultisetFingerprint`, and a row fold whose body reads only its member (`ProgramNode.ReadsOnlyMember`) a `FoldAggregate`, falling back to the ordered walk wherever the answer depends on order. Membership moves name their member on the feed (`ArenaCellMoveKind`), so mints and removals stay keyed | [keep an aggregate](../../../docs/reference/state/arena.md#keep-an-aggregate-over-a-row-by-its-changes) |
| The canonical bytes of one stored cell, to digest or compare what a reader is shown without exporting the row | `StateArena.WriteCell` over `TryNextCellSlot`; `WriteBehavior` for a trait | [the bytes of one cell](../../../docs/reference/state/arena.md#the-bytes-of-one-cell) |
| State kept outside the arena behind a write door: a version that moves on write, a digest cached by version and content, the slots that were written | `Versioned<T>`, `VersionedArray<T>`, `VersionedRecord<T>` (a section implements `IVersionedSection`); `SlotBinding` and `SlotNotes`, whose publish is the one writer of the shared `IndexVersions`; `Derived<TResult>` for an answer computed from holders | [the body state door](../../../docs/plans/body-state-door.md#the-design) |
| Hash the state; compose the world's hash | `StateArena.ComputeHash` (row digests cached by version; `RecomputeHash`, `CheckDigests`), composed by `WorldStateHashComposition` | [state hashing](../../../docs/reference/state/arena.md#state-hashing) |
| Grow or shrink a row's reserved room, priced by what it adds | `StateArena.TryReserveCells` (a mint grows through `TryGrowRow`), planned as an `ArenaReservation` (`ArenaLayout.Plan`), admitted by the arena's ceilings and the host's `GrowthAdmission`, applied by `StateArena.PlaceRow` | [arena](../../../docs/reference/state/arena.md) |
| Save, restore, relayout; replay one scope while the world runs | arena export/import and snapshots (`ArenaSnapshot.cs`, `ArenaScopeSnapshot.cs`); `WorldScopedReplayRuntime` | [checkpoints](../../../docs/reference/state/arena.md#checkpoints), [scoped replay](../puck-world/references/replay.md#scoped-live-replays) |
| Boards: grids, hexes, graphs, tilings, rays, masks, cell sets | `CompiledTopology`, `BoardQueries`, `BoardMask`; a board's value planes of any size (`StateArena.TryReadBoardPlanes` over `BitmapIndex`, window from `BoardMask.TryPlaneWindow`; `TryReadBoardRange` falls back to every cell) answer `board(mask, …)`, a board cell set, `boardCombine`'s sources, `clearEnclosed` and the component queries as cell-set words | [topologies](../../../docs/reference/state/topologies.md) |
| Combine, shift or flood boards a word at a time; write many board cells at once | `BoardCombination.Members` over `CompiledTopology.ShiftCells`, `ImageCells` and `Reach` (a flood fill from seeds through passable cells in one firing, `BoardCombineOp.Reach`, priced by `CompiledTopology.ReachWork`); `StateArena.TryWriteBoardCells`, the set door, admits the value once and writes only the cells that change | [transforms](../../../docs/reference/state/transforms.md#boardcombine) |
| Match words over board cells ("does this hand form a run") | `CompiledPattern` (Topology), the `$match` operand | [patterns](../../../docs/reference/state/patterns.md) |
| Choose the entry a score makes least or greatest (the nearest point, the cheapest option) in one pass | the `argmin`/`argmax` row folds (`ExpressionOp.ArgMinimum`, `ArgMaximum`, run in `FoldNode`); over a row of indices, the binder in brackets (`x[i]`, `RuleFacts.FoldMemberKey`) reads tables keyed alike | [fold over a row](../../../docs/reference/state/expressions.md#fold-over-a-row) |
| Pick the body a lock-on takes: the most central, nearest tagged body in a body's range and forward cone, or the next one to its right | the target query `target(<body>, <tagRow>, <range>, <halfAngle>[, <current>])` (`WorldRuleFacts.TargetPrefix`, `WorldTargetEnvelope`), the same tag-row walk as `nearest` (`WorldRuleHost.ResolveNearestBody`); `cell:<row>:$each` names a body a cell under the sweep's key holds | [lockon.puck](../../../worlds/standard/lockon.puck) |
| Read state in an expression; fold a row; call a function | the expression IR (`ExpressionProgram`), compiled to `CompiledProgram` and evaluated by `RuleExpressions.Evaluate` as a closure tree (`ProgramClosures`, built once per kind and kept) over `ExpressionArithmetic`; spelling in `ExpressionSpelling` | [expressions](../../../docs/reference/state/expressions.md) |
| Compile a rule; read a compile refusal | `RuleCompiler` (partial per concern: gates, effects, operands, patterns, transforms, vectors, disclosure) | [rules](../../../docs/reference/state/rules.md#compile-rules) |
| Evaluate rules each tick; Level versus Edge; atomic firings | `RuleEvaluator`, `RuleLatch`, `EvaluationFrame` | [rules](../../../docs/reference/state/rules.md#follow-one-evaluation), [below](#faults-firings-and-the-one-door) |
| Shuffle, deal, sort, arrange, flip a ray, transfer tokens, copy a whole row, observe | one kernel per case in `ArenaTransforms.TryApply`, resolved once by `RuleCompiler.TryResolveTransform` | [transforms](../../../docs/reference/state/transforms.md#one-implementation-for-every-caller) |
| Assign finite state values under binary compatibility restrictions, a minimum-cost one-to-one assignment, or one pick per group under a shared capacity | `StateTransform.SolveFinite` lowers to `FiniteConstraintPlan` (compatibility), `WeightedAssignment` (the `assignment` model) or `ChoiceKnapsack` (the `knapsack` model); `ArenaTransforms` reads live masks, verifies the result and publishes it through the journal. All three publish through one `SolverPublication` (one scope, every cell read back), and end a solve with no answer through `SolverVerdict`: a `refusal` slot on the transform records 0, 1 or 2 and the firing carries on, otherwise the firing refuses. The models write optional `work`, `optimum` (the assignment's least cost, the knapsack's best value) and `ties` slots, and the knapsack's `variant` reads back another equally good choice from the count table. The assignment's `variant` takes that many turns along tight cycles and paths (`WeightedAssignment.Turn`) and its `alternatives` slot says whether any exists; a compatibility solve's `count` block counts every answer under its own budget (`FiniteConstraintPlan.Count`). Labs, each reached from the gallery's lab wing: `worlds/debug/labs/seating.puck`, `formation.puck`, `loadout.puck` | [finite constraints](../../../docs/reference/state/transforms.md#solve-finite-compatibility-constraints) |
| A chain reaction, staged phases, take back a turn | rule groups (`RuleGroup.cs`, `RuleEvaluator.Groups.cs`) and arena undo (`ArenaUndo.cs`, served through `ArenaEffectHost`) | [rule groups](../../../docs/reference/state/rule-groups.md) |
| Reproducible dice, decks, evenly spread draws (`LowDiscrepancy`, `Stratified`, `UniformPlane`, spread dealer shuffle), generated text, Penrose patches, lookup tables | `GeneratorEngine`, `ArenaDraws`, `PenrosePatch`, `CompiledTable` (Generators); unbiased bounded draws come from `Puck.Maths` `BoundedRandomSampling`, spread draws and dealer shuffles from `LowDiscrepancy`, `DigitalNetSampler` and `StratifiedShuffle` (`Shuffle.cs` keeps Fisher-Yates for `WithReplacement` and switches to spread order when `StateGenerator.IsSpread(mode)`) | [generators](../../../docs/reference/state/generators.md), [shuffle](../../../docs/reference/state/transforms.md#shuffle) |
| Vector rows: nearest, mix, mean, remember | `ArenaVectorTransforms` (Vectors) | [vectors](../../../docs/reference/state/vectors.md) |
| Legal moves, a computer opponent's best move, chance nodes | `ArenaSearch` over journal scopes, judged by `IArenaSearchJudge.Judge` (`RuleArenaSearchJudge`, over a `RuleLatch.Fresh` latch that writes no edge bit); world jobs are `search` rows (`WorldSearchSection`); a job for one member of a set of rules (`member:`) judges that member's bindings alone (`RuleEvaluator.MemberScope`) and keys on its own rows (`RuleDataflow.KeyRows`, `CellAccess.OwnMember`); multi-draw sum chances collapse via `GeneratingFunction` (`WorldSearchChance.Draws`, `SearchChancePlan.FromSum`) and leaf chance plies with affine scores fold in closed form without per-outcome enumeration (`RuleArenaSearchJudge.TryFoldChance`, `ArenaSearch.Chance.cs`) | [search](../../../docs/reference/state/search.md) |
| Schedule a distance or region interaction | `WorldRuleHost` supplies carrier rows, positions and sampled occupancy to `RuleDueList`. `RuleEvaluator.DrainFactMoves` delivers moves to both rule families. | [analysis](../../../docs/reference/state/analysis.md) |
| Read and write sets, order-sensitive pairs, judge a binding only when something it reads moved, price a tick by that | `RuleDataflow`, `RuleHazards`, `RuleSchedule` and `RuleDueList` (per rule, and per binding of a keyed sweep, fed by `StateArena.TryReadCellMoves` and the host's fact moves), `RuleResponse` and `RuleWorkBudget`, converted to time by each device's `RuleCostCalibration` (`puck bench rules`) and held to the tick's rule budget (`WorldRuleTimePricing`) | [analysis](../../../docs/reference/state/analysis.md) |
| Bound the values a program or a read can answer; prove a written value lands inside what its destination keeps | `RuleBounds.Of` over `RuleCompileContext.ReadBounds` (a `ValueBounds`: an exact set by enumerating the reads' declared values through the one evaluator, else a range over `FixedInterval`); a host answers for its facts (`WorldBodyStateReads.TryCounterBounds`) | [bounds](../../../docs/reference/state/analysis.md#bound-what-a-program-can-answer) |
| Know which lane ordinals' slots were touched since you last looked, open writes and rewinds included | `ArenaLaneTouches` through `StateArena.WatchLaneTouches` (the cell-level `RowGeneration`); the open scopes' touched lane ordinals and keys are `StateArena.CollectOpenLaneOrdinals` and `TryCollectOpenKeys` | [arena](../../../docs/reference/state/arena.md#row-versions-and-generations) |
| Stop a Level rule firing again when its firing changed nothing | the firing schedule (`RuleDataflow.CollectFiring`), settled by `RuleEvaluator.FireProposal`; an unversioned host fact or host-owned row keeps it firing, so version them in the host (`IStateReader.TryScheduleFact`, `IStateReader.TryScheduleHostOwnedRow`) | [keep a Level firing](../../../docs/reference/state/analysis.md#keep-a-level-firing-that-changed-nothing) |
| A host fact, effect or row family only your host understands | facets and families registered on the compile context; `ArenaEffectHost` as the base host | [hosting](../../../docs/reference/state/hosting.md) |
| Decide what a recipient may read or write | `WorldRecipientView` over `WorldStateDisclosure`; mutation/guard admission in `WorldRecipientMutations`; audience enclosure in `StateArena.ReadAudienceEncloses` | [disclosure plan](../../../docs/plans/disclosure.md) |
| Every ceiling (cells, journal bytes, body slots, work units) | `StateCapacity`, `ArenaCapacity`, `RuleCapacity` | [limits](../../../docs/reference/state/limits.md) |

The world document's rule sugar (`rule`, `decision`, `forEach`, `schedule`,
`remove`) and how it lowers to state mutation kinds belong to `puck-world`
([mutations](../puck-world/references/mutations.md#rule-effect-sugar-puck--state-mutation-kind));
the `.puck` grammar to `puck-dsl`.

## Faults, firings and the one door

**A rule fault is in the value.** `RuleExpressions.Evaluate(ref frame, ...)` answers an `Outcome` (a number, an
absence, or a `Domain` or `Forever` fault) and nothing else carries it: `RuleEvaluation.Decide(ref frame, gate)` answers
a `Verdict` (`Faulted`, `Closed`, `Open`), `RuleEvaluator.EvaluateBindings` a `BindingsResult`, `IArenaSearchJudge.Judge`
a `JudgeOutcome` and `RuleEvaluator.Evaluate` a `RuleOutcome` (`Faulted` over `Refused` over `Fired` over `Idle`). The
deciding place reads what it was handed: a rule's judgement holds its latch on a fault, a group trigger neither runs nor
re-arms and a fixpoint pass counts no progress, a decision keeps its choice, a search step lands nothing and restarts. An
effect that meets a fault refuses its firing by name, so a firing that proposes is one no fault touched. Local code may
drop a value but never the fault: firing evaluations use `EvaluationFrame`; `RuleExpressions.EvaluateDetached`
enters the same evaluator only from the constant folder, the bounds lowering, a flock's affinity and browser
read-back, as `OutcomeDetachedAllowlist` specifies. Each consumer handles the cases of what it gets back.
`Absent` is a value each consumer answers, never a fault
([expressions](../../../docs/reference/state/expressions.md#constant-folding-and-faults)).

**An operand never evaluates an expression.** An operand read answers a `Fact` (an `Outcome`, a case of `Faulted`,
`Finite`, `Absent` or `Forever`, beside its cell kind) and an address resolves to a `Resolved<T>`; both default to the
faulted case and give their value only through `TryFinite` or `TryNamed`. An operand declares the addresses it reads
through (`IRuleOperand.Addresses`) and reads through what the evaluator resolved (`Read(ref frame, keys)`,
`RuleExpressions.ReadOperand`), taking the arena and clocks from the `EvaluationFrame`, which asks the host for each once
per evaluation (so `WorldServer.Arena`'s tick-pending guard runs once, at the first arena read): an address a program computes (a `cards[<expression>]` key, a `$zones[<expression>]` row,
a ring age) is tokens of the enclosing program that `RuleCompiler`'s lowering puts in front of the operand's own, so a
computed address is priced as the tokens it is; a pattern's per-token program is `IWordFoldOperand.WordProgram`, run
once per token by `RuleExpressions.FoldWord`, which `world.match` spells its word through as well. A new operand that
reads through a computed address declares it in `Addresses` and receives it in `keys`; it never calls
`RuleExpressions.Evaluate`.

**A firing is one journal scope.** `RuleEvaluator.FireProposal` (a rule) and `FireEffects` (a host's decision effects)
open it, write the edge bit through `RuleLatch.SetHeld` (and a host's own state through an `IFiringPrelude`), propose the
effects, and close it through the one door, `RuleEvaluator.Commit`, which switches on a `FiringDecision` (`Faulted` and
`Refused` rewind, `Closed` and `Held` commit the bookkeeping alone, `Fires` commits and delivers). A store that is
simulation state beside the arena's columns implements `IJournalParticipant` and records what it overwrites through
`ArenaJournal.RecordParticipant` before writing (it throws with no scope open); `StateArena.Rewind` hands the records
back newest first. `RuleLatch`'s lifecycle writers (`Restore`, `Clear`, `ClearRule`, `Prune`) take the arena's journal,
no default, and refuse inside a scope, since only a firing's writes are recorded; `EndSweep`, `Forget` and `Reset`
record what they remove when a scope is open. A decision's common and option effects are one firing: `FireEffects`
proposes the common effects, then the `IFiringContinuation`'s effects into the same scope, and the `IFiringPrelude`'s
binding rewinds with both; a decision's no-choice effects are one firing with the binding they clear the same way. The
continuation is handed the arms the common effects queued and skips the option when the population a reconcile of the
firing's proposal produces no longer holds its pair: the queued document rows compose against the proposed document,
and `WorldPopulation.ReconcileKeeps` runs the install's own reconcile (structural when
`WorldDocument.RebuildsPopulation` says the unit rebuilds the population, then the cell-driven counts from the open
arena, then the census re-clamp) over a scratch slot table. The reconcile is written once, generic over the slot table,
so a new retire rule in it reaches the forecast. A decision reads every gate and score before it writes its binding, so
a fault writes nothing. A queued arm keeps the host bindings it was queued under (`IEffectHost.CaptureBinding`,
`ApplyBinding`) for its preflight and delivery.

**Effects that leave the arena declare their sources.** An arm that fires outside the arena evaluates nothing itself:
it declares `IRuleEffect.Sources` (a key read as an index, an expression program, an operand) and
`RuleEvaluator.ProposeEffects` reads them during queued preflight, after the reversible effects and continuation, so a
source that faults is a `Faulted` firing and an absence is a value the arm answers. The values reach the arm through
`EffectFiring.Values`, by the position it declared them at, and are the same at the preflight and at the delivery
after the commit. A write's destination key answers a typed `WriteKey` (`Resolved`, `Faulted`, `Refused`), never a
reason to compare. The state transaction's input resynchronisation is two phases: `ValidateStateTransaction` prepares
each owner's selection (`WorldInputRuntime.TryPrepareBodies` and `TryPrepareAll`) while the journal can still rewind,
and `CommitStateTransaction` applies them (`ApplyPrepared*`), which cannot refuse.

`OutcomeAnalyzer` in `Puck.Analyzers` enforces `OUTCOME001`–`OUTCOME004` as Roslyn build errors outside xUnit v3
assemblies: dropped outcomes, unchecked `TryFinite`/`TryNamed` and one-case verdict comparisons, unlisted detached
evaluation, and an operand resolving its own address. Holding declared addresses for read sets and costs is allowed.
`OutcomeDiscardAllowlist` names the host bool entries; the analyzer cannot prove a stored bool is read or an explicit
fault arm is correct. See [the outcome and host contract](../../../docs/reference/state/hosting.md#outcomes-analyzer)
and [the behavior examples](../../../docs/reference/state/rules.md#rule-fault-examples). The
[remaining work](../../../docs/plans/open-items.md#rule-faults) includes body-target generations, proposal-owned host scratch
and the source-read timing choice; these are not guarantees the current implementation makes.

Action and shaping gates use the same `GateToken` programs, `RuleCompiler.CompileGate` Boolean
lowering and `RuleEvaluation.Decide` as rules. `ActionGateOperand` reads the typed `IActionGateFacts`
facet; `WorldBody.Gates.cs` supplies the current body, lane clocks and intent. The body vocabulary
in `WorldBodyGate.cs` admits only its registered leaves (`RuleVocabulary.CorePredicates = false`);
its scope validation is in `WorldDefinitionValidator.BodyGates.cs`. No body gate reads arena rows.

## Contracts that bite

- **A program evaluates as the tree its tokens lower to.** `CompiledProgram` and
  `CompiledGate` build their closure trees (`ProgramClosures`) at the first
  evaluation and never rebuild them, so their tokens are not written after it.
  A caller that rewrites tokens between evaluations (the constant folder, the
  bounds lowering) evaluates the span, which builds a tree for that one
  evaluation. A token array becomes a program only through an explicit
  `new CompiledProgram(...)` or cast, so no evaluation site wraps an array, and
  builds a tree, per call; a subprogram body is one program shared by every
  call site (`RuleCompiler`'s shared bodies), so a chain of calls builds each
  body once. A new token step is a new node in `ProgramClosures.Builder`.
- **An analysis visits each local once.** A local reaches the earlier locals it
  reads through `LocalOperand.Source`, so a chain whose every link reads the one
  before twice (the standard's `size-field.puck`, two locals a zone) doubles per
  link when walked as a tree. Reads come from `CompiledRuleLocal.Reads`, derived
  when the local is built; facts pass `RuleNeedsBuilder.TryEnter`; `RuleBounds.Of`
  keeps one memo per call. A new walk through a local's source does the same.
- **Determinism** (AGENTS.md rule 4). Values are integers and Q48.16
  (`maths-usage`). A draw is a site with a persisted cursor, never an ambient
  generator.
- **One transform kernel per case.** A rule firing, a search judge, the
  console and a host command reach the same `ArenaTransforms.TryApply` inside
  the caller's scope. A second shuffle or deal written in a host is a
  duplicate, not a feature.
- **Draw seeds frame strings before folding characters.** `GeneratorEngine`
  adds each rung's length as a `ulong`, then calls `ProbeHash.Add(ReadOnlySpan<char>)`.
  The nullable-string overload uses a `uint` prefix; it is not a replacement
  for the seed ladder's framing. The character fold itself belongs to Maths.
- **Writes outside a scope cannot be rewound**, and a relayout cannot run
  while a scope is open. Open a scope before any change you may need to take
  back. Every committed change outside a scope (an unscoped write, a turn
  rewind, a scope or snapshot restore) passes `StateArena.MarkOutOfScope`, which marks
  delivery, version, the change window and undo invalidation together;
  publication reads only the delivery mark, so a raw writer that skips the
  door changes state no session receives.
- **A row's room changes through one door and moves only that row.**
  `StateArena.PlaceRow` is the only caller of `ArenaLayout.Place` on a layout an
  arena stores: a row grows in place or moves to the end of the cell section,
  every other row keeps its slots, and the journal, change window and undo
  groups re-address only the moved row's entries. A step inside a scope journals
  the placement it left (`ArenaJournal.RecordPlacement`) and a rewind puts it
  back exactly. Growth is planned as an `ArenaReservation` whose `Work` prices
  the changed rows alone; the host judges it through `StateArena.GrowthAdmission`.
  An arena's `ArenaLayout` is its own (`TryClaim`), so nothing outside the arena
  may cache a `CellStart` across a growth; hashes and checkpoints read logical
  positions (`ArenaLayout.Compact` for a checkpoint's addresses). A move or a
  shrink re-addresses through one `IArenaEntryMap` (`ArenaRowStepMap`,
  `ArenaLayoutMap`), whose `TryMap` answers false for a position the shrink
  drops; each holder resolves that itself (the journal throws, the window goes
  opaque, an undo group loses its turns).
- **Retained undo holds only what a rewind can still restore.** A rewind stops
  at a group's newest unrewindable turn, so a turn stops being rewindable only
  through `ArenaUndoGroup.Lose`, which marks every turn the group holds and
  sheds their entries (the ring keeps its count, so rewinds answer as before).
  A write outside the turn, a scope or snapshot restore, an abandoned turn that wrote and a
  shrink that drops a retained position all reach it. That is what keeps an
  exported history importable: no entry addresses a position or holds a value
  its row can no longer take, and `ValidateUndoSnapshot` refuses one that does.
- **Addressing shortcuts change only the path, never the value.** Tick-path
  callers read by ordinal and interned key through one entry point; name-keyed
  entry points serve read-backs and validators
  ([the rules](../../../docs/reference/state/arena.md#rules-for-addressing-shortcuts)).
- **A row version moves only when committed bytes differ.** A cache keyed by
  it is invalidated by content; a cache over storage uses the generation. A
  write that changes bytes without moving the version leaves a stale digest,
  which `StateArena.RecomputeHash` against `ComputeHash` (every tick under
  `puck test --reproduce`) and `CheckDigests` sampling catch.
- **A skipped firing must be invisible.** A Level firing is skipped only after
  it proved, by running, that it moved no row version, wrote no row its firing
  schedule does not name, queued no arm, reported no refusal, and left the host
  alone (`IEffectHost.CommitStateTransaction` answered that the commit was the
  arena's alone); and only while every row and host fact that schedule names
  stands (`RuleEvaluator.VersionsMatch`, comparing arena rows by
  `StateArena.RowContent` where tracked and `RowVersion` elsewhere). A binding's
  capture names only the rows its own evaluation can read
  (`RuleSchedule.RowsFor` over `MemberIndices`, through `RuleEvaluator.BindingRows`):
  a row read only through the family member the binding's own key selects
  (`RuleReads.BoundOwnIndex`) is left out of every other member's binding, as the
  due list's member marks leave it, so one station's move never unseats another
  station's verdict. A fresh latch (a search judge's) keeps no verdict: its
  bindings share one entry (`RuleLatch.RuleState.Shared`) and no schedule is
  taken over it. The
  schedule rests on each effect's `CollectReads` and `CollectWrites`, on the
  compiler recording every facet-bearing fact and host-owned row where it
  creates it (`RuleNeeds.FacetFacts`, `RuleNeeds.HostOwnedRows`), and on the
  host versioning its facts and host-owned rows (`IStateReader.TryScheduleFact`,
  `IStateReader.TryScheduleHostOwnedRow`). `WorldRuleHost.DeriveFacts` derives
  body versions over awake non-sleeping and candidate-dirty slots
  (`WorldPopulation.CollectFactCandidateSlots`) and lattice field revisions
  (`FieldLattice.ValueRevision`). An effect that reads a row it does not
  declare, or a host source whose value moves without its version moving, is a
  wrong skip caught when `puck test --reproduce` replays the tick with every
  schedule off (`RuleEvaluator.SchedulingEnabled`), judging every binding in
  place. A new effect kind declares what it reads
  and writes; a new host fact or host-owned row stays unversioned, and so
  volatile, until the host can say when it moved.
- **An unvisited binding must be invisible too.** A due list visits a rule, or
  one binding of a keyed sweep, only when something it reads moved
  (`RuleDueList`). That rests on three things: every committed change to a
  row's cells is described through one door, as the cell that moved or the row
  whole (`StateArena.TryReadCellMoves`); a read declares how it reaches its row
  (`CellAccess.Each` for the cell under the `$each` key, a literal key, or any
  cell), which a schedule keeps as `RowReach`; and a row sweep's due positions
  name bindings only while the swept row's structure stands
  (`StateArena.RowStructureVersion`). A new operand that reads `row[$each]`
  and does not say so is merely judged more often; one that claims
  `Each` for a cell another binding's key can reach is a wrong skip, which the
  same replay catches. A family member selected by the binding's own key
  (`pile[$each]`) is declared by `LiveRow.CollectReads` as `CellReach.Member`
  with the member's family index, which `RuleSchedule` keeps as
  `RowReach.Member` and the due list maps back to the one binding whose key
  spells that index; a selection by any other index stays every member, any
  cell. A rule sweeping a row family (`forEach: pile`, `CompiledRule.ForEachFamily`)
  binds `$each` to a member's key and `$member` to its family index; its own
  member is `$member`'s (`LiveRow.SelectsOwnMember`, `RuleReads.BoundOwnIndex`),
  a cell under `$member` is `RowReach.MemberKey`, the own member's cell under
  `$each` (`pile[$member][$each]`, `LiveRow.CollectCellReads`) is
  `RowReach.MemberEach`, and the due list's `FamilySnapshot` maps a move to
  (member, key) positions. A reserved channel spelling `family[$member]` in an
  argument compiles once per member (`MemberOperand`, an `ICompositeFact` whose
  parts a rule's needs fold), each member's own reads tagged with its index; a
  new walk over operands unwraps it, or misses the facts and reads inside. A
  host fact read for
  `$each` normally moves by body index, which the due list maps to the key that
  spells the index; a source whose `$each` reads address what the key names
  (a body fact read through `placement:$each`, `WorldRuleHost`'s placement facts
  source) answers the key itself (`IStateReader.TryFactKey`), and a source that
  answers no key there wakes the wrong binding, which the replay catches.
- **Bounded before it runs.** Every row, pool, pattern and search has a
  ceiling checked at compile or load, and a world whose realistic tick exceeds the
  tick's rule budget on its slowest device is refused at load: the sheet's units
  are converted to time with each device profile's measured figures
  (`WorldDeviceProfile.Rules`, a `RuleCostCalibration` from `puck bench rules`),
  and what recurs on every tick of play plus the dearest line's answer to the
  changes one tick can bring (one in each swept family member, or at each moving
  body for a per-body pose read: `RuleWorkContributor.IndependentChanges`,
  `population.movingBodies`) (`RuleCostCalibration.Price`, `RuleTickPrice.Tick`) is compared with
  `simulation.rulePercent` of the tick period (`WorldRuleTimePricing`). Nothing
  reads the machine the check runs on, so the verdict is the same everywhere. A
  tick that runs over at run time spreads: once its charged firings pass the
  document's firing allowance (`RuleTickAllowance`, read by
  `RuleEvaluator.Allowance`), the rest of its due work carries to the next ticks,
  identically with schedules on or off; only firings that moved something are
  charged, which is what keeps the replay equal. Never carried: a started
  firing, the rest of a group pass, an events sweep, a `$tick ==` gate
  (`RuleTickAllowance.Transient`). When merged content hits the budget, first
  check the sheet prices only what can run (`world.budget.rules --why`), then
  that the devices are calibrated, then raise the authored share rather than
  cutting content
  ([the rule](../../../docs/reference/state/analysis.md#when-merged-content-collides-with-a-capacity)).
- **The sheet prices what the evaluator runs.** A rule a due list judges by
  change is priced for a tick at rest plus one change (`RuleResponse.Of`, read
  off the judgement walk a schedule is built from); a line judged in place (a
  group's, a search judge's, an interaction, a decision) for every binding. A
  `maxFirings` sweep is due by change: the bindings its cap leaves stay due for
  the next tick (`RuleEvaluator`'s `Defer`, which touches their latch entries as
  an in-place sweep does), so it is priced by change, every binding judged only
  while one tick's firings can pass the cap. A channel read for the body bound
  to `$each` rests and moves by that body (`WorldRuleHost.DeriveChannels`). A sweep of this tick's events (`RuleIteration.BindsEvents`: a contacts or input-events
  sweep) binds nothing at rest and is priced at one binding. A Level line whose firing closes its own gate
  (`RuleResponse.ClosesItself`: a literal the written literal fails, or `cell != source` with `cell = source` over
  one plain cell or one local) fires nothing at rest; the tested cell may be a host fact an `IFactSettingEffect`
  sets exactly, which for a register with an envelope needs the source's `RuleBounds` inside it. A line whose gate
  the host proves closed (`RuleResponse.NeverHolds`: a fixed-ply host answers ply zero, so `search(ply) > 0` never
  holds there) is charged its checks and no firing; the search judge prices those firings (`WorldSearchCompilation.JudgeCost`).
  A deadline a keyed sweep reads under its own key (`$tick >= due[$each]`) wakes only the bindings it is due for:
  `RuleEvaluator.SweepBinding` records each binding's wake (`RuleDueList.RecordBindingWake`), a full visit starts
  the table afresh, and a wake whose positions no longer stand wakes the sweep whole. A row that advances or cycles
  (`ArenaLayout.VariesWithTime`; a dynamics trait alone does not, since a rule reads a dynamics cell's stored target)
  is a clock row (`RuleSchedule.ClockRows`), not volatility: a verdict over it stands until the engine tick the row
  next moves at (`StateArena.NextLiveChange`), kept as `BindingSchedule.EngineWake` and checked exactly at the stand,
  with the due list woken at a simulation tick no later. Any "does this read move by itself" question asks
  `VariesWithTime`, never `HasTraits`, which is about clock storage. What rests is one answer: a row by its declarations
  (`RuleCompileContext.RowRests`, the advance-or-cycle and host-owned test
  `RuleSchedule.Build` applies), a host fact by `RuleCompileContext.FactRests`,
  and the world host refuses to leave unversioned a fact
  `WorldFactsCompileContext.Rests` answers for, so the sheet never prices by
  change a fact judged every tick. A new host fact that is a count, a flag or
  an event is added to both. A local neither the gate nor a zone selection's
  index reads is computed only when the rule fires, and priced with the firing;
  both read one `CompiledRule.Deferred`, which the compiler derives from the one
  door every `$local:` spelling resolves through. A zone selection resolves
  before the gate, so `RuleCompiler.TryResolveLiveRow` hands its index's locals
  to `ZoneTable.Reference`, the only way a selection enters the table, and
  `ZoneTable.SelectionLocals` joins the gate's reads. A second split of a rule's work
  (a new lazily evaluated part) is priced where the evaluator runs it, or the
  admitted sheet stops bounding the tick. Exclusive lines share an allowance
  unless a write can land between them in the tick's pass
  (`RuleCellWriters.Between`); a host that evaluates rules in another order
  places its lines and writers by that order.
- **A commit's price is what the commit does.** A host whose commit of one firing derives from what it wrote prices
  that into the firing (`RuleWorkBudget.Contributor`'s commit units, `WorldBodyStateEffect.Cost`). The world's
  commit resyncs only what the transaction touched: the bodies whose scale, kit or look registers were touched
  (`WorldPopulation.SyncBodyCells` over `ArenaLaneTouches`), and the drive gate and owners of each gate key written
  (`WorldGrants.SyncDriveGate`). A new derivation at the commit that walks the population is priced at the
  population, so make it follow the touched cells instead.
- **A price reads declarations, never members.** Every price reads a row's room
  through `RuleCompileContext.RowCapacity`: an uncapped keyed row is priced at
  `StateCapacity.MaxCellsPerRow` (or its token domain's room), never at its cells
  or the arena's reservation, so a growth never reprices the sheet and a hidden
  row's size never moves a number a recipient is told. `StateRow.InitialCellCapacity`
  and `ArenaLayout` capacities are storage; a new price that reads them is this
  class's defect ([prices read declarations](../../../docs/reference/state/analysis.md#prices-read-declarations)).
- **Disclosure is checked at every read.** Every untrusted read and delivery
  asks the recipient view again; caching a bound address never caches
  permission. Recipient mutations and guards require whole-row admission before
  grants or cell lookup, over the mutation's write footprint, which is derived,
  never listed: every name the submission spells at any position
  (`WorldMutationNames`, reading document values through the name registry's
  grammar), each row's token domain, every row keyed over it
  (`StateCatalog.DependentRows`, the relation the arena's commit check and the
  touched-row validator read too) and every state name the declarations around
  it spell (`WorldRowDeclarationNames`), every row a transform resolves to
  (`RuleCompiler.TryCollectTransformRows`; an unresolvable transform refuses), a
  placement's parent chain and the template every id on it spells as a dealt
  child, every state name the installed value an upsert replaces, a removal
  drops or a `Set*` replaces whole spells (`WorldRecipientView.AdmitsInstalled`,
  the keyed row found by the key composition matches, `WorldRowKeys`), and, for a spatial guard,
  every placement that can enter a census. A guard over the document answers only
  a recipient whose read door hands it a replica document. A name-bearing member
  the registry or `WorldMutationNames.Fields` does not hold escapes the footprint,
  so a new one is registered (`puck registry --check`, `WorldMutationNames.Uncovered`).
  A recipient's mutation of rules or
  interactions (`WorldSectionFacts.IsProgram`) is refused by kind before it
  compiles: authoring the program is the authority's. A `readersFrom` audience admits only
  while every recipient reads it whole. Whole-document validation and rule
  compilation read declarations, never current members: `RuleCompiler.RequireEnclosedAudience`
  judges row policies, and cell policies are the arena's at the firing. `cellVisibility`
  reserves cell-policy storage on empty rows and makes the row restricted for
  every recipient's writes; row-level visibility alone does not, so an owner's
  private inbox reads whole ([decision 3](../../../docs/plans/disclosure.md#3-a-writer-that-cannot-read-a-row-whole-cannot-write-it)).
- **A transient derived from a firing is disclosed by what the firing read.**
  A rule cue reaches a recipient only when it holds every dependency
  `WorldRuleDisclosure` collects: the rule's read and write rows, each host
  fact's own `CollectReads`, and what each fact declares on its type through
  `IWorldDisclosedFact` (bodies, field regions, placements, machine screens).
  A new host fact declares its own disclosure; `WorldFactOperand`,
  `WorldFactEffect` make it abstract, and a facet fact with no declaration
  reaches only the authority. Never classify facts by a list of types.

## Where each contract is enforced

| Contract | Enforced by |
|---|---|
| A fault is never dropped; an operand never resolves its own address | `OutcomeAnalyzer` (`OUTCOME001`–`OUTCOME004`), build errors |
| A program evaluates as its tokens say | the tree is built from the tokens alone (`ProgramClosures.Build`, `BuildGate`) and published once per program and kind; an array reaches an evaluation entry only as an explicit `CompiledProgram`. Nothing refuses a write to `CompiledTokens.Tokens` after the first evaluation: review holds it |
| A holder's state is written only through its write side | the compiler, which will not write through the read side's readonly reference, and `DoorAnalyzer` (`DOOR001`, `DOOR002`, `DOOR003`, `DOOR005`), build errors, for a mutating call on a copy, a reinterpreting cast, a mutable field in a record section and a kept write reference |
| A firing's writes land together or not at all | the scope `RuleEvaluator.FireProposal`/`FireEffects` open and `RuleEvaluator.Commit` closes |
| A committed change outside a scope is delivered, versioned and ends the undo turns over its rows | the one door `StateArena.MarkOutOfScope`; a restore marks rows only with the change `BeginOutOfScope` opened. The raw column writers are private to `StateArena`, so only its own files can skip the door, and nothing stops them |
| A planned cell read answers what the unplanned read answers | the one door `StateArena.TryReadPlannedNumber`, which alone builds (`CellReadPlan`'s constructor is internal to `Puck.State`) and reads a plan, and reads its cached slot only while the plan names this arena, row and declared key, the row's current `ArenaSlotMap` and that map's `Version`, which every change to the map (a set, a removal, a clear) moves. `RowStructureVersion` is not the guard: it moves at commit, and a member can leave and another take its slot inside an open scope. A writer that moves a key's slot without passing through the map breaks it; nothing refuses one. `CellReadPlanLawTests` |
| A board's value planes answer its storage | the stamp beside each `BitmapIndex` against `StateArena.RowGeneration`: the per-position door (`BumpGeneration`) sets the lane a Number or Presence write changed and restamps only planes that stood before it, the whole-row door (`BumpRowGeneration`) leaves them stale for `TryReadBoardPlanes` to reload, and construction and `Adopt` install them again. A writer that changes a board cell without moving the generation breaks it, as it breaks every generation-keyed cache |
| Side state rewinds with the arena | `IJournalParticipant`, recorded through `ArenaJournal.RecordParticipant`, which throws with no scope open |
| Retained undo holds only what a rewind can restore | `ArenaUndoGroup.Lose`, the one door a turn stops being rewindable through (a segment's `Rewindable` is set only by its `Reset`), reached by `InvalidateUndo`, `RetainWrite`, `CancelPending` and a remap whose `TryMap` drops a position; `ValidateLiveUndo` refuses an imported history that breaks it; `ArenaUndoLawTests.UndoRoundTripsAfterItsRowIsShrunkOrRewrittenFromOutsideTheGroup` |
| A nested clock's epoch never stands before its parent's, so it reads its parent's true line | `StateArena.SettleNested`, run before the store by the two arena doors that move a row's line (`TryWriteLive` for a slot write, `TrySettleRedeclared` for a redeclaration) over `StateCatalog.NestedClocks`. A new arena writer that moves an advancing slot's base or epoch without passing one of them breaks it; nothing refuses such a writer |
| An arena holds only a zone a checkpoint can restore (an ordered zone's cell is a true membership bit) | the one admission door `StateCatalog.Compile`, which refuses an ordered zone that is not kind Bool, so no other value is representable; a false cell is refused by `StateArena.TryValidateRelations` at creation, at the transaction boundary and on restore. A direct `TryWrite` of false lands until that check runs |
| Latch lifecycle writes stay outside firings | `RuleLatch` writers take the journal and refuse inside a scope |
| A transform reads no names while it runs | `RuleCompiler.TryResolveTransform` resolves to an `ArenaTransform` of ordinals |
| A rule fits its host | `RuleNeeds`, read off the rule's own declarations by `RuleNeedsBuilder` and admitted against the host's facets; a rule the host cannot serve is refused before evaluation |
| A realistic tick fits the budget, and a tick that runs over carries the same work everywhere | `RuleWorkBudget` in time (`RuleCostCalibration.Price`: the recurring lines through the exclusion tree in picoseconds plus the dearest change) against the slowest device's budget (`WorldRuleTimePricing`), at load and at every reuse of the programs, which reads the devices and the share afresh; an arena growth while a tick runs against what that budget leaves (`WorldRuleTimePricing.RefuseGrowth`); the evaluator's deferred locals and the sheet read one `CompiledRule.Deferred`, and the world host's rule pass and the sheet's line places (`RuleWorkContributor.Order`) read one `RuleEvaluationOrder`. A host with another pass order builds its own. At run time the one charge point (`RuleEvaluator.EvaluateOnceCore`, firings that moved something) and the one carry predicate (`RuleEvaluator`'s `Carries`) serve both the due walk and the in-place walk, and `puck test --reproduce` compares them |
| A price is a function of declarations | `RuleCompileContext.RowCapacity`, the one room `IRuleCostContext` serves every fact, search price and rewind estimate; `RecipientOracleLawTests` compares two hidden-member variants. Nothing refuses a new price that reads storage instead |
| A read audience encloses the destination's | `StateArena.ReadAudienceEncloses`, called by search and the disclosure transforms, over the restricting zones the arena derives from its own rows and layout (a catalog is reused across a policy-only redeclaration, so a list it derived goes stale). A transform's firing reads its bound live ends, `ArenaTransform.DisclosureReads` and the member reads of its own binding (`ArenaTransformBinding.Each`), which `RuleCompiler.SettleDisclosure` settles: only a member a live end selects by the binding's own key, read by that same key, is left to the bound-end check |
| A session mirror presents another stream's image only while disclosed alike | `WorldImageClasses.Judge`, the one door that binds a mirror to its class leader's (`WorldSessionMirror.Presented`), comparing `WorldRecipientView.DisclosureClass` at every delivery; review holds that the class names everything a stream's composition reads ([hazards](../../../docs/development/hazards.md#silent-invariants)) |
| A recipient's write answers alike whether a row it spells is withheld or absent | `WorldRecipientMutations.Admits`, the one door, over a footprint read from the name registry; `WriteDoorFootprintLawTests` probes every registered state position of every submitted model type, every kind's classification (`WorldRecipientMutations.JudgedElsewhere`) and every replaced section; `WriteDoorNoninterferenceLawTests` runs every vocabulary entry end to end and refuses an uncovered mutation member |
| A state write is validated only as far as its written rows reach, a rule firing's included | `WorldServer.TryValidateWrittenBindings` checks the written row's holders and each unit `WorldDefinitionValidator.TryValidateBoundUnits` reaches, both read from an index built once per document; a recipient admits each through `StateReadAccess`. An identity-bound row validates whole for every writer, and a recipient's write into a binding outside the registered units validates whole; the authority's is judged by its holders there, so no rule firing compiles the whole document on the tick. See the [bound-write checkpoint](../../../docs/plans/disclosure.md#bound-write-validation-checkpoint) and `BoundWriteValidationNoninterferenceLawTests`. |
| A host fact declares what a derived transient discloses | the compiler, through the abstract `CollectDisclosure` on `WorldFactOperand` and `WorldFactEffect`; `WorldRuleDisclosure.Classify` withholds an undeclared facet fact from every recipient but the authority; `CueDisclosureLawTests` |
| A binding's captured versions name every row its evaluation can read | `RuleEvaluator.BindingRows`, the one door every `VersionsMatch`, `CaptureVersions` and settled-write check (`WritesWithin`) takes its rows through, projecting `RuleSchedule.RowsFor` by `RuleReads.BoundOwnIndex`, the same index the operand selects its member row by; the projection is derived from `MemberIndices` alone, so a tag `RuleSchedule.Build` writes wrongly is caught only by `puck test --reproduce` |
| A skipped Level firing changes nothing | the firing's own proof in `RuleEvaluator.FireProposal` (the arena's `MoveSequence`, the journal's written rows against the firing schedule, the arm queue, the refusal serial, the host's answer from `IEffectHost.CommitStateTransaction`) and the one version door `RuleEvaluator.VersionsMatch`; `puck test --reproduce` replays with every schedule off (`WorldRuleHost.JudgesEveryBinding`), which judges every binding of every rule in place and fires every Level gate that holds, and compares hashes. Nothing but that replay catches an effect whose `CollectReads` omits a row it reads |
| A binding a due list did not visit would have answered the same | the arena's one change door (`StateArena.TryReadCellMoves`, fed where every row version moves), the host's fact moves, and the same replay, which visits every binding |
| A fact the sheet prices by change is one the host versions | `WorldRuleHost.TryScheduleFact`, which throws for a fact `WorldFactsCompileContext.Rests` answers for and no source names |
| A row's content number names one content | `StateArena.SettleContent`, called by the one door every version moves through (`BumpRowVersion`): numbers are compared only for a settled commit that changed the row's number cells alone, and every other move empties the row's memory |
| Same input, same state | row digests in `StateArena.ComputeHash`; `puck test --reproduce` compares two runs and recomputes every tick |
| A search job keeps its walk across a mint elsewhere unless its own mints could now answer differently | the one ceiling door `StateArena.FitsCeilings` (`RefuseHeadroom` for a vector, journal or host growth refusal) reporting to the `ArenaHeadroomWatch` a walk registers, read by `ArenaSearch.HeadroomStands`; a new ceiling comparison in `StateArena` that skips the door is caught only by review |

## Open gaps

- **Three disclosure models.** `WorldRecipientView` is the new one;
  `WorldStateDisclosure` statics and `WorldStateReadView` remain until the
  plan's step 6; bodies are disclosed spatially by `WorldObserverDisclosure`
  beside both ([disclosure plan](../../../docs/plans/disclosure.md)).
- Rule-fault follow-ups are in [the rule-faults packet](../../../docs/plans/open-items.md#rule-faults),
  evaluation cost in [the job-system memo](../../../docs/plans/engine-job-system.md#rule-evaluation-stays-serial).

## Verify

- Library laws, headless and GPU-free, one suite per project:
  `tests/Puck.State.Tests`, `tests/Puck.State.Rules.Tests`,
  `tests/Puck.State.Topology.Tests`, `tests/Puck.State.Generators.Tests`,
  `tests/Puck.State.Vectors.Tests`, `tests/Puck.State.Search.Tests`. Several
  also check the tick path allocates nothing once warm.
- What authors wrote keeps its meaning: `tests/Puck.State.Rebuild.Corpus`
  compiles, decompiles and recompiles every shipped `.puck` source.
- The rules lab (`worlds/debug/labs/rules.puck`) composes ordering, a capped
  sweep, a fixpoint group, the standard's timers and a drive hold; its `test`
  blocks are its verdicts, and as a benchmark route the run's `run.json`
  keeps each chapter's measured rule sheet. A benchmark chapter's `arrival` judges only
  pose gates, so a route of state expectations reads "arrived" whatever they say:
  the verdict is `puck test`'s.
- Counted work per chapter: `puck benchmark --headless` reads the `state.rules`,
  `state.search` and `state.arena` counters and the bytes each frame-thread part
  allocated (`frameThread.partsBytes`); `puck host allocations --pid <World>`
  names the allocating sites.
- A world's own verdicts: `puck test worlds/debug/<name>-tests.puck --jobs 1`,
  with `--reproduce` for anything that reaches the hash; it boots a World, so
  the lead runs it from a lane's verification request. `rule-faults-tests`,
  `unbiased-draws-tests`, `snapshot-partitions-tests` and `chess-tests`
  exercise this area; the debug-based `go-tests` and `reversi-tests` are held
  while the gallery ruling stands (AGENTS.md). The board games' lab
  (`worlds/debug/labs/board-games.puck`) holds chess and the card games, not Go
  or Reversi.
- Live: `world.state`, `world.why` and the rule trace over stdin
  ([verify state changes](../../../docs/reference/state/testing.md) maps each
  change to its check; its canaries table names checks quarantined under
  `experimental/`).

## Look-alikes

- `world.match` and the document `patterns` section match words over board
  cells; `inputPatterns` match timed input history (`input`).
- Operator document undo and history seek (`WorldPersistence.ApplyUndo`,
  `WorldHistory`) are not the arena's turn undo; the replay tape
  (`puck-world` replay) is not a scoped replay image.
- `ArenaTransforms.TryShuffle` draws through a refusable draw site;
  `Pcg32XshRr.Shuffle` draws unrefusably. They are different source
  contracts, not duplicates.

## Route adjacent work

| Skill | Route there for |
|---|---|
| `puck-world` | Rule sugar and its lowering, the tick order, grants and refusals, `world.state` and other verbs, booting and running a World. |
| `puck-dsl` | `.puck` grammar for `state`, `rules` and `search`, the compile and lint verbs, PUCKnnn diagnostics. |
| `maths-usage` | Fixed-point types, seeded streams and hashing primitives a state value or draw uses. |
| `physics` | Body facts a rule reads (`physics(quiescent)`), field lattices behind `field` rows, the body action gates. |
| `input` | `inputMatch`, `consumeInput` and the input operands a rule reads. |
| `verification` | Leases, the private CLI copy, flaky versus failing scenarios. |
