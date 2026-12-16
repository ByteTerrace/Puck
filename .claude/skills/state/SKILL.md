---
name: state
description: >-
  Use when modifying Puck.State or Puck.State.Rules: arenas, journals, row
  versions, fences, due lists, reservations, transforms, boards, search, or
  generators. Not for .puck syntax (puck-dsl).
---

# State and rules

## Current terrain

| Area | Primary owners |
|---|---|
| Catalog, rows, arena | `StateCatalog`, `StateRow`, `StateArena`, row traits in `Puck.State` ([data model](../../../docs/reference/state/data-model.md)). |
| Journal, mirrors, aggregates | `ArenaJournal`, `ArenaRowMirror`, `ArenaRowAggregate` ([arena](../../../docs/reference/state/arena.md)). |
| Rule compile & eval | `RuleCompiler`, `RuleEvaluator` in `Puck.State.Rules` (`OutcomeAnalyzer` enforces result handling). |
| Transforms | `StateTransform`, `RuleCompiler.Transforms`, `ArenaTransform`, `ArenaTransforms.TryApply`, `Disclosure.CollectAccesses` ([transforms](../../../docs/reference/state/transforms.md)). |
| Topologies, search, generators | `CompiledTopology`, `BoardQueries`, `BoardMask`, `IArenaSearchJudge`, `StateGeneratorDistribution`. |

## Contracts that bite

- **Dataflow & transform access accounting:** A fact's `CollectReads` reports only its own body; `RuleDataflow.CollectOperand`, `RuleEffects.CollectReads`, and `CompiledRule.CollectControls` collect the rest. Declare computed read addresses in `IRuleOperand.Addresses`, keep fault / closed-gate / absent states distinct, commit effects via `RuleEvaluator.Commit`, and ensure every resolved transform write appears in `ArenaTransforms.CollectAccesses`. Derived transform publications go through `ArenaTransforms.Publication` (`AdmitsPublication`), and persistent derived state (`components`) keys by arena and tracks rows via `ArenaRowMirror`.
- **Audience fence enforcement (`ArenaFence`):** `RuleEvaluator` installs `ArenaFence` via `StateArena.ExchangeFence`, and `StateArena` refuses withheld reads/writes/versions (`StateFenceException`). Every new row-naming public member on `StateArena` must begin with `Admit` (checked by `ArenaFenceLawTests`); trusted internal sweeps run under `LiftFence`.
- **Due-list parity (`RuleDueList`):** Scheduled sweeps must reproduce full in-place sweeps. Any binding selector must declare all read dependencies on its `SweepSet` (`Members`, `Values`, `Fact` / `FactRead.Whole`) in `RuleEvaluator.SetOf`, `RuleIteration.TrySchedule`, or `IRuleOwner.TryScheduleSet`, with parity cases in `DueListParityLawTests` / `RuleScheduleParityLawTests`.
- **Rewindable side state & paced folds:** Persistent side state across firings must implement `IJournalParticipant` and call `ArenaJournal.RecordParticipant` inside the firing scope before writing. Paced arg folds (`StatePace`) read/write only through `RuleEvaluator.FirePaced` ([expressions](../../../docs/reference/state/expressions.md#weigh-an-arg-fold-over-ticks)).
- **Row versions, tallies, clocks:** Match dependency kind (`RowGeneration` for writes, `RowStructureVersion` for membership/order, content tracking for values). Use tallies for computed counts, intern arbitrary string keys, respect rolling-window time invalidation, and preserve `StateAdvance` bounds across nested exact clocks.
- **Growth reservations, snapshots, undo:** Read [Arena reservations and snapshots](references/arena-and-reservations.md) before changing `PlaceRow`, `CommitReservation`, `RestoreSnapshot`, or `ArenaUndoGroup`.

## Verify

Validate authoring changes with `puck compile <source>` (which always validates), run `Puck.State*.Tests`, and inspect live rule firings/rollbacks via [world-operator](../world-operator/SKILL.md) (`world.state`). Full docs: [state reference](../../../docs/reference/state.md), [state in worlds](../../../docs/reference/state/worlds.md), [maths reference](../../../docs/reference/maths.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [puck-dsl](../puck-dsl/SKILL.md) | Authored `table`/`slot`/`pile`/`grid` and rule syntax. |
| [puck-world](../puck-world/SKILL.md) | Tick orchestration, authority, disclosure, and replay. |
| [input](../input/SKILL.md) | Input facts and gesture consumption. |
