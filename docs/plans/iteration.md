# Iteration

An author's edit shows in the running World in seconds
([the owner's ruling](../../AGENTS.md#the-bars)). This plan
holds the loops an author and a developer go round, how each is measured, what
makes each slow today, and the order of the work that makes them fast
(`WorldIterationClock`, `WorldReloadDelta`, `WorldSourceWatch`).

## Open work

### 1. Live edit & authoring loop

1. **Row-level reload deltas and parallel lowering (authoring loop step 3b).** A reload's delta still reads each changed root member whole (`WorldReloadDelta.Between`, `WorldDefinitionMembers.ShareUnchanged`). A one-colour edit in the debug world changes one prototype, and parsing, diffing, proving and sharing the whole `prototypes` member costs several times what slicing both revisions does. Cut a changed keyed member row by row from the members' canonical bytes, parsing only the rows whose bytes moved. Then hand changed source units directly from the compile session as row-level keyed deltas, and parallelize independent module lowering. [The authoring loop's build order](iteration/authoring-loop.md#build-order) holds this step's check, as it does for each numbered step below.
2. **Narrow full-install validation (step 5).** A value install validates its touched state rows, and a presentation install only the partition units its change reaches (`WorldDefinitionValidator.TryValidateChange`); neither compiles rules. Every other install still admits the whole candidate (`WorldRebuildPreparation`, `WorldDefinitionValidator.TryAdmit`). Validate a full install's change the same way, keeping the live programs when the change does not reach the document partition. The [disclosure checkpoint](disclosure.md#validation-partition-checkpoint) tracks the remaining dependencies.
3. **Content-keyed derived store (step 6).** Move remaining per-path compilation and lowering caches to content-addressed keys so branch switches and multi-world edits hit without re-parsing.
4. **Record edit deltas on replay tape (step 7).** Today a recorded reload stores a path and content pin and re-reads the file on replay; record the keyed edit delta on the tape so replay is self-contained.
5. **Save by derivation and shade decompilation (step 8).** Write in-world edits back through the source tree without clobbering module calls, including decompiling edited shade programs cleanly.
6. **One built CLI (step 9).** The CLI lives in the build store with a stub as `puck`, and the reinstall and lane-copy procedures are deleted from the skills. It needs nothing from the other steps and can start at any time.
7. **Template expansion caching (step 10).** Carry the [root declaration prepass and module instances](#keeping-a-template-expansion-step-10) through the expansion cache.
8. **Editor LSP on live World session (step 11).** Let the language server read live schema, diagnostics and running-world state from the active World session instead of cold-parsing the whole tree on each keystroke.
9. **Frame-thread emission off the main thread.** `SdfCompositionFrameSource.CaptureFrame` still runs every emitter's `Emit` on the frame thread when content changes. Snapshot presentation inputs on the frame thread (matching `WorldFramePresenter.RebuildStaticField`) and emit on the job pool.

### Keeping a template expansion (step 10)

Statement-position calls that reach `ExpandTemplateInvocation` use the same
kept-evaluation store as functions and bindings. The compiler proves lexical
reads in the declaration scope and argument reads in the invocation, including
the reads that choose declaration names. It rebuilds the overlay from the kept
bytes and lands it through the ordinary merge. The proof checks source spans,
records reads of the specific world rows the body asks about, and applies
catalog writes in order. A failed proof rewinds its catalog writes before
lowering begins. Cached binding heights contribute to the same depth budget
as evaluated reads.

The root declaration prepass still expands calls to discover names for forward
references. Preserve those bound invocations through root emission so their
outputs can use the same overlay path. Extend that path to module instances
once their nested annotations and exports can be replayed. Measure how much
work remains after an unrelated library edit and an unchanged recompile.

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
3. **The bake's take behind the identity's boundary.** `SdfMeshPathBake.TakeUnderGate` decides which lattices a dispatch batches, which it splits and which samples it reuses, never a sample's answer, yet it is a member of the bake's code identity: any change to the take moves the identity and every store bakes again. Its limit and price already stand behind `CodeIdentityBoundary`. Move the take into a type of its own marked the same, and give each member reached only through it a neutrality reason. *Check:* a change to the take's batching leaves `puck mesh identity --against` the build before it reusing every stage.
4. **One shared cross-backend mesh store (judged separately from cold bake).** Write a short memo fixing shared product naming (source program, authored parameters, writer+reader byte-format version), analytic attribute verification at receiver tolerance, and fetch-vs-bake pricing (with disclosure under [disclosure](disclosure.md#presentation-and-derived-product-disclosure)). Prototype: (i) desktop D3D12 ↔ Vulkan reuse verified by audit; (ii) cross-process public mesh fetch beside refused private fetch and tampered-mesh rejection (removed part, swapped material id, flipped normal patch); (iii) RTX ↔ Steam Deck exchange once Deck hardware is tested.

---

[Plans](README.md) · [Open items](open-items.md#bake-proportional-to-change) · [Edit to running](open-items.md#edit-to-running-hot-reload-and-boot)
