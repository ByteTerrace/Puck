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
7. **Template expansion caching (step 10).** A source edit re-expands every template call in the sources that read it, whatever the edit changed. The design is [below](#keeping-a-template-expansion-step-10).
8. **Editor LSP on live World session (step 11).** Let the language server read live schema, diagnostics and running-world state from the active World session instead of cold-parsing the whole tree on each keystroke.
9. **Frame-thread emission off the main thread.** `SdfCompositionFrameSource.CaptureFrame` still runs every emitter's `Emit` on the frame thread when content changes. Snapshot presentation inputs on the frame thread (matching `WorldFramePresenter.RebuildStaticField`) and emit on the job pool.

### Keeping a template expansion (step 10)

**Where the work is.** The debug root lowers about seventy statements, and its twelve `presenting` groups carry almost all of its 31 million units of evaluation work and its warm recompile's 2.8 GB. Each group's body is template calls (`galleryStand` and the templates it calls), which the world emitter expands where they stand (`WorldDocumentEmitter.ExpandTemplateInvocation`). A recompile in a session whose kept evaluations all still stand serves under half a million units. The door (`DocumentKeptEvaluations`) keeps only a document-level `let` and a call whose arguments are literals, colours or locals. The bulk escapes it in three places:

- calls with any other argument, about 214,000 per compile;
- values evaluated in a template's own scope (its parameters, its `let`s, a loop's locals);
- values written in place in a statement's body.

A one-colour edit to a library `let` (`lookWall`) costs exactly what no edit costs.

**The unit kept** is one document template call's expansion at a statement position, keyed by:

- the template's printed form and defining file;
- the target member it writes under;
- the vocabulary.

Calls nested inside it are kept on their own, so an outer call that must expand again is served its inner calls. A module instance (`use`) is the same unit, keyed by its arguments' values.

**What its record reads** are the reads the door already records: each name looked up, with the declaration or local value found, and each binding's value taken. Two extensions make template-scope reads recordable:

- A template's parameters and its `let`s are read by value, and so are a loop's or a lambda's locals.
- A read is recorded only when it asked the constants or locals of the scope the expansion stands in. A read through other bindings (a lambda a caller passed in) marks the expansion unkept, because a proof asks every read again in that one scope.

The emitter's reads of the document being built (`WorldDocumentRoot`: declared clocks, the state section, embeddings) and of its annotations go through one accessor, which records the digest of what it read.

**The one door its writes pass** is an overlay. The expansion writes into a fresh object and into source-map entries of its own (`SourceMap.PushIsolatedEntries`), as a module use already does (`ExpandModuleUse`). Compile-wide state (generated names, declared rows and enums, discovered embeddings, pool bindings) is written through an annotation journal the record holds.

The overlay merges into the target by one merge, the same on record and on serve:

- an array appends, and its rows' source-map pointers move by the array's length;
- an object merges member by member;
- a scalar the target already holds is lowered in place instead, since its diagnostics read the target.

Serving merges a copy of the overlay, registers the moved entries, replays the journal, and charges the budget what the expansion charged. An expansion that reported a diagnostic is not kept.

**Invariant and enforcer.** An expansion is served only when its key matches and every read in its record answers the same, asked again in order in the scope it stands in. Everything it wrote is in its record. `DocumentKeptEvaluations.Through` and its proof (`Stands`) enforce the reads. The overlay and the journal are the only writes an expansion being recorded can make: a direct write to the target or to the shared source map marks it unkept.

**Order of the work.** `WorldDocumentView` is the door the expansion's reads of the document pass. What remains:

1. Bind a call's and a template's arguments before the door, so a record reads its parameters in a scope made before it.
   - For a call, make its body scope (`DocumentLowering.BodyScope`) before `DocumentKeptEvaluations.Call`, and prove it there.
   - For a template, split `DocumentLowering.TemplateStatements` into the invocation it binds (argument validation, units, the invocation scope) and the statements it yields.
   - A proof must evaluate a by-need argument in the context the body would read it in: the functions being expanded, which `InlineCall` and `ExpandAsBound` set before the body runs. A first build proved the argument before that context existed. It then served calls wrongly across the sources of one session: `worlds/standard/water.puck` reported recursion and `worlds/standard/shading.puck` a `with` over a non-object. A one-process `puck compile --validate` of every root is the check.
2. Give the emitter's compile-wide state one write door: generated names, declared rows and enums, discovered embeddings, pool bindings and composition declarations. Each is a mutable object in `DocumentScope.Annotations`, written in place, so no recorder can see an expansion write it. The door is a journal an expansion's record holds and a served expansion replays.
3. Build the overlay door for template calls on `WorldDocumentView`: the target with the overlay over it for reads, each member read noted. Use the module-use isolation the emitter already has for the overlay and its source-map entries.
4. Widen the records to template-scope reads and locals, with the scope rule above.

*Check:*

- After the `lookWall` edit, the reload's compile reports evaluation work and allocation for the `presenting` groups that read `lookLevels` alone.
- A recompile with no edit does no evaluation work.
- The kept compile's JSON is byte-identical to a fresh session's compile of the same sources. The lane's harness compares the two digests.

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
