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

**Where the work is.** The debug root lowers about seventy statements, and its twelve `presenting` groups carry almost all of its 31 million units of evaluation work and its warm recompile's 2 GB. Each group's body is template calls (`galleryStand` and the templates it calls), which the world emitter expands where they stand (`WorldDocumentEmitter.ExpandTemplateInvocation`). The door (`DocumentKeptEvaluations`) keeps a document-level `let` and a call of a document-level function, a call whose arguments its values cannot key by the reads its body makes of its parameters. A recompile in a session whose kept evaluations all still stand serves about five million units. The bulk escapes it in two places:

- values evaluated in a template's own scope (its parameters, its `let`s, a loop's locals);
- values written in place in a statement's body.

A one-colour edit to a library `let` (`lookWall`) costs about what no edit costs.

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

1. Bind a template's arguments before the door, so a record reads its parameters in a scope made before it, as a call's already are (`DocumentLowering.CallFunction` makes the body scope before `DocumentKeptEvaluations.Call`).
   - A template invocation is bound whole before any statement of its body expands (`DocumentLowering.BindTemplate`, answering a `TemplateInvocation`): its arguments validated and bound, its body's declarations indexed and renamed, the vocabulary's initializer run, and the serial its bindings start at (`TemplateInvocation.BoundAt`). Every expansion of a template (`ExpandTemplate`, `TemplateStatements`) takes its statements from a bound invocation, so the template door of item 3 can stand between the binding and the body.
   - Why the first build failed (proven by a probe build). To digest a parameter's declaration it printed a by-need argument by its source, so the binding door (`DocumentKeptEvaluations.Binding`) also kept the argument's own evaluation, keyed by its text alone. That record's proof read the argument's names outside the context an argument is evaluated in (`ExpandAsBound`). In `worlds/debug/shade-tier-checks.puck`, `flowed(waterMaterial, ...)` proved `waterMaterial` while `flowed` was being expanded, which reported recursion, and the record's work was counted twice (the 164 units). The same build with by-need bindings refused at the binding door validates every root in one process, at a fresh compile's work.
   - **Invariant.** Every read a record holds was answered within the document's constants or by a binding the evaluation made itself, except a kept call's reads of its own parameters' values, which its proof asks again in the new call's body scope. A by-need argument's evaluation belongs to the frames outside its call: they see its reads and count its work, while the call and every frame begun inside it see neither. A frame that reads a by-need value whose evaluation it did not see is not kept.
   - What else the proof compares (from the cross-family review of the call door): a value's refusal state (a refused read's placeholder digests apart from the zero it stands for, `DocumentKeptEvaluations.AppendValue`); where each argument of an `'A'` call was written (the caller, or a default in the callee's own invocation); the compile state a vocabulary reads where an evaluation stands, as a fact (`IDocumentFact`, `DocumentKeptEvaluations.NoteFact`; the family catalog notes one at `WorldDocumentEmitter.GetOrCreateStateFamilies`). Nothing depends on where a binding is read: every binding and by-need value evaluates from depth zero (`DocumentEvaluationBudget.Detach`).
   - **Enforcers.** A name lookup has one door, `DocumentBindings.TryGetValue`. It reports the oldest frame outside the document's constants that the lookup asked, and a record that asked one older than itself is not kept (`DocumentKeptEvaluations.NoteBinding`). A by-need value is evaluated only under `DocumentKeptEvaluations.ByNeed`, which a binding read passes whole and the `LazyArgument` and `LazyLet` cases of evaluation pass again. That door hides the evaluation from frames begun at or after the binding and stamps the binding with the frames that saw it. Every read of a by-need value (`DocumentScope.TryEvaluateBinding`, `DocumentScope.TryLowerBindingAtHeld` and the door itself) checks the stamp (`DocumentKeptEvaluations.ReadByNeed`).
2. Give the emitter's compile-wide state one write door: generated names, declared rows and enums, discovered embeddings, pool bindings and composition declarations. Each is a mutable object in `DocumentScope.Annotations`, written in place, so no recorder can see an expansion write it. The door is a journal an expansion's record holds and a served expansion replays.
   - The state to move behind the door, by annotation: `GeneratedNames` (`WorldDocumentEmitter.Generated`), `DeclaredRows`, `DeclaredPools` and `DeclaredGates` (`DocumentScope.IndexDeclarations` and a module argument's placeholders in `PreserveExternalReference`), `DeclaredClockUnits`, the declared enums (`RegisterDirectEnums`, `MaterializeDeclaredEnums`), `DiscoveredEmbeddings`, `WorldPoolBindings` and `RecordedPoolBindings`, the composition (`CompositionAnnotation`), `StateWorldNames`, `ModuleAliases`, `ModuleInstancesAnnotation`, the records and record pools (`GetOrCreateRecords`, `GetOrCreateRecordPools`), the families and `TestsAnnotation`.
   - What is not compile-wide state and stays a scoped annotation, set and restored around a lowering: `MemberContext`, the value pointer, `CurrentRule`, the rule's locals, the placement and prototype rows, and `CallingFunctions`. The pool bindings (`WorldPoolBindings`, `WorldPoolBindingPools`) are bound around a rule's or pool block's lowering and released after it, so they are scoped too; they are held opaque, so an evaluation that reads them is not kept. `ExpandedBlocksCacheKey` is a cache of its own lowering. What a lowering installs once before its first statement and never writes again (the embedding lock, whether tests are included, the inherited state, the asset context, the document's directory, the document view) is configuration, read where it is needed.
   - The door is one catalog type the state is held in, `DocumentCatalog`, each catalog found in a scope's annotations by its name through `DocumentCatalog.Of`, with one typed method per kind of write (add a name, bind a key, append to a list) and per kind of read (whether a name is held, the value a key binds, every entry in order). A read notes a fact (`DocumentKeptEvaluations.NoteFact`): the answer to that one question, asked again of the same catalog in the scope the proof stands in. A write while an evaluation is recorded is noted (`DocumentKeptEvaluations.NoteWrite`): until item 3 gives an expansion's record a journal to hold it, it leaves every evaluation being recorded unkept.
   - **Invariant.** Everything an evaluation reads of the compile-wide state is a fact its record holds, and an evaluation that writes it is kept only by a record that replays the write. **Enforcer:** `DocumentCatalog`, the only holder of that state: its reads note facts and its writes are noted, and no annotation outside it holds compile-wide state.
   - *Check:* the step changes no document, so the fresh-against-kept comparison and the two one-process validations read as before it, and a search for `Annotations[` in the emitter finds only the scoped annotations and the configuration above.
3. Build the overlay door for template calls on `WorldDocumentView`: the target with the overlay over it for reads, each member read noted. Use the module-use isolation the emitter already has for the overlay and its source-map entries.
   - A template call at a statement position (`WorldDocumentEmitter.ExpandTemplateInvocation`) expands its body into a fresh object, the overlay, under source-map entries of its own (`SourceMap.PushIsolatedEntries`). While it expands, the overlay stands for its target (`WorldDocumentView.StandIn`): a statement written into an overlay standing for the root stands at the root (`WorldDocumentView.IsRoot`), a read of a root member reads its layers, the root's and then each standing overlay's, in the order the merges land them, copying nothing (`WorldDocumentView.Member`, `WorldDocumentLayers`), and a table keyed by the object written into is keyed by where the overlay lands (`WorldDocumentView.Landing`, the module aliases).
   - One merge lands the overlay (`WorldDocumentEmitter.MergeOverlay`): each member is assigned as the body assigned it (`DocumentLowering.AssignMembers`, so an array extends, an object merges member by member and a member assigned twice is reported where it was written), and each source-map entry the body registered at a node of the overlay is registered again where that node lands, a row appended to an array the target held moved by that array's length. The merge runs whether the body finished or failed, as a body lowered in place leaves what it wrote.
   - **Invariant.** The target and the source map after the merge hold what lowering the body in place left, and everything the expansion wrote is the overlay, its entries and its writes through the compile-state door. **Enforcer:** `ExpandTemplateInvocation`, the one place a statement-position template call writes, hands its body only the overlay. Where it stops: an entry registered at a pointer that names no node of the overlay is dropped, and a diagnostic the body places through the source map reads only the body's own entries.
   - *Check:* every root's documents compiled before and after the step are byte-identical, besides the fresh-against-kept comparison and the two one-process validations.
4. Widen the records to template-scope reads and locals, with the scope rule above, and keep the expansion. What the door needs, found while building items 2 and 3:
   - **The door.** An expansion's door on `DocumentKeptEvaluations` stands in `ExpandTemplateInvocation` between `BindTemplate` (always run, outside the record) and the body, its record beginning at `TemplateInvocation.BoundAt`. Its key: the template printed whole with its defining file (`PuckPrinter.Print` over a one-statement document), each argument as written and whether it is a default, the target's pointer (`DocumentScope.CurrentPointer`), whether the target stands at the root, the position (`DocumentLowering.MemberContext`), the base path and the vocabulary. Serving answers a copy of the overlay and its entries, and `MergeOverlay` lands either the same way.
   - **Reads of the invocation's own bindings.** A template's parameters and its body's `let`s are constants in the invocation's constants frame, each evaluated in a scope its record never reads (a parameter in the caller's, under a `Bind` barrier), so `NoteValue` leaves the record unkept today. A value read of a binding in that one frame (its serial taken once the invocation is bound) becomes an argument read, proved by reading it again in the new invocation's scope, as a call's `ReadKind.Argument` is; a binding any other frame the expansion made still leaves it unkept.
   - **What the record replays.** The overlay with its marks; its source-map entries (`SourceMap.Register` leaves every evaluation being recorded unkept today, so a frame must own the isolated map it records and only frames that do not are left unkept); the member origins of the overlay's own objects (`DocumentLowering.MemberOrigins` is opaque today, so an expansion that assigns a member is unkept: an origin written to an object inside the overlay, or to one not yet attached, is recorded by the object's place in the overlay and re-attached to the copy, and one written anywhere else leaves it unkept); and the catalog writes (`DocumentKeptEvaluations.NoteWrite` becomes a journal entry, the catalog's name, the key and the value, replayed through `DocumentCatalog` in the serving scope, for a catalog the record frame's annotations hold under that name; generated names are the common case).
   - **Scoped state the body reads**, keyed or left unkept: the pool bindings (opaque; a body holding a rule reads them, so the key holds the bindings in scope when the body begins and accesses inside the expansion are its own), the placement and prototype rows and the current rule (unkept when any is set at the call).
   - **What still leaves an expansion unkept and costs the most keeping:** reads of the document being built (`WorldDocumentView.Member`, which every state row's vector-space lookup makes): a fact asking the layers' rows a reader asks (a space by name, the count of spaces, a row's space) would hold them.
   - *Check:* as the plan's check below, with the harness's four reproducer cases and every root's documents byte-identical to a fresh session's.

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
