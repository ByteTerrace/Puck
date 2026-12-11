# A body's state behind one write door

Move body simulation continuation behind versioned value-type section holders (`Versioned<T>`, `VersionedArray<T>`, record holders in `Puck.State`) so authoritative continuation hashing (`WorldPopulation.AppendContinuationHash`) encodes only moved sections (~44–78 KB/tick vs 5.3 MB/tick) and rule fact derivation (`WorldRuleHost.DeriveFacts`) visits only written slots.

Today the body's Action section, both Input sections, lane recency, register writes, durable input and script actors sit behind holders (`WorldBody`'s `Versioned`, `VersionedArray` and `VersionedRecord` fields), with section capture images, `WorldContinuationMemo`, shared `IndexVersions` and the `DOOR001`–`DOOR003` analyzers. Everything not yet behind a holder folds through `WorldContinuationMemo` or encodes every fold.

## Steps

Land in order; verify each against `WorldReplayProbe.VerifiesIncrementalHash` (`puck test --reproduce`), reflection codec coverage, and deterministic `world.counters world.tick` counts:

| Step | Size | Lands | Check |
|---|---|---|---|
| **D5. Pose, Motion, Clocks, Tape & configuration** | Large | Move remaining `WorldBody` fields behind holders; make `WorldBody.FactHolds` a static function of Motion + configuration holders behind a derived view (`WorldBody.SetContactConfiguration` writes through the holder); simplify checkpoint restore and step snapshot to section copies; project crossings; delete `WorldBodyIntegrationResidue`. | Continuation bytes for these ranges fall from ~416 KB to ~19 KB/tick; sweep refusal laws and hall/walkthrough routes reproduce; capture -> contact-field rebuild -> capture yields one digest. |
| **D6. Contacts** | Medium | In `Puck.Physics`: value-type slot state struct, `FixedRigidWorld.Step` and association over spans, deleting manifold/slot-table objects. In `Puck.World.Server`: store contact records in the body's `VersionedArray`, delete `WorldRigidContact` and slot image, keep association list/scratch per step. | Rigid solver laws pass; every associated contact's stored state equals solved scratch and changed owners are noted; chess and go reproduce with parked islands waking/parking. |
| **D7. Entry & reader** | Medium | Move `Entry` Admission, Producer, Steering, Cadence and Navigation sections behind holders (immutable grant/revoked arrays); add `WorldBody.Profile` setter and profiled-slot set; drive continuation fold from slot notes with cached slot/segment digests under cache epoch, three-level rotating sample, open-phase guard, and per-island digests (`WorldPopulation.AppendSleepStateHash`). | Parked slots encode 0 bytes; total encoded bytes/tick drop to 44–78 KB; slot refolds equal slots noted; folding inside an open phase throws. |
| **D8. Label remaining fields** | Small | Add `DOOR004` analyzer and label all non-section scratch/diagnostic/derived fields on `WorldBody` and `Entry`. | Overwriting every scratch/diagnostic field at each capture yields identical hashes; restored derived/config fields match live bodies. |
| **D9. Followers** | Medium | Drive `WorldRuleHost.DeriveFacts` from slot notes (with recompute full-scan cross-check, rotating skipped-slot sample, and full-scan fallback during open phases): every write of `WorldBody`'s position, orientation and previous position goes through a setter that notes the slot, so fact derivation (`WorldPopulation.CollectFactCandidateSlots`) stops comparing unmoved cadence-deferred bodies, which a 10,008-body crowd shows as about 10,100 `world.tick.fact-slots` a tick; derive `PopulationPose`, `BodyActionState`, `Flock` and `Navigation` hash components from section digests (removing duplicate identity-record fold from `BodyActionState`). | Fact slot visits/tick drop from ~4,528 to written slots (~102 + rule-written); zero stale facts on replay, and `puck test --reproduce` holds; `collision` retune flipping `holdingunwalkable` wakes watching rule on next pass. |
| **D10. Rule latch** | Medium | Cache rule-name digests, key-name digests in `CellKeyTable`, and per-rule digests keyed by edge-bit version and key-table identity in `RuleLatch.AppendStateHash`. | Latch/undo laws and rule-fault tests reproduce; recompute covers latch. |
| **D11. Input owners** | Medium | Inventory `WorldInputOwner` writers, then move scalars, history ring and claim tables behind holders with per-owner digests (`WorldInputOwner.AppendStateHash`). | Input laws and walkthrough routes reproduce. |
| **D12. Write on change** | Medium | Guard unconditional Action and Input writers in `WorldBody.Advance`/`NextIntent` with equality checks; integrate turn budget behind turn test in `WorldBody.SteerUpToward`; convert idle tick-down counters to due-tick deadlines. | Filtered compares and visited slots fall toward moving bodies; re-record turn first-tick hash change. |

## Open questions

- **D6:** Confirm via split contact-store counter whether any contact owner is associated without stepping.
- **D7:** Check filtered-compare counters for `Entry` producer, steering and cadence sections.
- **D10:** Confirm which key-table and rule-set changes must invalidate the latch digest cache under `world.reload`.
- **D11:** Inventory all `WorldInputOwner` writers before moving them behind holders.
- **D12:** Rank remaining unconditional writers by filtered-compare count after D7.

---

[Plans](README.md) · [Engine job system](engine-job-system.md) · [Open items](open-items.md#the-cpu-frame)
