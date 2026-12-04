# Disclosure

Information-flow noninterference across state reads, writes, declarations, presentation and derived products: a recipient's delivered bytes, outcomes and pixels depend only on what its grants entitle it to observe.

Built: the noninterference harness and fuzzer (`puck disclosure`, `WorldDisclosureFixture`, six fixtures green across read/write/layout pairs), `WorldRecipientView`, `WorldDeliveryCursor`, `WorldDisclosureImages`, recipient-scoped sequences (step 1), view-gated reads (step 2), policy-uniform write refusals and `sealedInbox` (step 3), re-dealt disclosed placements and `$back$<slot>` (step 4), live `Operate` grant and escalation closures (D1), derived structural write footprint (`WorldMutationNames`, `WorldRecipientMutations`, `WorldRowDeclarationNames`), bound-write unit validation (`WorldServer.ValidateStateTransaction`, `WorldDefinitionValidator.TryValidateBoundUnits`), partitioned document validation (`WorldDefinitionValidator.Partitions`, `TryValidateChange`), and D0b1's first checkpoint (`StateRowDeclaration`, `StateReadAccess`, `WorldOperatorAuthority`, replica draw-secret stripping, `WorldDocument.TryPrepareMutation`).

## Open build order

No step widens recipient admission before its protection lands; conservative admission stays until its replacement completes.

| Step | Lands | Check |
|---|---|---|
| **0b. Remaining harness ingresses** | Feed QUIC socket peer, mounted WASM addon (`WorldAddonRuntime.Cells.cs`), federated traveller, and mid-run `Observe` revoke/regrant into `puck disclosure` transcripts. | Paired wire/ABI events and session lifetimes compare equal across all fixtures. |
| **D0a. Actual witnesses** | Extend typed payload/fuzzer vocabulary for W1–W8, H1–H3 (remaining board/search conditional iteration forms) and M5/M8, keeping positive controls and `RecipientOracleLawTests`. | Record first difference or refutation for each witness. |
| **D0b1. Finish declarations & acquisition wall** | Complete world-wide declarations carrier, compiler/evaluator migration (removing `IStateReader.Arena`, seeded rows in `RuleCompileContext`, lazy authority binders, and raw server/staging exports), migrate remaining operator commands/composition roots to `WorldOperatorAuthority`, add `DISC001` analyzer and remaining build-negative fixtures in `DisclosureSurfaceLawTests`. | Build-negative fixtures reject raw definition/arena/seeds/callback escapes; `DISC001` passes on moved consumers. |
| **D0b2. Static closure & validation units** | Narrow remaining cross-section reads out of the `document` partition (state declarations, placement reservations, identity-bound references, unbound sections); build declaration-derived security universes and transitive reverse closure; partition binding/relation/input validators. | H1 variants equal; unlisted read faults; count sparse/HUD-bound writes on 1/400-row, 1/1000-recipient workloads. |
| **D0b3. Host preparation & reservations** | Move envelope, face, population, solids, adjacency, spatial, machines, addons and input selection (`Input.TryPrepareAll`/`TryPrepareBodies`) onto declared reservations or transaction reads with no raw host store or late refusable install. | Public placement edit succeeds across restricted-deal variants; prepared results install without revalidation. |
| **D0b4. Authority maintenance** | Settle dirty units under authority access for rule, clock, draw, value and operator commits; commit index and state atomically and roll back host + arena on validation fault. | Interleaved rule firings and recipient edits leak no pending work; full validator agrees after every commit. |
| **D2. Neutral refusals & addon verdicts** | Return uniform neutral text/code at existing doors (operator-only detail); switch addons to bind-by-name with per-cell verdicts and delete `NotDisclosed`. | `SessionWriteDoorLawTests` and `RecipientOracleLawTests`; mixed absent/withheld addon writes both answer `NoSuchSubject`. |
| **D3. Guard read universe** | Evaluate all user and engine-built guards (including reflow `ExpectedInputs` and spatial reads) over entitled delivered images; remove empty-selection and policy-tier shortcuts. | Replica/lower-tier cell, input, spatial and `Placeholder` guards obey entitled images. |
| **D0d. Adjacent read handlers** | Move parked-body queries and HUD template reads onto caller-stamped restricted operations behind the acquisition wall. | W8 paired transcripts (counts, deadlines, lifetime) compare equal. |
| **D4. Authored writable scopes (operator-only)** | Add `writeScopes` schema/DSL, structural membership, policy templates, durable contributor stamps, static closure, total exports, row/key/byte reservations and runtime outside-growth caps. | Round-trip laws; refuse forged stamps, cross-partition domains, outside bindings/rules and overcommit. |
| **D5. Proportional scope installation** | Operator-only scoped append/reshape/remove in reserved ordinal regions with generation-safe handles, tombstones and deterministic partition-local key compaction. | Bounded storage under lifetime name churn; zero outside rows validated/compiled/copied. |
| **D7. Rebuild & policy transitions** | Re-offer scope rows through typed checks on restart/reload/reset/load/source replacement; widening publishes existing data, narrowing reseeds. | Eligible declarations survive restart/reload/reset; shrunken quotas/removed scopes drop deterministically. |
| **D6. Open scoped input & migrate consumers** | Open scope grants and partition read/write doors; migrate auction bids, granaries feed and public-scoreboard addon bindings off default-tier workarounds. | Two bidders cannot read/overwrite each other's rows; hidden outside churn cannot affect partition quotas; harness green across addon/peer/local ingresses. |
| **D0c. Switch general writes** | Route Replica general writes, console raw edits, typed addon writes, detached composition, transforms and batches through the prepared-result door; retire low-tier general forms. | W1–W7 and H1/H2 equal with positive controls; no raw recipient prepare/install caller remains. |
| **6. Delete legacy disclosure adapters** | Delete `WorldStateDisclosure`, `WorldStateReadView`, redundant `view.Withheld` branches and timeline lambdas once D0c/D0d/D6 finish; update docs. | `puck references WorldStateDisclosure` returns nothing; harness green over all fixtures and fuzzer. |
| **7. Red team** | Build an `IPuckExtension` seating AI agents over paired worlds (including `world.state.similar`); promote every discovered leak into a fixture script. | Red-team run finds zero leaks across all fixtures. |

## Presentation and derived-product disclosure

1. **Withdrawal chokepoint (steps 3–5 remaining).** Authority-decided revocation cuts and in-order stream delivery exist; remaining steps close presentation reuse leaks:
   - *Step 3 — Withdrawal reset & generation-owned cells:* reset revoked viewer state cleanly and gate async GPU job installs (nested images, temporal history, derived lighting) by access generation so pre-revocation jobs never install forbidden pixels.
   - *Step 4 — Mirror per span & holder per route:* keep presentation mirrors scoped per access span and hold active content together with its entitlement token per route so rate-held, paused or standing views (`SdfWorldPasses.Refresh`) immediately drop withdrawn pixels without evicting other entitled viewers.
   - *Step 5 — Presenter owed replacement:* bind permitted or authored fallback output immediately when access narrows inside `disclosed` or revokes entirely, verified on a held-refresh frame with an in-flight GPU job.
2. **Shared derived-product fetches.** Admit cross-process/shared-store mesh fetches only for publications whose analytic source program the viewer may observe; verify against tampered products (removed part, swapped material id, flipped normals) alongside [iteration](iteration.md#3-cold-bake-checks--candidates).
3. **Light across portal openings.** Gate destination-published pre-exposure portal light (both directional samples and averages — coarse averages still leak private deals) per viewer on the destination authority; fall back to local light on revocation. Verify by extending `WorldDisclosureRun` on `worlds/debug/shedding-disclosure.puck`.

## Other open items

- **Seat-reachable control verbs:** audit `player.confirm` (`PlayerCommandModule.Admission.cs`), `player.assign` (`PlayerAssignmentCommand.cs`) and `pipeline.commit` (`CommandAudience.Anyone`) and restrict them like `player.claim`/`pipeline.load`.
- **Growth reservation leak:** `StateArena.ReservationWork` and `WorldRuleHost.Growth` charge/admit against whole-arena reservations including hidden rows; admit memory ceilings once at load and make growth cost proportional to the growing row.
- **Search plan validation:** `WorldSearchCompilation` currently inspects live token counts/positions on every install; replace with declared relations (codes keyed over tokens, companion named by key).
- **World seed split:** separate disclosed layout seed (for noise/scatter placements/deals) from authority-only draw seed (`GeneratorEngine.ComputeSeedState`); check first whether a replica can predict hidden draws today.
- **Deferred keyframe ticks:** keep planned keyframe slot indices in `WorldPersistence.TryCaptureCheckpointCore` when an operator edit defers capture so keyframe timing cannot leak pending edits.
- **Body interest I1 & `world.identify`:** finish authority-granted camera/window anchor, hysteresis and priority accumulator under [replication](replication.md); confirm whether `world.identify` stays view-scoped or becomes operator-only.

---

[Plans](README.md) · [State and language](state-and-language.md) · [Open items](open-items.md#security-review)
