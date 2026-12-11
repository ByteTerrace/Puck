# Iteration

An author's edit shows in the running World in seconds
([the owner's ruling](../../AGENTS.md#the-bars)). This plan
holds the loops an author and a developer go round, how each is measured, what
makes each slow today, and the order of the work that makes them fast
(`WorldIterationClock`, `WorldReloadDelta`, `WorldSourceWatch`). The loop is
built and timed on the lead machine; a player install never builds the World.
Read each step's effect through `world.iteration`.

## Open work

### 1. Live edit & authoring loop

1. **Row-level reload deltas and parallel lowering (authoring loop step 3b).** A reload's delta still reads each changed root member whole (`WorldReloadDelta.Between`, `WorldDefinitionMembers.ShareUnchanged`). A one-colour edit in the debug world changes one prototype, and parsing, diffing, proving and sharing the whole `prototypes` member costs several times what slicing both revisions does. Cut a changed keyed member row by row from the members' canonical bytes, parsing only the rows whose bytes moved. Then hand changed source units directly from the compile session as row-level keyed deltas, and parallelize independent module lowering. [The authoring loop's build order](iteration/authoring-loop.md#build-order) holds this step's check, as it does for each numbered step below.
2. **Narrow full-install validation (step 5).** A value install validates its touched state rows, and a presentation install only the partition units its change reaches (`WorldDefinitionValidator.TryValidateChange`); neither compiles rules. Every other install still admits the whole candidate (`WorldRebuildPreparation`, `WorldDefinitionValidator.TryAdmit`). Validate a full install's change the same way, keeping the live programs when the change does not reach the document partition. The [disclosure checkpoint](disclosure.md#validation-partition-checkpoint) tracks the remaining dependencies.
3. **Content-keyed derived store (step 6).** Move remaining per-path compilation and lowering caches to content-addressed keys so branch switches and multi-world edits hit without re-parsing.
4. **Record edit deltas on replay tape (step 7).** Today a recorded reload stores a path and content pin and re-reads the file on replay; record the keyed edit delta on the tape so replay is self-contained.
5. **Save by derivation and shade decompilation (step 8).** Write in-world edits back through the source tree without clobbering module calls, including decompiling edited shade programs cleanly. `puck decompile` writes a palette's `shade` as its table key (`shade: "program/<hash>"`, which the compiler refuses as PUCK126), and `world.save` prints rows through the same `WorldDecompiler`, which has no case for a shading program.
6. **One built CLI (step 9).** The CLI is built and installed in several places that drift (the global tool, each lane's copy, the MCP hook's build, the Azure extension), so a lease protocol bump strands stale copies. The CLI lives in the build store with a stub as `puck`, and the reinstall and lane-copy procedures are deleted from the skills. Beside it, a worktree reuses the central build's outputs. It needs nothing from the other steps and can start at any time.
7. **Template expansion caching (step 10).** Carry the [root declaration prepass and module instances](#keeping-a-template-expansion-step-10) through the expansion cache.
8. **Editor LSP on live World session (step 11).** Let the language server read live schema, diagnostics and running-world state from the active World session instead of cold-parsing the whole tree on each keystroke.
9. **Frame-thread emission off the main thread** is the CPU frame's item in [other frame-time findings](open-items.md#other-frame-time-findings) (`SdfCompositionFrameSource.CaptureFrame` runs `EmitProgram` on the frame thread). Snapshot presentation inputs on the frame thread, as `WorldFramePresenter.RebuildStaticField` does, and emit on the job pool.

### Keeping a template expansion (step 10)

The root declaration prepass still expands calls to discover names for forward
references. Preserve those bound invocations through root emission so their
outputs can use the same overlay path. Extend that path to module instances
once their nested annotations and exports can be replayed. Measure how much
work remains after an unrelated library edit and an unchanged recompile.

### 2. Live look & gallery reload gaps

- **First palette edit rebuild:** confirm and fix why the first live palette colour edit can trigger a wider rebuild than subsequent edits.
- **Material-targeted GI relight:** `SdfMeshIrradiance.MaterialsKey` currently bumps the whole local lighting version on any material edit. Index which probes hit each material (and propagate bounce on later sweeps) so a single colour or emissive edit relights only affected probes instead of the full volume.
- **Pins across a reload:** in the first live gallery session the exposure pin was gone after a reload (the hall washed out) and an active `view.override camera <name>` kept its old rig until re-selected. The `world.exposure pin` lever and the composition overrides live outside the document and a reload does not touch them, and a named camera's rig compiles again when its `cameras` row moves (`WorldCameraRigCompiler.Cache.Resolve`); a headless reload keeps the free camera, a held clock and a seat's pose. Still owed, windowed since a headless World composes no render levers: the exposure pin across per-cell and presentation reloads, without resetting or leaking across cells, and the named camera across a reload of its row.
- **Light reuse across boots:** cache traced probe hits and relit cubes keyed by static draws and layout so an unchanged scene boots lit instead of starting from zero bounce; upload only top-level scene changes. *Check:* the boot loop's `world.iteration` line reports `lit` within seconds of `meshes` on the debug world in the quiet window.

### 3. Cold bake checks & candidates

1. **Quiet windowed readings owed** (the [verification debts](open-items.md#verification-debts) list them by link):
   - Staged reuse on windowed debug world (empty store vs warm vs simplification edit vs field-kernel edit: bake time, checkpoint hits/misses, GPU dispatches, disk bytes).
   - Cold bake held vs free-running and cold arrival in play (`puck bench startup --bake` under `puck lease quiet`, target ~60 s per backend), plus readings for single-round-trip `SurfaceRows`, `puck kernel-statistics` for gradient/surface kernels, and `puck mesh audit`.
   - Windowed live-edit checks, read with `world.iteration`: a state-row-only reload (`state rows re-seeded 1`); a one-colour palette edit begins no bake, builds no program and makes one presentation install; a form edit bakes only that creation's groups, floor first; and `puck test --reproduce` passes over a scenario that reloads mid-run.
2. **Simplification & merge tail.** If quiet profiles still show CPU tail in `SdfDualContouring.Merge` (piece numbering, plane gather, settle walk, quad collapse) or `SdfMeshCollapse` (`TryCollapse` and fan measures), parallelize the serial remainder or evaluate an attribute-quadric collapse (must pass `puck mesh audit` at all rendered levels, see [visibility](visibility.md) V3b).
3. **The bake's take behind the identity's boundary.** `SdfMeshPathBake.TakeUnderGate` decides which lattices a dispatch batches, which it splits and which samples it reuses, never a sample's answer, yet it is a member of the bake's code identity: any change to the take moves the identity and every store bakes again. Its limit and price already stand behind `CodeIdentityBoundary`. Move the take into a type of its own marked the same, and give each member reached only through it a neutrality reason. *Check:* a change to the take's batching leaves `puck mesh identity --against` the build before it reusing every stage.
4. **One shared cross-backend mesh store (judged separately from cold bake).** Write a short memo fixing shared product naming (source program, authored parameters, writer+reader byte-format version), analytic attribute verification at receiver tolerance, and fetch-vs-bake pricing (with disclosure under [disclosure](disclosure.md#presentation-and-derived-product-disclosure)). Prototype: (i) desktop D3D12 ↔ Vulkan reuse verified by audit; (ii) cross-process public mesh fetch beside refused private fetch and tampered-mesh rejection (removed part, swapped material id, flipped normal patch); (iii) RTX ↔ Steam Deck exchange once Deck hardware is tested.

### 4. The edit loop's defects

- [high] A fresh World artifact builds for minutes before boot against the
  half-minute figure; a live compiler stack sat in ILLink's data-flow analysis
  and `StaleCaptureAnalyzer.CompilationState.Collect`, which builds a call
  graph with no fast path when there are no replaceable types. Profile
  per-project, analyzer, restore and copy costs before naming a cause.
- [high] An edit still costs work in proportion to the whole document: the
  session emits no delta between revisions (step 3's remainder) and the
  candidate is validated whole (step 5).
- [high] Only two kinds of edit install narrowly
  (`WorldDocument.ReloadInstallKindOf`: state row values, or creations in what
  shading reads, and shade programs), so one colour in `worlds/gallery/day.puck`,
  a light, an exposure or a sky row rebuilds as a declaration change does.
  Derive what an install rebuilds from the document parts each compiled product
  read. Check: `world.iteration` after a one-colour sky edit reads no full
  install.
- [high] A full install costs the adopting tick in proportion to the world:
  a declaration change settles every row in a scratch arena
  (`WorldServer.RecompileRules`, `SettleInstalledRows`), loads every row
  (`SyncArena`'s `LoadInPlace`), delivers the whole definition and wakes every
  rigid body it reaches. Settle and load only rows whose declarations moved,
  wake only bodies whose colliders moved; the session's delta removes the
  preparation's gigabytes of parse and diff. Re-read the tick's cost.
- [medium] A reload that rebakes a creation shows its state-bound paints at
  their authored defaults until the state they read changes again: in the
  board games lab, after a few reloads of `worlds/standard/game-station.puck`,
  the chess board's squares (`chessStationShowOf0`, 0 for the bare glass's ink in
  state) drew lit under tic-tac-toe; a fresh boot drew them bare. Seed a rebaked
  paint from the mirror's current cell, not the document's initial value.
- [medium] A reload that changes a prototype a placement wears through
  `respond` leaves the placement showing the old prototype until its condition
  switches it away and back: a game station's console
  (`<id>-console-<place>-choose`, worn while `gameStationConsoleOf` reads 1)
  kept its old prompt plate after `worlds/standard/game-station.puck` moved it,
  and showed the new one only once its player stood up and sat down again.
  Re-stamp a responded placement whose current prototype changed.
- A shading edit validates its one creation
  (`WorldDefinitionValidator.TryValidateChange`) but canonicalizes and digests
  it twice, and reload's sender serializes and diffs whole trees: capture the
  edit's allocations.
- Every other mutation composes over `MaterializeArena`, exporting every row:
  export only rows whose version moved, and reload a same-catalog arena in
  place (`StateCatalog.MatchesShape`).
- A state-section edit builds five arenas (`world.boot.arena-builds`); read its
  `.seed`, `.view`, `.install` and `.scratch` counters to attribute the fifth.
- An edit to a project outside `PuckHotReload` is refused and `dotnet watch`
  stops applying changes: reboot as a rude edit does. An applied update leaves
  the installed SDF pipeline set, since the pass-pipeline cache is keyed by
  bytecode.
- Time the windowed C# loop on an idle machine: a `Puck.World.Client` edit to
  ready under 20 s, boot to ready under 6 s; measure cold and warm builds
  serially and read whether `MSBuildCopyContentTransitively` can be off.
- [medium] An edit to the bake's sources bakes a world again. A change to
  `SdfMeshPathBake`'s own files moves the bake's code identity, and Ambertide
  then bakes for three to four minutes from an empty store on the Steam
  Machine before a match can be read, against the minute the iteration bar
  asks of the debug world. An edit to `SdfMeshBakeReport`,
  `SdfWorldResidency` or `SdfWorldTables.ProgramUpload` leaves the store warm.
  Boot paused and wait for the bake before starting a match: a match that runs
  during it restarts the bake at every change of the program. Step 3 of
  [cold bake checks](#3-cold-bake-checks--candidates) moves the take behind the
  identity's boundary, one part of this.
- [low] Reload delta follow-ups: the rebuilt document skips the codec's grantee
  check, so `world.load` and `world.reload` accept different documents; and the
  "CAS resolution, first" comment in `WorldDocument.Apply` is false, since a
  delta's preparation failure is refused before it.

### 5. State across an install

- [medium] The seeded `World` Edit grant is lost across a load or full reload:
  authored state-writing rules refuse with `the live edit grant refuses
  state:blink`; cause unconfirmed.
- [medium · frame allocation] A row whose structure moves exports itself and
  serializes its skeleton for every audience on that tick
  (`WorldDisclosureImages.Refresh`, `WorldStateDisclosure.DiscloseRow`): take
  the skeleton's digest from the store and build the row only when
  `WorldDisclosureImages.Definition` is asked.
- [medium · scale] A disclosed row image is written and digested whole when
  one cell moves (`WorldDisclosureImages.Pass`): a per-cell digest tree.
- [medium · determinism · unconfirmed] Latches over pools may fire again after
  an edit if the replacement restarts generations or slot order
  (`RuleLatch.RemapKeys`): reproduce with a latched Edge rule over a pool
  across a state-section edit.
- A pool-declaring world's state edit is not narrowed to its named rows
  (`WorldDocument.NameStateEdit`), losing removed cells' per-cell traits;
  carrying pool storage rows through `TryRelayout` lifts it.
- A row named by a value write (`ExportComposeArena`) exports without its
  absent cells' per-cell traits, so the next install compiles the trait away.
- A cell written back under a per-cell `advance` trait after removal
  (`TryApplyCellUpsert`) gets no birth clock.
- A reload that changes one cell's seed in a state row re-seeds the whole row
  from the candidate (`WorldDocument.NameReloadEdit` works by row), so every
  other cell of it loses its live value: carry the live value of each cell
  whose seed did not change.
- [low] `RuleGroupState` and decision state survive a load while latches and
  scoped replays clear (`WorldServer.ContinueArena`); clearing needs a reorder,
  since a checkpoint restore sets group state before `RecompileRules(Load)`.
- [low · unconfirmed] A reload raising `bodies.capacity` validates
  `inhabit.count` against it but spawns only what the boot's entity table
  holds: grow the table or refuse by name.

### 6. Boot

- The player build is one composite ReadyToRun image (`WorldPlayerCommand`);
  not yet read on it: a windowed World's JIT count, the first crossing's frame
  and boot time.
- A developer boot still lowers each `.puck` cartridge to canonical JSON
  (`CartridgeSource.Prepare`, `CartridgeSource.Lower`); caching the lowering
  needs `ModuleResolver.ImportModules` to report the files it read, as
  `WorldCompileSession` keys a world compile.
- Two boot reads resolve by reflection: `WorldSubmissionCodec` through a
  `DefaultJsonTypeInfoResolver`, and `WorldAssetRowLoader` through
  `DocumentJsonOptions.Shared`.
- A strict enum converter of Puck's own would replace the family behind
  `StrictEnumConverter<T>`, keeping the schema's `enum` lists,
  `JsonStringEnumMemberName`, flags spellings and case rules.
- [low] Growing the program region waits for the device to go idle
  ([gpu cost](../../.claude/skills/rendering/SKILL.md#performance-and-cost)).
- Recheck `WorldCodeWarmer`'s windowed cold-write cost.
- [high] Specialization and pipeline caching: `SdfShadeKernels` compiles one
  unit per program identity, cached through `ShaderCompiler` across warm
  boots; re-read warm-store boot times on the RTX 2060 and check whether
  `cel+ink` still compiles under two identities. `SdfWorldPipelines.BuildOrder`
  starts `TableKernels` first, then longest bytecode first; check on Vulkan
  whether the first frame still waits long for the glass, sky-environment,
  bloom and display pipelines (it waited 172 s on the RTX 2060 before both).
- [unconfirmed] A `--no-incremental` Release build once failed
  `SHADERPKG_OUTPUT` with a package directory holding binaries but no
  manifest.

---

[Plans](README.md) · [Open items](open-items.md#bake-proportional-to-change)
