# Kernels: build, passes, reload

Read this before touching DXC build steps, a kernel wrapper,
pass labels, descriptor or register wiring, or the visibility record. Back to
[../SKILL.md](../SKILL.md). The [`Puck.SdfVm` README](../../../../src/Puck.SdfVm/README.md)
explains the pipeline; this page holds what an edit must respect.

## Building

```bash
dotnet build src/Puck.SdfVm -c Release -nodeReuse:false   # dxc on PATH, or /p:DxcCommand=<path>
```

The shader build is `build/Shaders.targets`, imported into every project by
`Directory.Build.targets`; projects without shader items never run DXC. It runs
`ShaderBuild` in the build-only `Puck.Shaders.Generator`, which compiles each
declared stage for its enabled backends through `ShaderCompiler` and its
per-user cache, and publishes the bytecode beside the source.
`PuckShaderSpirvEnabled` selects SPIR-V; `PuckShaderDxilEnabled` selects
vertex and fragment DXIL, and `PuckComputeShaderDxilEnabled` selects compute DXIL.
The DXIL pair defaults to true; SPIR-V defaults to true off Windows, in CI and
in a solution build, and to false in a Windows build of one project (the
development loop), which also removes the SPIR-V an earlier build left in its
output, so a Vulkan run there needs `-p:PuckShaderSpirvEnabled=true`. A
project's shader build is skipped while nothing its last run read
(`obj/.../shader-build.<hash>.inputs`), no output, no sidecar and no bytecode
under `Assets/Shaders` moved; build with `--no-incremental` after replacing
`dxc`. DXIL is built on Windows alone, whatever a project
sets: Direct3D 12 is its one reader, so a build on any other host plans SPIR-V
only (`_PuckShaderHostBuildsDxil`), and the cross-host comparison
(`puck shaders compare`) holds SPIR-V alone. Never add a DXIL output, artifact
or comparison off Windows. Each output's cache key hashes its stage source's
include closure (paths relative to each other, and contents), its `StepsOf`
options and the DXC identity, so an edit invalidates only the outputs whose
closure holds the edited file. A valid matching cache entry can be published
in any checkout with no DXC run; key and digest checks refuse damaged entries.
The `.spv`, `.dxil`, and `.hash` outputs are
gitignored build products; never commit them. The build removes bytecode
without a same-stem `.hlsl` when its sidecar records its bytes (the build wrote
it), printing one line per file, and fails on any other sourceless bytecode,
which it leaves in place; a pack that skips the build fails on bytecode stale
against its source or sidecar. Shaders target Vulkan 1.3 / SPIR-V 1.6 and Shader Model 6.6;
do not raise that floor without evidence from every supported GPU.

## Hot reload

With `Puck.World` running, edit a kernel and reload; no build comes between:

```text
world.shaders.reload          # a checkout's World reads its src/Puck.SdfVm/Assets/Shaders/Sdf
world.shaders.status          # idle | pending | applied | unchanged | failed
```

The reload reads the kernels the tree's `passes` directory carries and keeps
the rest (`SdfKernelTreeLoad`). A kernel's `sdf-*.comp.hlsl` source compiles
to the running backend's target alone, with the World's toolchain, into the
per-user shader cache the build uses, so an unchanged source is a cache hit and
the build after a reloaded edit publishes rather than compiles; a kernel carried
only as bytecode loads as it stands, and a source wins over bytecode beside it.
Compiles run one per processor, shortest recorded compile first, and each frame
installs the kernels compiled since the last batch as a reload of its own, so a
views-only edit renders after the views kernel's DXIL (seconds) while the
heavier bake kernel's still runs. Kernels of one batch may briefly pair with
older kernels of another; an edit to an HLSL-only contract between passes looks
wrong until the request settles. A tree may carry one kernel.
Without a directory, the command reads the bytecode deployed beside the running
`Puck.World`; a relative path resolves against the game's working directory. A
status of `unchanged` means no kernel's bytecode changed — usually an edit in
code that no shipped kernel compiles. A compile error fails the request with
each error's file, line and column. The issuing text session's later lines wait
for the request to settle, and its outcome prints on stderr
(`[shaders.reload: request=N applied|unchanged|failed ...]`).

`status` stays `pending` while the sources compile, the bytecode loads and the
changed pipelines are created on the thread pool
(`SdfWorldPipelines.PrepareReload`); a later frame
installs them (`SdfWorldTables.InstallReload`) without waiting for the GPU: it swaps the changed
pipelines in and retires the old ones with the tables' other replaced objects, released once a checkpoint
queued after the submissions that recorded with them completes; a failed load or pipeline build keeps
the previous kernels, and so does a tree whose kernels do not read the host's
interface: a kernel compiled against another instruction set (its pass block's
stamp) or binding anything where the host does not place it. Reflecting a DXIL
kernel needs the `dxcompiler.dll` beside the `dxc` on the path. Scene buffers, images and world state
survive; the cadence signature is invalidated. A reload also builds again any
kernel the residency refused (its creation failed; `NotReadyReason` names it),
even when the tree leaves its bytecode unchanged: that, or a device loss, is
the only retry a refused kernel gets, and a device loss is a refused pass
pipeline's only one. A residency builds its tables once the mesh bake's two
kernels and the region copy are built (`SdfWorldPipelines.PollRequired`,
`TableKernels`, which start building first), so the bake samples while a cold
driver compiles the rest; its frame waits for every other pipeline
(`SdfWorldTables.FrameWaiting`, the pass pipelines as `SdfPassPipelineSlot`s),
staging its upload from its preparation meanwhile, and the probes' work joins
once every kernel is built. The last
successful set survives device-loss recovery. `views.graphs` instances
(`pipeline.reload`) and `views.post` post-process packages are outside this
command, and host ABI or
buffer-layout changes need a rebuild.

## The frame

An SDF view is an `sdf.world` instance of the render graph: the graph compiler
splices its selected package fragment into the one-pass graph the runtime makes
for the instance. `NativeFragment` runs the mesh pass, the cascades, the pyramid,
`sdf.world$surface`, the probe lookup (`sdf.world$views-probes`) and
`sdf.world$views`, then `sdf.world$sky` and `sdf.world$composite`; `Fragment`,
which a view below a native ceiling runs, puts `sdf.world$resolve` between views
and the sky; `TemporalFragment` resolves over time, and a temporal view whose frame
carries reflections (`SdfFrameSettings.Reflections`) also puts the reflection pass
(`sdf.world$views-reflections`, `SdfWorldPackage.WithReflections`) before views.
A view of a program with a glass shape runs the fragment with the glass passes
(`SdfWorldPackage.WithGlass`): `glass-clear`, `glass`, `glass-tiles` and `glass-shade` after
`views`, chosen by `SdfWorldPasses.FragmentOf` (a bit of the render-extent
revision, so a program gaining its first glass shape rebuilds the view).
`world.counters gpu` lists them under the instance's name. The frame's preparation submits its residency's one
upload before any node records (`SdfWorldResidency.Stage`), counted
under the residency as `sdf:<name>` with three passes (`SdfWorldTables.PassLabels`):
`fillers`, the fillers' first transitions and clears on the first upload;
`upload`, the region copies; and `environment`, the
CPU candidate projection that decides whether the sky's environment map and
coefficients owe a device refresh: they do when lighting-visible irradiance
differs by at least 1/255 while ambient, reflections, sky-coloured fog or haze
reads it (`SdfWorldTables.SkyEnvironment.cs`). The residency's `sdf.environment`
graph producer records the map and its reduction (`sdf-sky-environment.comp`,
then `sdf-sky-environment-reduce.comp`) in passes of its own, and with them the
screen reduction (`sdf-screen-emission.comp`, one group per acquired screen
image) that direct screen lights read as `sdfScreenLights`. An upload
skips a pass it has no work for. Every pass of the view counts its own march steps
(`sdfWorkSteps`: each field evaluation of a bake sample, each bounded
volume sample and each reflection ray step) and the pixels it writes an output for (`sdfWorkTexels`: set by
the record and output writes; a raster pass one per fragment)
into its node's kernel counters through the generated `puckCountWork` (one
atomic a thread group into the row `workCounterRow` names, `GpuKernelCounters`,
every thread of the group calling it, so a counting kernel never returns before
it), while a reading demands them (`IGpuWorkSource.DemandKernelCounting`, which every
counts report calls; `world.counters arm`), and none otherwise: a frame outside
a reading records `GpuKernelCounters.DisabledRow` and its sample reads
`kernel-counts=off`. The node clears the counters ahead of the first pass and
copies them to the slot's readback behind the last, whenever counts or named
detail rows are owed; `world.counters gpu` reads them as
`march.steps` and `texels.written`, per-backend deterministic. Generated
`puckCountShapes` adds `sdfWorkShapes` and `sdfWorkGradients` to the same row as
`shapes.evaluated` and `shapes.gradients`; only the bake evaluates shapes, and
it runs as background GPU work with counters of its own that nothing reads
back, so no view's node counts its steps or shapes (its done line counts its
samples and taps). The
sky and composite passes also count `sky.evaluations`, `sky.hashes` and
`sky.texture-loads` into their named layer rows through `puckCountDetail`. The
shading passes (views, glass, and the reflection pass's air in-scatter) count what
their lanes did into statics and add them once a wave through `puckCountShading`:
`shade.operations` (`sdfWorkShadeOperations`, each value an authored shade
program's generated code or interpreter executed, never a march step) and
`environment.lookups` (`sdfWorkEnvironmentLookups`, each read of the cached
environment in `shade/sdf-sky-lighting.hlsli`, which are no sky evaluations). A kernel
that includes the sky lighting reads and shade interpreter must flush both
statics, since a lane's count that no pass adds is lost without notice. A kernel counts only through these generated functions and
never scales `workCounterRow` itself: the disabled row's words wrap to indices just
below the counter buffer, a write Direct3D 12 drops and Vulkan loses the device on,
so every add to the pass row passes `puckAddRowWork`, which tests the row first. A
new counting site adds to the static of its own kind (`sdfWorkSteps` only for a
spatial step) beside the work it counts. The
runtime declares a view unchanged when nothing it renders from moved
(`SdfWorldResidency.IsUnchanged`, `RenderGraphFrame.Unchanged`) and records none
of its passes. The upload and the view's passes, in order:

| Label | Kernel | Does |
|---|---|---|
| `upload` | `region-copy.comp` (`Puck.Shaders`, one pipeline a device) | Copies the words each staged table owes (program words, dynamic transforms, screen surfaces, screen mappings, volumes, decals, mesh draws, the irradiance volume, the lights, active shadow handoff controls, and the sky's block and layers) from the ring slot's staging buffer, which states the copy in a header and run table, into the region's device-local buffer, one dispatch per region that owes any, then transitions each copied buffer for reading (`SdfWorldTables.Regions.cs`). Under the ring policy nothing is copied and the kernels bind the slot's buffer. A view's camera, quality and levers, the light count, the shadow slot table and the curvature shading are no table: each pass writes them into its pass block (`SdfFrameBlock`). |
| `pose` (in the residency's upload) | `sdf-mesh-pose.comp` | Poses every skinned or displaced draw's vertices (`sdfMeshDeformedVertexOf`: displacement, dual-quaternion skin, pose, carry) under the frame's transforms into the posed vertices (16 bytes a vertex: three floats and an octahedral normal word; one buffer every ring slot reads while they stand, a second from the first change until they have stood for `PoseSharedFrames`, `GpuStandingRing`; no dispatch while the buffer holds the inputs, `SdfPoseStanding`), one dispatch a pose set (the shared rows', then each distinct overlay the frame's views carry, `SdfPoseOverlay.SetOf`), a group a job of the pose table (`SdfMeshPosed`, laid out by `SdfWorldTables.LayPosedVertices`), after the region copies and before the shadows. Every reader of such a draw's vertex (the vertex stages, the surface pass, the glass passes, the motes, reprojection) fetches it there (`sdfMeshWorldVertexOf`) instead of skinning per vertex or per pixel; a rigid draw's pose table word is `SDF_MESH_UNPOSED` and its readers place it themselves. Skips an upload with no posed draw. `world.residency` prints the layout (`posed draws=`). |
| The world's shadow entries (`SdfWorldShadows`, in the residency's upload) | `sdf-mesh-shadow.vert` | The depth-only selection emits entry and solid/thin exit arguments under a light-box cull. Entry culls back faces of closed, rigid casters wholly beyond the near plane. Solid exit culls front faces. Glass extinction uses its own stages (one optical-depth sum a channel where the buffer holds the colour plane, `frame/sdf-shadow-optical.hlsli`) and clears the previous redraw's dirty optical tiles, their colour words included. A rectangle draws through a viewport of its own. The anchor's view's shadow tier sizes the entry. |
| `mesh` | `sdf-mesh.vert`, `sdf-mesh.frag` | Rasterizes the view's mesh visibility; skips a frame with no opaque draws, its target and depth barriers with it (`Skips`), but only once every instance of its target holds the clear such a frame records (`SdfWorldPassRecorder.TargetsHoldClear`; the glass passes skip together with their shading pass instead). A target that last drew keeps its hits when its part skips, and the surface pass reads a hit's draw and triangle against the current draw records: a stale hit names a triangle past the mesh now at that draw, which Direct3D 12's bounded views read as zero and Vulkan reads as a page fault and a lost device. A part's draw count falls to zero whenever landing holds every draw of it out (a relocation re-owes its meshes). |
| `pyramid` | `sdf-mesh-pyramid.comp` | Reduces the mesh target into the ambient occlusion's depth pyramid (`frame/sdf-mesh-pyramid.hlsli`): levels one to four, each texel one actual pixel's ray parameter and coordinate; skips a frame with no mesh draws. In a reflecting fragment it also writes the reflection pyramid (`frame/sdf-reflection-depth.hlsli`): each texel the largest inverse forward depth of its block, levels one to four reduced in each group's memory and the levels above gathered with atomic maxima into words the recorder clears before the dispatch. It is not the draw-occlusion pyramid `SdfMeshOcclusion` builds between the mesh pass's phases (farthest forward depth per block), and neither replaces the other ([visibility plan](../../../../docs/plans/visibility.md#where-visibility-stands)). |
| `surface` | `sdf-world-surface.comp` | Runs 16×16 shared-tile workgroups (`SdfWorldPackage.SurfaceTileEdge`) to write every pixel's visibility record from the mesh target, misses included: the hit, its frame slot and normal, reduced-rate screen-space ambient occlusion bilaterally upsampled across world tangent planes, and the stable slots' cascade soft shadows into K (per-pixel block classification, tile-wide Lit/Umbra skip, compacted reduced-rate nearest-blocker search, and adaptive `GatherRed` penumbra filtering, sized by `SdfSurfaceQuality`). Calls no field query. |
| `views-probes` | `sdf-world-views-probes.comp` | The probe lookup at a rate coarser than the view's (`passes/sdf-views-probes.hlsli`): an invocation a cell of `SdfWorldPackage.ViewsProbeRate` pixels a side. A group first finds the representative of each of its cells and of the ring of cells about it, a cell's first pixel from its centre outward whose hit shades with the volume. Each invocation then writes its cell's pixels' mixes: a pixel's shares of the representatives of the four cells about it, each cell's bilinear share weighed by how nearly the pixel lies on the representative's surface (`sdfProbeBlend`), or, for a pixel none of them serves, one of the cell's extras, a gather of its own that the cell's later unserved pixels compatible with it share (`sdfViewsProbesCompatible`). The group then serves each gather its cells named from the preceding render's kept gather where one stands (every view, `passes/sdf-probe-history.hlsli`) and gathers the rest (`sdfMeshProbesAtComplete`), a gather a lane, resolves each into a slot (its blended cubes, its lights' agreement and the lights its corners disagree on), the representative's in its cell's record and every extra's in the pool after the records' planes, and writes each representative's gather into the history. Counts each gather it ran as a texel. Stands or renders with views (`SdfWorldTables.PassSignature`). |
| `views-reflections` | `sdf-world-views-reflections.comp` | Only in a reflecting temporal fragment (`SdfWorldPackage.WithReflections`), three dispatches the pushed index chooses: step zero prefilters the preceding frame's history colour into `SdfWorldPackage.ReflectionColorLevels` levels of means (`frame/sdf-reflection-color.hlsli`), a group a 32 by 32 block; step one runs an invocation a cell of the records (1 or 2 pixels a side, `SdfWorldPackage.ReflectionCellOf`) traces one mirror ray from the cell's representative pixel this frame (`sdfViewsReflectionPhase`), if it is glossy enough for the screen to change it (a specular or metal material under `SdfReflectRough` whose lobe returns at least `SdfReflectLeast`): projected onto the screen, clipped to the screen and the near plane, and marched through the reflection pyramid, climbing a level as it leaves a cell in front of everything the cell holds and entering a cell a level finer where it falls behind the cell's nearest surface, within `passGroup.reflectionSteps` reads and `SdfReflectBehindPixels` render pixels behind occluders; at level zero it judges a covered pixel by its sample's tangent plane and meets it only by crossing that plane from the front inside the pixel, walking past a face turned from the ray. It takes the hit at that crossing (`sdfReflectCrossing`), and reads it from the preceding frame's history colour where `sdfPreviousPoint` puts it, from the history pixels there that show no surface nearer than the hit (`sdfReflectHistoryRead`, whose weight scales the hit's share), as one filtered sample of the prefiltered level the specular lobe's footprint spans (`sdfReflectColorFootprint`), adding the air's in-scatter the composite added there; a ray that passes in front of everything and ends over uncovered pixels answers the open sky by their share about its end (`sdfReflectOpenAt`), as far as its end stands from the screen's edge and less the farther it walked behind an occluder. Writes the cell's record, with the ray's travel and the representative's normal and tangent plane (`passes/sdf-views-reflections.hlsli`). Step two runs an invocation a render pixel: it weighs the 2x2 cells about each glossy pixel by a tent about their representatives and by how nearly each lies on the pixel's surface (`sdfViewsReflectionWeigh`), re-aims each cell whose ray reached a still surface or the open sky along the pixel's own mirror ray and reads the history there (`sdfReflectPixel`, `sdfReflectAimedTravel`, `sdfReflectRead`), and writes the pixel's answer (`SdfWorldPackage.ReflectionPixels`), which views blends over the irradiance volume's reflection (`sdfViewsScreenReflection`). Counts each ray as a texel and each pyramid read as a step, in the detail row of what the ray answered, and each answered pixel and its re-aimed reads in the `re-aimed` row (`SdfWorldPackage.ReflectionOutcomes`). Stands or renders with views. |
| `views-filter` | `sdf-world-views-filter.comp` | Only in a binned fragment (`SdfWorldPackage.WithBins`, a view of a frame that runs authored programs while `world.shaders.bins` is on): gathers and filters as views does, writes each hit's filtered occlusion, shadows and key light colour into the filter record, and writes each 8×8 tile's bin (no pixel with a program, or any), its count and its light masks (`sdfViewsTileLights`, the lights and screens the tile's walks visit) into the shade bins after a clear of them. Reads the probe records for the traced lights each tile's probes see. One dispatch. |
| `views-bins` | `sdf-world-views-bins.comp` | Only in a binned fragment: one group turns the bins' counts into offsets, then an invocation a tile scatters the tiles into a list sorted by bin and writes each job's indirect arguments. Counts each bin's tiles in its `no-program` and `program` detail rows. |
| `views` | `sdf-world-views.comp`, `sdf-world-views-plain.comp`; binned `sdf-world-views-shade.comp`, `sdf-world-views-shade-plain.comp` | Gathers each group's records with a two-pixel apron into group-shared memory and averages the occlusion and K over each pixel's 4×4 window (`sdfViewsFilter`), then materials and their paints (`sdfApplyPaints`, each one primitive through `evaluateShape` at the hit), lighting through the one light interface, the irradiance volume (the slots the probe lookup's mix names for the pixel, blended, `sdfViewsProbesAt`; views never gathers) and diagnostics, shading the hits only into the lit image: premultiplied by coverage, the coverage in alpha, a miss uncovered. In a reduced or temporal view it writes `currentColor` at the render grid instead. In a binned fragment it reads the filter record instead of gathering and dispatches each bin's jobs indirectly, the no-program bin on the plain shading kernel, and reads each tile's light masks from the shade bins, so a binned kernel holds no barrier. Calls no field query: a paint evaluates one shape, never the program. |
| `glass-clear` | `sdf-glass-tiles.comp` (steps 0 and 1) | Only in a glass fragment (`SdfWorldPackage.WithGlass`, a view of a program with a glass shape): keeps the slot word of each tile the last tiles pass listed as its previous slot word, then zeroes its slot's owner word and run of sums and its slot word, then the counts and the three masks; a buffer pair no submitted recording of this recorder cleared whole is cleared whole (`SdfGlassTilesRecorder`). Reads the visibility records only so it stands or records with the raster. Counts a texel for each pixel whose sums it zeroed. |
| `glass-tiles` | `sdf-glass-tiles.comp` (steps 2 and 3) | Only in a glass fragment: commits the instance's glass plan (`SdfWorldPasses.CommitShadePlan` with `glass`), compacts the tiles the raster marked into the list in increasing tile order and the blocks of four by four tiles it marked into the block list, one group scanning each mask a chunk at a time (`sdfGlassTilesCompact`), and writes `glass-shade`'s indirect arguments, a record a job, from the tiles' count, and `glass-probes`' in the buffer's last record, a group a listed block. Then, behind a barrier on the tiles, resolves every pixel of each listed tile a slot holds into its sums' front words (`sdfGlassResolveFront`: the layer list's first entry through the mesh hit door, its plane along the shading pass's ray cut at the visibility record's opaque hit, its shading and geometric normals), a group taking four tiles at a time and striding by the groups dispatched, which the pushed index carries above the step bits; it reads the visibility records and writes the sums through `sdfGlassSumsUpkeepRW`, a version preserving the raster's words (`glassSumsResolved`) that `glass-probes` and `glass-shade` read. Counts a texel for each pixel of a listed tile and each pixel it resolves, and in its detail rows (`SdfGlassTilesRecorder.ListDetails`) the pool's `slots` (from the sums' length), the listed tiles a slot holds (`slots-claimed`), those the pool held none for (`tiles-unslotted`) and the pixels that show a front face (`fronts`). Signs as `glass-shade` does, since the plan's widths follow the lighting. |
| `glass` | `sdf-mesh.vert`, `sdf-mesh-glass.frag` | Only in a glass fragment: draws the glass draws alone with no attachment (`SdfMeshRasterPass.GlassRenderPass`), every face before the pixel's opaque hit (the visibility record, read in the fragment stage) accumulating its signed ray distance, face count and material's optical depth into the glass sums with integer atomics (`RenderGraphPortAccess.FragmentWrite`) and every visible front face entering the pixel's layer list, claiming each tile's slot of the glass pool first (`sdfGlassClaimSlot`, which marks the tile in the glass tiles' marked mask, writes its slot word, or the refused word past a bounded walk, and marks the tile's block); a draw whose box lies wholly beyond the near plane accumulates from the opaque hit (`sdfGlassBeyondNear`, the head of `frame/sdf-glass.hlsli`), so its hidden faces write and claim nothing. Skips, with every other glass pass, a frame whose view sees no glass draw (`SdfWorldPasses.GlassSeen`), so no pass reads sums its frame did not write. |
| `glass-probes` | `sdf-glass-probes.comp` | The shared spatial lookup (`sdf-probe-lookup-stage.hlsli`) at the nearest glass interfaces, each pixel's front read from the sums' front words through its tile's slot (`sdfGlassProbeFront`, `frame/sdf-glass-front.hlsli`), so it reads no mesh vertex, with records and history of its own in the glass pool, numbered by slot, through the world interface; a group for each block `glass-tiles` listed, dispatched indirectly from the arguments' last record, a cell of a tile no slot holds writing nothing. Resolves cubes and traced-light visibility into the same slot layout as views, interpolates compatible representatives and retains extras at discontinuities. Skips with the glass raster when no glass draw is visible. Counts representative gathers, temporal hits and history rejection reasons in `SdfWorldPassRecorder.GlassProbeDetails`. |
| `glass-shade` | `sdf-glass.comp` | Shades each shown tile into the glass image and sky filter (`sdfGlassPixelNeeds`). Refracted samples test every tap against the entry plane. The resolve selects the current glass image using the filter's coverage bit and keeps opaque history for reprojection and reflections. `SdfGlassRecorder.WorkDetails` counts the listed and shaded tiles, probe reuse and farther light walks. |
| `resolve` | `sdf-resolve.comp` | Only in `Fragment` and `TemporalFragment`: reconstructs the render grid's samples into the lit image and each output pixel's surface transport at the output grid, over history when the view is temporal. |
| `sky` | `sdf-sky-runs.comp` | The sky's field runs on the render grid, from views' color, only where a pixel or one of its neighbours is not wholly covered: the stack's lowest field run's offset, then each upper field run's scale and offset, the base's alpha marking an evaluated texel. Each layer counts `gpu.sky.evaluations` in its own detail row (`SdfSkyDetails`). Binds the sky interface (`SdfWorldInterfaces.SkyParameters`) and the World set. |
| `composite` | `sdf-composite.comp` | The view's color: the lit image (already through each hit's atmosphere transmittance) plus each atmosphere kind's in-scatter colour by the surface transport's weight for it (the fog's and the haze's sky from the environment map the residency's upload renders, `sdfSkyEnvironment`, filtered bilinearly along the pixel's ray, evaluating no sky layer; each kind counted once a pixel in the `atmosphere` detail row), the sky's layers in their authored order (each field run's summary filtered from the texels the sky evaluated, each point layer evaluated at the pixel), through the haze and the medium, beneath it by its coverage, then the bounded media over the surface share to the transport's distance and over the sky share to the far distance. |

The ceiling (`SdfViewSnapshot.RenderCeiling`) and the temporal ask
(`SdfViewQuality.Temporal`) select the fragment (`SdfWorldPasses.FragmentOf`)
and are the whole render-extent revision, so a fragment change is always a
rebuild the node holds its last image through, never a frame of one graph at
another's grid. A view at a native ceiling that asks for nothing temporal uses
`SdfWorldPackage.NativeFragment`, eleven passes whose composite writes `color`,
and ignores the current grid (`SdfViewSnapshot.RenderGrid`). A view below it uses
`Fragment`, and a view asking for temporal reconstruction uses
`SdfWorldPackage.TemporalFragment` at any ceiling (the reduced passes plus the
reactivity buffer and the history).
In `Fragment`: views writes `currentColor` (one retained allocation) at the active
render grid, then `sdf-resolve.comp` writes the lit image and the surface transport
at the output grid, the sky evaluates its runs on the render grid from views' color, and the composite follows the resolve at the output grid, reading its render grid from the recording
(`RenderGraphPackageRecording.RenderWidth`), the node's one resolution of it.
Scratch is allocated at the render ceiling; current-grid changes, a layout
transition's dip among them, replace no resources and rebuild nothing. `place`
places the full-output image in its rect, resampling it again unless the
scheduled extent equals the rect's pixels. No output-sized surface is written
until a reader needs one. The shared `Shared/reconstruction.hlsli` module
(in `Puck.Shaders/Assets/Shaders`) supplies both kernels' filter and has no
SDF-layer dependency.

The `views` and `views-filter` kernels share one entry point (`passes/sdf-pixel-entry.hlsli`),
one 8×8 group (`SDF_VISIBILITY_GROUP_EDGE`) per block of the render grid, dispatched as `SdfShadeDispatch`
jobs whose pushed index is the first group, and a binned views kernel
(`SDF_VIEWS_BINNED`) as a bin's indirect jobs whose pushed index names the bin
and the job's first entry in the bin's tile list; `sdf-world-surface.comp` dispatches
16×16 shared-tile workgroups (`SDF_SURFACE_TILE_EDGE`) directly over `sdfSurfaceTileStage`.
Each wrapper includes the common head
(`passes/sdf-pixel-pass.hlsli`) and its own stage module, so its
include closure holds no other pass's stage; the surface wrapper defines
`SDF_SURFACE_PASS`, which binds the records read-write. Every raster pass first dispatches
`sdf-mesh-occlusion.comp` for box culling and level choice from retained mesh
metadata. Opaque occlusion retains its two phases; glass uses one. Each shadow
cascade selects into entry and solid/thin exit phases, with one counted
call per phase, one entry phase under a light-box cull. Exit and optical phases read
only box classification and run after entry is final; see [the world's shadows](contracts.md#the-worlds-shadows).
Per-pass GPU state retains level and mesh identity across frames and
buffer growth. The raster passes draw with their own
`sdf-mesh` interface, one set per frame slot from a pool of their own, push the
indirect command identity (`SdfKernelInterfaces.MeshPushedIndex`), and skip a frame with no mesh
draws (`IRenderGraphPackageRecorder.Skips`), recording neither their draws nor
their target and depth barriers. A view the cadence gate declares unchanged
records none of its passes, and its latest output stands. Each pass also
declares a signature: visual edits execute sky/composite, hit lighting adds
views and resolve, selected shadow directions add the cascades and surface, and
geometry/camera changes execute every active pass. Temporal sampling renders
geometry while samples are owed; visual edits leave settled lit history and its
ring standing. `world.cadence off` disables both gates for measurement.
Retained inputs use their last queued writes, and standing passes use the
existing tracker without recording their planned accesses.

The visibility record is 32 bytes per pixel of the view's render ceiling
(`SdfWorldPackage.VisibilityRecordByteLength`), the fragment's counted
`visibility` buffer, allocated as the render extent times one viewport at
`VisibilityPixelByteLength` a pixel: the record, the pixel's word of the tint
plane that follows every record (the key light's transmitted colour), and its
word of the barycentric plane after that (a hit's weights of its posed triangle,
which a skin's layer frame interpolates by, so views never poses the triangle);
`world.budget` prints the allocated bytes. `frame/sdf-visibility.hlsli` owns its
eight words: the ray parameter, the identity and the material, exact; the
triangle; the draw's frame slot (`SDF_TRANSFORM_SLOT_NONE` for a static draw);
a 16-bit octahedral normal; curvature and ambient occlusion as halves; and K,
four stable shadow-slot visibilities packed as 8-bit lanes. The surface pass
writes every word of every in-extent record each frame it runs, so every
in-extent record is current. Every reader and writer uses the module's typed
load and store functions, so a layout change edits only that module,
`VisibilityRecordByteLength` and the pick readback's offsets
(`SdfWorldPickReadback`). The identity's fields are `SDF_VISIBILITY_KIND_*`,
`SDF_VISIBILITY_KIND_SHIFT` and `SDF_VISIBILITY_SOURCE_MASK`, generated from
`SdfVisibility`; `SdfVisibilityLawTests` refuses a kernel that spells any of
them by hand. `world.debug-view visibility` colors each pixel by its record's
kind.

A shadow handoff is a pass value: the views kernel fades the outgoing light
from its stable slot's cascade by the handoff's weight, reading the active
fade count from the pass block (`SDF_SHADOW_FADE_CAPACITY` bounds it), and the
incoming light lights unshadowed until it holds the slot. The host uploads each
active 16-byte `SdfShadowHandoff` through its counted region.

## Buffer hazards

Every scratch buffer and image of a view is a resource of
`SdfWorldPackage.Fragment`, and the render-graph planner orders them: each
fragment pass declares the versions it reads and writes and the access each
port names (a compute read or write, a color attachment), and
`ShaderPipelineCompiler.Accesses.cs` gives every access its prior state and
barrier, the first use of a frame included, which orders it after the frame
before. `SdfWorldPassRecorder` records no barrier; the instance's node records
the planned ones before each executing pass. Scratch is retained, one
allocation per instance shared by every frame slot, and a counted buffer is
sized by the bases the residency reports (`SdfWorldResidency.CountsAt`,
through `IRenderGraphPackageFactory.CounterOf`); the view's color is published
per frame slot. A dispatch that only reads a buffer binds it read-only: a
read-write binding would keep the buffer in `UNORDERED_ACCESS` on Direct3D 12
and cost a transition before every reader. The interface binds the visibility
records twice, read-write for the surface pass and read-only for views, the
resolve and the composite. A new pass, a new scratch resource, or a binding-kind
change edits the fragment, and `SdfPassPlanLawTests` holds the planned order, the
between-pass buffer transitions, each buffer's size at every capacity and the
mesh pass's attachments to its own tables, so the law moves in the same change.
The host-written tables are regions, not scratch: the residency's upload
transitions each buffer it copied into, once.

A package pass that draws nothing can forward its input as its output. Later
package inputs resolve through that alias; their barriers skip the unused
output allocation and preserve its prior state for a later draw. The forwarded
image is already shader-readable from the read that established the alias.
Transitioning the unused allocation instead produces Vulkan's
undefined-to-read-only warning at startup; the composition-chain runtime law
also exercises the return to drawing after all frame slots forwarded inputs.

Vulkan's [DrawIndex](https://docs.vulkan.org/refpages/latest/refpages/source/DrawIndex.html)
starts at zero per native call. Its vertex stage reads each command's identity
at the pushed word base plus six times that index (`GpuDrawIndirectCommand.Words`), through the
[`vk::builtin` mapping](https://github.com/microsoft/DirectXShaderCompiler/blob/main/docs/SPIR-V.rst)
in DXC. These sources agree on the mapping. Without native counted drawing,
[`vkCmdDrawIndexedIndirect`](https://docs.vulkan.org/refpages/latest/refpages/source/vkCmdDrawIndexedIndirect.html)
issues the initialized slots in one call when multi-draw is enabled; without
multi-draw it issues one slot per call and advances the base with it. Empty
rejected slots preserve order. `VulkanIndirectCountLawTests` exercises native,
fixed multi-draw and single-slot fallback offsets without a driver. First
instance is zero in every path. Selection dispatches use bounded two-dimensional
groups so the draw capacity does not depend on the API's single-axis limit.
The DrawIndex shader requires both device feature `shaderDrawParameters` and
SPIR-V capability [DrawParameters](https://github.khronos.org/SPIRV-Registry/extensions/KHR/SPV_KHR_shader_draw_parameters.html)
(4427) in `VulkanShaderCapabilities.Enabled`.
Enabling the device feature alone still refuses the module before a pipeline
can be created.

On Direct3D 12 an indirect argument buffer read by a vertex shader declares both
indirect and shader-resource access. Buffers use enhanced access barriers, so a
new command list never assumes decay between lists in one batch. Growing the
per-draw history orders its UAV clear, copy and shader accesses. `TransferWrite`
names the storage clear (CLEAR_UNORDERED_ACCESS_VIEW synchronization); `CopyWrite`
names the copy destination (COPY synchronization). Readback copies also declare
`CopyWrite`. See the [backend contract](../../../../docs/rendering/directx.md)
and [enhanced barrier specification](https://microsoft.github.io/DirectX-Specs/d3d/D3D12EnhancedBarriers.html).

Motion history can be copied twice without a shader reading it in between,
especially in an unread routed world. `SdfWorldTables.Motion.BeginHistoryCopy`
orders prior shader writes/reads and transfer writes before copy reads/writes;
its source/destination declarations feed the backend's access barriers. A shader-read-only
dependency misses the earlier copy. The
[Vulkan synchronization specification](https://docs.vulkan.org/spec/latest/chapters/synchronization.html)
and [LunarG's validation guide](https://www.lunarg.com/wp-content/uploads/2024/01/Guide-to-Vulkan-Synchronization-Validation-FINAL-01-18-2024.pdf)
agree that WAW needs a memory dependency. `GpuUploadRuns` also keeps every
range disjoint: a bridge absorbs all touched runs so a batch never copies
the same destination word twice without a barrier.
Clamp a carried selection level to the current mesh's table before reading
its vertex count even when no draw will be emitted: a culled draw retains
history while its mesh can change to one with fewer levels.

## Registers and bindings

No SDF kernel declares a binding or a register by hand. Every per-view kernel
but the bake's includes `isa/sdf-world.interface.hlsli` (through `passes/sdf-world.hlsli`),
and the mesh bake's two `isa/sdf-mesh-bake.interface.hlsli` (through
`passes/sdf-bake-world.hlsli`), all generated from `SdfKernelInterfaces` and
owned by `puck shaders generate`; the pass-pipeline cache creates each pipeline from its
interface's layout (`SdfWorldPipelines.Acquire`), and the tables and recorders write every
binding by member name. A binding's
Direct3D 12 register is its binding number in its group's space, as for every
pass, and `ShaderRegisterBindingLawTests` holds every register the build
compiles, and every pipeline source a world package or a test fixture carries
(each `*.hlsl` and `*.graph.json` under `worlds/` and `tests/Shared/Pipelines/`,
and the sources a `*.graph.json` names), to its binding number and set, with no
exception. A buffer one pass writes and a later pass reads is two members over
the one buffer, the writer's with an `RW` suffix: shared code reaches the
visibility records through `sdfVisibilityRecordBuffer`, which resolves to its
kernel's member. A new
resource is a member of the interface, never a declaration in a kernel. The
full binding map is in
[sync-pairs.md](sync-pairs.md#engine-buffers-groups-and-bindings).

## Diagnostics

`world.debug-view off|depth|normals|raydir|material-id|visibility|motion|sky-cost|ao|shadow|indirect|rates|rate-flash|overlaps`
selects a diagnostic image (`proximity` is the final image the composite dims and rings with each surface's distance to the nearest other object's field, glowing where another object's solid lies inside it, from the field pass a view adds only while a field view shows, `SdfWorldPackage.WithField`, `passes/sdf-world-field.comp.hlsl`; `ao` and `shadow` are the filtered ambient occlusion and key-light visibility views shades with; `indirect` is the irradiance volume's light alone, exposed, which shows a probe artefact apart from the direct light; `rates` is the final image with each item a `world.rates` lever holds tinted by its tier, and `rate-flash` tints each only on the frames it updates) (`DebugViewModes.Names` is the list, a sync pair with
`frame/sdf-debug-modes.hlsli` and `debug/sdf-debug-views.hlsli`); `depth`
isolates the raster. The tier views read an `SdfUpdateRateCode` the host writes
only while one shows (`SdfFrame.SlotRateCodes`, `SdfFrame.ScreenRateCodes`): a
body's in its slots' position `w`, a screen's or a window's glass in its ripple
record's state `z`, both zero otherwise, so no other view's bytes or cadence
move. To see what a shadow cascade sees, place a camera at the
shaded point looking along the sun direction under `material-id`.

The debug views see the mesh, not the field: no pixel kernel walks the program.
The field's own diagnostic is `world.slice` (`SdfFieldSlice`), which samples a
plane through the bake's gradient kernel and writes a PNG of
the distance bands beside `|grad d|` (a far field that stops rising reads
`clipped=` and paints magenta, out of the statistics); `creation.shape` reads each shape's
exactness off its lowering without a GPU.

## Captures, faults and validation

- **GPU captures.** Boot with `--capture-tool pix` (Direct3D 12) or
  `--capture-tool renderdoc` (either backend), then `gpu.capture <path>
  [<frames>]` captures the next frames and narrates `[gpu.capture] <tool> wrote
  <file>`. A crossing lands on the same tick every run, so put
  `world.wait <ticks>` before the capture to catch it; a steady frame is any
  frame after `[sdf.mesh-gi] done`. Launch through `dotnet <dll>` or
  `dotnet run`, never `Puck.World.exe`. Read a capture with RenderDoc on either
  backend: `renderdoccmd convert -f x.rdc -o x.zip.xml -c zip.xml` exports every
  call of the frame with its parameters and debug names, which is how
  submissions, barriers and copies are counted. PIX analysis (`pixtool`, the PIX
  UI) needs Windows developer mode; a PIX timing
  capture also needs an answered UAC prompt, which is the owner's to grant. Pass timestamps are recorded only under
  `world.gpu-timing`; read pass times there, beside the capture.
- **Device faults.** A removed Direct3D 12 device prints its DRED record as
  `[d3d12-dred]` lines; `gpu.faults remove` removes one on purpose. The record
  names lists and allocations by their `GpuObjectName`, so a GPU object created
  with `name: default` reads `(unnamed)` there. The fence that reports a removal
  is only the first call after it, never evidence of which work hung. A lost
  Vulkan device reports `VK_EXT_device_fault` and its last pass checkpoints
  (`VK_NV_device_diagnostic_checkpoints`) in the loss's message. Under each
  faulting address it names the objects bound there now, or unbound there
  recently, by their `GpuObjectName`, or the nearest bound objects on either
  side (`VulkanDeviceAddressBindings`, fed by
  `VK_EXT_device_address_binding_report` whenever the device supports it): a
  read just past a buffer's end shows as the nearest object below, and a read
  of a released buffer as an unbound range. NVIDIA reports a shader's faulting
  data page as an untyped (`none`, type 0) address beside the instruction
  pointer, and it is named like the rest. A shader forms an element's offset in
  32 bits, so a negative index lands 4 GiB above its buffer at an address no
  object holds: the report then lists the buffers starting just above the
  address less 4 GiB ("a negative 32-bit offset of up to ... bytes from"),
  nearest first, the likeliest to be the one indexed; one that recurs across
  runs whose layouts differ is the one. The driver reports no unbind for a buffer
  destroyed inside memory that stays allocated, so a bound entry can outlive its
  object. Objects are keyed by type and handle
  together, and a name lives only while its object holds a bound range (the
  unbind of the last one retires it, and an unbound entry keeps the name the
  object had then), so an object named before the driver reports its first
  range reads `(unnamed)`. The boot log's
  `[device-fault] VK_EXT_device_address_binding_report reporting` lines name each
  object type the record receives reports for.
- **Validation layers.** Under `--debug-layers`, any `[vulkan-debug]
  validation`, `SYNC-HAZARD-*` or `[d3d12-debug]` line is a bug to fix in the
  engine, never a message to filter. `--debug-layers full` adds Direct3D 12
  GPU-based validation and Vulkan GPU-assisted validation (out-of-bounds access,
  groupshared races) and best practices; the boot's bake takes minutes under
  it, so wait on `[sdf.mesh-bake] done` before judging a frame. Its
  `[vulkan-debug] best-practices` lines are advice to triage, not failures, and
  the layer's own `validation WARNING` notices at device creation (adjusted
  features, core plus GPU-assisted being slow) are not about the engine.
- **`Fatal error. Internal CLR error. (0x80131506)`.** Check a World run that
  dies this way against the pinned JIT's GC hole around inline P/Invoke first
  ([toolchain cautions](../../../../docs/development/contributing.md#hardware-and-toolchain-cautions)):
  a CsWin32 COM call in an optimized loop can hit it, and the debug layer makes
  it likelier because each call stays in native code longer. The managed stack
  it prints is whichever thread allocated, not the culprit.
  `DirectXCommandListRecorder.RecordBackBuffer` (`Puck.DirectX.Presentation`)
  keeps `[MethodImpl(MethodImplOptions.NoOptimization)]` until that note says
  the JIT is fixed.
