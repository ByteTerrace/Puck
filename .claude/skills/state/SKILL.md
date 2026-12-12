---
name: state
description: "Maps Puck state and rule execution: arenas, journal scopes, row versions, hashes, typed operands and faults, transforms, boards, search, generators, and draws."
---

# State

| Task | Owner |
|---|---|
| Name and store cells, pools or traits | `StateCatalog`, `StateRow`, `StateArena` and the row trait types in `Puck.State`. [Data model](../../../docs/reference/state/data-model.md) |
| Rewind state or track row changes | `ArenaJournal`, `StateArena`, `ArenaRowMirror` and `ArenaRowAggregate`. [Arena](../../../docs/reference/state/arena.md) |
| Compile and evaluate a rule | `RuleCompiler`, `RuleEvaluator` and the compiled operands in `Puck.State.Rules`. `OutcomeAnalyzer` checks how callers use their results. |
| Work with boards or search | `CompiledTopology`, `BoardQueries`, `BoardMask` and `IArenaSearchJudge` in Topology and Search. |
| Add or change a transform | `StateTransform` in State, then `RuleCompiler.Transforms`, `ArenaTransform`, `ArenaTransforms.TryApply` and `Disclosure.CollectAccesses` in Rules. A transform that publishes derived cells writes through `ArenaTransforms.Publication` and asks `AdmitsPublication`; one that keeps derived state across firings (`components`) keys it by arena and follows its rows with `ArenaRowMirror`. [Transforms](../../../docs/reference/state/transforms.md) |
| Work with random draws or distributions | State's generator traits and `StateGeneratorDistribution`, over the exact primitives in Maths. |

## Contracts that bite

- A fact's `CollectReads` names only what its own body reads. The walk takes the rest from the shapes the evaluator dispatches on: every operand's `Addresses` (`RuleDataflow.CollectOperand`), every effect's sources, value source and addressed key and live row at any depth (`RuleEffects.CollectReads`), and a rule's controls in evaluation order (`CompiledRule.CollectControls`). A transform's resolved writes must all appear in `ArenaTransforms.CollectAccesses`, or its compile stops.
- An `audience:` rule is guaranteed by the arena, never by that walk: `RuleEvaluator` installs the binding's `ArenaFence` (`StateArena.ExchangeFence`) and the arena then refuses every row the audience's readers may not read, for a read, a write or a version alike (`StateFenceException`, counted `WithheldFromAudience`). A new public member of `StateArena` that names a row starts with `Admit`; `ArenaFenceLawTests` fails one that serves a withheld row or is unclassified. Work that follows every rule's rows inside a visit (a due list's drain, the host's books at a commit) runs through `LiftFence`. The compiler's `RuleAudience.Require` over `RuleDataflow.CollectDecisions` (reads and writes) is the early refusal only.
- A sweep the due list leaves alone must be one an in-place sweep reproduces. The due list wakes a rule only from what its `RuleSchedule` declares (`RuleDueList.Follow`), so whatever chooses a sweep's bindings declares everything that choice reads as the schedule's `SweepSet`, with the changes that matter: `Members` (a row's keys and order), `Values` (keys held by their cells' values), `Fact` (one scope of a host source, or `FactRead.Whole` for any move of it). The declaring places are `RuleEvaluator.SetOf`, `RuleIteration.TrySchedule` and `IRuleOwner.TryScheduleSet`; a set that declares nothing is swept every tick. A new set or input gets a case in `DueListParityLawTests` or `RuleScheduleParityLawTests`, which run one script scheduled and in place. [The decision](../../../docs/decisions/state-and-language.md#rule-evaluation-is-proportional-to-change).
- Declare computed read addresses in `IRuleOperand.Addresses`. The evaluator resolves keys before the read. Preserve the distinction between a fault, a closed gate, and an ordinary absent value. Effects commit through `RuleEvaluator.Commit`.
- A paced arg fold (`argmax(row, x -> score, perTick: n)`, the source of a write into a `paced` table) keeps its walk in rows the catalog generates beside the table (`StatePace`), and `PacedFoldEffect`'s one door (`RuleEvaluator.FirePaced`) alone reads and writes them, restarting a walk whose inputs' stamp moved. [Weigh an arg fold over ticks](../../../docs/reference/state/expressions.md#weigh-an-arg-fold-over-ticks).
- Side state that survives between firings must rewind with the arena. Implement `IJournalParticipant` and call `ArenaJournal.RecordParticipant` before writing, inside the firing scope.
- Choose the row version that matches the dependency. `RowGeneration` tracks writes, `RowStructureVersion` tracks cell membership and order, and row-content tracking supports value-dependent reuse. An aggregate over an ordered walk needs the same order after a rebuild.
- Computed integer counts belong in a tally. Arbitrary keyed strings are interned. Use a window for a rolling aggregate and observe its time-dependent invalidation.
- A row's room changes only through `StateArena.PlaceRow`, which moves only that row, and a reservation lands only through `CommitReservation`, which refuses one not admitted. Admission is a function of logical state and input only: `ArenaReservation.Price` prices the rows a change touches from their capacities and declarations as if the growth moved, all of a reservation's steps together so the price is never below the work, and the retained journal ceiling is held at the steps' peak undo share, not their final one. Each price goes to one account (`ArenaReservation.Account`, read by `PriceCharged`): `Play` for play's growth, and `Administrative` for every restore (`RestoreScope`, `RestoreSnapshot`, a rewound turn's room) and for play's doors inside `StateArena.Administer` (journal-tail recovery, the paused administrative drain). `WorldRuleHost.AdmitGrowth` holds play to the tick's `simulation.rulePercent` allowance at twice its committed prices, and judges an administrative reservation alone against the same allowance, so a restore never changes what play admits in its tick; with no `GrowthAdmission` neither account has a ceiling beyond the arena's own. Every room change, a rewind's included, lands through `CommitReservation`; `ValidateScope` admits nothing, and `RestoreScope` and load validation judge the visibility they leave even when no room changes. `ReservationWorkCharged` depends on placement and is measurement only. Never cache a `CellStart` across a growth: hashes and checkpoints read logical positions, and a move or shrink re-addresses entries through one `IArenaEntryMap`.
- `RestoreSnapshot` judges everything only the live arena can (its compact replacement, the final keys and visibility together, undo and the host) before the twin, and writes only after both pass, so a refusal leaves the arena untouched.
- Retained undo keeps entries only in turns a rewind can still reach. A turn stops being rewindable only through `ArenaUndoGroup.Lose`, which every out-of-scope change, scope or snapshot restore, and dropping shrink reaches through `StateArena.MarkOutOfScope` and `TryMap`.
- An arena holds only state its checkpoint restores. `StateCatalog.Compile` admits ordered zones only as kind Bool, and `TryValidateRelations` judges seeds at creation, commits at the transaction boundary, and a snapshot on a twin before `RestoreSnapshot` writes anything.
- Nested exact clocks need coefficient and value bounds from `StateAdvance`. Preserve these at every composition and settle dependents when an ancestor clock changes.

## Check the behavior

Compile the authoring document with `puck compile --validate <source>`. For a firing change, ask for a focused lab run with `world.state` before and after the command, then exercise rollback. For a new read dependency, check that a change to the computed key invalidates only the work that depends on it. [State in worlds](../../../docs/reference/state/worlds.md). The [state reference](../../../docs/reference/state.md) maps the rest.

## Route adjacent work

| Skill | For |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | Parser and lowering for the authored form. |
| [puck-world](../puck-world/SKILL.md) | Tick, authority, disclosure and replay boundaries. |
| [input](../input/SKILL.md) | Input facts and retained gesture state. |
| [maths-usage](../maths-usage/SKILL.md) | Exact arithmetic, hashes and randomness. |
