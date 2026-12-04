# Iteration

An author's edit shows in the running World in seconds
([the owner's ruling](../../AGENTS.md#how-a-change-is-judged)). This plan
holds the loops an author and a developer go round, how each is measured, what
makes each slow today, and the order of the work that makes them fast.

Built: `WorldIterationClock` (`world.iteration`, `puck bench loops`), staged bake reuse (`puck mesh identity --against`), live reload diff/merge/share (`WorldReloadDelta`, `WorldDocumentWalker.Share`, `WorldRebuildPreparation`), floor-first edited rebake (`SdfMeshBakeGroup.Shape`), `WorldSourceWatch`, `world.pins`, `world.undo` replay over reloads, `SdfProgram.SharesField`, incremental irradiance proxy/budget pacing, and single-round-trip GPU surface sampling (`SdfFieldFormulas.EdgeRoot`, `SdfSampledLattice.SurfaceRows`, `SdfMeshPathBake` chunk workers).

## Open work

### 1. Live edit & authoring loop

1. **Row-level reload deltas and parallel lowering (authoring loop step 3b).** `WorldReloadDelta` still merges a whole changed root member list and serializes both revisions once (`WorldDefinitionMembers`). Hand changed source units directly from the compile session as row-level keyed deltas, and parallelize independent module lowering. *Check:* for a one-value edit, the first after a boot included, the session's counters read one source lowered, a handful of rows merged and no whole-document serialization, and the incremental-equals-clean law (`IncrementalCompositionLawTests`) passes over an edit corpus drawn from the debug world.
2. **Narrow document validation (step 5).** Every install other than a state-value edit still validates the whole candidate (`WorldRebuildPreparation` full install). Validate only touched partition units on reload, reusing `WorldDefinitionValidator.TryValidateChange`; the [disclosure checkpoint](disclosure.md#validation-partition-checkpoint) tracks the remaining dependencies. *Check:* `world.boot.validations` counts how many units each edit reaches, for the delta and for `world.row.set` alike.
3. **Content-keyed derived store (step 6).** Move remaining per-path compilation and lowering caches to content-addressed keys so branch switches and multi-world edits hit without re-parsing. *Check:* two checkouts at one commit share every entry (hits counted, no misses), and an edit to a renderer file misses no compile.
4. **Record edit deltas on replay tape (step 7).** Today a recorded reload stores a path and content pin and re-reads the file on replay; record the keyed edit delta on the tape so replay is self-contained. *Check:* `puck test --reproduce` over a scenario that edits a source mid-run passes with the working tree restored to its starting state.
5. **Save by derivation and shade decompilation (step 8).** Write in-world edits back through the source tree without clobbering module calls, including decompiling edited shade programs cleanly. *Check:* in the debug world, a palette colour changed by `world.row.set` on a template-written creation saves into the call that passed it, `puck format --check` still passes, `git diff` shows that one span, and the decompile round trip holds over the shade corpus.
6. **One built CLI (step 9).** The CLI lives in the build store with a stub as `puck`, and the reinstall and lane-copy procedures are deleted from the skills. It needs nothing from the other steps and can start at any time. *Check:* in a fresh worktree `puck --version` names that worktree's sources with no manual step, and a rebuild while the language server runs succeeds.
7. **Template expansion caching (step 10b).** Values are kept (`DocumentKeptEvaluations`); a template's statements still expand again, because a template body writes into the object it expands in and into compile-wide state through separate sinks. Keeping an expansion needs one door those writes pass. *Check:* a value tuned through a shared `let` and the same value as a literal reach the frame with the same counted lowering work.
8. **Editor LSP on live World session (step 11).** Let the language server read live schema, diagnostics and running-world state from the active World session instead of cold-parsing the whole tree on each keystroke. *Check:* an error introduced in a gallery source that only the composed world refuses appears on its line in the editor without a reload.
9. **Frame-thread emission off the main thread.** `SdfCompositionFrameSource.CaptureFrame` still runs every emitter's `Emit` on the frame thread when content changes. Snapshot presentation inputs on the frame thread (matching `WorldFramePresenter.RebuildStaticField`) and emit on the job pool.

### 2. Live look & gallery reload gaps

- **First palette edit rebuild:** confirm and fix why the first live palette colour edit can trigger a wider rebuild than subsequent edits.
- **Material-targeted GI relight:** `SdfMeshIrradiance.MaterialsKey` currently bumps the whole local lighting version on any material edit. Index which probes hit each material (and propagate bounce on later sweeps) so a single colour or emissive edit relights only affected probes instead of the full volume.
- **Per-cell reload pins:** verify `world.exposure pin` and `galleryFill` survive per-cell / presentation reloads without resetting or leaking across cells.
- **Light reuse across boots:** cache traced probe hits and relit cubes keyed by static draws and layout so an unchanged scene boots lit instead of starting from zero bounce; upload only top-level scene changes. *Check:* the boot loop's `world.iteration` line reports `lit` within seconds of `meshes` on the debug world in the quiet window.

### 3. Cold bake checks & candidates

1. **Quiet windowed readings owed:**
   - Staged reuse on windowed debug world (empty store vs warm vs simplification edit vs field-kernel edit: bake time, checkpoint hits/misses, GPU dispatches, disk bytes).
   - Cold bake held vs free-running and cold arrival in play (`puck bench startup --bake` under `puck lease quiet`, target ~60 s per backend), plus readings for single-round-trip `SurfaceRows`, `puck kernel-statistics` for gradient/surface kernels, and `puck mesh audit`.
   - Windowed live-edit checks still owed: state-row-only reload (`state rows re-seeded 1`), colour edit baking zero groups, form edit baking only that creation floor-first, and `puck test --reproduce` over a mid-run reload.
2. **Simplification & merge tail.** If quiet profiles still show CPU tail in `SdfDualContouring.Merge` (piece numbering, plane gather, settle walk, quad collapse) or `SdfMeshCollapse` (`TryCollapse` and fan measures), parallelize the serial remainder or evaluate an attribute-quadric collapse (must pass `puck mesh audit` at all rendered levels, see [visibility](visibility.md) V3b).
3. **One shared cross-backend mesh store (judged separately from cold bake).** Write a short memo fixing shared product naming (source program, authored parameters, writer+reader byte-format version), analytic attribute verification at receiver tolerance, and fetch-vs-bake pricing (with disclosure under [disclosure](disclosure.md#presentation-and-derived-product-disclosure)). Prototype: (i) desktop D3D12 ↔ Vulkan reuse verified by audit; (ii) cross-process public mesh fetch beside refused private fetch and tampered-mesh rejection (removed part, swapped material id, flipped normal patch); (iii) RTX ↔ Steam Deck exchange once Deck hardware is tested.

---

[Plans](README.md) · [Open items](open-items.md#bake-proportional-to-change) · [Edit to running](open-items.md#edit-to-running-hot-reload-and-boot)
