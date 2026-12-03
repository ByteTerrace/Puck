---
name: rendering
description: "Maps Puck's SDF renderer and GPU code: mapCore, mesh bake, HLSL kernels, SdfOp, Vulkan vs D3D12, SdfWorldTables, dynamic transforms, shader reload, field scopes, GPU cost. Sculpting: sdf-authoring."
---

# Rendering

A map of Puck's GPU presentation code: where each part lives, the contracts
that bite when you change it, and how to see a change. [Rendering](../../../docs/rendering/README.md)
and its handbook explain the renderer; package READMEs own the detail, and
[contracts](references/contracts.md) holds each area's full contract.

Rendering is presentation: floats are legal, and nothing here may feed back
into simulation state. The deterministic contract lives with the fixed-point
query evaluator (`SdfFieldEvaluator`) and `maths-usage`.

## Where things live

| Area | Code | Explanation |
|---|---|---|
| Program model and ISA | `src/Puck.SignedDistance` (`SdfOp`, `SdfShapeType`, `SdfBlendOp`, `SdfDomainOp`, `SdfProgram*.cs`, `SdfProgramBuilder*.cs`, `SdfOpRoles`) | [program model](../../../docs/rendering/sdf/handbook/program-model.md), [Lipschitz](../../../docs/rendering/sdf/reference/lipschitz-and-field-correctness.md) |
| CPU interpreter and queries | `src/Puck.SignedDistance/Queries` (`SdfFieldEvaluator`, its `Bounds`, `Cull` and `Certificates` partials, `BakedWorldQuery`) | [queries and determinism](../../../docs/rendering/sdf/handbook/queries-and-determinism.md) |
| Mesh bake | `src/Puck.SdfVm` (`SdfMeshPathBake`, `SdfMeshLibrary`, `SdfMeshStore`, `SdfMeshRegionArena`); `src/Puck.SignedDistance/Baking` (`SdfSampledLattice`, `SdfDualContouring`) | [mesh bake](references/mesh-bake.md) |
| GPU engine | `src/Puck.SdfVm` (`SdfWorldResidency`, `SdfWorldTables.*.cs`, `SdfWorldPasses`, `SdfWorldPassRecorder`, `SdfWorldPipelines`) | [`Puck.SdfVm` README](../../../src/Puck.SdfVm/README.md), [frame rendering](../../../docs/rendering/sdf/handbook/frame-rendering.md) |
| Kernels | `src/Puck.SdfVm/Assets/Shaders/Sdf`: `isa/` (generated), `field/` (the interpreter the bake samples through: `mapCore` in `sdf-map.hlsli`, the part walk in `sdf-parts.hlsli`), `frame/` (the visibility record, the mesh tables, reprojection), `shade/`, `sky/`, `debug/`, and under `passes/` one `*.comp.hlsl` wrapper per dispatch plus the stage modules | [kernels](references/kernels.md) |
| Generated kernel declarations | `src/Puck.SdfVm.Model` (`SdfIsaHlsl`, `SdfRenderHlsl`, `SdfKernelInterfaces`, `SdfSkyKindsHlsl`) and `src/Puck.Shaders.Model` (`ShaderDeclarations`); written by `src/Puck.Shaders.Generator` before any kernel compiles | [sync pairs](references/sync-pairs.md) |
| Authored shading | `src/Puck.SignedDistance/Shading` (`SdfShadeProgram`), `src/Puck.SdfVm.Model/SdfShadeHlsl*.cs` | [authored shading](references/authored-shading.md) |
| Cameras and views | `src/Puck.SdfVm/Views`; `WorldViewInstances`, `WorldScreenBinder.*` | [motion and views](../../../docs/rendering/sdf/handbook/motion-and-views.md) |
| World data into frames | `src/Puck.World.Client` (`WorldFramePresenter`, `WorldSceneEmitter`, `WorldPlacementStamper`, `WorldCreationInstances`); `CreationStampEmitter` | `puck-world` skill |
| Shader packages, pipelines, render graph | `src/Puck.Shaders` (`RenderGraphRuntime`, `ShaderPipelineRenderNode`, `ShaderPipelineCompiler`), `build/Shaders.targets` | [shaders reference](../../../docs/reference/shaders.md), [runtime contracts](references/runtime-contracts.md) |
| Device memory and residency | `src/Puck.Abstractions/Gpu/Residency` (`GpuRegion`, `GpuResidency`), `SdfResidencySelector`, `SdfMeshRegionStore`, `MemoryAccount` | [GPU residency](references/contracts.md#gpu-residency) |
| Backends | `src/Puck.Vulkan`, `src/Puck.DirectX` and their `.Presentation` projects | [contributing: GPU support](../../../docs/development/contributing.md#gpu-support-and-shader-builds) |

Find the existing mechanism before adding one. [What already does
it](references/contracts.md#what-already-does-it) indexes the renderer by
capability (text, occluders, glass layers, form bands, background GPU work,
memory admission, far products and the rest); add the row you find when your
capability is missing from it. Then ask the code with `puck references`,
`puck declarations` and `puck search -M 0` (the `symbol-analysis` and
`content-search` skills).

## Which reference to read

| Before you change | Read |
|---|---|
| Lights, sky, air, exposure presets, the ambient occlusion profile, a screen's standby look | [authored environment](references/contracts.md#authored-environment-and-standby-surfaces) |
| The display pass, bloom, a pass's cadence signature, motion scopes, `world.wait residency` | [camera bloom](references/contracts.md#camera-bloom) |
| Glass shadows, detail tiers and floors, clusters, copies, templates, draw rows, screen slots | [mesh pipeline limits](references/contracts.md#mesh-pipeline-limits) |
| Skinned blends across moving owners, operands, influences | [moving blends](references/contracts.md#moving-blends) |
| `GpuRegion`, the mesh region store, mapped buffers, held limits, retirement, parking | [GPU residency](references/contracts.md#gpu-residency) |
| Cascades, anchors, the shadow schedule, moved rectangles, the distant map | [the world's shadows](references/contracts.md#the-worlds-shadows) |
| The collider and contact debug views, `WorldDiagnostics`, the overlay triplet | [diagnostics](references/contracts.md#evidence-preserving-diagnostics) |
| A dispatch of a view: surface, probes, views, reflections, glass, resolve, lights, ink, exposure, temporal history | [which dispatch owns the code](references/contracts.md#which-dispatch-owns-the-code), [kernels: the frame](references/kernels.md#the-frame) |
| `SdfShadeProgram`, the op table, admission, the per-program views and glass kernels | [authored shading](references/authored-shading.md) |
| A C#↔HLSL layout or constant | [sync pairs](references/sync-pairs.md) |
| The bake's contouring, groups, mesh region, store, `puck mesh audit` | [mesh bake](references/mesh-bake.md), [the baked mesh](references/contracts.md#the-baked-mesh) |
| The irradiance volume, probe visibility, the camera sample | [mesh GI](references/mesh-gi.md) |
| The render-graph runtime, a recorder, a capture path or pacing | [runtime contracts](references/runtime-contracts.md) |
| A kernel's registers, occupancy, divergence, memory access or waits | [gpu cost](references/gpu-cost.md) |

## Which dispatch owns the code

A view is a chain of separate dispatches: `mesh` (graphics, two occlusion
phases with the occlusion kernel between them) → `pyramid` → `surface` (each
pixel's visibility record: normal, screen-space AO and the world's cascaded
soft shadows) → `views-probes` (the irradiance gather, once a cell) →
`views-reflections` (temporal views only) → `views` (materials and lighting) →
`resolve` → `sky` → `composite`. A program with glass adds `glass-clear`,
`glass`, `glass-tiles`, `glass-probes` and `glass-shade` after `views`; a frame
that runs authored programs adds `views-filter` and `views-bins` before
`views`. The shadows are drawn once per world in the residency's upload, not
in a view.

The mesh bake's kernels are no pass of a view: they run as the residency's
background GPU work (`SdfGpuWork`, `SdfMeshBakeGpuWork`), and
`world.gpu-timing` does not see them; the bake's done line carries their
`gpu-work=[…]` counts and each kernel's own time, rows and work in
`kernels=[…]`.

The contract most often missed: AO and soft shadows are estimated in the
surface pass (`passes/sdf-surface-stage.hlsli`) and only filtered in `views`, so
a wrong occlusion or shadow value is the estimate's, and an edit to the views
lighting code changes nothing. Every pass's contracts, from the cascade layers
to the stored light scale and the glass tiles, are in
[which dispatch owns the code](references/contracts.md#which-dispatch-owns-the-code);
[kernels](references/kernels.md#the-frame) says what each pass writes.

## The world's shadows

A world's shadows belong to its residency, never to a view: `SdfWorldShadows`
draws them in the residency's per-frame upload ahead of every view, and every
view reads them through `SdfWorldTables.CascadesOf` and the layers
`SdfWorldShadows.ViewOf` names. `SdfWorldShadows.Decide` is the one door that
decides an upload's shadow work. Never read an entry's camera from a fresh
`SdfMeshShadowCascades.Fit`. Anchors, the schedule, moved rectangles, glass
extinction, block bounds, memory and the distant map are in
[the world's shadows](references/contracts.md#the-worlds-shadows), and the
[decision](../../../docs/decisions/rendering.md#a-worlds-shadows-are-drawn-once-and-cost-what-moved)
records the options weighed.

## Editing kernels

Each rule below is stated in full, with its reason, under
[editing kernels](references/contracts.md#editing-kernels).

- **One `mapCore` call site a kernel.** Every call site is a full inlined copy
  of the interpreter. More samples go through the existing rolled `[loop]`,
  never a new call, and never `[noinline]` (a real SPIR-V call loses the device
  on NVIDIA's Vulkan driver). The field view's one `sdfFieldQuery` follows the
  same rule.
- **One walk in `mapCore`.** A second walk chosen by a program-uniform flag is
  taken for instanced programs too on some drivers, so every bake group samples
  the whole program.
- **Index local arrays by constants only.** NVIDIA's Vulkan compiler keeps a
  dynamically indexed local array in per-thread local memory; unroll and guard,
  or pick the element by comparison.
- **No signed `%` of a value that can be negative.** This is a driver hazard,
  not the kernel's logic bug: NVIDIA's Vulkan driver answers a signed remainder
  (`OpSRem`, which DXC emits for `%` on `int`) of a negative operand wrongly
  where Direct3D 12 answers it right, so tiles are right on D3D12 and scrambled
  on the negative side under Vulkan. Lift the value to non-negative and wrap it
  as `uint`, as `sdfMeshIrradianceSlot` does.
- **Bindings are generated.** No kernel declares a binding or register by hand;
  a new resource is a member of `SdfKernelInterfaces`.
- **A hit read from GPU data goes through `sdfMeshResolveHit`**, and mesh words
  go through `sdfMeshRecordWord`, `sdfMeshWord` and the vertex decoders in
  `frame/sdf-mesh-words.hlsli`.
- **A fragment stage addresses per-pixel storage only under `!IsHelperLane()`.**
- **Check screen eligibility (`sdfScreenSurfaceShades`) before reading a screen
  table.**
- **The bake kernels include `passes/sdf-bake-world.hlsli`, never
  `sdf-world.hlsli`.** Their bytecode keys the stored meshes; check with
  `puck mesh identity --against`.
- **Keep each pixel kernel's include closure its own,** and include a shared
  header as `Shared/<name>.hlsli`, never through `../`.
- **Keep control flow uniform around barriers and groupshared gathers.**
- **Hot reload compiles kernel sources only.** `world.shaders.reload`, then
  `world.shaders.status`. A host ABI, buffer-layout or C# ISA change, and any
  edit to the composition-owned raster stages (`SdfMeshRasterPass`), needs a
  rebuilt host; change the C# and HLSL layouts together
  ([sync pairs](references/sync-pairs.md)).

## Changing the instruction set

First check whether the new behaviour composes from existing instructions; if
it does, emit that program from a builder method. Otherwise add one entry to
`SdfFieldOps`, `SdfFieldShapes`, `SdfFieldBlends` or `SdfFieldReliefRows`, and
write its arithmetic as a formula in `SdfFieldFormulas`, which the generator
lowers to every reader (fixed-point C#, HLSL, the wide and dual readers).
Regenerate with the shader generator build or `puck shaders generate`, and check
the tree with `puck shaders generate --check`. Cover every packed lane in
`SdfEncodingProbe` and check both backends with `SdfFieldDeviceLawTests`. The
facets, the formula lowerings and the target escapes are in
[changing the instruction set](references/contracts.md#changing-the-instruction-set).

## Field contracts that bite

`mapCore` carries one running distance for the whole program; a subtraction is
exact only where its subject is nearest; an instance bound is an influence
sphere tested per sample; a field scope is a real per-sample cost, so never wrap
one primitive in a scope for its Lipschitz factor; unbounded is a state
(`SdfBoundAlgebra.Unbounded`), not a number. A frame that supplies fewer
transforms than `RequiredDynamicTransformCapacity` throws, because a slot
rendering at identity is a bug: fix the emission. The full list is under
[field contracts that bite](references/contracts.md#field-contracts-that-bite)
and [capacity and emission](references/contracts.md#capacity-and-emission).

## The baked mesh

Every view renders meshes the program is baked into, with no field walk in the
frame. There is one contouring (`SdfSampledLattice` through
`SdfDualContouring`). A mesh is a function of its geometry
(`SdfMeshGeometryBuilder`), and stored meshes are keyed by geometry and the
bake's identity (`SdfMeshBakeClosure`): editing any code the bake reaches moves
the identity, so the next boot bakes cold, and `puck mesh identity --build
<dir> --against <dir>` names what changed before any boot. `puck mesh audit
--world <file>` (with `--cpu` to bake offline) checks a bake against the CPU
field without a GPU. Read [the baked mesh](references/contracts.md#the-baked-mesh)
and [mesh bake](references/mesh-bake.md) before changing the bake, the contour,
grouping, the mesh region or the store.

## Performance and cost

Judge cost by counted work, code and disassembly. A wall-clock or GPU-timestamp
reading is evidence beside the counts of the same run on a quiet machine, never
the verdict alone, and timing belongs to the lead's quiet window.

```text
world.cadence off      # a still scene otherwise skips frames and reads near zero
world.rates off        # far or small work otherwise updates at a reduced rate
world.counters gpu     # per-pass counted work; filter with summary, node, pass, counter; idle nodes fold into one line, `all` lists them
world.gpu-timing on    # per-pass timestamps; `timeline` orders each node's span on the queue; idle rows fold into one line, `all` lists them
world.budget           # program words, instances, scopes, segments
host.frames            # produce, simulate and the worst iterations split into phases
```

[Performance and cost](references/contracts.md#performance-and-cost) holds how
to read each report, the benchmark verbs and the frame-thread contracts (what
a frame captures, packs and dresses); [gpu cost](references/gpu-cost.md)
holds what a kernel costs on the hardware. The frame bar is AGENTS.md's ("The
bars").

## Seeing a change

- **Build.** `dotnet build src/Puck.SdfVm -c Release -nodeReuse:false` runs DXC
  (needs `dxc` on `PATH`). A Windows build of one project builds DXIL only; run
  Vulkan from a solution build or with `-p:PuckShaderSpirvEnabled=true`. Never
  copy bytecode between trees.
- **Run it.** A lane boots no World: it builds and files the run as a
  verification request (AGENTS.md, "Code first, verification after"). The lead
  starts a World with `puck_world_start` (`windowed: true` under a GPU lease),
  edits, runs `world.shaders.reload`, captures, and stops it with
  `puck_world_stop` ([puck-world](../puck-world/SKILL.md#the-live-world-is-shared)).
  A batch that changed rendering or GPU code also gets a windowed Vulkan boot of
  a gallery root.
- **Settle before judging.** A claim about how something renders rests on an
  inspected capture of a
  [settled scene](../verification/SKILL.md#readings-and-measurement)
  (`world.wait bakes <seconds>` returns a settled result). Compare backends under `world.lockstep on`,
  set before the first tick, with exposure pinned (`world.exposure pin`). Flicker,
  ghosting and trails show only in a presented capture
  (`puck_capture_frame` with `mode: "presented"`).
- **See a surface value through the existing views, never a new debug mode.**
  `world.debug-view <mode>` lists the modes (`ao`, `shadow`, `depth`,
  `material-id`, `motion`, `proximity`, `rates`, `colliders`, `contacts`);
  `world.ao` toggles the occlusion live, and `world.slice.live` is the field
  views' slicing plane, which shows distance bands and `|grad d|` through the
  field pass (`passes/sdf-world-field.comp.hlsl`, entered only while a field view
  shows). The shading kernels walk no field, so a per-pixel distance is read
  there, never by calling `mapCore` from `surface` or `views`
  ([field views](../../../docs/reference/commands.md#field-views)).
- **Device-free suites.** `tests/Puck.SignedDistance.Tests` (ISA packing,
  Lipschitz, bakes) and `tests/Puck.Shaders.Tests`.

The hazards behind each step (lockstep waits, convergence, capture fixtures,
paused timing) are in [seeing a change](references/contracts.md#seeing-a-change);
GPU captures, device faults and the validation layers are in
[kernels](references/kernels.md#captures-faults-and-validation).

## Route adjacent work

| Skill | Route there for |
|---|---|
| `sdf-authoring` | Sculpting creations: primitives, blends, palette, rigs, bake work and bytes. |
| `puck-world` | What world-document sections mean and console verbs' semantics. |
| `puck-dsl` | `.puck` grammar and the compile/lint verbs. |
| `maths-usage` | Fixed-point primitives for the query evaluator. |
| `dotnet-performance` | Host-side C# hot paths. |
| `platform` | Native windows, display facts (VRR, colour space, display power), precision waits, camera rings that feed shared textures. |
| `physics` | Contact against the authored field, which the drawn mesh must agree with. |
| `verification` | The landing bar, GPU legs and how to read a failed check. |
