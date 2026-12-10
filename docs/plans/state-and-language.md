# State and the authoring language

One live state substrate, deterministic semantic pricing, a composable `.puck` authoring language, and worlds as tests. Settled choices live in [state-and-language decisions](../decisions/state-and-language.md) and substrate contracts in [State and rules](../reference/state.md).

## The forcing world

`worlds/debug` is the proving ground: reusable modules from `worlds/standard/`, two independent cabinet instances, pool claims/releases, and cross-authority record transfers. Missing capabilities from quarantined `experimental/` worlds are inventoried and ported into debug-world exhibits rather than reviving experimental sources.

## Open packages

### C1 — Ceilings as prices

Feeds [S10 step 7](#s10--the-state-review)'s single deterministic semantic allowance (deleting the reference-cycle model). Remaining accounting and report gaps:
- Charge line-of-sight envelope field-program visits and grid accesses, refused speculative prefixes and their rewind costs, and search restart/replay/cancellation/output work in the semantic sheet.
- Emit source-attributed reports distinguishing known, unmodeled and overflowing work that survive budget refusal and expose arena bytes separately from measured physical headroom, shared across server, console, browser and portal.

### S6 — Modules, and the forcing world

Remaining work on the module expander (`module`, `use`, `import`, `export`):
- Integrate reusable modules in `worlds/debug` and `worlds/standard/` with authored tests and source-attributed refusals.
- Namespace remaining flat module declarations under `alias$name` (spawn points, kits, look names, cameras, navigation domains, property names); support dotted `alias.name` on JSON imports; refuse aliased pool/host-pool collisions in JSON composition; include deal variant maps in export checks.

### S7 — Records and pools

Remaining work on `record`, `pool`, `claim` and `release`:
- **Remote home adoption:** transfer identity-owned records across separate authorities with signed provenance and an authority-to-package map, closing the debug-world cross-authority round trip.
- **Timed and policy row traits on records:** support row-only traits (`dynamics`, `cycle`, `phase`, `visibility`, `knowledge`) on record fields without changing their semantics before converting remaining row-based consumers.

### S8 — Tests are worlds

Remaining gaps on `test` blocks and `puck test`:
- Ship authored tests for every reusable debug-world module (green under `--reproduce`) and delete C# laws pinning those worlds' gameplay.
- Add concise surface syntax for standing/walking/channel steps and yaw in pose steps, plus a rule operand over recorded command refusals.
- Add browser-host test execution to prove server-vs-browser determinism: `puck test` (`src/Puck.Cli.Worlds/Test/TestCommand.cs`) has no browser host, and the browser host has no command ingress or authoritative server for one.
- Close remaining game-test coverage: guarded `phaseOf` advance in Hidden ranks and Hearts, `player.leave` in Arena, `nearest` args in Word spy, and a Reversi search job if needed; when ported to debug exhibits, grow Snake past 6 segments via `history(row, age)` and play a full Word spy round.

### S9 — The authoring consensus

Wave 1 (`with`, `function`, compound assignment, one expression language, one bracket rule, computed writes, `derivedFaceScreens` derivation) is largely built. Remaining work:
- **Wave 1 follow-ups:** convert gallery text runs and emboss runs to `with`; derive a world's body capacity in the engine (the owner's G7, [decision](../decisions/state-and-language.md#ergonomic-is-optimal)) in place of hand-summed totals such as `galleryWorldCapacity` in `worlds/gallery/gallery-world.puck`, and replace index-computed grants (`subject: "body:3"` in `worlds/debug/possession-tests.puck`, `$"body:{fifthBody}"` in `worlds/gallery/time-field-tests.puck`) by addressing pieces through their placements (`reserve + inhabitants`).
- **Wave 2:** unify every condition as an expression (HUD visibility, placement responses, element text, action gates, view and camera weights) with no JSON showing through, reading the subject as `self` and writing action effects as assignments; name a seat's bindings and HUD in `playerDefaults` and delete the positional choice in `WorldIdentity` ([the rulings](../decisions/state-and-language.md#the-authoring-consensus)); strip remaining noise fields (`mode: Level` default, single hash spelling).
- **Wave 3:** names for bodies and identities with dot reads; one composition construct; typed test steps with `eventually`.
- **Wave 4:** complete state sugar; one rule grammar for cartridges; one authorization declaration; creation axes and rotations (owned by [modeling authoring](modeling-authoring.md)).

### S11 — Ergonomic is optimal

The designs the owner chose under the ruling are recorded in
[the decision](../decisions/state-and-language.md#ergonomic-is-optimal); the
one still open, G7, is S9's wave 1 follow-up.

**What the hidden-information games met** that a game spells around rather
than a language gap: a rule's write never mints a key in a keyed row (only a
pile takes new members), so every chat slot, audience cell and vote is
declared up front, and a literal-key read of a cell no seed declares is
refused at validation (`StateCellUndeclared`); a search job restarts whenever a
row it reads changes and `observe` restamps every remembered cell, so a job
scoring over a `knowledge` row finishes only when the observe runs on change.

### S10 — The state review

Remaining steps in order:
- **Step 0:** Align parallel rule evaluation with the [engine job system](engine-job-system.md) state/jobs ownership contract (fixed partitions, declared read epochs, partition scratch, deterministic commit/slot/key order, snapshots only at publication boundaries).
- **Step 1:** Verify addon reads and change deliveries against per-recipient disclosure: the [disclosure](disclosure.md#the-build-order) harness's step 0b, which adds the mounted addon as a compared principal.
- **Step 4:** Hash and checkpoint remaining uncaptured machine states (applied screen operations, live coupled links, enabled rewind history; running addons are already captured).
- **Step 5:** Complete continuation rewind in `WorldScopedReplayRuntime`, `ArenaScopeSnapshot` and `WorldPersistence.Checkpoint.cs` covering timed, vector and pool rows (first consumer: chess undo).
- **Step 6:** Migrate entities to records in pools with references, seats as entities, and chess pieces migrated.
- **Step 7:** Edges as values, versioned facets, explicit rule order, key-name reclamation, rare traits as facets, and one deterministic semantic work allowance (folding C1 and search aggregate yields/shares, deleting the reference-cycle model).

### Additional open items

- **Per-key versions for keyed sweeps:** measure keyed-sweep rule evaluations per tick against changed keys on a many-key world; if redundant, track per-key `IndexVersions` in `RuleSchedule` / `RuleEvaluator.VersionsMatch` so only changed keys re-evaluate with identical state hashes.
- **Rule faults:** queued body-target generations, proposal-owned host scratch, source-read timing choice and measurements ([open items](open-items.md#rule-faults)).
- **Decisions & `$bodies`:** document or lift the restriction refusing `$bodies` sweeps in decisions and browser rule hosts (`ILiveBodies`).
- **Deferred games** (build only if their capability remains unproven elsewhere): Landlord (ring topology, escrowed trade, `overflow: refuse`, `sort`), Wordguess (text pattern algebra, guess ring), Match-3 (`stabilize` cascades, refill draws), Hexcolony (Hex+Graph, longest route, UCT with chance), Tower defense (`nav`, `board(pathCost)`, flow-field `stabilize`), Ribbon (Penrose tiling generator, de Bruijn ribbons, enclosure > 64 cells).

---

[Plans](README.md) · [Decisions](../decisions/state-and-language.md) · [Open items](open-items.md#next)
