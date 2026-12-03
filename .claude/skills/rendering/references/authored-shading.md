# Authored shading: admission and execution

`SdfShadeProgram` is a sealed presentation program with a private constructor.
`Compile` is its only admission door: expressions become typed SSA in dependency
order, exact binary32 arithmetic folds, commutative operands sort, common values
share a register, and only surviving outputs emit instructions. The world
vocabulary's `WorldShadeLowering` uses the ordinary parser, lexical scopes,
template/function expansion and compile-time loops; it does not run a second DSL.

A program has four phases (`SdfShadePhase`, `SdfShadeProgram.PhaseCount`):
surface, light, compose and ink, each a header vector of its slice. The ink
phase draws a line over the composed colour: it reads `ink.under`, `ink.line`
and `ink.exposure` beside the stamp, writes `color` and `coverage`, and runs
only through `sdfShadeInkPhase`, where one of its line inputs is live (an
`edge.*` distance within the reach, or `ink.line` above zero). Admission
refuses an ink phase that reads no line input, and prices the phase as if
every pixel ran it (`SdfShadeProgram.PixelWork`). The `line` channel carries a
per-pixel line to it: a light phase's `line` output, folded by maximum over
the walk, then `compose.line` and the compose phase's own `line`. The `edge.*`
members are the view's edge search's (`passes/sdf-views-filter.hlsli`, the
[handbook](../../../../docs/rendering/sdf/handbook/lighting-and-shading.md#ink)),
far for a pixel whose view searched none and on every glass interface.
`surface.pixel` is the world size of a display pixel, the unit of every width.
`surface.objectPosition` is the hit in its draw's own frame, the space its
mesh's vertices lie in: `sdfShadeStamp` takes the layer position for a draw
shading in a slot's frame and inverts the record's pose and carry for one
shading in the world's (`sdfMeshObjectPoint`, `frame/sdf-mesh.hlsli`), so every
copy of a static creation reads the same point at the same place on it, in the
units its mesh was baked at. `drawDirection` carries a direction of that frame
to the world.

The stamp and allowed phase reads are `SdfShadeOps.Inputs`; output members and
types are `SdfShadeProgram.OutputType`. A light's direction, reach, probe share
and visibility are evaluated once (`sdfLightInputs`) and read by both the default
response and the light phase's stamp: `light.visibility` is the share the default
response lets through (a cascaded directional's slot shadow; for any other
directional or point light the probes' share times the ambient occlusion; one
otherwise), `light.probeShare` the probes' share alone and `light.occlusion` the
surface's ambient occlusion
([decision](../../../../docs/decisions/rendering.md#global-illumination)). There is no author buffer address or
neighbour read. Runtime parameters occupy a separate typed block. Structural
constants enter code; runtime data does not. Canonical words, parameter layout
and the live semantics fingerprint determine identity. Author names are reporting
metadata. Canonical documents retain a flat dependency-ordered value graph, so
common expressions do not expand exponentially when serialized.

A palette row's `shade` list composes programs into one definition before
admission (`WorldShadeLowering.Program`): each element lowers into the same
outputs and parameters in order, a later output replacing an earlier one, and
while an element lowers its surface reads of `material.*` and `surface.normal`
resolve to the surface outputs the elements before it wrote
(`SdfShadeComposition.Inherited`). An element may be an admitted program held
as a value, such as `base.shade` in a function that wraps a row: its canonical
values expand back into expressions and its parameters take fresh slots
(`SdfShadeComposition.Import`, which a view's program laid over a material's at
run time composes through too, `SdfShadeComposition.Over`). So a surface treatment (terrain bands) and a
light response (cel) are one program with one identity, and admission prices the
composition as one. Only the surface phase chains; the light and compose phases
read the composed surface through `surface.albedo` and its siblings.

## One program, one row

A world holds each program once, in its root `shades` table, under its identity
(`ShadeReference.KeyOf`: the definition's name, a slash and the SHA-256 of its
compact canonical JSON); a palette row, a look case and `render.shade` each
write that key ([decision](../../../../docs/decisions/rendering.md#authored-shading)).
The invariant is that every use a consumer reads holds its program, and the
program is the one its key names. The places that keep it:

- **Lowering.** `WorldShadeLowering.Lower` answers a key, and the compilation
  keeps each program once (`ProgramsOf`), with each program expression's
  identity in that compilation (`CacheKeyOf`: a template call's template and
  evaluated arguments, a value by its value, a list by its elements), so a
  palette row a template repeats lowers once and costs a key a use.
  `WorldShadeLowering.Import` reads a key as the program this compilation
  lowered under it. `WorldDocumentEmitter` writes the compilation's programs as
  the root's `shades`; `WorldDocumentMembers` hoists a program written inline
  into the table, keeps the rows a whole document's uses name and refuses a key
  no row holds.
- **Composition.** `WorldDocumentBasis` adopts `shades` rows whole: equal keys
  are equal programs, so layers and sibling imports never merge one member by
  member.
- **The model.** `ShadeReference` reads a key alone or a whole program, and
  writes its key. `WorldDefinition.ShadesRaw` writes the table derived from the
  uses (`WorldShadeTable.Of`), so a row nothing names is dropped and a use
  holding its program (a mutation's inline program) carries it.
- **Resolution, the one door.** `WorldStateDocumentValues.TryResolve` and
  `TryResolveGraph`, which every door that turns bytes into a live world runs,
  call `WorldShadeTable.TryResolve` first: every key-only use takes its program
  from the table, and a key the table does not hold, or a row whose key is not
  its program's identity, is refused by path. `ShadeReference.Definition`
  throws on a use no door resolved, so a reader that skipped the door fails
  loudly rather than shading with the default. A projection carries the table
  (`WorldProjectionDocument.Shades`) because its prototype bodies travel as
  content-addressed objects that name their programs.

The table is a document shape only. Admission, `DeclaredShadeMaterials`,
`world prepare`, the publication door and the specialized kernels see programs
by content and identity as before, and a definition object shared by a key's
uses is compiled once (`SdfShadeProgram.Compile`'s per-instance table). The
bake never reads a program, so the table leaves the bake identity alone.

The document language's `fraction(x)`, `clamp(x, lo, hi)` and the constant `pi` are read in a phase too, and lower to
ops the table already has (`x - floor(x)`, `min(max(x, lo), hi)`, a literal), so no op is added and a hand-written
function of the same formula admits as the same program (`WorldShadeLowering.Expression`). The rest of the document's
shared vocabulary reads the same way, so one `function` serves a document value and a shade program when it uses only
words both have ([the DSL reference](../../../../docs/reference/dsl.md#one-function-a-value-and-a-shade-program) lists
those that differ): the canonical spelling of each alias (`sine` for `sin`, `squareRoot` for `sqrt`, `minimum` for
`min`, derived from `ExpressionVocabulary.Aliases` in `WorldShadeLowering.Spellings`), `sign`, `hypotenuse` and
`logarithm(x, base)` (lowered to table ops), `round` (the `Round` op, HLSL `round`, which rounds halves to even as the
document's does), `let x = v in body` (lowered as a phase `let` is), and a vector's component by `.x` to `.w` or a
literal index `v[0]` to `v[3]`. A refusal names the construct, its line and column in the shade's own source, and the
nearest word the table admits; reading `surface.albedo` in the surface phase points to `material.albedo`.

A structural argument read out of a record (`pen.uneven`) enters as its value
(`WorldShadeLowering.BindParameter`), since inside a phase a dotted name is a
stamp member. `WorldShadeLowering` binds each runtime argument through an immutable typed view;
integer expectations cross `let`, `select`, conditional and function bindings.
One source argument may supply float and uint views without changing either slot.
Admission labels live parameters by their output uses, ignoring declaration order
and dead slots; symmetric uses order their data consistently. Each slot's label
recomputes only the nodes that reach it. Raw definitions cross the same null,
type, shape and checked-arithmetic guards in `Compile`.

`Compile` answers a source equal in content to one admitted under the running
code revision with that program, or the same refusal, without compiling again:
a document change rebuilds its object graph, so the validator and presentation
see fresh definitions of unchanged programs on every edit. The key is
`SdfShadeProgram`'s private `SourceKey`, which deconstructs every source record
positionally; a positional member added to a source type is written there or
the build fails. Callers hold no shade cache of their own.
`world.counters sdf.shade` counts requests, compiles and content reuses.

The canonical SSA receives deterministic register allocation into the named
set bounded by `MaxRegisters`. Evicted pure values are rematerialized from their
dependencies; admission prices that final instruction stream. Operands held by
an enclosing expression cannot be evicted, and a destination may reuse its dying
source. Output masks write phase outputs at each defining instruction, before a
temporary is reused. Excess held operands or work are refused, never spilled into
an interpreter array. The generated stamp,
registers and outputs are named fields selected by constant-index helpers; every
decoded register field is masked. CPU compilation does not prove zero driver
spill; a driver's pipeline statistics do, read per device. A register reading
names its kernel: Vulkan's `[pipeline-statistics]` lines print
`sdf-world-views`, `sdf-world-views-plain` and `sdf-world-views.shade-<set>`
apart. Neither CPU admission nor these readings prove the measured dispatch
margin; that stays open in the [author-shader plan](../../../../docs/plans/open-items.md#author-shaders).

`SdfShadeOps.Table` owns the op names, arities, helper-closed work and HLSL
templates. `SdfShadeHlsl` derives both the interpreter switch and straight-line
emission from the same typed functions. Results and shared float helper returns
are `precise`; no contraction or reassociation is permitted. Host folding is
limited to exact IEEE arithmetic, comparisons and literal vector construction;
transcendentals stay on the device. Integer conversion is explicit: `quantize`
floors then bitcasts, and `hash` consumes unsigned bits. The shared stage
sanitizers replace non-finite outputs with the value the stage holds for that
output, clamp domains and normalize normals. A light phase's assigned outputs
(`SdfShadeProgram.AssignedOutputs`, the light and compose phases' fourth header
word, a constant per arm in a specialized kernel: `sdfShadeAssigned`) are terms
the default response never computes (`sdfLightResponse`'s `replaced`), so a cel
band pays for no GGX lobe it discards, and a non-finite authored light term falls
back to no light. `SdfShadeHlsl.Invocation` generates the surface, light, compose and ink doors
used by both the views and glass kernels (the glass stage calls no ink door yet). Glass supplies contact and thickness;
authored roughness drives both its light response and its optical frost and
environment. The standard water program keeps the underlying glass smooth while
its reveal supplies foam, selected by the `flow` template's structural glass argument.
The frame operations share the old layers' slot and transformed-static-draw
conventions. Executed instructions contribute to `sdfWorkShadeOperations`, which counts as
`gpu.shade.operations`, never as `gpu.march.steps`.
The interpreter adds its validated instruction count once after the phase;
straight-line emission adds the number of values it emits once after each
phase or light carry. Keep those counts beside value selection in
`SdfShadeHlsl.EmitValues`, rather than adding a mutable counter
update to every value's body. Specialization emits only the op overloads its
typed streams use; the interpreter still emits every admitted signature.

The standard programs live in `worlds/standard/shading.puck`, called by the
foliage, water and styles libraries and the debug world's exhibits; the terrain
program (`terrain`, laid on a row by `terrainMaterial`) lives with the terrain
library in `worlds/standard/terrain.puck`.
`world.shade programs|layers` selects programs (the default) or the old layers
for comparison. A program that omits the surface phase keeps the material's
layers as its surface (`sdfShadeHas(binding, 0u)` in the views and glass stages,
`SdfShadeProgram.Authors` on the CPU); the standard's `cel` relies on it. While
`world.styled off` suppresses every cel style, `sdfShadeBinding` marks a styled
material's binding unstyled (`sdfStyleAuthored`), and `sdfShadeHas` reads its light,
compose and ink phases as omitted. A material with no program inherits `WorldRenderDefaults.Shade`
(`render.shade`); `world.shade default <program|document>` selects an admitted
named scene program or restores that document default. `SdfFrameBlock.WriteShadeDefault`
carries its identity and parameter range; `SdfWorldTables.PackShadePrograms`
uploads its code and parameters after the scene's appearance words, then the
views' own programs and binding tables ([a view's own program](#a-views-own-program)).

`SdfAppearance.Pack` alone places admitted programs in the appearance tail.
Its material stride is generated from `MaterialVectorsPerEntry`. Row 32 carries
program and parameter ranges; row 33 carries demand and read flags, with the
runtime's specialization readiness in z.
`SdfShadeReads.Edges` (a live read of an `edge.*` member in any phase) is what
makes a frame's views search for edges (`SdfFrameBlock`'s `inkEdges`). All program
operands and shape side-table addresses are slice-relative. `sdfShadeRead` checks
the relative range and the enclosing allocation before reading; shape helpers
receive a relocated address only after their complete side table passes it.
The shade fingerprint covers templates and the embedded field helper semantics.
Emitter C# source is not part of program identity: the shader compiler's content
key already includes the emitted HLSL. It joins the renderer stamp, not the field identity.

Costs are checked sums over allocated instructions. `SdfShadeCost.Shape` charges
convex vertices, ellipse bisection, and every sweep strand/sample/refinement;
the ellipse and sweep loop bounds are generated from the evaluator constants.
`PixelWork` includes the bounded light walk, default phases and fixed stage work.
`MaxOps` bounds allocated instructions separately from weighted work. Admission
checks the allocated phases' `PixelWork` at `MaxLightWalk` for a complete 8x8 group,
including every glass interface a pixel shades (`SdfShadeProgram.GlassInterfaces`), against `MaxWork`. This admission bound is provisional;
it is not a measured timeout margin. `SdfShadeDispatch.Plan` partitions the full
padded extent into whole groups under that bound and the backend group-count
limit; `SdfShadeDispatch.For` prices a pixel's walk at the view's light-walk
bound (the count of lights `SdfWorldTables.SelectedLightCountOf` selects for the
view, clamped at `MaxLightWalk` and rounded up to `SdfShadeDispatch.WalkStep`,
with `glass: true` excluding face lights),
and prices the tier the residency records the frame with (`SdfWorldResidency.ShadeTier`,
an `SdfShadeTier`): no program for the plain kernels, a specialized selection's
straight-line arms (`SdfShadeStraight.Costs`: each canonical value once, without the
interpreter's `SdfShadeOps.DispatchWork`), the interpreter otherwise. A plan bounds
its own tier and every cheaper one (`SdfShadeDispatch.Covers`). A binned views pass
and the glass shading pass record the plan their arguments' writer last committed
(the bins pass, the glass tiles pass: `SdfWorldPasses.CommitShadePlan`, `ShadePlanOf`),
so they advance by the widths the arguments hold while the writer stands. A writer can
stand, or be skipped, on a frame that publishes a costlier tier while its reader
records, so `SdfShadeSlots.RecordSelection` never refuses a plan: one that does not
cover the residency's tier records with the units it priced and the plain kernel for
every other pixel, and the writer whose committed plan does not cover the tier records
whatever its signature says (`SdfWorldPasses.WritesStalePlan`), so the plain fallback
lasts at most the frames the writer is skipped. A publication that moves to a cheaper
tier invalidates nothing.
Its `Record` door pushes each job's first group; both recorders use it.
The shared pixel entry remaps that ordinal to the original grid, preserving the
views filter's local lanes and barrier. `SdfWorldResidency.InFlightShadeIdentities`
holds each submission's identities on the residency that recorded it, until a
proof of completion removes them, and never asks a fence: a reusable slot fence
reads signaled after an abandoned submission and after a loss's teardown drain
alike. `SdfShadeSlots` is the one door: a recording captures its residency and
plan, only a pass that drew is armed (`ShaderPipelineRenderNode.SubmitPackageReadbacks`),
and the node's wait of the slot (`IRenderGraphPackageReadback.Completed`) or a
released recorder's next package frame (`SdfShadeReleases`) completes it. A device
loss before either proof marks the submission lost, and it stays reported for the
quarantine. The quarantine and the calibration of `MaxWork` belong to the remaining
[shader plan](../../../../docs/plans/author-shaders.md).

Read flags come only from live input ops. `SdfAppearance.ResolveShadeReads`
selects reads from the active programs and inherited default or legacy layers;
emissive lanes remain independent. `SdfFrameBlock` writes clock and world lanes
only when those reads require them. Default identity and data invalidate shading;
its demand separately invalidates the surface pass. Shadow demand combines base wrap with the
program's proven wrap and tilt bounds; unproved normal or light response reach
demands every side. `sdfMaterialShadowDemand` drives cascade queries, including
the exactly opposite face for every-side demand. `sdfLightVisibility` keeps an
unqueried authored slot at zero even during a shadow handoff. `world.budget` reports admitted program identities,
author names, static cost and demand. `shade-cost` displays the sum of explicit
phase work over `MaxPhaseWork`; `shade-tier` shows a pixel's tier: grey for no
program, cyan for a program whose specialization is pending or explicitly
interpreted, green specialized. There are no quarantined kernels yet.

## A view's own program

A camera program's `shade` (with `shadeMode`, `Wrap` by default) gives every
view it frames a program of its own (`WorldCameraLook`, `SdfViewSnapshot.Shade`,
`SdfViewShade`). `SdfViewShade.BindingsOf` derives, once for a palette and
default, the program each material wears in that view: the view's program laid
over the material's own (or the default) by `SdfShadeComposition.Over`, the
same composition a palette row's `shade` list lowers through, or the view's
program alone under `Replace` and for a material that runs none. A composition
admission refuses falls back to the view's program alone on that material and
prints one `world.shaders` line.

The invariants, and what holds each:

- **Each pixel runs one program.** The bindings are whole programs, so the
  specialized permutations, ownership and binning work unchanged; the views'
  programs join the frame's active set through `SdfFrame.ShadingPrograms`, and
  `PrepareShade` reconsiders it whenever any view's bindings change
  (`ShadeViewsStand`).
- **A view names a table exactly when it binds its own programs, and the table
  is the one its frame derives.** `SdfWorldTables.PackShadePrograms` is the one
  writer of the shading tail and of each view's table vector
  (`SdfPassValues.ShadeViews`), and repacks whenever the program, the default or
  any view's bindings changed. The kernels take a material's binding through
  `sdfShadeBindingRow` alone, which reads the view's table (two vectors a
  material, `SdfAppearance.WriteShadeBinding`, the layout of rows 32 and 33)
  when `shadeView` is set and the material's rows otherwise.
- **A view without a program of its own pays nothing.** The binding row is one
  uniform select over the same single read; the plan prices a view's own
  programs alone (`SdfShadeDispatch.For`'s `view`), the edge search runs only
  for a view whose programs read edges (`SdfFrameBlock.ShadeReadsOf(frame,
  view)`), and the surface pass signs the view's demand
  (`SdfViewShade.Bindings.DemandSignature`).
- **Readiness agrees with the selection.** `PublishShadeSelection` writes each
  table's readiness words with the materials', and a repack clears the
  publication so the next one writes them again.

## Per-program views and glass kernels


`SdfShadeKernels.Plan` emits three independent outputs per program: unsplit
views, glass, and binned views. Each generated include holds one program only;
editing it changes only those outputs' content keys. `world prepare` uses the
same plans and exports each output separately. No interpreter arm is embedded
in a specialized permutation.

`SdfWorldResidency.PrepareShade` owns a build per program. It starts every
active program's build at once, those on visible draws first, and leaves the
compile turnstile (`ShaderCompileTurns`) to bound how many tools run; unused
declarations start once no active build is queued or pending.
A build compiles only the kernels the program's uses record it with: the views
kernel of the residency's binning (`ViewsShade` while bins are on, `Views`
otherwise) and `Glass` where glass runs the program (`SdfWorldTables.GlassShadeIdentities`).
A use that needs another kernel later (the bins lever, a material turned glass)
builds the unit again with it; the kernels the published unit holds join their
pipelines in the cache, and that unit stands until the larger one replaces it.
Each completed unit publishes independently at a frame boundary. Pending or
failed programs keep running through the fixed interpreter. An edit retains
every unaffected unit and parks retired units built for the current interpreter
in a bounded LRU (`ContentAddressedLruCache`, capacity 32) keyed by
`SdfShadeKernels.Identity`, publishing a parked unit at once on revert when it
holds every needed kernel; a kernel reload or device loss clears the parked
table and retires units built from replaced sources.
`world.shaders.status` distinguishes queued, compiling, specialized, failed and
explicitly interpreted programs, and under each program the registers and
occupancy the driver gave each of its specialized kernels
([gpu-cost](gpu-cost.md#read-a-kernels-registers-and-occupancy)). Build logs
separate bytecode compilation from reflection and driver pipeline creation.

A specialized light phase recomputes, per light, every light-invariant value
that is cheap to rebuild (constants, parameter reads, stamp inputs, ops of at
most 8 work units past dispatch) rather than carrying it across the light walk,
where the views kernels' registers peak; only expensive invariants are carried.
`puck shaders specialize` prints each program's `light-carried=` count.

The frame's selection is an immutable array of ready units.
`SdfWorldTables.PublishShadeSelection` writes readiness into material row 33.z
and the default program's `shadeDemand.w`, in the same ring-uploaded data as the
bindings: one bit a kernel the program's unit holds (`SdfShadeKernels.ReadyOf`,
generated as `SDF_SHADE_READY_*`). The generated `sdfShadeOwnsMaterial` takes the
calling kernel's bit and gives unprogrammed pixels, and every program no unit of
that kernel holds, to the interpreter, and each ready identity to its own
permutation. A recording takes only the units holding its kernel
(`SdfShadeSlots.RecordSelection`), and a views plan is priced at
`SdfWorldResidency.ShadeTierOf` its binning, which is the interpreter's tier
while an active program's unit lacks that binning's kernel. The views stage decides ownership after the tile's barriers and
before the light walk; its caller stores only owned pixels. Publication
invalidates shading once, so a standing scene and the tier diagnostic show the
arrival immediately, without clearing history or rebaking geometry. Parameter
values remain outside program identity and require no compilation.

With `world.shaders.bins` enabled, the filter and bins passes keep the existing
plain and programmed tile lists. The plain list dispatches once. The interpreter
and ready permutations reuse the programmed list. The filter stores a mask of
program identities in the tile's existing bin word. A permutation skips the
whole group when its bit is absent. Programs sharing a bit still use the exact
per-pixel identity check, as do pixels along a material boundary.
A frame with no program uses plain kernels. Disabling bins runs the same
ownership rule over unsplit jobs.

A glass pixel can contain several interfaces. `sdfGlassProgramMaterial`
compares their program identities: a stack sharing one program uses that
permutation, while a stack with different programs stays interpreted. A
conservative extra layer can therefore keep a pixel interpreted. The interpreter
alone maintains tile shown bits and tile counts over all covered pixels. The
separate glass-probes dispatch owns the spatial slots, probe history and gather
counts for every program. Shading permutations read those slots only for their
owned pixels and write disjoint colors and sky-filter words; spatial-pixel and
shading work counts follow the same ownership guard in `sdf-glass-stage.hlsli`.
Glass plans always price interpreter work, including after all units publish.
`SdfWorldTables.GlassShadeSelection` records only the permutations a baked
glass material or a host-supplied glass draw's own materials can call
(`SdfWorldTables.HostGlassRevision`), including an inherited world default and
any view's own bindings; `PrepareShade` keys on that revision so added, removed
or remapped host glass draws refresh specialization needs without reacting to
unrelated draw moves.
The shared irradiance gather and directional reads keep their outer corner
loops rolled, so their nested helper bodies enter DXC once rather than being
copied for every corner.

`puck shaders specialize <world> --compile --serial --profile <directory>`
audits these outputs without a World or GPU. It reports each unit's source and
bytecode bytes, elapsed compile time, DXC invocations and a warm repeat.
`--edit-probe` changes one admitted output after warming and checks that only
one program's three keys change.

## Publication, ownership and GPU lifetime

- **Only current requests publish.** `PrepareShade` removes superseded entries
  before polling arrivals; detached builds retire into the catalog's
  `RetiredBuilds`. `SdfShadePipelines.BuildAsync` accepts exactly one program
  and validates its reflected interface before returning a unit.
- **A recording pins every unit before exposing a handle.**
  `SdfShadeSlots.RecordSelection` captures the frame's array;
  `SdfShadeSubmission` pins its units and transfers those pins through
  submission retirement. Completion, pre-submit abandonment and device loss
  drop the pins. A retired unit is disposed at zero pins; device teardown and
  the residency's final idle drain dispose all built units.
- **The frame thread waits for neither compiler nor driver.** Compilation uses
  `ShaderCompileTurns`; reflection and pipeline construction remain in
  `SdfShadePipelines.BuildAsync`. Canceled builds are detached and drained
  before their device or catalog is destroyed.
- **The selection and its readiness flags agree for the entire frame.**
  `PrepareShade` publishes both after packing and before any recorder captures
  them. Readiness belongs to the tables' ring slots, never to authored words.
  Every views or glass pass takes its selection through `RecordSelection`.
- **A unit compiles the sources its interpreter was compiled from.**
  `SdfKernelSource` carries the stage and include closure beside the bytecode.
  `SdfShadeKernels.Plan` reads only that snapshot and checks that its closure
  actually contains the generated include. Unknown sources refuse specialization
  while the interpreter continues. Deployed source and bytecode must be
  installed together.
- **Ownership never skips an unsplit barrier.** Views tests it after filtering
  and tile lights. Glass keeps tile eligibility independent of ownership and
  tests ownership after the tile's barriers, before reading spatial slots or
  shading a pixel.
- **Plain tiles contain no programmed hit.** The filter classifies through
  `sdfShadeBinding`; readiness changes execution, never that classification.
  Filter records and tile light masks retain their existing cadence inputs.
- **All permutations share the arguments the bins pass wrote.**
  `SdfWorldPasses.ShadePlanOf` and `SdfFrameBlock.WriteShadeBins` keep job
  widths and buffer strides together. Graph ordering still places clear,
  classification, offsets and scatter before indirect reads. Only the
  programmed list repeats; each pixel has one writer.
- **Graph storage and pipeline ownership stay separate.** Filter records,
  lists and indirect arguments retire with their graph. Ready permutations
  retire through submission pins. Sharing an argument list creates no ownership
  of its storage beyond the graph.

The disjoint-write and lifetime guarantees require a GPU review when changed.
An offline compile checks neither driver cost nor pixel ownership in motion;
the lead checks both backends in the gallery.

Check changes with the `shade-*` spelling pairs and `ShadeLoweringTests` in
`Puck.World.Transpiler.Tests`, plus `puck test` of those authored admission worlds.
The pairs compare canonical documents, program words, identities and costs.
`ShadeTierEquivalenceTests` parses and symbolically executes the actual HLSL
generated by `SdfShadeHlsl.Generate` and `SdfShadeHlsl.Specialize` (stage
hooks, light-walk carry and every phase output) over every shade admitted by
`worlds/gallery/gallery.puck` and `worlds/debug/labs/tree.puck`, holding
every output to one expression so a visible change when a specialization
replaces the interpreter is not in the generated instruction streams or hooks.
`puck shaders generate --check` checks generated-table drift. CPU shader
compilation can check both backend formats. `SdfShadeDispatchTests` checks padded
group coverage and work bounds. GPU comparisons use non-lockstep settled stills
in one process, the tick paused (`world.rate pause`), the exposure pinned to an
explicit EV and the camera fixed (`view.override camera look`), on Direct3D 12
and Vulkan, with the old debug sweep's still tolerance (prior art, `experimental/debug-world/sweep.json`:
a channel more than 16 levels apart, amber past 2 % of pixels). Fresh lockstep
processes do not repeat. A large world's stills drift between captures even
paused (two back-to-back captures of one mode differ in a fraction of a percent
of pixels past the tolerance, and more as wall time passes), so a comparison reads each
cross-mode pair beside a same-mode pair taken over the same interval; confirm
the graph a still came from before it (`world.counters gpu pass <label>` names
a binned pass only while the binned graph is installed). Check backfaces
under wrap and animated normals, contact foam and static transformed flow, and
clock/world-lane/no-read cadence separately. `puck mesh identity --against`
checks that presentation changes leave the bake identity alone. Timing is read
by the [shader plan](../../../../docs/plans/author-shaders.md#the-decision-matrix)'s matrix.

`worlds/debug/shade-surface-checks.puck` isolates the shadow and glass cases:
its `shadeWrap` and `shadeTilt` state cells drive the panel's world lanes, a
blocker covers one panel, and shallow glass copies carry object-frame flow with
one rotated copy. Shadows are explicitly enabled; the minimal basis defaults
them off. Keep indirect lighting off for the isolated shadow witness, and check
the cel sphere with indirect lighting enabled separately.
`worlds/debug/shade-checks.puck` isolates cadence and the inherited default.
Use `world.row.set render shade` to select programs reading `clock`,
`lanes.world0`, or neither, and inspect the views pass while simulation runs.
The clock reader executes as ticks advance; the lane reader stands until
`shadeLane` changes; the neither-reader stands throughout. `SdfFrameBlockLawTests`
checks the corresponding clock/lane bytes and default identity directly.

Wait for `world.wait ready` before submitting simulation-routed setup commands
under lockstep. `WorldRenderProbe` includes `RenderGraphRuntime.Render` in readiness,
so it reports the dependency holding a tick, including probe convergence in a routed
view, instead of declaring a partially completed graph ready. A frame rendering
while simulation commands wait is not evidence of a device hang; inspect that
reason and the advancing work counters first.

Keep lockstep enabled from startup for fresh-process animation comparisons.
Pausing the boot world does not pause routed instances: inspect
`world.instance.status` and pause their schedules too when their lighting must
stand. A `world.wait captures` answer only means no request remains pending;
confirm the requested PNG and its capture completion line. A refused request
also drains that queue, including when convergence outlasts the host's capture
hold budget. After an unknown control outcome, read the current state before
moving a camera or issuing the next capture.

### Gradients of a height

`gradient(point, height)` in a source definition (the language's `gradient(point, q => height)`,
[the DSL reference](../../../../docs/reference/dsl.md#slopes-of-a-height-gradient-and-relief)) is exact forward-mode
differentiation in the compiler (`SdfShadeProgram.Gradient.cs`), not a table op: the height lowers over a variable
standing for the point (a `variable` expression, whose node no lowered node shares), and each node of that graph
carries one derivative row a component, the field walk's dual convention (`field/sdf-dual.hlsli`). Rows are ordinary
nodes made through the compiler's one door (`Compiler.Make`), so they fold, share and price as authored code; a null
row is structurally zero and writes nothing, and a height node the point does not reach is its own value. The
invariant is that no `variable` node leaves the gradient: `Differentiation.Primal` replaces it by the point in every
value a row reads, and the variable's key is no digest, so no lowered node can share it. A lattice's row reads
`latticeGradient`; a `cells` channel's row reads `cellsGradient` (channel 0 F1, 1 F2 − F1, its canonical name the
channel, as a component's is), which `sdfShadeCellsGradient` answers from `sdfCellDistanceGrad` over the one search;
a `cellBorder`'s row reads `cellBorderGradient` (`sdfShadeCellBorderGradient`, the same search and its border pass).
`Compiler.Fuse` then lets a live gradient op answer its noise's value too: a `lattice` beside its `latticeGradient`
reads lane 0, as does a `cellBorder` beside its `cellBorderGradient`, and a `cells` channel beside its
`cellsGradient`, so a pattern and its relief run one noise. Shape,
lines, refract, tilt and the gradient ops have no derivative and are refused (PUCK126). `ShadeGradientTests` holds
the gradient to a central difference across a brick joint and prices relief against its pattern.

`latticeGradient` uses `sdfLatticeNoiseGradient3`, shared with the old flow layer. The standard `flow` takes its slope
from `gradient` over `flowPattern`, its shifts and weights held at the point's values.
`cells(point, seed)` returns `[F1, F2 - F1, id]` from `sdfShadeCells`, which shares
`sdfCellNearest`, the one 27-cell Worley search, with the field's cellular relief
(`sdfCellDistanceGrad`). `cellBorder(point, seed)` is the true distance to the cell's border (`sdfCellBorderFrom`:
Quilez's second pass over the 5x5x5 cells about the nearest feature's, the field's `Border` mode too); F2 − F1 is zero
on a border but its slope there varies with the two features' spacing, so a band of it draws grout and cracks of
uneven width, and a band of `cellBorder` one width. The standard package's pattern library in
`worlds/standard/shading.puck` (`shadeFbm`, `shadeRidged`, `shadeTurbulence`,
`shadeWarp`, `shadeCellBorder`, `shadeCellId`, `shadeRamp`, `shadeBrick`) builds
on it, and its `relief` template tilts a normal by any height's gradient. The edge
helpers ramp over an authored `bevel` floored at two pixels' footprint
(`shadeBevel`), since a hard step has no slope to carve, and the noises fade each octave by
its footprint (`shadeOctaveFade`: `shadeFade` of `pixel * filterScale * lacunarity^i`, the lattice octave's cells a
pixel; a faded octave of a noise with a nonzero mean fades to that mean, `shadeBandLimited`). Every octave
still runs its lattice, since the program is straight-line and has no branch that skips an instruction, and the
`pixel` a caller passes is in the pattern's own units (`surface.footprint * scale`), as the edge helpers'. A template argument may
be a function (`WorldShadeLowering.BindParameter` binds it as written), which is how
`relief` takes its height. Inside a shade program, a `reduce` over a structural array unrolls at
compile time (`WorldShadeLowering.Reduce`), and an element or member of
compile-time data (`stops[i].color`, `size[0]`) reads as its literal, so those
helpers cost what their hand-unrolled forms would.
`shape` is a coverage-distance operation: within its footprint neighbourhood it
evaluates the admitted primitive, and outside its bounding box it returns the
positive box lower bound, as the paint path skips that exterior. It is not an
exact outside-distance query. Its op records a footprint read, packs the bounds
with the descriptor, and charges the full helper even when the early-out wins.
`SdfPaintShape.Of` enforces primitive admission for both paints and shade shapes;
captured scale and primitive rotation both reach their point evaluation. Shade
definitions normalize through `SdfShadeShape.Canonicalize`, including convex
profile start and unused controls, before their canonical document is written.
