# Rendering contracts by area

The [rendering skill](../SKILL.md) maps where the code lives and which
reference to read. This file holds the contracts each area keeps: what a change
must keep true, the one door each mechanism goes through, and the evidence that
shows it. Sections follow the frame from the authored environment through
residency, shadows, the dispatches and the kernels to cost and seeing a change.

## Authored environment and standby surfaces

`SdfLights` and `SdfSky` start with empty tables. `SdfAtmosphere.None` gives
clear air and `SdfExposure.Default` applies unit gain. Author the look in
`render.lighting`, `render.sky`, `render.atmosphere` and `render.exposure`.
The standard's light, backdrop, air and exposure presets live in `stars.puck`,
`skies.puck` and `tones.puck` under `worlds/standard/`.

The ambient occlusion quality switch gates the profile from
`render.ambientObscurance`. Zero radius or strength means unit visibility.
The standard authors the profile in `worlds/standard/quality.puck`.
`render.screenStandby` supplies the screen face's display-linear colour and
key-light share while the source is missing. The standard's value is in
`worlds/standard/panel.puck`. A display's adaptation (`screens[].adaptation`,
a palette slot's `emissiveAdaptation`) is the share of the view's exposure
its picture follows toward display white; the standard's displays take
`displayAdaptation` from `worlds/standard/displays.puck`.

## Camera bloom

The [bloom decision](../../../../docs/decisions/rendering.md#bloom-is-a-cameras-scatter-applied-once-before-tonemapping)
owns the design; the [frame handbook](../../../../docs/rendering/sdf/handbook/frame-rendering.md#camera-bloom)
owns authoring and pass order. `SdfWorldPackage.WithDisplay` is the view's last
stage: it renames the composite's output to `scene-light`, adds the optional
output-relative pyramid, and ends in the `display` pass, which sharpens, adds the
scatter, applies `render.tone`, fades by screen fidelity and encodes on the
extended sRGB curve into `color` ([the decision](../../../../docs/decisions/rendering.md#scene-light-is-converted-to-display-values-once-at-the-end-of-each-views-graph)).
`SdfOpticsRecorder` records the pyramid and the display pass over one interface
(`SdfWorldPackage.OpticsMembers`, `isa/sdf-optics.interface.hlsli`).
`SdfWorldPasses.Entry.Converts` decides which views take the stage: every view
but one published as a window's light (`Unexposed`) or a sky layer
(`GeometryOnly`); the screen shading reads the same split by `SdfScreenFace`
(an opening shows linear light, a display decodes its working image).
`Entry.OpticalBloom` gates transport, diagnostic, full screen fidelity and
disabled views before allocating. Keep that gate and `world.bloom`'s reported
bypass reasons aligned. The display pass's values (tone, sharpness, fidelity,
scatter) enter its cadence signature (`SdfWorldTables.PassSignature`), or a still
view keeps its old picture after a `render.tone` edit. Root `place` only places.
Never bloom portal/window/mirror transport or raw screen textures. Never sharpen
the scatter. Every diagnostic except the bloom-only view bypasses optical scatter,
and a debug view that is not scene light passes the display pass unencoded
(`DebugViewModes.ComposesFinal`).

The tables build each view's signature inputs once a frame: its pass block, with the
world's shared cascade set as the view reads it, and the hashes every pass group takes
of it (`SdfWorldTables.CascadesOf` and the memo beside it, which also compares the
shadows' `ContentRevision`). The renderer's passes read the set through
`SdfWorldTables.CascadesOf`, never `SdfMeshShadowCascades.Fit`. A pass-block value
taken from the tables belongs in `SdfPassValues`, which the memo compares by value;
a value read from anywhere else must move the memo's epoch (`ForgetViewInputs`),
or a pass stands on a stale signature. `world.counters sdf.cadence` counts the
signatures, blocks and fits.

Another instance's image (a screen's source, a sky layer's infinity image) changes
in place behind one handle, so no table hash sees it. A pass that samples one folds
its read's publication and taint into its signature (`SdfWorldPasses.ReadSignatureOf`,
whose `ReadsOf` lists which parts sample which images; an unlisted part folds every
screen), and the rest stand on their own inputs. A screen is never a reason to
force every pass. The whole view stands on the same images: the render graph hands
`IRenderGraphPackageFactory.IsUnchanged` what each read will bind this frame
(`RenderGraphReadStands`: a producer already declared unchanged, read at its current
frame), and `SdfWorldPasses.ReadsStand` holds every screen the views pass or the sky
samples, and every infinity image, to the publication the view's latest render
observed, so a still screen in a still view renders nothing.

A window session's frustum is fitted to the part of its glass its viewer sees
(`WorldPortalVisibility.Window`, `WorldWindowFrustumFit.FitFrom`), and the host
sizes its image by that part (`WorldPortalVisibility.Coverage`), so a glass at the
near plane or past the image's edges renders about a texel a pixel of what can be
seen. The window rides the view (`SdfViewSnapshot.ImageWindow`); `SdfWorldPasses`
notes it as each render is prepared, on the frame thread, and the sampling view
writes the window of the image it binds into `screenWindows`, which
`sampleScreenSurface` maps the source through. Never compute the window again on
the sampling side: a held or standing image keeps the window it was rendered at.

A pass signs with its motion scope's revision, not the residency's
(`SdfMotionScope`, [decision](../../../../docs/decisions/rendering.md#a-pass-stands-on-what-it-can-show)):
the mesh pass's scope for it and everything that shades what it drew, the glass
pass's for the glass passes, one for each cascade (`SdfWorldPasses.MotionOf`).
`SdfWorldTables`' motion scopes are the one place a staged change is judged, and
the list of what reads a transform slot lives in that file's header: a draw's
record, its frame slot, a skin's members, and a light, a medium or a paint riding
a slot. Add a kernel read of `sdfDynamicTransforms` for anything else and you must
name it there, or a pass stands on a stale image; nothing else catches it. Build a
pass's cull through `SdfWorldPasses.CullOf` and note its extent (`NoteDrawn`), so
the scope judges by the cull the image was drawn under. `world.residency` prints
each scope and why it last moved (`motion-scopes=`); `sdf.cadence.scopes` against
`scopes.met` is how many stood. A scope that never stands names its cause there.
A skinned draw's record carries the host bound the scopes judge it by
(`SdfMeshBox.TryOfSkin`, written by `NoteSkinnedRows`), so every pass culls it.
A screen's emission lights the scopes its range reaches (`NoteEmission`), moving
their lighting revision (`SdfMotionScope.Lighting`, `sdf.cadence.scopes.lit`);
the range lives in the screen surface row's `origin.w` and the shader windows the
light to zero there (`sdfLightWindow`), so the two stay one value. The views pass
folds only the screen images whose faces its mesh scope keeps
(`SdfWorldTables.ScreenFaceShows`).

`Shared/bloom-filter.hlsli` uses cell-edge reflection and conservative cell
integration. Unit-sum taps alone only preserve constants: edge clamping duplicated
a corner impulse's energy, and point resampling odd levels changed their mean.
Keep the constant, impulse and odd-grid witnesses in `BloomEnergyLawTests`; include
the final placement tent and FP16 storage. Fractional radii blend symmetric kernels
at adjacent integer widths, rather than combining their interpolation with the
resampling. Placement can minify the retained source envelope during a shrinking
layout transition. Integrate its entire footprint, including edge hats; the axis's
three cached pairs are not a tap limit. Keep the 2×, 4×, 10× and one-pixel placement
constant/impulse witnesses. Renormalizing truncated taps still discards energy.
`CameraBloom` is a value; `WorldBloomLawTests` covers on/off allocation.
Seat lens selection happens beside pose selection from the active endpoint's program.
`PlaceViews` derives optical placement from the resulting snapshots, including routed
seats and camera-mode overrides. Never infer it from unused boot-world programs.
Publish that demand for the next `BeginFrame` reconciliation. Reconfiguring from
placement mixes newly selected capture-fill/environment reads with footprints
already formed for the current frame and can make a capture refuse or crash.

Pin exposure (`world.exposure pin`, which also stops local adaptation) for on/off captures, and record each EV with
`world.exposure`. Use `world.rate pause` to hold one simulation tick for the pair.

For a motion burst, arm it inside a sustained pan and inspect its reported ticks:
an eight-tick pan can finish before the first of eight asynchronous captures lands.
Motion still runs publish an Operator attachment, as sweep and motion routes do.
Use it to inspect a stalled run; for shadow-only diagnostics, disabling indirect
lighting avoids an unrelated probe-convergence wait. Keep lighting enabled for
normal frame measurements. `world.cull frustum` changes camera selection too;
use `world.cull camera` to isolate cascade culling with camera occlusion unchanged.
`world.wait residency` follows the latest render schedule through
`SdfWorldPasses.PendingMeshesIn`: newly scheduled renders, standing and deferred
contributors owe their geometry, including before the first submission. The host
residency is checked directly. Unread views and waiting views with no produced image
do not contribute. Readiness reads the schedule on the host pump, without looking
its names up in a potentially replaced node set.
A refusal names what the residency owes (`SdfWorldTables.MeshResidencyPending`):
the staged list's owed bytes and meshes, how many restore from the store or are
in landing, whether background work may bind, and the arena's relocations, or the
required upload against those submitted and completed and its fence. Landing runs
at `SdfGpuWork.UploadBytesPerSecond` of wall time, so a boot owes the debug
world's whole mesh region for some seconds whatever the frame rate
(`world.residency` prints the region's size). The rate, like every other that
meters background work (the budget's credit, a deferred job's wait, the
irradiance grants, the intervals between lighting captures and scene builds, a
probe's light age), reads the device's clock (`IGpuDeviceContext.Time`, shared
through `SdfResidencySelector.Time` and `SdfMeshIrradiance.Time`): the host's
wall clock in a World, and in a device-free law a `VirtualClock` the rig steps one
display period for each frame it drives (`VirtualClock.Frame`), so the frames the
law drives decide when background work lands. A wait for work running on the
thread pool (a build, a trace's worker) stays real time and is bounded by
`TestLiveness`; never meter it with the device clock. A rig that settles the
irradiance volume within a count of frames waits out `SdfMeshIrradiance.HostWorking`
after each one (the worker computing on the host, not blocked on a probe job), so
the frames count device round trips, not how fast the pool runs. A frame's default
`Lights` and `Sky` are written into its content on first read, so a residency's copy
carries a rig's edits to them.
What the irradiance volume publishes reaches a view through signatures alone: each
publication moves `SdfWorldTables`' irradiance revision, which the tables' signature
and the lighting group fold, so the shading passes gather again exactly when it
publishes, and a camera sample's reading arrives through the exposures' air light and
camera light in the pass block. `SdfWorldResidency.IsUnchanged` reads no state of the
volume's background work, so nothing the pool finishes mid-frame decides whether a view
stands; `SdfMeshIrradiance.Settling` serves a converging frame, the residency's
preparation and a rig that settles the volume whole.
A wait on every allocated residency's bake settles once each has baked: a routed scene no
view renders is staged by the frame's minimum (`SdfWorldPasses.StageMinimum`), so its GPU
work starts whether or not anything shows it.

## Mesh pipeline limits

Glass shadow extinction is authored by `SdfGlass.ShadowDensity`, grey (zero by
default; standard water opts in), and `SdfGlass.CastsColor`, a share of the
glass's own absorption added per channel (`ShadowColorExtinction`, zero by
default; the standard's `stainedGlassPalette` opts in). Cascade selection's
optical indirect phase routes glass to `SdfMeshRasterPass.ShadowGlassKey`;
opaque entry/exit stay in their own phases. Count glass vertices once and each
executed opaque phase. Only a program with a drawn glass that casts
(`SdfProgram.HasGlassShadows`) gives the world's shadow entries an optical
buffer (`SdfWorldShadows`' `Optical`, under the shadows' reservation), and only
one whose glass casts colour (`HasColoredGlassShadows`) gives it the colour
plane (`SdfWorldPackage.ShadowOpticalBytes`). Each texel holds two words (the
red, or grey, sum and the nearest entry), then the dirty-tile bitmap, then the
plane's green and blue sums; every kernel finds the plane by the bound
buffer's length (`sdfShadowOpticalHoldsColor`), so the allocation is the one
place the layout is decided. A buffer without the plane casts its red sum grey.
`pipeline.inspect world` (or a session node named by `world.counters gpu`)
reads the installed graph's named allocations and actual bytes. Read it beside
`world.residency` and `host.memory`; those broader reports alone do not identify
an optical buffer. A document reload clears the exposure pin, so pin the same
EV again before comparing density-only reload stills.
The glass fragment rejects a triangle with zero extinction in every channel
before any optical write (an indexed draw's vertex belongs to no one triangle,
so no vertex stage can); opaque vertices export only position and clip
distance. The extinction (density and colour) has its own cadence signature,
shared by cascades and surface, including palette-only uploads.
The cascade's optical-depth buffer integrates to its first opaque depth with
the shared `frame/sdf-optical-depth.hlsli` terms, one wrapping 32-bit sum a
channel at the cascade's own scales (`sdfShadowOpticalAccumulate`,
`SdfWorldPackage.ShadowOpticalDistanceScale`): the terms wrap modulo 2^32, so
paired faces still cancel exactly, and a texel reads right while its true
optical depth is within ±8192 (the camera's sums keep 64 bits).
Surface shadow taps read extinction and nearest glass entry beside the opaque
depths; the filter accumulates its lit and known shares per channel, the
role's visibility is the brightest channel, and the primary role's colour
relative to it goes to the visibility record's tint plane (`sdfMeshShadow`'s
`transmitted`, one word a pixel past every record,
`SdfWorldPackage.VisibilityPixelByteLength`). Views filters the tint over the
K row's window weighted by the primary visibility (a binned view's filter
record carries it in its fourth word), and the light phase's door multiplies a
directional's colour by `SdfLightInputs.transmitted` before the default
response or a program reads it (`sdfLightTransmission`, role 0 only). Glass is
still absent from the irradiance trace, so the coloured patch bounces white. Keep the separate glass descriptor
set: binding the sampled entry depth while it is an attachment is invalid on
Vulkan even when an earlier shader does not read that binding. Return the
entry depth to its attachment layout before the graph's outgoing transition.
Material row 25 carries the glass's shadow extinction: the colour it casts in
xyz and the grey density in w (`SdfAppearance.Pack`,
`sdfMaterialShadowExtinction`); keep its C# pack and HLSL load together without
changing the row stride.
For a neutral-default comparison, omit density from both prototype palettes
and field materials in `state.world`; changing only the prototypes leaves
field water shadowing. Compare fresh base and head processes with lockstep and
pause enabled before startup, identical camera, tick and pinned exposure. A
surface-only hot swap cannot establish the complete renderer's neutral default.
The glass fragment returns zero depth, which fails the pipeline's Greater test
against non-negative opaque exit depth while preserving its optical side effects.
`world.shaders.reload` replaces that kernel but not `SdfMeshRasterPass`'s
occlusion/selection pipeline; a selection diagnostic needs a rebuilt host.
For an independent vertex check, `world.cull off` and one fixed `world.detail`
level make the mesh, glass and cascades select the same geometry: each cascade
must count twice the mesh vertices plus exactly the glass vertices.

Each view draws a bake group at the detail its own pixels need. Where the bake keeps
a group's floor of its own shape beside the finer tier it draws
(`SdfMeshPathBake.FrameAccess.FloorOf`), the dresser binds the floor's pieces after
the mesh's in every placement's rows and gives all of them one band (`SdfMeshBand`):
the sphere about both meshes' box and the floor's cell, the cell its contour was actually
drawn on (`SdfMesh.BakeCell`), which a floor whose lattice is capped at its samples holds
finer than its tier's rung. `sdfSelectionBandKeeps` draws
the floor where its cell projects under half a pixel (a view) or half a texel (a
cascade) and the finer tier everywhere else, deciding from the shared words and the
draw's pose alone, so exactly one tier of a placement draws; a finer tier yields only
while every floor row it names stands. Floor rows stay out of the irradiance volume's
static scene (`SdfMeshDraw.InStaticScene`), which traces the kept floor through the
group's row instead (`SdfMeshDraw.Trace`). A shape names its materials by place, so a
floor kept across a replan or a renumbering can match the group's shape while carrying
another program's material ids. A kept floor changes only through `Group.SetFloor`, which `KeepFloorOf` and
`Renumber` hand the library's copy in the group's own ids (`Group.FloorIn`), or no
floor where the library holds none. Copies share their group's tier, but each copy
draws the level of the collapse chain its own pixels allow (a level each doubling of
the error, `SdfMeshCollapse.CellShares`), so a far copy is not drawn at its nearest
sibling's detail; the chain's coarse levels also serve views far smaller than the tier
was demanded for. A selection mark holds a draw's level in `SdfKernelInterfaces.MeshMarkBits`
bits; a view's compaction also adds every command it keeps to its level's drawn-triangle
word (`SdfKernelInterfaces.MeshLevelTriangleBase`, a cluster's at its own level), so a
view's `drawn.*.level<n>` and `drawn.*.triangles` count exactly what it drew, clusters
included, while a cascade's come from its marks. A draw drawn in clusters is marked at its
finest cluster's level, so its tier line counts that level's whole mesh, an upper bound.

A large mesh is drawn in clusters inside its one draw (`SdfMesh.Clusters`,
`SdfMeshClusters`): its own triangles and its first clustered levels lie cluster by
cluster, the places clusters share held by the collapse through those levels
(`SdfMeshCollapse.ClusteredRuns`), so any mix of clustered levels is watertight. A view
whose draw's own box asks a clustered level culls each cluster by the frustum, gives it
the level its own box asks, and tests it against the pyramid in the late phase, keeping
each cluster's visibility and level in the draw's second state row; the compaction writes
one command per emitted cluster (`sdfOcclusionCompactPhase`), whose identity names the
cluster's segment past the mesh's levels (`sdfMeshClusterSegment`), which
`sdfMeshLevelIndex` resolves for the raster and the hit door alike. A view's compact lists
hold one command a draw plus `SdfWorldTables.MeshClusterCommands`, kept beside the rows'
mesh claims; a command past that capacity would be dropped, so every path that changes a
row's mesh goes through those claims. A cascade draws a clustered mesh whole.

Draw selection reads the retained `SdfWorldTables` staged draw span, the same
records whose boxes and GPU records were uploaded. Never borrow the frame source's
mutable draw list across staging: a portal handoff can clear it while the retained
count still names the previous records.


The frame rasterizes baked geometry. `SdfCompositionFrameSource` allocates the
live transform table and reports an actual `[world.render] envelope`; it builds
no worst-case probe. `WorldRigidAssets` emits local creation templates once and
supplies `SdfMeshInstance` roots and identities, one row per copy that it rewrites
in place (`SdfMeshInstance.Update`), so a moving body allocates nothing; a consumer
that compares a copy by reference compares its `Revision` too, as the composition's
copy journal, the dresser and its bindings do. `SdfMeshDresser.Dress` expands
the shared mesh into copies without program or palette duplication. Fixed placements
reuse the ordinary static emitter in prototype-local ranges (`SdfMeshTemplateRange`),
including its per-shape bounds, detail regions and separate groups. The largest
occurrence bakes at ordinary authored scale; copies use relative matrices. Do not
replace that partition with one dynamic whole-object range or promote the default
bake spacing into explicit detail: both increase tessellation. A template draws
only through the copies that name it: an emitter publishes its fixed template ranges
(`ISdfSceneEmitter.MeshTemplateRanges`) as it publishes its dynamic template slots,
and the bake's one copy index (`SdfMeshPathBake.CopiesOf`) answers no copies, not
"the group once", for a template group no copy names. A responding row keeps a
template for every creation it can show; a template that drew itself once would put
the creations it does not show at their templates' frame, on top of the shown one, and
the irradiance volume would trace two coincident surfaces with two materials, whichever
the CPU and the GPU walks each meet first. A variant bakes only once a copy names it,
so a copy moved to a template with no mesh yet keeps drawing the one it drew until the
template's own product lands (past the floor an arrival plans first, which a thin face's
paints can miss), and that template bakes ahead of every other group, its first detail
included (`SdfMeshPathBake.StandIns.cs`): the dresser
reads a group's copies through `FrameAccess.CopiesOf` (the stand-ins applied), demand
through `CopiesOf` (the named copies plus those standing in). `IsDynamic` selects
static lighting membership; `UsesRootMaterialFrame` independently selects material
coordinates while retaining the root slot for skinning and portals. Dressing retains
group/copy topology and immutable per-surface picking metadata across pose changes.
Its flat reverse binding indexes consume the frame's captured transform changes;
the output draw journal and GPU tables retain independent consumer cursors. Keep
the source identity, captured serial, roster and row count together. Never use a
later producer serial for a borrowed frame or skip the final GPU history settle because no draw changed.
`GpuChangedRows` owns both journals and publishes only its `GpuRowChanges` reader.
Every consumer uses `GpuRowCursor`, which validates reader, roster, extent, revision and captured endpoint,
returns bounded runs (a whole-table run on refusal), and commits only after consumption.
The tables retain producer indices while meshes are owed: `StageMeshDraw` alone packs a live row or
retires its history and writes `SdfMeshRegion.WriteAbsent`. `SDF_MESH_ABSENT_FLAG` rejects selection
before mesh reads; zero placement words reject every triangle through the existing hit door.
`GpuRowIndex` supplies the mesh-to-row landing chains and the dresser's slot/copy chains.
`GpuBufferPages` issues the mesh destination's writable lease. Landing completion and
`MeshStands` require its generation unchanged; a moved mesh without one stays owed and
its rows stay absent. `GpuRegion` clips coalesced copy runs to this coverage and checks
the proof again at recording, restaging stale requests and retaining unmapped debt.
Mapping changes re-owe the host-known prefix and stale published meshes; a shrink
re-lands survivors even without arena relocation. Destination replacements read
the new buffer's authority. A mapped destination changes its chunks' backing behind the same leases.
Landing stages only its mesh's rows; the draw cursor remains usable while other meshes are owed.
The staging door maintains the tables' glass row set. `RecordLanding` requires the service's actual
queue to be the device's frame queue before it owes any words.
`SdfMeshRows.Create` returns the table and its sole writer. The dresser owns runs per host, group and own-mesh
occurrence; allocator tickets guard frees and fresh occupancies guard history even for same-mesh reuse.
The frame keeps its host inputs (`MeshDraws` and its journal) and references the dresser's `MeshRows` and dressed pick map, which `SdfMeshDresser.Dress` adopts onto the frame in place (`SdfFrame.AdoptDressing`) rather than copying the record; a frame another dresser dressed is copied first. The revision, journal, serial and staging cause of a dressed frame are the rows' own, read through `SdfMeshDraws` (`SdfFrame.DrawRows`), never the host fields. Claims and glass counts move inside writes.
`SdfMeshHistory.Observe` compares table identity and occupancy; free/owed/refused rows retire in `StageMeshDraw`.
Only start over rebuilds every owner: retry, the free share, forced packing or a noncanonical locked frame.
Picking stamps the mesh target's row table/revision and rejects a changed row identity before resolving its owner.
The static scene key and diagnostic comparison ignore row order.
`world.rows check on` enables independent dress, pack, generation-ledger, seed and quiescent device comparisons
(`sdf.rows.check`); `force limit <bytes|auto>`, `force relocate` and `force skip tables` exercise
refusal, relocation and an expired consumer. `force skip host`, `force skip scene`, `force pack` and
`force dress-fault [<dresses>]` exercise the remaining cursor and publication paths. `host.memory collect` and `gpu.faults lose` exercise
trim and new tables. The device-free witness is `SdfMeshArrivalLawTests`; a headless World stages
no draws. `SdfMeshRows.Writer.SetClips` compares clip values in order and revisits only their old/new slot chains,
indexed across host, rigid-copy and in-place rows. The table derives staged draws from base draws, owns one carried
run per clip, and reconciles changed membership before publication. `SdfSlotClip.Apply` is only the rebuild oracle's
clip step. `rows.written`, `rows.clipped` and `rows.restored` in `sdf.instances` count by owner kind.
`world.residency` reports logical journal/scratch array bytes separately from
mesh residency and the overlapping process/account/backend memory readings.
Pending bake demand reads the same occurrence index and transformed copy boxes;
prototype-origin boxes and a union of far-apart copies misprice both priority and
near-residency diagnostics. Animated
creation fields use root and motion-owner deltas; CPU pose scratch remains per
actual shape. Bake groups keep separate bounds and detail even when they share
a motion slot; the lattice frame and instance selector are independent. Use
`boundInSlotFrame` for rest-pose offsets on a moving owner's slot; a world-axis
offset would move the bake's box away from the geometry when that owner starts turned. A skin
past 255 members throws before queuing, instead of attaching excess members
to the root. Volume overflow is explicit. Scope depth is 4, and derived faces
follow authored screen indices. A program declares any number of screens: a
screen's index is its identity (the material id carries it), and a residency
holds one of `SdfProgramBuilder.MaxScreenSurfaces` slots for each screen that is
resident now (`SdfWorldTables.SettleScreenSlots`, the one door, nearest first;
past the slots a screen shades as one with no source, never refused). Every
per-screen table and kernel read goes through the slot (`SlotOfScreen` on the
host, `sdfScreenSlot` in the kernels, which reads the identity-to-slot map in
the mapping table's tail); never index a table by identity. Every set of
resident screens (bound, emitting, sampled) is one
`UInt128` slot mask walked by its set bits through `BitWords`, and the kernels
read it as a `uint4` (in the lighting path, a resident screen's or emitter face's
light is a `SDF_LIGHT_FACE` index in `SdfLightList`): never loop over every slot,
and never add a `uint` screen mask. A screen's glyph grid claims its run from
the shared cell pool (`SdfWorldTables.MaxScreenDecalScreens`). `SDF_MAX_INSTANCES` bounds
one bake program, not a per-world render budget.

## Moving blends

Creation noise relief requires all shapes to ride the root. `CreationMotionPlan` refuses a relieved document
with part owners; validation reports the same boundary, including look part followers. Root drivers such as
`sizeBy` keep one composed field through `WorldPlacementStamper.EmitRootSurface`, shared with rigid body assets.
It bakes in creation units with the relief's detail spacing; only the root matrix changes with size or pose.
Opaque relief follows shapes and text in their field scope; glass keeps its own surface, as static emission does.
Amplitude and wavelength scale with the creation in both render and fixed contact emission. `sizeBy` reads
authoritative state; solid roots draw the contact-sampled scale published in the tick snapshot, interpolated beside
their bodies. Never feed a presentation driver's phase into collision.

`CreationMotion.Envelope` bounds each cross-owner smooth seam; `CreationMotionPlan.RenderDocument`
is the pooled emitter's partition. A rejected seam partitions its authored group by actual motion owner.
PUCK122 prints the rotation and displacement bounds and whether it skins or creases. A regular-polygon
field, an unbounded waveform, an effector or state-bound rest cannot enter an admitted skin.
Driver weights, including `weightBy`, are clamped by `WorldGaitDrivers`.
Engraved moving creations use `WorldCreationInstances.EmitEngravedOwners`: the shared group and text
emitters carve each rigid owner's rest surface, and the lettering rides that surface. A glyph therefore
never enters a cross-owner influence reading. Followers and their descendants inherit the actual slot
partition and cannot enter a finite-envelope blend.

The pool marks its rigid delta-frame instances `SdfInstanceRange.RestPoseSkin`.
`SdfMeshGeometryBuilder` freezes those slots at identity and includes the opt-in in geometry and form; a
skin bakes once, at that rest. Do not freeze arbitrary dynamic slots: those may carry absolute poses.
`MovingBlendRestLawTests` exercises swing, slide and timeline owners through the real packer.

A cutter whose owner moves alone and only carves is an operand (`CreationMotion.OperandShapes`), never a skin
member or a crease: the pooled emitter declares it on the instance of the group it cuts
(`SdfInstanceRange.Operands`), that group rides its one surface owner's slot (`CreationMotionPlan.TryCutSlot`;
a group of several surface owners beside an operand is partitioned, `CreationMotion.SharedOperandGroups`), and
`SdfMeshBakeGroup.Seal` refuses an operand beside a skin member. The geometry hashes the operand's pose snapped
to the group's tier cell once the tier is known (`SdfMeshGeometryBuilder.AppendOperands`), in geometry and form,
and keeps it in the pose rows the bake samples. `SdfMeshPathBake.Revisit` is the one door for frame inputs that
move without a program rebuild, sampled snapshots and operand poses: it visits only their readers, snaps and
compares each operand every frame (`SdfMeshGeometryBuilder.OperandsMatch`), and plans a moved group again
through `Succeed` or as its in-flight bake's `Successor`. `world.counters sdf.mesh-inputs` counts the re-plans
and the coalesced successors (`SdfMeshInputs`). `puck mesh audit --cpu --pose` given an operand's slot offset
plans its group again with the cut there and prints the operand's snapped pose. Contact still reads the cut at
rest (G5), and relief still refuses any part owner (G2).

`SdfFieldEvaluator.ReadInfluences` shares the point interpreter with culling disabled, carrying owner
vectors through every composition and scope. `ReadInfluenceGradient` takes fixed central differences
of the renormalized pair. `SdfMeshSkin.Build` samples exact positions once and copies tuples to every
crease/material vertex there. A third share above 1/64 falls back to rigid owner contours, through
`SdfMeshSkin.Split`, `SdfMeshAudit.MemberFields` and `SdfMeshPathBake.ContourLevel`; the bake report names it.
`SdfMeshCpuField` is the shared CPU sampler for that contour and the CLI's offline tools.

`SdfMesh.Influences` carries the second member, unorm16 share and three binary16 gradient components
in twelve bytes beside `VertexMembers`. Keep both through native copies, material renumbering,
subsets, planar compaction, codec and uploads. Planar merge compares full tuples and removes no
blend-zone vertex. Motion reseats must consider either used member.

`frame/sdf-mesh-skin.hlsli` owns group-relative dual-quaternion blending, the first-owner hemisphere
rule and the Jacobian normal correction. The current pose runs once an upload, in the pose kernel
(`sdf-mesh-pose.comp`, `SdfWorldTables.PosedVertices.cs`), which writes every skinned or displaced
draw's world vertices into the posed vertices, one set a distinct pose overlay; previous positions
(reprojection) still pose inline. `sdfMeshWorldVertex` returns position and corrected normal together,
fetched from the view's pose set for a posed draw and placed inline for a rigid one, so a new reader of
a vertex goes through it and never skins; `sdfMeshSurfaceNormal` resolves each triangle's vertices once. The CPU audit reuses Maths' `FixedRigidTransform` carrier; posed GPU
arithmetic remains presentation float and cross-backend bit identity is not claimed.

`puck mesh audit --cpu --world <source> --prototype <id>` prints blend-zone vertices, split-tuple
places (must be zero), and geometry keys. `--pose '1=0,0,0,0,0.05,0,0.9987492'` applies a current
delta by member slot offset in the group frame and audits against the posed field. Compare both
envelope extremes. A build cannot prove motion: request a 60-frame presented burst on both backends,
with motion diagnostics on still parts, as the [moving-blends memo](../../../../docs/plans/moving-blends.md) specifies.
Opaque and glass shading share `sdfLayerFrame` for material coordinates and lanes.

A retained separate bake group must still ride the newly planned `Slot`, even
when its instance selector and local geometry stay unchanged. Rigid draw poses
are picking metadata; `SdfMeshDraw.MotionIdentity` names the stable body/surface
for both whole-list and changed-record uploads. Rigid copies include the entity
address and pose-discontinuity epoch in that identity, so teleports and reseats
seed the previous mesh matrix at the new pose, including authored meshes.
Noncopy groups consume the same captured transform-reseat journal at mesh staging.
A root or vertex-used skin-member cut advances the draw generation and seeds its
compact previous matrix, even when packed pose bytes are unchanged. Keep this
consumer cursor independent of dynamic-table and draw-change cursors; unknown
history cuts transform-dependent draws conservatively. Ordinary continuous motion
does not trigger a reseat roster scan. `SdfMovedTransforms.Commit` retains explicit
equal-pose cuts during both incremental updates and repacks.
Rigid root followers observe
portal carry history, reseeding when it expires. Isolation also filters rigid
templates, parented paints and volumes, text and authored meshes.

`SdfMeshLibrary` retains an age-ordered byte budget derived from available
machine memory, evicting oldest geometries rather than clearing the library.
Measure draw/vertex
counts, actual transform rows, program/material bytes, region residency and
bakes; frame times and edit-to-running are the lead's quiet-window readings.

## GPU residency

A table the host writes each frame is a `GpuRegion` (`Puck.Abstractions/Gpu/Residency`). Create it with the
profile constructor so it chooses ring, in place or staged by `GpuResidency.Select`, and grow it only through
`Grow`, which chooses again and restages a region past a ring's share of the aperture; never select a policy or
replace a region in the owner. A write owes and copies into the host copy only the words that differ, and a flush
writes only owed words (`GpuRegion.LastFlushedBytes`): `world.residency`'s `region-flushes` line names what the latest
upload flushed of each residency table, and a render node's regions count under its `region copies` pass
(`world.counters gpu counter gpu.uploads`). A ring writes each change into every slot's buffer, so a table whose rows
move every frame (the animated bodies' transforms) flushes about twice its changed rows. A fixed policy (the always-staged mesh region, uniform frame blocks) uses the policy
constructor. Round a constant-buffer block with `IGpuBindings.ConstantBufferBytes`. What `Grow` returns retires
after the submissions that read the old buffers (`SdfWorldTables.Retire`).
The mesh region is the presentation's, never a residency's: every residency on a device names its meshes in one
`SdfMeshRegionStore` (`SdfResidencySelector.AttachStore`), where a mesh any number of them name is placed, landed and
held once, and keeps only its draw records, in a staged region of its own tables bound at `sdfMeshDraws`
(`SdfWorldPackage.MeshDrawRecords`); a record's word offsets address the store's region at `sdfMeshRegion`. A kernel
reads a record through `sdfMeshRecordWord` (`frame/sdf-mesh-records.hlsli`) and a mesh word through `sdfMeshWord`
(`frame/sdf-mesh-words.hlsli`), and a reader that keeps both in one buffer binds it at both members. The store's gate
is held across a residency's staging (its names, the plan and the records it packs), so residencies packed side by side
never interleave; never read another residency's rows or draws from a store callback, only what that residency last
told the store (its landing priority). A mesh the store lands, moves or takes back has its rows staged again in every
residency that names it (`SdfWorldTables.NoteStoreChange`), and the copies no landing job carries (a compaction's
moves, a grown region's carry) ride whichever upload records next (`SdfMeshRegionStore.RecordOwed`), which relies on
every residency's upload of a frame reaching the queue before a view of that frame records. A residency's World sets
bind the buffer its own plan left (`BindMeshStore` runs after `SdfMeshRegionStore.Plan` in the staging, since the
records it packs address that plan's placements), and a buffer the region replaced is held while any residency's sets
may still name it (`SdfWorldTables.NamesReplacedStoreBuffer`, in the replacement's pending use). A set bound before
the plan reads a grown region's records through the smaller buffer, past its end.
A world is resident once: a mesh renumbered for another program's materials (`SdfMesh.GeometrySource`) is placed as
its triangle materials alone and draws the first mesh's vertices and indices (`SdfMeshRegion.PlacedWordsOf`), so use
`PlacedWordsOf`, never `WordsOf`, for anything the region places or lands; the library finds a living mesh its cache
let go of instead of decoding a second (`SdfMeshLibrary.Revived`); and a second scene of the world the presentation
draws takes that world's demand (`SdfFrameContent.DemandViews`) and its tiers (`SdfMeshLibrary.TiersOf`). Editing any
type the bake's closure reaches (`SdfMesh`, `SdfMeshLibrary`, `SdfMeshStore`, `SdfMeshPathBake`) moves the bake
identity, and the next boot bakes the world cold.
A staged region created `mapped` (the mesh region, the probe scene) asks `IGpuBufferFactory.TryCreateMapped` for a
destination that reserves the region's `GpuRegion.MostBytes` and backs 1 MiB chunks on demand (`IGpuMappedBuffer`; Direct3D 12's
`DirectXGpuMappedBuffer` at reserved resources tier 2, tile runs from `DirectXHeapArena.PlaceTiles`; Vulkan's
`VulkanGpuMappedBuffer`, a sparse buffer whose chunks bind page runs from `VulkanMemoryArena.PlacePages` through
`VulkanLogicalDevice.QueueSparse`). Every region holds at most `GpuRegion.MostBytes`: `MaxByteCount`, or less where the
device's storage views span less (`IGpuBindings.MaxStorageBufferBytes`), since its destination binds whole as one view and
the mesh words door bounds its reads by the view's length. Vulkan holds a view to 2^31 - 1 bytes
(`VulkanLogicalDevice.StorageViewLengthBytes`): NVIDIA's driver reports 2^32 - 1 but answers `GetDimensions` with zero
past 2 GiB, so a 4 GiB mesh region drew nothing. `VulkanGpuBindings.WriteBuffer` refuses a longer view. A device created without `GpuOptionalCapabilities.MappedBuffers` (the capability
missing, or `--withhold-gpu mapped-buffers`, which is how the two paths are compared on one machine) answers none and
keeps a contiguous destination. It grows and shrinks in place, with no carry and no second buffer, and the
selector leaves no replacement room for it (`SdfResidencyGrant.Mapped`). Its buffer's length is the reserved range, so
never map a region a kernel sizes with `GetDimensions` (the irradiance feedback). `SdfMeshRegionStore.Cover` is
the one place the mesh region's interior backing follows the arena: a chunk no placement covers is
unmapped behind its readers, and one a placement needs again is mapped before any landing leases it.
It gives chunks back before it backs any, and a chunk the device refuses makes it forget the meshes no name holds
and try again at every residency's service (`SdfMeshRegionStore.Service`) as the given-back chunks retire. A mesh named ahead that lies in a
refused chunk is refused ahead (`SdfMeshRegionStore.RefusesAhead`), so it takes the draws and the mesh it replaces gives
up its memory; a product waiting on words the device will not back would otherwise hold the bake pending for good.
A region has two limits, both from `SdfResidencyGrant.ReserveGrowth`: the bytes the arena places in (`LimitBytes`,
what the pool has room for) and the device bytes the region may hold while it places storage the draws can do without
(`HeldLimitBytes`), which is the whole of what the pool's limit leaves the region (`SdfResidencySelector.ShareOf`; the
selector keeps one region grant, which holds the reservation, and a detail grant per residency, which budgets its bake
by its share of the bytes its draws name, a mesh several residencies name counted in equal parts). The pool's
room at boot is the fixed storage of views that open later, so a product that waits beside the mesh it replaces must
not fill it: the fixed class then passes the pool's limit and nothing gives the room back. The arena's one placing door
(`TryPlace`) refuses a waiting product that would take the region past the held limit (for a mapped region, the chunks
its placements cover), and a held limit that falls under what the region holds takes back, at the next plan
(`SdfMeshRegionArena.SetLimit`), the meshes no list names and then the waiting products, which take their draws at once
(`RefusesAhead`). A drawn mesh and a kept floor are placed and kept whatever the held limit says, since refusing either
leaves a hole; the bake's budget (`SdfResidencyGrant.Budget`, `SdfMeshTier.BudgetEighths` of the same share) coarsens
the drawn meshes, so a region stands over its share until it has. `world.residency` prints `region-held-limit`, `arena-held`, `arena-placed` and
`shed`. What gives way when the names do not fit lives in one order in `SdfMeshRegionArena.Plan`: floors named ahead,
then the draws' newly named meshes (highest priority first when they pass the room, `priority-plans`), then the
products; a draw's mesh with no free run takes placed products' words before it is refused (`displaced`), never a
floor's. The priority is the store's one measure (`SdfMeshRegionStore.MeasureUse`), shared with the landing order:
a residency measures only its own rows, only in its own staging, and that staging measures every mesh it newly named
before its plan ranks, so a new caller of `SdfMeshRegionStore.Name` outside a staging would rank unmeasured meshes at
zero. A mapped region's chunks come from small heaps kept for tiles (`DirectXHeapArena.TileHeapBytes`, a few chunks each), which are freed only when empty, so chunks
given back leave spare memory only a mapped region can take (`IGpuMappedBuffer.SpareBytes`): the selector counts it as
the regions' and a region grows into it without a promise. A refused mesh presses `Retier` on its own, so pressure
raises the detail bias before it leaves a hole.
Uniform construction, growth and descriptor writes share `IGpuBindings.RequireConstantBufferSize`: aligned,
nonzero and within `IGpuBindings.MaxConstantBufferBytes`, the current backend's view limit.

A growing table picks its next size with `GpuCapacity`: `Grown` (a fraction of the current size, for amortized growth)
or `Headroom` (a fraction over the need, for a table fitted to its need). An object replaced while a queue may still
read it waits in a `GpuRetirementQueue` keyed by a completion point counted on one queue (an upload's sequence, a native
fence value). An owner that lets go of objects other nodes' submissions read, and that no longer records itself (a
released residency, a dropped portal's or routed view's tables), hands them to the device's one retirement
(`GpuDeviceServices.Retirement`, a `GpuDeviceRetirement`) instead of waiting for idle: `RenderGraphRuntime` polls it
after each frame's batch, which queues a timeline checkpoint behind it, and the hosts drain it at a loss
(`DeviceLossRecovery`) and at teardown (`LauncherHostRun.DrainRetirement`). A residency's one release
(`SdfWorldResidency.ReleaseDeviceObjects`, final or on a loss) retires every build it still leases, a kernel reload's
included, into `SdfWorldPipelineCatalog.RetiredBuilds` and waits for none; a loss alone then drains that table. So
`WorldRenderRoot` drains the device's retirement
itself before that table, in its holdings and in its loss.
A residency no reader asked for parks on a live device (`SdfWorldResidency.Park`, decided once a frame by
`SdfWorldPasses.ParkUnobserved` from `SdfResidencySelector.Excess`, the device pool past its limit, which follows the
system's budget less the usage the ledgers do not hold, or at once on the pressed wait when the sight has let its world
go, `SdfWorldResidency.SightLetGo`): `m_tables` is cleared between frames and the tables go to the
device's retirement, keeping the bake, the lighting's measured words (for `SdfResidencyParking.ForgetLightingSeconds` from the device quality table's `parking` row, neutral 0 disabling timer drop, after which the residency's upkeep disposes the volume and a wake lights the world from nothing), the frame and the leased pipeline set. Every
path that reaches the tables goes through `m_tables`, so a reader that comes for a parked residency prepares it, which
builds new tables, and its views keep their last images while `SdfWorldResidency.Waking` stands. Every staging
(`Stage`, `BeginStage`) claims the wake before it prepares (`ClaimWake`, which `Observe` and `Want` share), and a
preparation that finds the residency standing parked settles nothing for the frame (`BeginPack`), so whichever door
prepared it first, a render's staging builds the tables in the same frame; a new door that prepares a residency for a
render goes through a staging, or its recording reaches `Staged` with no tables. A park while
`OwesPreparation` would rebuild at once, so a parked residency owes nothing and has nothing arriving.
The host residency (the boot world's) parks by the same rule. Its capture still places the cameras every frame, but its
preparation of a parked host settles nothing. The sight judges it from construction (`SdfWorldResidency.JudgeBySight`), so
whether it stays resident never depends on the order its seats arrived in. One door wants every residency: the sight's
walk (`WorldViewGraphHost.WantSightedWorlds`, inside the host's capture after the routes are dressed) wants the world each
displayed view resolves to this frame (seats, operator and named cameras, panes, roots, and camera views a displayed
consumer reads), whether its render runs or stands on its cadence, and the world behind each window it sees or nears; a
reader that takes from a sighted residency (the far product) wants it while it reads. A render observes but never wants,
so a window kept rendering only for an arrival lets its world go. A presentation whose every seat is routed into another
world's scene (a client joined to a remote authority) and that shows nothing of the host lets it go, arrival included.
Readiness and settled skip it only while `WorldScreenBinder.HostStandsAside` holds, which is `StandsParked`: a frame that
shows it has claimed its wake before the pump reads either. A parked host the sight wakes with no view rendering it is
staged as the frame's minimum, so its bake and lighting bind their work, and a park resets the tables-built signal, so a
pass build waits for the next tables (`SdfWorldResidency.WaitTablesAsync`, `WaitReadyTablesAsync`).
A view its viewer may not see now is paused (`WorldViewGraphHost.ApplyPause`) and publishes nothing; the render graph
treats such a producer with no image as it does an absent source (`RenderGraphRuntime.NoteStandIn`), so a reader drawing
its stand-in (a shut portal's glass) holds no frame completion, engine readiness or capture.
A world behind glass is observed by the presentation's sight, not by being read (`WorldViewGraphHost.WantSightedWorlds`
through `SdfWorldResidency.Want`): only a consumer whose image renders this frame judges its world's glasses, so the
walk passes on through a window only when its glass is seen or of unknown sight, never through one out of sight, held
small or merely leading (a window's camera stands where its viewer looks through it, and judging from there kept every
world behind every painting wanted). A glass out of sight leads by the walk from its consumer's seat to its facing side,
over the navigation of the seat's delivered world (`WorldPortalReach`, `IWorldSeatNavigation.Reach`, a bounded
`NavigationRuntime.MeasureRoute`), within the glass's world's `views.portalLead` plus the glass's reach, and by the
straight line on its facing side where no domain covers the walk or the consumer is a window. `world.residency`'s
parking line names who last wanted a residency and why (`wanted=seen|unknown|walk@…|line@…|rendered by=`) beside
`read-ago`, `read-by` (the instance whose render or read last observed it) and `wanted-ago`, so a world that never
parks names its holder. A world the seat stands in is read by the seat's own view (`read-by=world`) whatever its
`wanted-ago` says: check `body.where 0`'s `instance:` before calling such a read unwanted. An infinity layer's residency is released
once no output names it (`WorldScreenBinder.ReleaseUnreadInfinityResidencies`): a consumer whose target has not fitted
its sky for the active quality table's `parking.forgetLightingSeconds` (when positive) retires. Never add a `TryWaitIdle` to a release
path; `SdfWorldTables.Dispose` and `IGpuSurfaceUpload.DisposeCompleted` wait for nothing. A render node's build in
flight retires into its runtime's `GpuImageLeases.RetiredBuilds`, which `DrainDisposals` waits out before the device
goes. A package recorder never sees a fence: a result its recording captured (a readback, a publication, a
submission's shading identities) lives in a `RenderGraphSlotResults` and is read only when the node reports the slot
complete (`IRenderGraphPackageReadback.Completed`), which the node does from `WaitSlot` as it reuses the slot or as
soon as an owed slot's fence reads signaled (`ShaderPipelineRenderNode.PollReadbacks`), and before it disposes a
retired graph whose submissions completed. Buffers a recording replaced retire at that slot's next completion
(`SdfMeshOcclusion.Completed`). A reusable slot fence reads signaled after an abandoned submission and after a loss's
drain, so polling one is never a proof.

## The world's shadows

A world's shadows are its residency's, never a view's: `SdfWorldShadows`, owned by the tables, drawn in the
residency's per-frame upload (`SdfWorldTables.SubmitUpload`, its `shadows` pass) ahead of every view's submission, and
read by every view through `SdfWorldTables.CascadesOf` and the layers `SdfWorldPassRecorder.BindPorts` binds. No view
fragment holds a shadow pass or storage (`SdfWorldPackage.NativeFragment`); the [decision](../../../../docs/decisions/rendering.md#a-worlds-shadows-are-drawn-once-and-cost-what-moved)
records the options weighed.

- **Anchors.** The near, far and secondary entries belong to anchors, each eye-centred on one view and snapped to cells
  of an eighth of each entry's reach (`SdfMeshShadowCascades.Fit`, `CellOf`, `HalfExtentOf`). Views whose eyes share a
  near cell share an anchor; one elsewhere takes its own up to `SdfWorldShadows.MaxAnchors` while the shadows' fixed
  reservation has room for its layers (anchor 0 always), then reads the nearest (`SdfWorldShadows.Assign`). The distant entry is one for the world, centred on its first shadowed view. A view's pass
  set binds its anchor's layers and rebinds when `BindingRevisionOf` moves.
- **The one door.** `SdfWorldShadows.Decide` decides once for the upload about to be submitted (frozen by `Submitted`
  until the residency's next frame start, `BeginShadowFrame`), `Record` draws exactly that, and `Submitted` commits the
  cameras. Readers read `ReaderCamera`: the camera a redraw completing this upload drew from, else the committed one,
  else none (an entry no submitted upload drew is empty, `Holds` false), and bind `ViewOf`, which names the pair that
  camera drew (a lent pair only from the upload completing its redraw). Never read an entry's camera from a fresh
  `Fit`, or a layer from anywhere but `ViewOf`.
- **Whole redraws.** An entry redraws whole when the light turns past its tolerance (`farShadows.turnDegrees`,
  `distantShadows.turnDegrees`, else `PenumbraShare` of the drawn penumbra and a texel for a caster as tall as the
  reach), its eye's cell changes or its texels change; the distant entry also when `StaticDrawRevision` moves. A
  recording that draws a layer whole calls `CastersRead`.
- **The schedule.** `Want` names each entry's redraw, `Schedule` admits shares under `UploadVertices` in `Priority`
  order (under way, unseen, anchor, far/near/second/distant), `Finish` fixes the work. A share's cost is the entry's
  measured whole (`SdfMeshOcclusion.Measured`, the vertex words at `SdfKernelInterfaces.MeshVertexCountBase`) over its
  shares; the authored far period and distant `frames` are minimums. A standing entry's redraw of several shares borrows
  a pair from the spares (`Lend`, at most two pairs) and swaps it in on its last share (`Submitted`); a redraw of one share
  lands in the upload that draws it, so it draws over the entry's own pair as an unseen entry does. Spares no redraw used
  for `SpareKeptUploads` uploads are given back, and the spares with the pairs lent never pass two (`KeepSpares`). A redraw that loses its
  texels or allocation ends and returns its pair (`EndRedraw`). Every drawing of one entry (shares, rectangles, glass)
  selects into one `SdfMeshOcclusion.Storage`, which is safe only because an upload records each drawing's stage, select
  and draw before the next stages.
- **Moved rectangles.** `SdfWorldTables.NoteMotion` hands every non-shading change's before and after boxes to
  `SdfWorldShadows.Moved` before the scopes' early return; keep that call first, or a staging whose scopes are all met
  drops the change. `Moved` skips a change whose box lies within the finest judged texel of the box the entries last
  judged the row by (`m_judged`), for a standalone row or a rigid slot (one box its pose carries, decided in
  `SdfWorldTables.DecideMotionSlot`); any other slot is a union that can hide motion, and owes both ends whenever it
  moves. A slot judged rigid that is not would let its casters drift a texel unseen, so a new member kind of a slot
  (a second carry, a fixed member) must leave `rigid` false. With every motion scope met, a rigid slot is not placed
  at all while its pose change bounds its box's displacement from the shadows' judged box (`TryJudged`) under
  `StillDisplacement` (`CarriedBound.Displacement`, counted in `sdf.residency.motion.rows-spared`); its judged pose
  follows `m_judged`, so a new writer of `m_judged` for a slot key must leave a box `TryJudged` answers truthfully. A passed change goes to each entry, which judges the row against its `Footprint` from
  where it last drew it (`MoveTexels`) and owes at most `MaxRectangles` merged rectangles (`OwedRects`); a redraw under
  way also owes its own layers (`m_pending`), handed over when it lands. An upload takes the owed rectangles whose
  expected vertices (the entry's measured vertices a rectangle texel) fit `RectangleVertices`, at least one, and the
  rest wait; a layer owed whole (past half its area, or `MovedEverywhere`) is redrawn by the schedule, never by one
  rectangle in one upload. A decision takes the owed rectangles into its
  work and an unsubmitted decision gives them back (`Restore`). A change no box bounds (`MovedEverywhere`, a seeded
  history) owes the whole layer, and a moved glass caster owes the extinction. A rectangle draws through a viewport of its own from the camera of that rectangle of the plane (aspect in
  `SdfFrameBlock.WriteShadowCamera`), keeping the casters in that box (`SdfMeshCull.OfLightBox`).
- **Layouts.** Every layer rests shader-readable between uploads; the recorder moves it to the attachment layout and
  back (`Entry.Move`). A new layer is cleared before anything binds it.
- **Glass.** An entry's glass extinction (`Optical`) is drawn with each whole redraw, against the front depth, from a
  selection of every draw (`OpticalKind`). It is replaced when the texels change or when a drawn glass starts or stops
  casting colour (`m_opticalColor`), since the kernels find its colour plane by its length; `world.residency` names an
  entry holding one `/optical` or `/optical-color`.
- **Draws that cast no shadow.** A palette slot with `castsShadow: false` (`SdfMaterial.CastsNoShadow`, carried on the
  appearance outline) bakes its shapes into groups of their own (`SdfMeshBakeGroup.CastsNoShadow`), whose records carry
  `SdfMeshRecord.NoShadowFlag`; the selection kernel filters that flag out of every split-exit staging
  (`SdfMeshOcclusion.Stage`'s `splitExit`, which the world's shadows pass for every drawing), so a new shadow drawing
  must stage with `splitExit` or it draws them.
  `NoteMotion` takes whether each side casts (`SdfMeshRegion.CastsShadow`), so such a draw's motion owes the shadows
  nothing. A static one stays in the irradiance volume's scene and the far product.
- **Block bounds.** A pair of layers carries its block bounds (`Pair.Blocks`, `frame/sdf-shadow-blocks.hlsli`): a
  fitted plane and the depth range off it for each block of `SdfWorldPackage.ShadowBlockEdge` texels and the filter's
  reach about it, which the surface pass classifies a receiver by before any tap (`sdfMeshShadowClass`: lit, umbra
  or filter, the first two the taps' own answer to the bit). They must describe the layers whenever a view reads the
  pair, and one place keeps that: `Entry.Record` reduces them (`Entry.Reduce`, `passes/sdf-shadow-blocks.comp.hlsl`)
  after the layers rest, over every block in the upload that completes a whole redraw, over the blocks a rectangle
  can change, and the glass flags alone under a redrawn extinction. A new drawing into a pair that views read owes a
  reduction there, or the surface pass classifies by bounds of what the layers held before; a change to what a tap
  reads (the filter's radius `SdfKernelInterfaces.MeshShadowFilterTexels`, the slope or cone clearances, a new term
  in `sdfMeshShadowSearchTap`) changes `sdfMeshShadowClass`'s bounds in the same change. `SDF_SURFACE_OMIT_SHADOW_CLASSES`
  compiles the classes out for a reload, which must leave a paused still unchanged.
- **Memory.** Every layer, block-bounds and extinction buffer is held under one fixed `MemoryAccount` reservation
  (`Hold`, `TryHold`), counted in `SdfWorldTables.TableBytes`. An anchor no view has read for `AnchorKeptUploads`
  uploads (past the slowest view rate) gives its layers back in `Assign`, the one place that rule lives, whatever room
  the pool shows: a device allocation is charged to the process's commit, so device room is no reason to hold it.
- **Descriptors.** The tables reserve the descriptor pools of the distant entry and the first anchor at construction
  (`SdfWorldShadows.ReservedEntries`, listed in `SdfWorldTables.DescriptorPools` beside the mesh store's own,
  `SdfMeshRegionStore.DescriptorPools`), so the first shadow takes no descriptor range a later frame could be refused;
  a later anchor is made only where the heaps admit its pools then (`IGpuBindings.CanAdmit`), else its view reads the
  nearest anchor.
- **Standing.** `SdfWorldTables.ShadowsStand` says every entry a view reads has drawn and owes nothing, so a still
  frame's upload draws no shadow. Only under the rates lever (`SdfUpdateRates.ShadowDistant`, on in a World) does a
  layer hold; with the levers off, as a bare `SdfFrame` has them, every static layer is drawn again on every upload, so
  a device-free law that pins a still upload sets `UpdateRates` and settles to `ShadowsStand` first.
- **Evidence.** `world.residency`'s `shadows` line prints the uploads, the measured GPU time of the shadow pass
  (timestamps around it, read when the slot completes), moved changes and how many reached the entries, the bytes held
  and the spares, anchors, each view's anchor and each entry's state: its redraw (`2of5lent`), its last whole redraw's
  measured triangles and shares (`tri…in…`), its rectangles' average triangles and count, what ended its holds
  (`ended-turn…-cell…-static…-fit…`) and the blocks its bounds reduced in how many dispatches (`blocks…in…`); `world.rates` counts `shadow-<entry>.static|share|live|held` per world upload; the selection marks name each
  drawing (`drawn.shadow-far.a0 rect0.*`). Timings belong to the lead's quiet window.

### The distant shadow map

The cascade set's fourth entry (`SdfMeshShadowCascades.DistantEntry`) is authored per device row
(`WorldQualityPreset.DistantShadows`) and at boot (`render.distantShadows`), carried on `SdfFrame.DistantShadows`. It
draws the static scene alone (the selection's `staticOnly`, rejecting `SdfMeshRecord.DynamicFlag`, set from
`SdfMeshDraw.IsStatic`, which a skinned or displaced draw never is), follows no motion, and redraws only for a turn, a cell
or a static change; `StaticDrawRevision` follows casters, not records (`SdfMeshDraw.SameCaster`), and only
`StageChangedDraws` and `Unname` advance it. A new path that changes a static draw's record outside those two leaves a
stale map standing. Because the set's count is four while the secondary entry may be empty, test entries with `Holds`,
never `index < Count`.

## Evidence-preserving diagnostics

`world.debug-view colliders|contacts` uses the beauty path through temporal
resolve, sky, glass, fog, exposure and the display pass's sharpen, tone and encode. Keep
`DebugViewModes.PreservesScene`, `sdfDebugPreservesScene` and the temporal epoch
key together. Diagnostic marks belong only to `AnnotationWriter.EmitDiagnostics`'s separately
reserved overlay channel; its masks protect every causal footprint, including
overflow beyond the sixteen visible pins. Focus removes chroma outside those
footprints without changing luminance. Keep masks exact rather than coalescing
them into spatial bins: those bins show as rectangular chroma islands in focus.
Beyond the mask reservation, conservatively protect overflow and leave focus
off. Place badges beside witnesses with short leaders; collisions overflow to
the report rather than forming a screen-wide leader band. Never paint a diagnostic into history,
the visibility buffer or lighting.

`WorldDiagnostics` separates collision-versus-authored-field from
field-versus-baked-mesh. The latter reuses the irradiance scene's retained
triangle hierarchy only when its exact draw records and delivered document
version match and the bake has settled. The client document is not necessarily
the server's object: compare `WorldDocumentVersion` by value, never their
definition references. `SdfMesh.BakeCell` comes from the actual
contour lattice, survives cache storage and material renumbering, and supplies
the hit triangle's half-cell-diagonal budget. No saved baseline or allowlist is
involved. A second `SdfWorldPicker` per instance asynchronously reads cluster
depth without stealing pointer requests; discard results across camera, mesh,
program or view changes.

`WorldDiagnosticGeometry` must read each compiled collider as physics does.
For `RoundedBox`, `Extent` is the inner box and `Radius` is its spherical
offset: sample its faces, edge fillets and corner fillets, then apply `Rotation`.
Distance queries inverse-rotate and subtract the radius after measuring the
inner box. Treating this kind as an unrotated sharp box creates metre-scale
false findings and also misclassifies buried union surfaces. Compare witnesses
with `FixedSurfaceQuery` and the contact narrowphase. Chamfered authored Boxes
can still yield real inward discrepancies from their conservative inside
colliders; neither the fillet nor the chamfer is an error-budget allowance.

Opposing planar face interiors of touching boxes are inside their union, not exposed collision boundaries; certify that local relation before comparing them with the exterior mesh. Edges and corners stay measured, except against the mesh where no free ball of the hit triangle's half diagonal reaches the witness (`WorldDiagnosticGeometry.OpensOnto`): the fillet groove along an edge three filleted boxes share is in the field and the colliders but under the bake's cell, and counts `enclosed`. Only exact collider distances may close such a void; a bound's blocks a ball only when its centre lies inside. Mesh diagnostics use `WorldDiagnosticMeshQuery` and the retained scene's
`TryNearestSurface`, not normal-ray hits. The nearest query reuses both levels
of the trace hierarchy and tests world-space triangle distances (object-space
nearest points are wrong under nonuniform scaling). It includes edges and
zero-distance witnesses. The search radius is four times the sum of
collision/arithmetic precision and the scene's largest bake half diagonal; only the returned
triangle's own precision enters its budget. A miss is unknown. Grounded checks
require the nearest retained support surface to be walkable; a missing or
unqualified hit is unknown too. `coverage.comparisons` counts red, clean and
unknown witnesses separately from causal findings. Never add a fillet, bound
or snap-reach allowance, or suppress authored-field findings to quiet the mesh
audit. The owning decision is [diagnostic evidence](../../../../docs/decisions/rendering.md#a-diagnostic-view-never-covers-its-evidence).

Captures on the synthesized overlaid root retain the beauty image, annotated
image and JSON together. Attach the companion to `WorldRootGraph.OverlayInstance`,
which serves the screenshot, not `ComparisonLiveRoot`, which is the beauty
source. The capture companion waits for both display encoders;
its closure owns pixels and JSON before background encoding starts. Custom
authored roots need an equivalent beauty/overlay split before they can supply
a triplet. See [scene diagnostics](../../../../docs/reference/commands.md#scene-diagnostics)
for commands, coverage and the GPU handoff checks.

## What already does it

The skill's map answers "where is symbol X". A duplicate is written when the
question is "what does X" and no index answers it, so this table is by
capability. When your capability is in it, read the home before writing a line;
when it is not, search by what the code does, not by the name you expect, and
add the row you found.

| You need to | Existing mechanism | Home |
|---|---|---|
| Keep a display surface's look the same under every exposure (a screen's picture, a console's or table's glowing glass) | One gain, `sdfEmissionAdaptationGain` in `shade/sdf-light.hlsli`, applied to a screen's picture (`SdfScreenBrightness.Adaptation`, the mapping record's display row) and to an emissive material (`SdfMaterial.EmissiveAdaptation`, row 22.y) before the shade and a program's compose read it, and to the light the face casts (`sdfFaceLight`, the range `PackScreenReaches` sizes by `SdfPhotometry.AdaptedLuminance`, an emitting patch's volume light at the brightest exposure). The standard's value is `displayAdaptation` | `src/Puck.SdfVm`, `worlds/standard/displays.puck` |
| Draw text in the world: lettering that is relief, a display's own text, or words on a surface that follow state | `SdfProgramBuilder.Text` (marchable `Glyph` shapes, a creation's `textRuns`), a screen's glyph decal (`SdfWorldTables.SetScreenDecal`, `WorldScreenTextDecal`), and a text paint's surface text (`SdfPaint.Text`, `SdfWorldTables.SetSurfaceText`, `WorldSurfaceTexts`); both shade-time tiers sample through `shade/sdf-glyph-ink.hlsli` | `src/Puck.SignedDistance`, `src/Puck.SdfVm`, `src/Puck.World.Client`; [text and glyphs](../../../../docs/rendering/sdf/reference/text-and-glyphs.md) |
| Show a formula on a surface (fractions, roots, norms, scripts), or the engine's own primitive and blend maths as a person reads it | A math text paint (`math: true`): `Puck.Text.MathMarkup` and `MathLayout` set the lines through the surface text tier (a rule is a stretched glyph cell, so no shader of its own), and `WorldMathText`'s `@formula` brings in `SdfFormulaTypesetting`, a lowering of the same `SdfFieldFormulas` tree every reader runs, listed through the catalogues' generated `FormulaUses`; never hand-type a formula a screen shows. `world.formula` prints one, `world.texts` reads back a laid-out math text | `src/Puck.Text`, `src/Puck.SignedDistance/Typesetting`, `src/Puck.World.Client/WorldMathText.cs`; [math text](../../../../docs/rendering/sdf/reference/text-and-glyphs.md#math-text), [the learn panel](../../../../docs/authoring/learn-panel.md) |
| Compute or check a lane the builder derives from others (a scale's correction, a repeat's reciprocal, a noise relief's normalization), or ask how the program door classes a lane | `SdfDerivedLanes` (the one function per derived lane, called by the builder and the door), `SdfNoiseDisplacement` (the decoded noise relief), `SdfProgram.LaneContractOf` | `src/Puck.SignedDistance`; [Lipschitz reference](../../../../docs/rendering/sdf/reference/lipschitz-and-field-correctness.md#procedural-detail) |
| Weight a relief by regions (no relief over a bowl, a pad, a path) | `SdfReliefMask` (a band, `SdfReliefBand`, over listed region shapes, `SdfReliefRegion`), carried as `SdfOp.ReliefRow` rows before the relief and decoded once by the program's door (`SdfProgram.ReliefMasksAt`); a document's masks compile through `CreationStampEmitter.ReliefMasks` | `src/Puck.SignedDistance`; [sync pairs](sync-pairs.md#instruction-semantics-shared-by-both-interpreters) |
| Evaluate the field on the CPU, deterministically (contact, picking, bounds, cull certificates) | `SdfFieldEvaluator`; its GPU partner is `mapCore`. A box rule, certificate or region drop reads a parameter through the compiled instruction's enclosures (`Bounds0X` and the rest), never its raw lane, so the render reading's bounds hold the kernels' float parameters | `src/Puck.SignedDistance/Queries`; [sync pairs](sync-pairs.md#instruction-semantics-shared-by-both-interpreters) |
| Make a point or box query of a large program cost what stands near it, or prune a program per region | A regional `SdfFieldEvaluator` (`regional: true`, `IndexesRegions`): a tape per cube of the world, recorded by the interval walk. A point query answers what the plain evaluator answers to the bit; a box query (`TryDistanceBounds`, which contact's clearance proofs read) is cut along region faces and answers the hull of its parts, as certain an enclosure but not the same interval, and records the regions it reads so its interval never depends on earlier queries. The server's per-collider fields are regional. A new drop rule belongs in that walk, proved against its enclosing interval, never in a pruner of its own or on a Lipschitz bound, which holds for no single candidate | `SdfFieldEvaluator.Regions.cs`; [region tapes](../../../../docs/rendering/sdf/handbook/queries-and-determinism.md#region-tapes) |
| Write or change a primitive's or blend's distance arithmetic, an op's point map or field edit, a scope pop or a material winner once for every reader (fixed-point C#, precise HLSL, the wide C# for normals) | `SdfFieldFormulas` in the closed expression language of `SdfFormula`, named by the catalogue entry's `Formula`, `DistanceFormula`, `Winner` or `Operand` | `src/Puck.SignedDistance/Formulas`; [changing the instruction set](#changing-the-instruction-set) |
| Bake a mesh from the field, or find the one already baked | `SdfMeshPathBake` (the path), `SdfSampledLattice` and `SdfDualContouring` (the sampling and contouring), `SdfMeshStore` (the shared on-disk cache of baked meshes, one set per bake identity) | `src/Puck.SdfVm`, `src/Puck.SignedDistance/Baking`; [mesh bake](mesh-bake.md) |
| Judge which way a contour's triangle faces, or hold a vertex move to it | `SdfContourFacing` (the lattice edge a quad crosses, then its corners' patches), read through `SdfContour.QuadAxes` and `Patches`; never vertex normals or a triangle's earlier facing | `src/Puck.SignedDistance/Baking`; [mesh bake](mesh-bake.md#contouring) |
| Make coarser levels of a baked mesh, or choose a draw's level | `SdfMeshCollapse` (half-edge collapse, every level's vertices at the mesh's own places, a corner's third face taking a vertex made there with its own normal), `SdfMeshDetail` (the level a draw takes) | `src/Puck.SdfVm` |
| Cull or level parts of one draw apart (a tree beside the eye) | `SdfMeshClusters` (the clusters of one mesh, made by `SdfMeshCollapse`), the clustered branch of `sdf-mesh-occlusion.comp.hlsl` | `src/Puck.SdfVm` |
| Contour a group's field again at a coarser cell, or measure any level's error against the field (bracketed both ways, enclosure, material and normal runs) | `SdfMeshPathBake.ContourLevel`, `SdfMeshFieldLevels` (offline, `puck mesh audit --cpu --field-levels`) | `src/Puck.SdfVm`; [mesh bake](mesh-bake.md) |
| Skip drawing what a view, a cascade or the previous frame hides | `SdfMeshBox` and `SdfMeshCull` (host boxes), `SdfMeshOcclusion` (the depth pyramid test) | `src/Puck.SdfVm`; [the dispatch bullets](#which-dispatch-owns-the-code) |
| Put the world's placements into the program a frame draws | `WorldPlacementStamper` (static placements), `WorldCreationInstances` (animated, attached and inhabited creations), `CreationStampEmitter` (a creation's stamp); one shape's chain, field ops, panel, relief and trims are `ShapeEmission.Emit` for both, each path supplying only its `IShapeEmissionFrame` | `src/Puck.World.Client`, `src/Puck.World.Authoring/Authoring` |
| Decide when a frame rebuilds and how it presents | `WorldSceneEmitter` (the composed revision), `WorldFramePresenter` (the `ISdfFrameSource` that delivers it) | `src/Puck.World.Client` |
| Move a screen's picture with a body or a device it carries, with no rebake | The screen-surface transform seam: a frame source's `ScreenSurfaceTransforms` providers, polled each frame (`SdfScreenSurfaceTransform`), with the picture drawn on a creation box in the screen's material; a screen row's `carry` (`WorldScreenCarry`, a look or attached placements) feeds it through `WorldCreationInstances.TryCarriedScreen` | `src/Puck.SdfVm/SdfWorldResidency.cs`, `src/Puck.World.Client/WorldCreationInstances.Carry.cs`; [engagement](../../puck-world/references/engagement.md) |
| Hand a residency a frame every frame without allocating, or keep one past its source's next capture | `SdfFrame.Writer`, the one door that changes a frame after construction: `Write` a frame of the producer's own from its `SdfFrameContent` (per frame) and `SdfFrameSettings` (per setting), or `CopyFrom` another frame. A source's frame is borrowed until its next capture; `SdfWorldResidency` renders its own copy, written into whichever of its two capture writers the tables do not hold. Never `with` a frame on a per-frame path | `src/Puck.SdfVm` |
| Add a camera or another view of the world | the view types in `src/Puck.SdfVm/Views`, `WorldViewInstances` | [motion and views](../../../../docs/rendering/sdf/handbook/motion-and-views.md) |
| Run GPU work off the frame (a bake, a relight) | `SdfGpuWork` and its clients, `SdfMeshBakeGpuWork`. A client's per-slot buffers come from the recording (`SdfGpuWorkRecording.HostBuffer`, `DeviceBuffer`), never the buffer factory: that door reserves them (`SdfGpuWorkHold`). A client cuts each job to the allowance its take is handed (`SdfGpuWorkAllowance`: what the charged jobs in flight leave of `SdfGpuWorkBudget.FrameAllowanceSeconds`, the share the frame leaves free, which `WorldBackgroundAllowance` feeds from every node's timestamps) at its kind's `SdfGpuWorkRate`, and while work is queued takes no job priced past it, deciding before it takes anything; never a fixed share. A job past what is left holds the presentation's budget (`SdfGpuWorkBudget.Hold`, `holds:`/`holding:` on `work-budget`): other services queue nothing new until it runs, and over the frame's period it waits for the share to pay its price, so indivisible work can run when enough room has accrued. The bake prices the selected field's instruction spans and dispatches oversized lattices in sample windows ([job sizing and counters](../../../../docs/rendering/sdf/handbook/frame-rendering.md#what-each-pass-costs)). An arrival's bake work (a group drawing nothing yet, or the first detail over its floor) owes the frame and takes the GPU the frame leaves idle between frames, from a quarter of the period up to one period, under its own allowance, which presentation governs (it rises while frames present on time and halves on a refresh missed behind owed work, under a ceiling of the period less the frames' GPU time at full clock, `SdfGpuWorkBudget.OwedCeilingOf`) (`ISdfGpuWorkClient.TryTakeOwed`, `SdfGpuWorkBudget.OwedAllowance`), outside the credit, while ordinary background work keeps the frame allowance; so do the landing of a mesh a staged draw waits for and a seen irradiance volume's first light (`SdfMeshIrradiance.OwesFirstLight`) and the relights a lighting jump owes the probes a view may read (`OwesSeenRelight`, `SdfMeshIrradiance.OwedAfterJump`, ordered first in the worker's list), each a client whose every job is then owed (`ISdfGpuWorkClient.OwesAll`). The residencies' services divide the budget by their display share, never by pump order: each holds a turn (`SdfGpuWorkBudget.Join`, weighed by `SdfGpuWork.Weigh` from `SdfFrame.DisplayShare`) that every budgeted step, owed or not, asks first (`SdfGpuWorkBudget.Takes`, `work-turns` and `turn-holds` on `world.residency`). The budget counts frames background work may have cost (`FramesMissedBehind`, `frames-behind` on `world.residency`) | `src/Puck.SdfVm`, `src/Puck.World.Presentation/WorldBackgroundAllowance.cs`; [the bake's dispatch](#which-dispatch-owns-the-code) |
| Find the k-th surface a ray crosses, or every solid stretch along a line of sight | `SdfFieldEvaluator.Crossings` (the shared march lowered to intervals, over one field or a union of two), `WorldQueryField.Crossings` for the client's static field | `src/Puck.SignedDistance/Queries` |
| See a view through the walls on its line of sight, holding the wall it cuts past while the camera moves | A camera program's `cut` op (`SdfCameraCut`), placed per view by `WorldViewCut` as the view's clip (`SdfViewClip`, `SdfWorldPackage.ViewClip`): a cylinder or cone about the centre ray, cleared to just past the focused wall, which the opaque mesh fragment discards before its depth write (`frame/sdf-view-clip.hlsli`), so every later pass sees the surface behind as the view's own and the ground beside the line of sight stays; the cut never moves the near plane, which would take the floor with the wall. A program's `history` (`WorldCameraHistory`) chooses whether the view keeps temporal history; every history read already rejects a pixel whose surface the cut removed (receiver identity and depth: `sdfHistoryReceiverMatches`, the reflection history's depth test, the probe history's receiver test) | `src/Puck.World.Client/WorldViewCut.cs`, `src/Puck.SdfVm/Views`; the standard's lens (`worlds/standard/lens.puck`) |
| Give one view its own shading (a see-through look, a debug view, a photo mode's grade) | A view's own shade program, `SdfViewSnapshot.Shade` (`SdfViewShade`, from a camera program's `shade` and `shadeMode`, `WorldCameraLook`): its bindings (`SdfViewShade.Bindings`, each material's program laid under it by `SdfShadeComposition.Over`, or replaced) pack as a table of the view's own after the default (`SdfWorldTables.PackShadePrograms`), which the view's pass block names (`SdfWorldPackage.ShadeView`) and every kernel reads in place of a material's rows 32 and 33 through `sdfShadeBindingRow`. Each pixel still runs one program, which specializes as any does; a view with no program of its own reads what it read before | `src/Puck.SdfVm/SdfViewShade.cs`, `src/Puck.SignedDistance/Shading/SdfShadeComposition.cs`; [authored shading](authored-shading.md#a-views-own-program) |
| Let what a view uncovers linger as a deliberate look | A program's `history: Trail` with its `trail` (`SdfViewTrail`, `SdfWorldPackage.HistoryTrail`): the resolve keeps a share of the colour a rejected receiver stood in and fades it at the half-life, marking the pixel in the history surface (`SdfHistoryTrailBit`) so the variance clip spares it while it lasts; the view renders through the trail's life after a change (`SdfViewTrail.Renders`, `SdfTemporalHistory.Changed`) | `passes/sdf-resolve.comp.hlsl`, `frame/sdf-history-surface.hlsli`; the lens lab's `lens-trail.puck` |
| Have the residency ready what a view is about to show before it shows it (a cut or zoom easing to its goal) | `SdfFrameContent.AnticipatedViews`: demand points alone, read after the frame's views by `SdfMeshDemand` | `src/Puck.SdfVm`, `WorldFramePresenter.Anticipate` |
| Have the frame thread take work up while it waits between frames, or wake it for a GPU completion | `HostWaits.Serve` (a `WaitService`, served by `HostWaits.Pace`) and `IGpuSubmissionFence.SignalOnCompletion`; never a poll loop or a thread of your own that records. A wait inside the frame's open batch (a residency's staging, `SdfGpuWork.Drive`) hands its submissions off first (`IGpuSubmissionFence.HandOff`), or the completion it sleeps on never comes before the flush | `src/Puck.Abstractions/Waiting`, `src/Puck.Abstractions/Gpu/Device` |
| Darken what stands about a creation, or shadow a lamp, a tube, a screen or an emitter face by it, wherever it is on screen | The analytic occluders: `SdfOccluder` records (a sphere, capsule or box: a body's kit collider where one solid stands for it, `WorldCreationOccluders.BodyLocalOf`, else `SdfOccluder.Fit` from a creation's rest box, which counts a warped or swept shape by its cull sphere; `WorldCreationOccluders` posing one for each placement and body showing a creation with an `occlusion`), the frame's `SdfOccluders` table, culled into each view's and 8×8 opaque or glass tile's occluder mask beside the light list (`SdfLightSelection.SelectOccluders`, `sdfViewsTileLights`, `sdfGlassTileLights`, `sdfClusterNarrowOccluders`), read only by `sdfOccludersAmbient` and `sdfOccludersShadow`; `world.occluders` lists what the residency last packed and who cast each | `src/Puck.SignedDistance/SdfOccluder.cs`, `frame/sdf-occluders.hlsli`; [the handbook](../../../../docs/rendering/sdf/handbook/lighting-and-shading.md#analytic-occlusion-proxy-spheres-capsules-and-boxes) |
| Compute irradiance, and check it on the CPU | `SdfMeshIrradiance`, whose CPU reference shares one probe lookup with the relight and the views shader | `src/Puck.SdfVm`; [mesh GI](mesh-gi.md) |
| Meter a view's picture for its exposure (histogram, percentiles, dead band, cut snap) | the composite's histogram (`passes/sdf-composite.comp.hlsl`), read back by `SdfSkyRecorder`, reduced by `SdfExposure.Meter`, followed by `SdfViewExposures` | `src/Puck.SdfVm`, `src/Puck.SignedDistance`; [the decision](../../../../docs/decisions/rendering.md#lights-screens-and-the-camera-are-photometric) |
| Size a view's GPU storage to what its passes need, growing and shrinking it without a stall | A count basis the view's counter fills (`ShaderPipelineStorageCounts`) and a preferred revision that rebuilds the graph beside the installed one: `SdfGlassPool` (bounded on the host from the glass draws' boxes), `SdfShadeLightPool` (fitted to a word its pass reads back, `SdfShadeLightPool.DemandReadback`), both moving by `GpuCapacityHysteresis`. A recorder reads a range of its pass's output back each frame through `RenderGraphSlotReadback` (`SdfFieldBands` sizes its band by one) | `src/Puck.SdfVm`, `src/Puck.Shaders/Graph`, `src/Puck.Abstractions/Gpu/Residency`, `src/Puck.Shaders.Model/Pipeline` |
| Convert an image source's color or encode a display output | `ImageSourceConversion` and the display encode, each paired with its HLSL | `src/Puck.Abstractions/Sources`; [sync pairs](sync-pairs.md#image-sources) |
| Encode or decode the sRGB curve, or turn an authored hex colour into light | `SrgbTransfer` (extended, the twin of `Shared/transfer.hlsli`); `HexColor` parses to a `DisplayColor`, whose `ToScene` makes the `SceneColor` shading reads | `src/Puck.Maths` |
| Convert a view's scene light for the display (sharpen, bloom, tone curve, encode) | `SdfWorldPackage.WithDisplay`, its `display` pass (`passes/sdf-display.comp.hlsl`, `Shared/display-transform.hlsli`) and `SdfOpticsRecorder` | `src/Puck.Shaders.Model/Graph`, `src/Puck.SdfVm` |
| Share a constant or a layout between C# and HLSL | a generated declaration (`SdfIsaHlsl`, `ShaderDeclarations`) first; a hand pair only where the table lists one | [sync pairs](sync-pairs.md) |
| Add a pipeline variant to a pass | `GpuPassPipelineKey`: a field that changes the pipeline enters the key, or leases share the wrong pipeline | `src/Puck.Shaders/Pipeline` |
| Let an author program how a surface shades | `SdfShadeProgram` (the op table, admission, cost) | `src/Puck.SignedDistance/Shading`; [authored shading](authored-shading.md) |
| See the field itself at every pixel (a slicing plane, or each surface's distance to the nearest other object, where one placed object's solid passes into another's) | The field views: one field pass (`SdfWorldPackage.WithField`, `passes/sdf-world-field.comp.hlsl`, `SdfKernel.FieldView`) evaluates the residency's field per render pixel over the field entries (`SdfFieldEntries`: each copy's template in the copy's frame, every other object in world space), each tile walking the entries its spheres keep; the slicing plane is `SdfFieldView.Plane` (`world.slice.live`), the proximity view the debug mode `proximity`; an object is `SdfMeshDraw.ObjectKey` (`SdfMeshObjectKeys`), and the composite lays the colours over the view | `src/Puck.Shaders.Model/Graph/SdfWorldPackage.Field.cs`, `src/Puck.SdfVm/SdfWorldTables.FieldView.cs`; [field views](../../../../docs/reference/commands.md#field-views) |
| Walk one contiguous run of program instances through `mapCore` without an instance mask buffer | `SDF_INSTANCE_RUNS` (`sdfInstanceRunFirst`, `sdfInstanceRunEnd` in `field/sdf-program.hlsli`, the jump in `field/sdf-layout.hlsli`), with `SDF_INSTANCE_MASK_ALL` as the mask base; only the field pass defines it, so the bake kernels' bytecode never sees it | `field/sdf-program.hlsli` |
| Take a pattern's slope, a normal from a height (bump, relief) | `gradient(point, q => height)`: exact forward-mode differentiation in the shade compiler, never finite differences; the standard `relief` template tilts the normal by it | `Shading/SdfShadeProgram.Gradient.cs`; [gradients of a height](authored-shading.md#gradients-of-a-height) |
| Keep the nearest few fragments a pixel's raster names, whatever order they arrive in (an order-independent k-buffer) | The glass layer list: one 64-bit key a fragment (distance code, draw, triangle), inserted by 64-bit atomic maximum carrying the displaced entry on (`sdfGlassEnterLayer`), read nearest first (`sdfGlassLayerAt`, `sdfGlassNextLayer`) | `frame/sdf-glass.hlsli`, `passes/sdf-glass-stage.hlsli` |
| Make a glass pane glow, shimmer or cycle colour (a magic barrier, a portal's surface) | The standard's `magicFilm` shade program (`magicFilmed` lays it on a glass row), a compose phase the glass pass runs per interface; an emissive glass with no program glows by its `emissive` | `worlds/standard/shading.puck`, `passes/sdf-glass-stage.hlsli` |
| Find where two surfaces, objects, folds or materials meet in a view, or draw a line there | The view's edge search (`sdfViewsSearchEdges`, `sdfViewsEdgesWord`), read by a program as `edge.*` and drawn by its ink phase through `sdfShadeInkPhase`; an object is `SdfMeshDraw.ObjectKey`; the looks are `worlds/standard/ink.puck` | `passes/sdf-views-filter.hlsli`, `src/Puck.SdfVm.Model/SdfShadeHlsl.Invocation.cs`; [the handbook](../../../../docs/rendering/sdf/handbook/lighting-and-shading.md#ink) |
| Read how a device can back a large buffer (sparse binding, reserved resources, memory priority, pageable device-local memory, storage-buffer array indexing) | `GpuDeviceCapabilities.Backing` (`GpuBackingSupport`) and its native figures, read at device creation and printed on `world.counters gpu`'s `capabilities` line | `src/Puck.Abstractions/Gpu/Device`; [streaming plan](../../../../docs/plans/streaming-and-memory.md#the-prototype-as-built) |
| Make a kernel variant depend on something only some devices have (ray queries), or withhold it to run the fallback | `GpuOptionalCapabilities`, read into `GpuDeviceCapabilities.Optional` at device creation (Direct3D 12's options 5 tier, Vulkan's optional extensions in `VulkanLogicalDeviceFactory`); a variant names it in `SdfKernelSet.RequiresOf`, `SdfWorldPipelines.Acquire` leases it only where `SdfWorldPipelines.Runs`, its caller asks `SdfWorldPipelines.Leases`, `VulkanShaderCapabilities.Optional` admits its SPIR-V capability on that device alone, and the World's `--withhold-gpu <capability>` leaves it off | `src/Puck.Abstractions/Gpu/Device`, `src/Puck.SdfVm` |
| Build, compact or bind an acceleration structure the ray hardware walks | `GpuDeviceServices.AccelerationStructures` (`IGpuAccelerationStructures`: size, create, scratch, `GpuAccelerationStructureInstance` records, the descriptor of a `GpuBindingKind.AccelerationStructure` binding) and the recorder's `BuildAccelerationStructure`, `WriteCompactedSize` and `CompactAccelerationStructure`, which carry their own barriers; a buffer a build reads declares `GpuBufferUsage.AccelerationStructureInput`. Both backends refuse every call on a device without `GpuOptionalCapabilities.RayQuery` | `src/Puck.Abstractions/Gpu/Rays`, `DirectXGpuAccelerationStructures`, `VulkanGpuAccelerationStructures` |
| Read what the device lets the process use per segment (a DXGI segment group, a Vulkan heap), or charge a device allocation to the physical memory it was placed in | `IGpuDeviceContext.MemoryReading` (refreshed by `RefreshMemoryReading` on the frame thread), `GpuMemorySegments` (the one place a segment's pool is decided), `GpuDeviceMemoryWork.CountAllocated`'s segment argument (Direct3D 12's through `DirectXDeviceMemory.SegmentOf`, Vulkan's through `GpuMemorySegments.OfMemoryType`); `MemoryAccount.ReadPools` and `host.memory` print them | `src/Puck.Abstractions/Gpu`, `src/Puck.Hosting/Jobs/MemoryAccount.cs`; [streaming plan](../../../../docs/plans/streaming-and-memory.md#step-1-as-a-brief) |
| Grow or shrink a large device buffer without holding a second copy, or give back its unused interior | `IGpuMappedBuffer` through `IGpuBufferFactory.TryCreateMapped`, used through a `GpuRegion` created `mapped` (`Grow`, `Shrink`, `MapRange`, `UnmapRange`) | `src/Puck.Abstractions/Gpu/Residency`, `src/Puck.DirectX/DirectXGpuMappedBuffer.cs` |
| Reserve device memory before allocating it, share a pool between residencies, or hold detail to a budget | `MemoryAccount.ReserveDevice` (a holder's peak, under the owner its objects are named for, `GpuObjectName.MemoryOwnerOf`), `GpuDeviceMemoryWork.TryAdmit` (the one door every native allocation asks; `CountAllocated` takes only its `GpuMemoryGrant`), `GpuMemoryAdmissionScope` (opened around the synchronous allocation of a replacement its holder can do without, so a full pool refuses it instead of admitting it past the limit), `SdfResidencySelector` (the one detail bias, each bake's budget, each mesh region's reservation, `SdfGpuWorkBudget`, the lighting's reservation `SdfLightingHold` under `SdfResidencySelector.LightingOwner`); never a share of `GpuMemoryProfile`. `host.memory families` prints each reservation by owner (`MemoryAccount.ReadReservations`) | `src/Puck.Hosting/Jobs/MemoryAccount.cs`, `src/Puck.Abstractions/Gpu/Counters`, `src/Puck.SdfVm/SdfResidencySelector.cs`; [streaming plan](../../../../docs/plans/streaming-and-memory.md#step-3-one-reservation) |
| Keep an owner's device memory resident while a full device demotes the rest | `IGpuDeviceContext.PrioritizeMemory(owner, priority)`, the one door: it records the owner in `GpuDeviceMemoryWork.Priorities`, which each backend's block pool reads as it makes a block (Direct3D 12 `SetResidencyPriority` on the heap or committed target, `DirectXHeapArena`; Vulkan `VK_EXT_memory_priority` on the allocation, `VulkanMemoryArena`), keyed so a block holds one priority. `ShaderPipelineRenderNode` marks its owner `High` before it creates anything; no call site sets a native priority; `gpu.memory.prioritized` counts the bytes a device accepted a priority for | `src/Puck.Abstractions/Gpu/Residency/GpuResidencyPriorities.cs`, `src/Puck.DirectX/DirectXHeapArena.cs`, `src/Puck.Vulkan/VulkanMemoryArena.cs` |
| Read where frame time goes | `world.counters gpu`, `world.gpu-timing`, the bake's `gpu-work=[…]` line | [performance and cost](#performance-and-cost) |
| Know which draws a raster pass selected and at which level (triangles drawn by level and tier, mesh bytes no pass selected) | The occlusion kernel's selection marks, taken only while a reading asked (`SdfWorldTables.MarksSelections`), one stage in `SdfWorldTables.SelectionMarkFrames`, read back with the portal sight verdicts through the slot's one readback (`SdfMeshOcclusion`) and read against the row epoch (`SdfWorldTables.ObserveSelectionMarks`); `world.residency`'s selection line | `src/Puck.SdfVm` |
| Show a world from far away without holding it (a planet from its moon, a neighbour across a seam) | The world's far product (`SdfFarProduct`: read from the mesh store under a name of its static draws' shapes, placements and materials, and derived by `SdfMeshCluster` and `SdfMeshChunks.Bake` from a settled residency's static draws only where the store holds none; its log line says `stored` or `derived`), drawn by a sky `view` layer with `farProduct: true` through `WorldFarProductEmitter`; products are published and judged by document version in `WorldScreenBinder.Device.Far.cs` | `src/Puck.SdfVm`, `src/Puck.World.Presentation`; [decision](../../../../docs/decisions/rendering.md#a-far-viewer-draws-a-worlds-far-product) |
| Let one residency serve viewers of several disclosures (a window whose session is withheld some placements), or keep a draw out of every view but one audience's | A draw's audience tag (`SdfMeshDraw.Audience`, from its rigid copy's `SdfMeshInstance.Audience`, staged at `SdfMeshRecord.AudienceShift`) and a view's audience (`SdfViewSnapshot.Audience`), filtered in the selection kernel from the controls `SdfMeshOcclusion.Stage` writes (its audience argument has no default; a window, mirror or portal seen through a home view takes that view's audience, and cascades select their own viewers' draws only while every view is theirs, `SdfMeshAudience.NeutralOnly` otherwise); a tagged draw is never static, so the far product, the irradiance volume and the distant map hold none. The World's side: `WorldSceneProof.SharesContent`, `WorldPlacementAudiences.Varies`, `WorldAudienceOverlay`, `WorldRigidAssets.AudienceRefusal` | `src/Puck.SdfVm.Model/SdfMeshAudience.cs`, `src/Puck.World.Presentation/WorldScreenBinder.Device.Session.cs`; [decision 10](../../../../docs/plans/streaming-and-memory.md#decision-10-a-world-is-resident-once-and-an-instance-is-an-overlay-on-it) |
| Cut a run of slots behind a front that sweeps its real surface, with an emissive edge (a form dissolving or materializing) | The form bands: `SdfFormBand` in `SdfFrameContent.FormBands` (from each emitter's `ISdfSceneEmitter.FormBands`), packed into the frame's sampled table (`SdfFrameSampled`'s header and band words, `SdfWorldTables.PackFormBands`, whose draw rows `PackFormBandRows` names after staging), read by `frame/sdf-form-band.hlsli`: the raster's cut (`sdfMeshFormBandClip`, opaque and glass fragments), the views pass's edge (`sdfMeshFormBandEdge`). A band covers a run of slots, or the draws one displacement moves (`SdfFormBand.Displacement`: a net's sheet, whose static draws ride no slot), found for a draw through one door (`sdfMeshFormBand`); a front is a plane along its axis or a sphere about its origin (`SdfFormBand.Radial`). One front formula (`sdfFormBandAhead`) serves the cut, the edge and the motes; shadow passes do not cut | `src/Puck.SdfVm`, `src/Puck.SdfVm/Assets/Shaders/Sdf/frame/sdf-form-band.hlsli` |
| Fly many small glowing points (motes) without storing them | The mote pass (`SdfKernel.Motes`, `passes/sdf-motes.comp.hlsl`): one invocation a mote of the frame's form bands, its surface point on a band's draw rows through the mesh door and its path closed forms of its seed and the band's time (PCG3D), splatted with integer atomics into the composite recorder's half-extent mote light (`SdfWorldPackage.MoteLightWritten`, `frame/sdf-mote-light.hlsli`), which the composite adds before the exposure; `SdfSkyRecorder` owns, clears and dispatches it only while a mote flies (`SdfWorldTables.FormMoteTotal`) | `src/Puck.SdfVm/SdfSkyRecorder.cs`, `passes/sdf-motes.comp.hlsl` |
| Keep drawing a body's current look until every group of its requested successor lands | The forms: `SdfMeshForm`, `SdfFrame.MeshForms`, the bake's dormant and held forms behind `DressedCopiesOf` (`SdfMeshPathBake.Forms.cs`), the stamp pool's hand-over (`WorldCreationInstances.Forms.cs`); `world.residency`'s `forms` counts | `src/Puck.SdfVm`, `src/Puck.World.Client`; [mesh bake](mesh-bake.md#the-mesh-region) |
| Show something where a group's detail has not landed or was refused | The group's floor: planned first on an arrival in view (`SdfMeshDemand.Sees`; one out of view bakes its detail directly, behind the groups in view), kept while detail draws, evicted to on refusal (`SdfMeshPathBake.Floor.cs`, `Group.KeptFloor`); `world.residency`'s floor line | [mesh bake](mesh-bake.md#groups-poses-and-materials) |
| Name a backend's compiled-kernel extension, or its target from an extension or some bytecode | `ShaderBytecode.FileExtension` (the extension), `ShaderTargets` (`Of` a backend or bytecode, `FileExtension` and `DeployedPath` of a `ShaderTarget`); never a `.dxil`/`.spv` ternary or string compare. A kernel-loading API (`SdfKernelSet.Load`, `SdfWorldPipelineCatalog.LoadDeployed`, `GpuRegionCopyPass`, `SdfMeshRasterPass`) takes a `ShaderTarget`, never an extension string | `src/Puck.Abstractions/Gpu/Shaders`, `src/Puck.Shaders.Model/Compiler/ShaderTarget.cs` |
| Place several images into rects of one output in one pass, or let a package pass leave trailing inputs unbound | `RenderGraphPackageCatalog.PlaceViews` (the `place` kernel's body, `place.hlsli`, over up to `PlaceSourceCount` sources, recorded by `PlacePackage`, each source placed by its version's name through `IRenderGraphPlacements`), which `WorldRootGraph` places every view and pane through; `RenderGraphPackage.OptionalInputs` | `src/Puck.Shaders/Graph/PlacePackage.cs`, `src/Puck.Shaders.Model/Graph/RenderGraphPackages.cs`; [shaders reference](../../../../docs/reference/shaders.md#the-default-root-graph) |
| Build a render-graph package's one cached pass pipeline and recover it in `Create` | `PassPipelineBuild.AcquireAsync` and `Of` | `src/Puck.Shaders/Graph` |
| Let a package recorder record on a job-pool worker, or change state outside its instance before it does | `IRenderGraphPackageRecorder.PrepareRecord` (frame thread, before the wave forks) and `RecordingDomain` (what recordings that must share a thread name: an SDF view's residency through `SdfViewRecorder`), grouped by `RenderGraphRuntime.RecordWave` | `src/Puck.Shaders/Graph/RenderGraphRuntime.Waves.cs`; [runtime contracts](runtime-contracts.md#1-image-lifetime-is-leased-per-image-and-per-reader) |
| Spread one node's passes across command lists recorded on several threads | `IRenderGraphPackageEmitter` (`Decide` in pass order, `Emit` on a lane), the node's walk and lanes (`ShaderPipelineRenderNode.RecordPasses`, `EmitLane`, `FrameSlot.Lists`), the wave's emission fork (`RenderGraphRuntime.EmitWave`), lane counts (`GpuWorkLedger.EnterLane`) | `src/Puck.Shaders/ShaderPipelineRenderNode.Emission.cs`; [runtime contracts](runtime-contracts.md#1-image-lifetime-is-leased-per-image-and-per-reader) |
| Keep a graph replacement from holding two whole graphs, or decide whether the budget may refuse it | `ShaderPipelineRenderNode.CarriedStoragesOf` (the one door a replacement takes over the installed graph's storage through, matched against the instances' own extents and sizes), `ReplacementGivesWay` (a graph whose counts moved cannot render, so its replacement is the instance's least and only a cap refuses it), `InstancesOf` (history only compute touches keeps two instances); `pipeline.inspect <instance>` reads the result | `src/Puck.Shaders`; [memory budget](../../../../docs/reference/shaders.md#memory-budget) |
| Read a presented surface back to CPU pixels in a backend's presenter | `PresentationCapture` | `src/Puck.Shaders` |
| Size a bake lattice over a box at a cell, or find a sample's point | `SdfMeshLattice` (`Dims`, `Over`, `PointOf`) | `src/Puck.SdfVm` |
| Read a slot's pose the way the bake does (unset orientation is the identity), or carry a part's or group's box through one | `SdfMeshGeometryBuilder.PoseOf`, `SdfMeshBox.OfPart` (a part in its group's frame) and `SdfMeshBox.Carried` (a slot-frame box to world); never an inline `Orientation == default` test | `src/Puck.SdfVm` |
| Pack or unpack an octahedral normal as signed-normalized N-bit fields | `SdfOctahedral.PackSigned`/`UnpackSigned`/`SignedScale`; in HLSL the 16:16 word's one decoder `sdfOctUnpackSigned16` (`field/sdf-octahedral.hlsli`), which the visibility record and a mesh vertex share | `src/Puck.SignedDistance/Illumination` |
| Code or decode a mesh vertex (its position on its mesh's grid, its normal), or write a vertex section | `SdfMeshVertexGrid` (`SdfMesh.VertexGrid`, `Conform`, `WriteVertex`, `WriteHeader`); in HLSL `sdfMeshVertexPosition` and `sdfMeshVertexNormal` (`frame/sdf-mesh-words.hlsli`); never read a vertex's words by hand | `src/Puck.SdfVm.Model`, `src/Puck.SdfVm` |
| Hold a colour of light in one word, or a non-negative value (a distance, an inverse distance) in a field narrower than a half float | `puckPackSharedExponent` (`Shared/shared-exponent.hlsli`), `puckHalfCode`/`puckHalfDecode` (`Shared/half-code.hlsli`, a half's top bits, order-preserving) | `src/Puck.Shaders/Assets/Shaders/Shared` |
| Divide by a fixed divisor, mix or hash packed keys, or compare keys, inside bake or presentation code | not rendering: the `Puck.Maths` primitives, which `maths-usage`'s Choose table lists | [`maths-usage`](../../maths-usage/SKILL.md#choose); `puck scan --only duplicates --against <base>` before landing |

## Which dispatch owns the code

A view is a chain of separate dispatches: `mesh` (graphics, in two occlusion
phases with the occlusion kernel between them, `SdfMeshOcclusion`) → `pyramid` (the ambient occlusion's
depth pyramid from the mesh target) → `surface` (each pixel's visibility record from the mesh
target: normal, screen-space AO, the world's shared cascades' soft shadows into K;
`passes/sdf-surface-stage.hlsli`) → `views-probes` (the irradiance volume's
gather once a cell, `passes/sdf-views-probes.hlsli`) → `views-reflections` (temporal views only,
the screen-space reflections) → `views` (materials and lighting) →
`resolve` (reduced or temporal views) → `sky` → `composite`. A view of a
program with a glass shape (`SdfProgram.HasGlass`) inserts `glass-clear` →
`glass` (graphics with no attachment, the glass draws alone) → `glass-tiles` →
`glass-probes` → `glass-shade` after `views` (`SdfWorldPackage.WithGlass`), each
costing the 8 by 8 tiles the glass raster wrote in, and every later reader of the
lit image reads the glass image (the glass pool's slot of the pixel's tile) where
the glass tiles show a pixel's tile (`frame/sdf-glass-tiles.hlsli`). A view of a frame that runs authored programs inserts
`views-filter` → `views-bins` before `views`, which then shades in bins
(`SdfWorldPackage.WithBins`, [authored shading](authored-shading.md#per-program-views-and-glass-kernels)). The surface pass
runs a 16×16 shared-tile stage (`SdfWorldPackage.SurfaceTileEdge`,
`passes/sdf-world-surface.comp.hlsl`), while `views` and `views-filter` share
`passes/sdf-pixel-entry.hlsli`; all three share `passes/sdf-pixel-pass.hlsli`
and call no field query. The table in
[kernels](kernels.md#the-frame) says what each writes.

The mesh bake's kernels (`sdf-mesh-bake-mask`, and the three samplers that share
`passes/sdf-mesh-bake-stage.hlsli`: `sdf-mesh-bake` for values,
`sdf-mesh-bake-gradient` for gradients and `sdf-mesh-bake-surface` for a surface lattice's edge-root searches, whose
state it holds in groupshared memory across each walk so the walk keeps the gradient kernel's registers, each one
`mapCore` call site) are no pass of a view: they run as the residency's
background GPU work (`SdfGpuWork`, its bake client `SdfMeshBakeGpuWork`), a
ring of slots each submitted on its own fence and refilled when a slot's job
completes and its readback is released, stepped on the frame thread at the top
of each frame, after each upload, and inside the host's wait between frames
(`HostWaits.Pace`), which a job's fence, a client's offer and the budget's
next credit end early. A job binds the latest upload's World set
with its own point table and runs only while the tables' uploaded program is
the bake's (`SdfWorldTables.BindsBackgroundWork`, `BackgroundProgram`).
`world.gpu-timing` does not see it; the bake's done line carries its
`gpu-work=[…]` counts, each job's GPU time measured by its own timestamps.

- **AO and soft shadows are estimated in the surface pass and filtered in
  views.** The estimates (`sdfMeshAmbient`, `sdfMeshShadowFilter` and their shared
  4×4 tap pattern `sdfMeshPattern`, `passes/sdf-surface-stage.hlsli`, configured by
  `SdfSurfaceQuality` in `passGroup.surfaceQuality`) are the
  surface pass's, written into the visibility record; views only averages them
  over a 4×4 window (`sdfViewsFilter`, `passes/sdf-views-filter.hlsli`) before
  shading. A wrong occlusion or shadow value (a dark band, a missing crease,
  acne) is the estimate's, so an edit to the views lighting code changes
  nothing; the window and the pattern's tile are a pair. A side is queried
  wherever the light's diffuse response is non-zero, which for a wrapped
  material reaches past the terminator to `n·l > -wrap` (`sdfMaterialShadowDemand`);
  such a side reads the cascade's exit layer (below), or the wrap would shadow
  itself away in the open. A side the response does not reach is never queried: its slot holds `SDF_SHADOW_UNQUERIED`
  (`frame/sdf-shadow-visibility.hlsli`), which decodes as fully visible, and
  the window's shadow average takes only queried pixels (`sdfShadowQueried`).
  An unmeasured slot averaged in lights a one-pixel line along every
  terminator and rounded edge the cascades shadow (indoors, a cosine just
  above zero under the 100 klx sun), and no debug view shows it, since
  `shadow` shows the visibility without its cosine. The average also leaves out neighbours whose normal
  turns away, so a crease's two lit faces keep their own shadows. A sunlit spot on a wall's top under a slab is the
  filter's (`sdfMeshShadowSearchTap`): a blocker counts whole only inside the
  light's cone over the point, and the penumbra is the in-cone blockers' harmonic
  mean gap times the light's slope, each tap's 2x2 texels weighed by their bilinear
  shares, so the estimate leans to the nearest blocker and moves continuously as the
  receiver does; the nearest single texel jumps from texel to texel and draws the
  lattice into a wide penumbra's edge. The slope clearance that keeps a grazing receiver off its own surface grows as `1 / |n·l|`, so the
  depth a tap clears is capped (`sdfMeshShadowCleared`); thin lit or violet bands along every silhouette in
  `world.debug-view shadow` under a roof are that cap failing, a grazing receiver clearing the roof. `world.debug-view ao` shows the filtered occlusion and `world.debug-view shadow` the key light's
  answer as its walk reads it (`sdfDebugKeyShadow`: grey facing the light, amber where the probes answer, violet on a
  queried side past the terminator, dark blue unqueried), and `world.ao` toggles the occlusion live. The shadow view
  runs the probe lookup (`sdfViewsProbesWanted`) and the occlusion filter, since the probes' answer it shows reads
  both; a view mode that reads the probes without asking for the lookup reads another frame's slots. Judge a lit wall
  only by grey: a wall's own room face reads visible through the exit layer whenever the sun is behind it.
- **A shadow edge is never sharper than the reconstruction of a texel.** A penumbra the map
  cannot hold (the sun's softness under the near entry's texel, about 1.8 cm at the default
  16 m reach and 2048 texels) is filtered by the texel-limited spline
  (`sdfMeshShadowSplineTap`: the cubic B-spline, `puckCubicBSplineWeights`, over the 4x4 texels
  about the receiver, four gathers), which `sdfMeshShadowFilter` blends into the rotated
  spiral of bilinear taps between one and two texels of radius. A bilinear read of binary
  texel tests, at a filter of a texel or less, draws the lattice as a staircase along every
  sharp edge. A Filter-class receiver whose search met no blocker is filtered at the contact
  width, never answered lit: a sparse search proves no edge absent, and a lit answer
  narrower than the filter cuts its ramp off on the texel lattice.
- **A cascade has two layers.** Each cascade pass draws its depth (every face,
  `SdfMeshRasterPass.ShadowDescription`) and its exit layer (faces toward the
  light culled, `SdfMeshRasterPass.ShadowExitKey`) into its two outputs. A triangle the
  surface pass sees turned from the light compares against the exit layer, so
  its own body lets a wrapped material's light through while any other solid in
  front shadows it; one facing the light keeps the depth, which holds no wall's
  far face to leak light along the wall's foot. Winding says where light leaves
  only for a draw that encloses a solid (`SdfMeshDraw.EnclosesSolid`); any other
  draw (an open authored sheet, a portal-clipped body, a mirrored draw) enters
  the exit layer whole, through the depth's cull-none pipeline, so it still
  shadows a wrapped side behind it. A receiver turned from the light offsets
  straight toward the light: an offset along its reversed face normal reaches
  `1 / (n·l)` times as far and passes a near blocker. A pipeline description field
  that changes the pipeline must enter `GpuPassPipelineKey`: the cache shares one
  pipeline per key, so a lease differing only in an unkeyed field silently gets
  the other's pipeline (the exit layer then holds the depth's faces).
- **Every raster pass culls draws by a host box** (`SdfMeshBox`, `SdfMeshCull`,
  tested by `frame/sdf-mesh-selection.hlsli` through `SdfMeshOcclusion`): a
  view's frustum, a
  cascade's light box and the receivers it shadows. A box is the mesh's
  position bounds through the draw's matrix and carry, so a draw whose vertex
  stage moves vertices any other way (members' slots, a displacement) must have
  no box (`SdfMeshBox.TryOf` returns false) or it vanishes while visible. A
  missing object that `world.cull off` brings back is the cull's;
  `gpu.vertices` in `world.counters gpu` counts what each pass draws. The same
  box chooses each kept draw's level of detail (`SdfMeshDetail`): the view's by
  its error in display pixels over the box's nearest depth, with the 1.1-pixel
  band kept per draw in the GPU state, a cascade's by its texel. The residency
  uploads bounds and level metadata once
  in each changed mesh record. A draw riding its frame slot (`SdfMeshDraw.RidesSlot`:
  every draw with a frame slot, whose matrix is the slot's pose at its scale)
  keeps its scale as its pose and its box in the slot's frame
  (`SdfMeshRecord.SlotBoxFlag`); the kernels pose it from the slot's row
  (`sdfMeshPoseOf`) and derive its world box the same way (`sdfSelectionBox`), so
  a body that moves rewrites its slot's row and no record. The host judges it by
  `SdfMeshBox.Ridden`, the box's twin, held per row as last judged
  (`SdfWorldTables.RowSelection`) and moved as its slot moves (`CollectMovedSlots`, `DecideMotionSlot`).
  A moving draw riding its slot (`SdfMeshDraw.PlacedBySlot`) keeps its scale and
  no pose: every CPU reader places it through one door, `SdfMeshDraw.PlacementIn`
  (the frame's transform rows), and `SdfMeshDraw.FixedPlacement`, which a static
  scene reads, refuses it. Such a draw compares equal wherever its slot moves, so a
  body that only moved writes no draw and no row (`SdfMeshDresserSlotLawTests`);
  a moving rigid copy's pose moves no `SdfMeshInstance.Revision` either. A cut
  of a rider's pose history (`SdfMeshObservation.PoseCut`) reseats its slot's
  previous row (`ReseatRiddenSlot`). Every raster pass uploads 224 bytes of controls
  and records one counted indirect draw per phase. A draw with no
  box draws its merged mesh, so a skinned body never coarsens. A shape that
  changes when `world.detail 0` is set is the level's.
- **The mesh pass also culls by occlusion** (`SdfMeshOcclusion`,
  `passes/sdf-mesh-occlusion.comp.hlsl`, the default `world.cull occlusion`):
  phase one draws the previous frame's visible set through a counted indirect
  draw (`IGpuRecorder.DrawIndirectCount`), the kernel builds a farthest-depth
  pyramid from the target's fourth channel (forward depth) and tests every kept
  box, phase two draws the newly visible over phase one's target and depth. The
  recorder moves the mesh target between the phases itself and returns it in
  its attachment layout. The early occlusion dispatch binds a sampled filler;
  only the late set binds the target after its transition. Vulkan requires the
  descriptor's image layout even when the selected kernel branch never samples
  it, and rewriting one shared set changes both recorded dispatches.
  Draws a kernel issues are counted on the GPU past the
  counter rows (`GpuKernelCounters.DrawnWords`), so `gpu.draws` and
  `gpu.vertices` include them. Cascade selection emits entry and exactly one
  exit command per kept opaque draw: solid exits use front-face culling, thin/clipped
  exits the unculled pipeline. Glass emits once in its extinction phase.
  Count those emitted commands, without another
  selection or history write. Count entry and exit with separate wave reductions:
  64 lanes of a maximum mesh's vertices fit a uint sum, twice that does not;
  `puckAddWork` carries each addition into the 64-bit accumulator.
  `CountingRecorder.DrawIndirectCount` counts the API call,
  not its unknown draw/vertex totals. An object `world.cull frustum` brings back is the
  occlusion's. The identity is a root-constant argument on Direct3D 12 at every
  execute-indirect tier (`DirectXPipelineLayout.DrawSignature`); tier 1.1's incrementing
  constant gained nothing on the shadow passes and drew more vertices. Vulkan reads it
  from the
  argument buffer through its pushed word base plus `DrawIndex`
  (`sdfMeshRasterIdentity`); first instance stays zero. When
  `VulkanGpuRecorder.CanDrawIndirectCount` is false, the recorder issues those same initialized
  slots in one fixed `vkCmdDrawIndexedIndirect` when multi-draw is available; otherwise
  it advances the word base for each individual slot, including empty rejected slots;
  no raster CPU cull or level path remains. Keep command-to-vertex read barriers and
  preserve level state when buffers grow. Compute binds the read-only command
  alias to the dummy, while raster binds its real command buffer; binding it
  alongside the compute writer would demand conflicting resource states.
  `SdfMeshCull.Keeps` remains a live host query: `WorldCreationInstances.Rates.Shown`
  uses it to keep an off-camera body's pose updating when its shadow is visible.
  It does not select raster arguments. Include that downstream World consumer
  when checking references; the SdfVm test project's dependency closure alone
  cannot establish that a helper is unused.
- **Reprojection interpolates displacement.** `sdfPreviousPoint` in
  `frame/sdf-reprojection.hlsli` adds the triangle's weighted vertex movements
  to the current hit. Unchanged vertices return that hit exactly before any
  barycentric calculation: a long, thin triangle's float Gram determinant can
  cancel to zero, and rebuilding a second world position can invent motion on
  a still surface. `SdfReprojectionDeviceLawTests` includes this thin-triangle
  witness on both backends. Check the static `motion` view when history fails
  to accumulate; unchanged geometry must show valid, zero object motion.
- **A receiver's depth belongs to the output ray.** Different jittered rays
  hitting one grazing plane can have very different ray distances. Project each
  tap's tangent plane onto the output pixel's unjittered ray before storing or
  validating its receiver depth (`sdfHistoryReceiverDistance`). Identity and the
  relative depth tolerance stay unchanged. The reprojection device witness
  maps two samples at distances 64 and 32 onto the same receiver depth 128.
- **Stationary reconstruction keeps a complete jitter window.** The resolve's
  stationary window retains each phase's color over its coverage (a
  shared-exponent word in the window) and its coverage (a nibble of the history
  surface's phases word, `frame/sdf-history-surface.hlsli`, which also says which
  phases the window holds); phases weigh an eighth each, the mean's coverage is
  the codes summed and its color the phases' coverage times color, so the two
  agree exactly. Transport is not windowed: an output pixel's transport is its
  shown coverage times the nearest-depth tap's air, or the window's held air
  word where this phase hits nothing. The history color is what the pixel
  shows, and the composite reads it as the lit image (`TemporalFragment` has no
  output-extent `lit`), so a pixel the history color stores is the picture.
  It is one retained buffer the resolve updates in place (a mutable input of the
  fragment's own, `SdfWorldPackage.HistoryWindowWritten`), not two-copy history:
  every access to it goes through `sdfHistoryWindowWord`, which takes the
  invocation's own id, and a pixel keeps its window only while its history comes
  from its own pixel (`historyPixel == pixelIndex` in `stationary`). Reading a
  window at a reprojected position would read words another invocation of the
  same dispatch is writing; a moved pixel restarts its window instead. The graph
  admits such a buffer only when the updater's one mutable input is the only
  reference any pass makes to it (`ShaderPipelineCompiler.UpdatesInPlace`), so a
  second reader of the window is refused; a graph replacement keeps the window
  and the two history rings together or restarts all three
  (`ShaderPipelineRenderNode.PreserveCarriedStorages`).
  Replacing one phase and summing in fixed order removes periodic newest-phase
  bias and keeps samples the current neighborhood misses. A complete window is
  summed in full only once a period, on its 8 by 8 group's turn; on the other
  frames it keeps its mean and replaces the one phase's term in it (the
  replacing branch of `sdfResolveTemporal`). That branch rests on two things
  a change to the resolve must keep: a complete stored phases word means the
  frame before stored the window's mean at this pixel (the history color, since
  a complete window shows its mean and a picture that is not finite stores an
  empty phases word); and the turn is uniform over a group, since a turn chosen
  by pixel puts a summing lane in nearly every wave and saves nothing. Moving and reactive
  pixels use the clipped resolve while their window fills. A stationary window
  keeps its validated receiver while the footprint still sees it; choosing a
  new thin adjoining face each phase can reject the window on the next phase.
  The window describes an output footprint, which can sample different receiver
  identities on opposite jitter phases at a static silhouette. If ordinary
  receiver validation rejects it, retain the bounded window only after proving
  the unjittered camera is exactly unchanged, every tap is nonreactive, each
  visible tap's previous point equals its current point, and the receiver the
  history surface names there has not moved (`sdfHistoryReceiverStill`): still
  taps say nothing of a body that stood over the pixel long enough to fill its
  window and then left, which the window would show as a fading copy of the body.
  This extra motion check runs only for rejected footprints. A displaced camera
  keeps ordinary receiver rejection; a stationary current receiver alone does not
  prove no disocclusion.
  The package owns
  `TemporalPeriod`, `HistorySurfaceWords`, `HistoryCoverageSteps` and
  `HistoryWindowWords`; the generator carries them into HLSL. A layout change
  needs a host with the matching history allocation before loading its kernels.
  Account for this output-sized history in GPU memory: the surface and the color
  in two copies, the window in one. Keep the surface and window planar, every
  access through `sdfHistoryWord`: interleaved, a pixel's words put each lane of
  each access on its own sector and held the resolve at L2 bandwidth. A complete
  window shows its own mean, so only an incomplete one reads the reprojected
  Catmull-Rom history. Coverage is exact by construction (an integer sum of
  codes), so full coverage stays one; never move it into a half-float running
  mean, where a rounded value just below one becomes 0.9995 and invents a
  background share on an opaque surface. The analytic resolve device witness
  checks full coverage.
- **Coincident exposed faces cannot accumulate a stable receiver.** Check
  `world.debug-view material-id` when a static patch changes identity or never
  completes its phase window. Separate meshes sharing an exposed plane can
  alternate winners as jitter or a refresh changes rasterization. Fix the
  authored overlap, rather than weakening receiver rejection. A slab owns its
  horizontal finish; a wall or lintel meeting it ends at the slab's underside.
- **A form band is the frame's, keyed by slot.** The frame's sampled table opens with
  `SdfFrameSampled.TableHeaderWords` words (band count, band base, mote total), so a
  displacement handle's word sits past them (`sdfMeshDisplacementEntry`); a new reader of a
  handle adds the header. The bands are sorted by first slot and searched by the draw's frame
  slot (`sdfFormBandOf`), so a run is a contiguous slot range and runs never overlap; a draw with
  no frame slot (a net's displaced draw, a static placement) carries no band and lends a band no
  mote rows. `SdfFormBandSide.Whole` cuts nothing: the edge glows either side of the front and the
  motes leave where it crosses (a shell flaring, a strand parting). Mote work is one invocation a
  mote of the frame's live bands, culled after its position is known, so it scales with the motes
  asked for, not with what is seen. A band
  change moves the frame-sampled revision, a geometry value, so every pass of a view renders
  while a form changes. A form playing its leave stays drawn by the bake through
  `SdfMeshFormRange.Lingers` ([mesh bake](mesh-bake.md#the-mesh-region)).
- **A seat's character fade is view-local.** `SdfViewSnapshot.StampFade` supplies
  a transform-slot range and opacity through `SdfFrameBlock`; the mesh and glass
  fragments call `frame/sdf-stamp-fade.hlsli` before writing depth or glass sums.
  Keep view-only offsets in `SdfFrameBlock`, separate from the bake-only
  `SdfMeshBakeBlock` initializer, so view edits do not invalidate meshes.
  Keep the opaque fragment free of `earlydepthstencil`: discarded pixels must
  reveal the room. Shadow passes and independently filmed mirror/portal views
  receive no fade. Vulkan requires `shaderDemoteToHelperInvocation` at device
  creation and capability 5379 in `VulkanShaderCapabilities`; `clip` compiles to
  that feature even when the live opacity is one.
- **A view can pose one stamp its own way.** `SdfViewSnapshot.PoseOverlay`
  (`SdfPoseOverlay`: first slot, slot count, first overlay row) makes that view
  read a stamp's dynamic-transform slots from other rows of the same table: the
  pass block's `poseOverlay`, applied by `sdfViewPoseSlot` (`frame/sdf-mesh.hlsli`)
  to every skin member read (`sdfMeshSkinSlotsOf`), to the frame slot a draw rides
  (`sdfMeshPoseOf`, `sdfMeshPreviousPoseOf`, so the view poses the draw from the
  overlay row), and to a hit's shading frame
  (`sdfMeshHitFrameSlot`, `sdfMeshSurfaceNormal`). The residency's upload poses a
  posed draw's vertices once a distinct overlay (`SdfPoseOverlay.SetOf`), and the
  pass block's `poseOverlay.w` names the set the view reads. Only a seat's own view carries
  one, for its guess layer (`WorldCreationInstances.GuessOverlay`); a new reader of
  a mesh vertex's or a hit's slot goes through `sdfViewPoseSlot`, or that view draws
  the shared pose there. A light anchored to a slot, a mirror's or portal's own
  view and the host's anchors read the shared rows. The GPU culls a rigid draw by
  the box its view poses it at (`sdfSelectionBox`); the motion scopes judge it by
  its shared pose's box, and an overlay row that moves meets that view's scopes
  whole.
- **Every light answers through one interface,** `shade/sdf-light.hlsli`; a new
  light kind is a branch there and nowhere else. The lights table is the one
  light list: the frame's lights, then a face light (`SdfLightKind.Face`) at
  `SdfWorldTables.FaceLightBase` plus the slot for every resident screen slot,
  a screen and an emitter face alike (`SdfWorldTables.Lights`, packed by
  `PackFaceLights` after the screens' slots and ranges settle); the host spatial
  grid (`SdfLightGrid`), the view's selected count (`SelectedLightCountOf`), the
  pass block's counts (`lightCount`, `frameLightCount`) and the irradiance
  volume's traced lights all read that one `SdfLights`. No screen mask or second
  walk exists: never add one. Views and glass visit lights through one list
  (`SdfLightList`, `sdfLightListAt`), so a light left out of a cluster's or
  tile's list costs no iteration. Glass walks each 8×8 glass tile's reaching lights below
  `passGroup.frameLightCount` (leaving face lights out, since a pane over a
  screen stands inside the face's whole range; `sdfGlassTileLights`, over the
  owned glass pixels' ray intervals); views walks each depth-split 8×8 cluster's list
  (`sdfViewsTileLights`, `passes/sdf-views-lights.hlsli`): from the global prefix
  and the cells of `sdfLightGrid` its near and far depth boxes meet, the lights
  whose range sphere (and spot cone, or a face's half space in front of it)
  meets each cluster's box and whose bound there reaches the
  cutoff (`sdfLightReachesBox`, `frame/sdf-lights.hlsli`, which the probe
  lookup's slots also judge their lights by, with a floor of zero; a face's
  bound reads its reduced luminance through `sdfFaceLight` and its own cosine
  toward the box). The cutoff is `sdfLightCutoffNits`: the view's share of
  display white or a floor of `SdfPhotometry.ReceivedShare` of the indirect light
  the surface receives, whichever is greater. A pixel fades by its own floor
  (`sdfLightReceivedFloor`, `SdfShadeSurface.lightFloor`, from the indirect light
  it reads before the walk); a tile tests by a floor no greater than any of its
  pixels' (the least received cube luminance of the cells they blend,
  `sdfViewsCellLeastReceived`, `sdfViewsPixelLeastReceived`), so a new reader
  that changes what a pixel's indirect reads, or a floor term a tile cannot bound
  (an occlusion, a material's receive), breaks the tile's guarantee; glass and
  the probe lookup take a floor of zero. Of the lights the volume traces
  (`sdfLightTraces`: a static point, spot, line or face light) only those the
  probes about some shaded pixel of the tile leave visible enter the list: a
  light every answering slot the tile's lit pixels blend lists as completely
  occluded is left out (`sdfViewsIntersectSlotZeroMask`, `sdfViewsTileOccludesTraced`). A cluster list
  may leave out only a light that adds nothing at the points its lanes shade,
  so a new light kind or reach (an authored falloff past `Param`, a face that
  lights behind itself) widens `SdfLightGrid` and the tile test in the same change, or tiles cut
  its light off. `SdfLightList` carries the analytic
  occluders' mask beside the list (`SdfOccluder`, `frame/sdf-occluders.hlsli`), culled by the same
  boxes once a cluster's list stands, the probes' answer included
  (`sdfOccluderReachesWalk`): its
  ambient adds nothing at or past its `Reach` from its centre
  (`sdfOccludersAmbient` multiplies by `sdfOccluderWindow`), and its shadow,
  which reaches as far as its light does, nothing outside the hull of the light
  and its bounding sphere grown by the penumbra (`sdfOccluderShadowsBox`, the
  host's `SdfLightSelection.ShadowMaySee`). A new occluder term, or a wider
  penumbra in `sdfOccludersShadow`, widens those tests and the view selection in
  the same change. An occluder takes from the ambient, indirect and environment terms and
  from a ranged light's visibility (a face's included) in
  `sdfLightInputs`, never from a directional's, and never from a body's own
  surfaces (`SdfOccluder.OwnSlot` against the surface's frame slot); a light
  whose segment passes a box occluder's bounding sphere by the widest penumbra or
  more skips its golden-section gap search (`sdfOccludersShadow`). The probe
  lookup resolves every listed occluded light's share in one walk over the
  corners (`sdfViewsProbesStoreSlot`), not a corner walk a light. A binned
  view's tile words hold two depth clusters' offsets, counts and occluder masks plus the mid-depth split (`SdfWorldPackage.ShadeTileClusterWords`,
  nine) and a shared pool of packed light indices (`sdfShadeLightPoolBase`) whose words the host fits to what
  the filter pass's tiles last asked for (`SdfShadeLightPool`, read back from the pool's cursor). A tile's run in the
  pool holds a light both its lists keep once: the near list's other lights, the shared ones, then the far list's
  other lights, so the near header names the run's first words and the far header its last, and each part ascends. The
  filter's recorder clears only each view's header; every other word is written before it is read
  (`SdfWorldPackage.ShadeTiles`). A tile stores both
  its lists or neither: one the pool has no room for marks its counts `SdfShadeTileUnpooled`, and its binned pixels
  walk the view's whole light table, so a pool too small for the frame slows tiles (the filter's `tiles-unpooled`
  row) and never drops their lights. The probes' half rests on one rule the light
  phase's door enforces: a traced light whose probe share is zero adds nothing,
  whatever the program (`SdfLightInputs.none` in the generated
  `sdfShadeLightPhase`, which also answers for a ranged light
  whose reach is zero, the view's cutoff included: `sdfLightCutoffFade`, the
  same rule `sdfLightReachesBox` bounds a tile's boxes by, so a change to one is
  a change to both), so a change that lets an unseen traced light add
  anything (a new response term, a door that skips the test) narrows
  `sdfViewsTileOccludesTraced` in the same change. The unsplit kernels decide a tile's two clusters in
  their own group (`sdfViewsTileLights`); a binned view's filter pass decides them and writes the cluster headers
  and packed pool entries into the shade bins (`sdfShadeTileLightsWord`), which the binned kernels read,
  so they hold no barrier and shade a pixel from its records alone. Beside the
  cluster headers it writes the tile's traced-light shares (`sdfShadeTileSharesWord`,
  `sdfViewsStoreTileShares`): for the first `SDF_SHADE_TILE_SHARED_LIGHTS`
  traced lights each cluster keeps, each cell's representative's share of the four
  by four cells the tile's pixels blend, which a binned pixel's walk reads in
  place of its slots' occluded-light list (`sdfViewsLightVisibility`, through the
  slots' cells `sdfViewsProbesAt` records); a pixel that reads an extra, and a
  light past those, read the slots. A change to a slot's light words or to
  which cells a pixel blends changes the tile's shares with it. A face's
  luminance reads zero for a slot that shows no bound source and is no emitter
  face (`sdfFaceLight`, the state row), since a source binds without moving the
  lighting a tile stands on. `SDF_VIEWS_OMIT_LIGHT_TILES` reads the
  tiles' saving. A slot reader issues all four slots' loads with no branch
  between them (`sdfViewsProbesAt` repeats an answering slot in a slot of no
  share): a branch on each slot's share ran the slots one after another wherever
  a wave's lanes blend different cells. The walk's cost is its visits', not its
  registers ([frame budget](../../../../docs/plans/frame-budget.md#where-the-time-goes)).
  The walks count their visits (`gpu.lights.visited`, and the face lights among
  them `gpu.lights.faces`, on `world.counters gpu pass sdf.world$views` and
  `$glass-shade`, through `puckCountLights`), while `sdf.world$views-filter`
  counts `lights-dropped` and `cluster-lights`. Index a vector at run time only
  through `puckComponent` (`Shared/component.hlsli`). A line (tube) light (`SdfLightKind.Line`, a world's
  `tube` light) is ranged like a point (`sdfLightRanged`, `SdfLight.IsRanged`):
  its record carries the midpoint in `Direction`, the half segment in
  `SpotAxis` and the radius in `SpotOffset`; it shades by the segment's vector
  irradiance (`sdfLineReach`) and a representative-point lobe
  (`sdfLineSpecular`), the tile test bounds it by the midpoint's distance less
  the half segment, and the irradiance volume traces it as a point at its
  midpoint carrying its whole intensity (`SdfMeshIrradiance`'s capture), so a
  long tube is a chain of segments cut where walls or slabs close it off.
  A bound display is a light of its own, a face light of the lights table
  (`SdfLight.Face`: centre, unit facing in `SpotAxis`, area over π in `Weight`,
  range in `Param`, slot in `SpotOffset`). An opening is not: its slot holds a
  record that lights nothing, and its light reaches the room only through the
  irradiance volume as an emitting patch (`SdfWorldTables.OpeningLights`; see
  [mesh GI](mesh-gi.md)). A display's colour is its face's mean
  luminance, which `passes/sdf-screen-emission.comp.hlsl` reduces from the
  picture on the GPU (`sdfFaceLight`), a static one is traced
  by the irradiance volume for its visibility alone (no bounce; its place joins
  the volume's local key, so a face coming or moving relights the probes'
  bits without starting an epoch, and a slot a new screen claims reads the
  previous holder's bits until they are relit), a carried one
  (`SetScreenSurface`) is untraced, and it shades as a Lambertian face of its area
  (`E = L·A·cos / (d² + A/π)`) windowed to zero at its range, so a screen
  lights what stands before it with what it shows. A world wanting a screen's
  glow on its surroundings declares a `screens` row, never a point light beside
  it, and a lamp's light stands at its fixture's glowing face in that face's
  colour (the gallery's `glowSpotPower`, `worlds/standard/architecture.puck`).
  An emitter face (`SdfScreenSurface.IsEmitter`, a box shape's `lightsAs: Face`,
  declared by `SdfProgramBuilder.EmitterFace` from a static stamp) is the same
  light with no picture: it holds a screen slot under an identity past every
  screen the residency binds (`SdfWorldResidency.BindScreens`,
  `SdfWorldTables.WriteDeclaredSurface`), its state row says
  `SdfScreenFace.Emitter` and carries its material, and the emission pass
  reduces a grid of the face's points through `sdfApplyPaints`
  (`shade/shade-paints.hlsli`, the paints' one implementation) times the
  material's emissive. The face's own material and paints shade as before.
  A face lights where its surface is drawn: a face declared in a mesh
  template's instances (`SdfScreenSurface.Instance`, a responding static row's
  template, which `WorldRigidAssets` emits at the prototype's origin) lights
  once for every copy that draws the template, carried by the copy's root
  matrix (`SdfWorldResidency`'s `CollectEmitterFaces`), and every resident
  emitter slot's rows are written from that list each settle, so a copy that
  moves or swaps templates moves its light. A face on a stamp that rides a slot
  (a body, an animated placement) declares none yet. An emitter face's material
  emits nothing into the irradiance volume (`SdfMeshIrradianceScene.Emits`),
  which every other emissive reaches as sampled patches ([mesh GI](mesh-gi.md)).
- **Cel shading is a style per material, not a whole-image filter, and the
  banding is a program.** The standard's `cel` shade program
  (`worlds/standard/shading.puck`) is the one implementation of the band; no
  kernel bands. Its specular disc scales and softens with coat-adjusted
  roughness, `softness` and per-pixel normal turn, and fades in cavities and
  contour-thin bevels so matte materials and soft fillets take no false band.
  A palette row's `styled` (`SdfMaterial.Styled`, material row 22) is
  the styled mark the engine keeps beside it, and nothing else.
  Every other material inherits the world's default (`render.styled`) through the
  pass block's `styleMode` (`SdfShadeStyle.Mode`), read by `sdfStyleEnabled` and
  `sdfStyleAuthored` (`shade/sdf-style.hlsli`). `world.styled off` writes a
  negative default mode, and `sdfShadeBinding` then marks a styled material's
  binding unstyled: `sdfShadeHas` reads its light, compose and ink phases as
  omitted while its surface phase (a terrain under cel) still runs.
  A program that omits the surface phase keeps the material's layers
  (`sdfShadeHas(binding, 0u)` in both stages; `SdfShadeProgram.Authors` on the
  CPU, which `SdfAppearance.ResolveShadeReads` reads). The program's result is
  scene light for the display pass's one `render.tone`; never expose or
  compress inside a material.
  Keep screen pictures, portal pictures, sky and self-emission out of both the
  banding and ink. The tuning belongs to the lighting cadence signature, never
  the bake closure.
- **Ink is a program's fourth phase over edges the view searches once.** The
  one edge search is in `passes/sdf-views-filter.hlsli` (`sdfViewsSearchEdges`
  seeds, `sdfViewsEdgesWord` measures): the filter pass of a binned view writes
  each pixel's edges as the filter record's third word, and an unsplit views
  kernel searches in its own group. Seeds lie between neighbouring pixels that
  jump (occlusion by signed tangent-plane crossing clearance
  `sdfViewsEdgeClearance` with convex silhouette cap `cosine / curvature`,
  crease, edge key, material) and live as bit masks a tile row and column in
  group memory. Each lane seeds a run of one column (`SDF_VIEWS_EDGE_SEED_ROWS`),
  reading every entry it holds once (`sdfViewsEdgeEntryAt`: its normal decoded
  and its ray built once), so a pair's clearance and crease test reuse them.
  No tile-wide bound skips the clearance exactly: it is at most
  `(Δt + t_far·|Δray|) / (footprint·t_near)`, whose second term is about one
  footprint, so the bound proves no occlusion only on surfaces nearly facing
  the camera. The search, the filter's window and the light lists take the
  tile's one group memory in turn (`passes/sdf-views-tile.hlsli`), each phase
  ending at a barrier after its last read, so a group holds the largest
  phase's words. Group memory bounds how many filter groups an SM keeps
  resident as tightly as the kernel's registers do, so a phase's new array
  goes in that memory's layout, never beside it. Shallow overhangs carry their footprint clearance in
  `edge.depthGap` (`sdfViewsEdgesPack`) and retain contact classes below full
  clearance so width tapers smoothly. A pixel's distance is a bit scan down its
  column and along each row it reaches, never across an occlusion or an object
  boundary. Every bound in the search is the reach (`SdfShadeOps.EdgeReach`,
  `SDF_EDGE_REACH`) and none is the tile's: a bound that reads the tile's edge
  draws a seam every eight pixels. The comparison reads the visibility record's
  depth, normal, curvature, material and edge key (`SdfMeshRecord.EdgeKeyWord`,
  `SdfMeshDraw.EdgeKey`, set by `SdfMeshDresser` through
  `SdfMeshObjectKeys.HeadOf(..., separateGroups: true)` while
  `SdfMeshRecord.ObjectKeyShift` keeps the whole object as one for field
  proximity), never a draw index, so a chunk seam has nothing to differ by. `sdfShadeInkPhase`
  (`SdfShadeHlsl`) is the one door the phase runs through, with the gate and
  the composition inside it. A view searches only while `inkEdges` is set
  (`SdfShadeReads.Edges` over the frame's programs), and the views rate widens
  its tile border to the reach in such a view (`sdf-views-rate.hlsli`). `line`
  is a keyword in HLSL: the channel's kernel variables are `linework`.
- **The frame shades luminance in nits, and each view's composite applies its
  exposure** (`SdfPhotometry`, `SdfViewExposures`, the pass block's `exposure`).
  A light record carries illuminance or intensity over π; emission, sky layers
  and displays are nits. A new constant meant as a display colour (an outline,
  a grid, a placeholder glass) is divided by `passGroup.exposure` or it vanishes
  outdoors and blows out indoors. A window's view and a sky layer's view publish
  nits under the authored window share of their exposure (`SdfViewSnapshot.Unexposed`,
  `SdfViewSnapshot.WindowAdaptation`, neutral 0, standard 0.75), and the opening applies the rest of the
  viewer's. A point or spot light's falloff is exactly zero at its range, each
  cluster shades only the lights from `SdfLightGrid` its depth box reaches (`SdfLightSelection`,
  `sdfViewsTileLights`), and a static one is occluded by the irradiance
  volume's nearest traced lights, read as each probe's occluded-light mask (`SdfLight.IsTraced`, `SdfMeshIrradianceProbe.TracedLights`, `SdfMeshProbeLightMasks`, `sdfMeshLightVisibility`): a
  fixture that lights through a slab is an anchored light or a volume that
  holds no probe there. `world.exposure` reads each view's EV, its image
  meter's reading, target and band state, and its camera sample's source. An
  automatic exposure meters the view's own composite output a few frames late
  (`SdfExposure.Meter`), so a debug view meters nothing and holds; pin the
  exposure for any before/after comparison. A view never assumes the open sky for
  its air: before its first camera sample its `airLight` is zero, so the fog and
  haze in-scatter no sky, and only then do surfaces no probe answers read the open
  sky. The camera sample lights the whole view at once (its air and every
  unanswered surface), so a reader takes only a whole answer: its corners read every
  written probe whatever epoch it was relit under, as the views do
  (`sdfMeshIrradianceWritten`), and across a cut a view keeps its last sample, as
  the exposure keeps its EV, until the device answers the cut, then eases to it; the
  frame thread's trace (`TrySampleCamera`'s `holding`) seeds only a view with no
  sample. `camera=none` or `held` names its `wait=`, and `air=` the share the
  composite applies ([mesh GI](mesh-gi.md)).
- **A view stores its light at a scale near its exposure** (the pass block's
  `lightScale`, `SdfPhotometry.StoredLightScale`, a power of two kept within
  `StoredLightBand` stops of the exposure), so a star's surface and the noon sky
  fit the same half-float images. The views pass multiplies the nits it writes
  into the lit image by `sdfStoredLightScale`, the glass pass divides it out as
  it reads the lit image and multiplies again as it writes the glass image (both
  stored, so a reader selects between them per tile with no rescale), the resolve
  works on stored values throughout, and the composite divides it out before the
  exposure; a debug image that is its own picture is stored unscaled. A new reader
  or writer of a view's lit image goes through `sdfStoredLightScale` or it reads
  the light thousands of times too dim or too bright. The temporal history holds
  one scale (`SdfTemporalEpoch.LightScale`), so a scale step restarts it.
  `world.exposure` prints each view's `stored=2^n`. The irradiance volume's
  shared-exponent cubes are not scaled and top out near 65,000 nits.
- **Temporal views can share shading in smooth interiors.** The device table's
  `viewsRate` chooses the coarsest spacing and classification tile. The resolve
  publishes smooth axes in the existing history surface. `sdfRateTile` checks
  that history against current geometry and ink and packs the agreed axes in the
  probe record. The views entry packs each cell's representatives into adjacent
  lanes and writes each pixel once. For the table fields and the four tile counts
  see [temporal reconstruction](../../../../docs/rendering/sdf/handbook/frame-rendering.md#temporal-reconstruction).
- **The irradiance volume is gathered in the probe lookup and read once per shading sample.** The
  probe lookup pass (`views-probes`) runs `sdfMeshProbesAt` at one representative
  pixel of each `SdfWorldPackage.ViewsProbeRate`-pixel cell (its first pixel, from
  the centre outward, that shades with the volume), at its geometric normal, and
  resolves each gather into a slot (`sdfViewsProbesStoreSlot`): everything a shading
  sample reads of the volume. It also writes every pixel's mix, one word: the pixel's
  shares of the representatives of the four cells about it, each cell's bilinear share
  weighed by how nearly the pixel lies on the representative's surface (`sdfProbeBlend`:
  off its tangent plane by no more than the normal bias, a cell's pixels, or what a
  smooth surface turns by between the two, and facing alike). A pixel none of the four
  serves joins one of its cell's extras, a gather taken at the first such pixel that
  the cell's later unserved pixels compatible with it share (`sdfViewsProbesCompatible`,
  at most `SdfViewsProbeExtras` a cell; a pixel past them blends by the bilinear
  shares alone). Views blends the slots its pixel's mix names (`sdfViewsProbesAt`) and
  holds no gather, so a blend never steps across a visibility edge the record shows, a
  surface reads the volume's light interpolated between cells rather than a cell's
  edge, and the shading kernels carry none of the gather's code. A change to which
  cells a pixel blends keeps the tile lights' rule: the tile's occlusion mask
  (`sdfViewsIntersectSlotZeroMask`) is intersected over the ring cells about the
  tile and the pixels' extras, so it leaves out only a light no pixel of the
  tile can see. Every view, a nested one included, first
  reuses its preceding render's gather for a receiver that passes the same tolerance
  against the receiver it was taken at (`passes/sdf-probe-history.hlsli`, the
  native fragment's `viewsProbeHistory` history buffer at the view's own extent,
  bound per recording by `SdfHistoryPorts`): reuse needs only the
  preceding render's camera and grid (`previousView`), never jitter, so a history
  resource does not make a fragment temporal (`SdfWorldPackage.IsTemporal` is the
  one test, by the resolve's history color). Only a complete gather is kept, and an
  entry stands under the volume's geometry serial and, past a window's move, only
  where `sdfProbeHistoryHolds` still holds its receiver
  (`SdfMeshIrradianceParameters.Geometry` and `Windows`, stepped in
  `SdfMeshIrradiance.Publish`; a new input a gather reads must step one of them).
  The geometry serial is unique to one publication of one volume in the process and
  never zero, so an entry validates itself whatever render wrote it: a pass that
  skips cells or draws nothing leaves entries still safe to read.
  `world.counters gpu pass sdf.world$views-probes counter texels` counts the gathers
  that ran. The lookup runs a group's gathers no history serves as one list, a
  gather a lane: in foliage many pixels gather, and inside the views kernel each warp
  holding one would pay a whole gather at views' occupancy. Records and history lie in
  planes, one word of every cell a plane (`sdfViewsProbeWord`), so a wave's
  accesses coalesce. A slot holds the gather's blended cubes (the light a surface
  receives and the radiance a reflection adds, a shared-exponent word a face, and the
  sky shares), its traced lights' agreement, and the lights its corners disagree on with
  each one's share; a views pixel reads its cubes along its shading normal and mirror
  direction (`sdfViewsIndirectSeen`, `sdfViewsReflectionShare`) and a traced light's
  visibility from the agreement and that list (`sdfViewsLightVisibility`). No views
  kernel includes a reader of a probe's corners: one pixel that read sixteen corners
  made its whole wave pay for them, and the gather's arrays set every kernel's
  registers, so a new thing views needs of the volume is a word the lookup resolves
  into the slot, never a corner read in views. A cell's representative's slot lies in
  the record's planes; an extra takes a slot from the pool that
  follows the planes in the same buffer (`sdfViewsProbePoolSlot`), whose count
  `SdfWorldPassRecorder` zeroes before the lookup's dispatch, and a group of cells the
  pool has no room for keeps no extra, its pixels reading their representatives'. The
  mixes follow the pool, a word a pixel (`sdfViewsProbeMixWord`).
  A slot lists at most `SdfViewsProbeListedLights` lights its corners disagree on and
  rounds the rest to seen or unseen. The gather
  supplies indirect light, reflections and traced static-light visibility. The glass lookup
  (`glass-probes`, `passes/sdf-glass-probes.comp.hlsl`) uses the same implementation
  (`passes/sdf-probe-lookup-stage.hlsli`) at the nearest glass interfaces, with records and
  history of its own in the glass pool (`SDF_VIEWS_PROBES_POOLED`: `sdfViewsProbeRecordAt`,
  `sdfViewsProbeMixWordAt`, `sdfProbeHistoryEntryAt` and `sdfProbeHistoryPreviousAt` number a
  cell by its tile's slot, and a pooled kernel has no full-grid numbering to call), a group for
  each block of tiles the glass covers. It gathers at the surface's own normal before flow or programs tilt it;
  shading reads the resolved slots along its shading normal. Far interfaces and a medium
  containing the camera still gather at their own receivers. The lookup skips with the glass
  raster when `GlassSeen` is false, preserving history without reading stale hits.
  `passes/sdf-views-split.hlsli` holds the
  views pass's compile-out switches for reading each part's share of
  `sdf.world$views` with a reload; a reload re-specializes the authored shading
  programs independently; read `world.shaders.status` for `specialized=` equal
  to `programs=` before reading a views timing.
  Each probe publishes its own measured cubes, without neighbour filtering.
  Visibility uses a 12×12 octahedral first-hit surface map, one bounded ray
  per texel. Each word packs ray distance and two signed normal bytes;
  negative distance marks a measured miss. Four reflected angular taps reconstruct compatible surface patches before
  testing signed receiver gaps and blocked coverage. Radial depth interpolation rejects
  coplanar receivers at grazing angles, so no mean/squared-distance pair remains.
  Keep `SdfMeshProbeDepth.Visibility` and `sdfMeshProbeDepthVisibility` together.
  The sky cube comes from the same full-reach radiance rays as bounced light.
  Surface support stays within the angular taps; no neighbour vetoes or suspect sets return.
  The first sweep caches FP16 normal gradients from each texel's local angular
  neighbourhood. Interpolate compatible quadratic coefficients and intersect
  their entering root; a tangent alone shadowed
  the visible side of sparsely sampled curved geometry. The sparse-curve law
  checks against exact mesh segments. No triangle-footprint clipping is used.
  Gather weights are trilinear share × a half-spacing smooth distance fade in front of the receiver × depth
  visibility. The actual receiver is biased by `NormalBias` metres, never by
  spacing; clamping the lookup must not move the visibility-test receiver.
  The volume has three nested levels, a table per tier with a spacing per axis
  (`SdfMeshIrradiance.LevelsOf`: the tier's window, 4×2×4 m storey cells, 32 m
  cells); a receiver's stages run finest first (finer levels within their
  surface maps' reach, the holding level bounded, the same probes unbounded,
  the finest level's boundary probes), and the first that answers counts only in
  its share, its weight over the cage's front weight before visibility (a finer
  level past its window easing out over its reach's outer half), the rest
  coming from the next stage over another cage. Sixteen pre-scaled slots, named by
  each stage's cage word (`sdfMeshProbeCageWord`) rather than sixteen addresses;
  a corner answers where its weight is positive, and `sdfMeshProbeAt` is the one
  door to its probe. Taps on solids close as a majority at a coarse level and
  smoothly over their whole share at the finest (a narrower ramp there draws a
  plinth's wedge across the floor from every low probe beside it), taps a coarse
  level's trace marked sheets (the curvature half's low bit) at almost any share.
  Only the finest level keeps the behind-plane floor. Nothing a camera sees reads
  an unmeasured surface as black. Wherever no cascade holds a point (past the
  cascades, blended across the band at their edge by the K row's coverage lanes;
  on glass; in a view with none, as `world.shadows off` makes) a shadowing
  directional's visibility is the probes' light bits (`sdfLightVisibility`). `SdfMeshIrradianceGatherDeviceLawTests` holds the GPU and CPU
  gathers to the same slots, weights, share and sun visibility.
  Relocation (`SdfMeshIrradiance.PlaceBatch`) keeps a probe clear of geometry within
  its own cell; every lookup uses its recorded offset. Placement takes the nearest clear exit; its short rejection rays
  stop at one spacing, with no openness score. Debug with `world.probe` after bakes and GI settle;
  its exact reference segment distinguishes sampling errors from cube content.
  Local adaptation consumes this same gather, so an irradiance error also
  changes exposure. See [mesh GI](mesh-gi.md) for sampling, storage,
  boundary behavior and the fixed-camera checks on both backends.
- **A glossy surface reflects the screen first, then the volume.** A temporal
  view whose frame carries reflections (`SdfFrameSettings.Reflections`, a device
  table's `reflections { cell, steps }`, `world.reflections`) runs the reflection
  pass (`passes/sdf-world-views-reflections.comp.hlsl`,
  `SdfWorldPackage.WithReflections`, chosen per view in `SdfWorldPasses.Entry.Fragment`):
  one mirror ray a cell of 1 or 2 pixels a side, from the cell's representative,
  which turns through a 2x2 cell's pixels frame by frame (`sdfViewsReflectionPhase`).
  The ray is marched through the reflection pyramid (`frame/sdf-reflection-depth.hlsli`:
  each texel the nearest surface's inverse forward depth over its block, linear along
  a ray's projection, so a cell the ray passes in front of is skipped whole; and the plane
  its block's covered pixels lie on, if one, since a plane's inverse depth is affine on
  screen, so a ray in front of that plane where it enters and leaves a cell skips it too:
  without it a ray rising off a floor sees the floor's near edge in every coarse cell and
  crawls a pixel at a time until its budget runs out, in stripes by row; a ray that crosses
  a planar cell's plane inside the cell steps to that crossing and reads it at level zero
  rather than descending a level a read), which
  the pyramid pass writes beside the occlusion's pyramid in a reflecting fragment;
  level zero is the mesh target itself. Levels above a group's own are gathered with
  atomics into words the recorder clears (`SdfWorldPackage.ReflectionDepthWordsBelow`,
  the C# twin of `sdfReflectDepthBase`). A ray the march finds behind a face met it only if
  its crossing of the face's plane projects onto that face (`sdfReflectEnteredFace`), and
  passed behind it where the crossing lies over a gap (the opening over a sill); an
  occluder's assumed thickness decides only where a nearer surface hides the crossing, since
  a fixed thickness thickened every reflected silhouette by pixel steps. A ray walks at most
  `SdfReflectBehindPixels` render pixels behind occluders before it gives up, and at most `passGroup.reflectionSteps`
  reads; a hit's share and an open-sky answer's both fade over the most pixels the ray
  walked behind an occluder in one walk, so the give-up is where they reach none, and toward the
  screen's edge, never by the reads it took (how many a ray takes follows its
  alignment to the pyramid's blocks, so a fade by reads draws the blocks); an open-sky
  answer also takes the uncovered share of the render pixels about the ray's end
  (`sdfReflectOpenAt`), so where rays stop answering the volume takes over with no line.
  Every per-cell answer must stay continuous in the ray's
  direction: on a smooth mirror neighbouring cells trace nearly the same ray, and an answer
  that switches whole between them (a toward-eye test, a count of pixels, a history test
  that passes or fails whole) shows as stair-steps and streaks along the switch, and in
  motion the resolve smears them into dotted and stair-stepped trails, since its
  neighbourhood box admits whatever a stray bright sample reaches. At level zero the march judges a covered pixel
  by its sample's tangent plane (`sdfReflectMarch`, the record's distance and normal, the
  ray's travel at a share from `SdfReflectRay`): it meets the pixel only where it crosses
  that plane from the front inside the pixel, and a face turned from the ray is never met,
  so a ray leaving a curved surface walks past its own neighbouring pixels rather than
  stopping on them. The hit is that crossing (`sdfReflectCrossing`), so what a ray reads
  moves continuously rather than a render pixel at a time along a reflected silhouette. What it
  reaches is read from the preceding frame's history colour (a `PreviousFrame` port,
  bound through `SdfHistoryPorts`) at the hit's previous position (`sdfPreviousPoint`, the
  hit's own triangle's motion): the one place a reflection's history is reprojected, by
  the mirrored hit's motion. Only history pixels whose receiver stands no nearer than the
  hit count (`sdfReflectHistoryRead`): one nearer showed an occluder the hit stood behind,
  one farther lies across the hit's own silhouette, and the hit's share is the bilinear
  weight of those that count, so it falls continuously behind an occluder's edge and a
  thin bright strip reads as the edge the screen showed rather than a hole. The read is
  one filtered sample of the level of that colour the specular lobe's footprint spans:
  the pass's first dispatch prefilters the history into levels of means
  (`frame/sdf-reflection-color.hlsli`, `SdfWorldPackage.ReflectionColorWritten`), so a
  rough floor's blur is the same every frame and adds no noise the resolve must reject in
  motion; never spread a wide footprint over a few history taps, which shows the hit as
  offset blocks that break up as the camera moves. With it comes the air's in-scatter the composite added there, which the history does not hold
  (`sdfSampleTransport` along the preceding camera's ray to the hit, times the history's coverage there, then `sdfAirFogColor`, `sdfAirHazeColor`). A
  record is one cell's: colour at the stored scale, the screen and open-sky shares, how far
  the ray ran and whether what it reached moved, and the representative's normal and tangent
  plane (`frame/sdf-reflection-answer.hlsli`). A pixel weighs the 2x2 cells about it by a
  tent of one cell about each representative and by how nearly that representative lies on
  its own surface, falling smoothly to nothing at the probe lookup's tolerances
  (`sdfViewsReflectionWeigh`); never accept or reject a cell whole, which turns a silhouette
  into steps of a cell as the representatives take turns. Blending the cells' answers alone
  is a half-resolution image whose grid moves with the representatives' turn: it stair-steps
  and crawls in motion, where the resolve cannot keep a reflection's history. So the pass's
  last step (`sdfReflectPixel`) answers each pixel itself, into `SdfWorldPackage.ReflectionPixels`,
  which views reads (`sdfViewsScreenRead`): each cell whose ray reached a still surface or the
  open sky is re-aimed along the pixel's own mirror ray, run as far as the cell's ray ran and
  slid onto the tangent plane of what the screen shows there (`sdfReflectAimedTravel`), and
  read from the history at that point (`sdfReflectRead`, the trace's own read), counting by
  the share of the read that shows the point rather than an occluder before it; a rough lobe
  (more than `SdfReflectAimedRadius` history pixels) and a moving hit keep the cell's answer.
  The glass shading pass still blends its own records' cells (`sdfViewsScreenRead` over
  `sdfReflectionRecordAt`). The volume
  (`sdfViewsReflectionShare`, the sky share it keeps and the radiance it adds) still answers what
  no kept ray reaches, and a view whose
  fragment holds no pass (`passGroup.screenReflections` zero) reflects the volume
  alone. The light stage reads the answer (`sdfViewsScreenRead`) and the probes' share before it
  reads the sky: when the sky's total weight in the answer is exactly zero
  (`sdfViewsReflectionReadsSky`: no open-sky share, and the volume keeps none of it or the
  rays answered the whole reflection) `worldEnvironmentReflection` is never evaluated, with no
  threshold, so an interior whose probes see no sky pays no sky lookup. A new term that
  takes sky weight in `sdfViewsScreenReflection` widens that test in the same change. The records' cell is read back from their allocation
  (`SdfWorldPackage.ReflectionCellOf`), never from the frame, since a graph built for one
  cell records until its replacement installs. The history holds light at the epoch's
  stored scale, which a scale step restarts, so the pass reads nothing while
  `historyFrames` is zero; a new reader of the history colour keeps that rule. An
  operator camera's delta moves (`view.override camera turn|swing|move|fov`) continue its
  shot (`WorldCompositionState.OperatorShot`) and keep the history; a pose, look or orbit
  is a new shot and cuts it. `world.counters gpu pass sdf.world$views-reflections`
  counts the rays it traced (texels) and the pyramid reads (steps), and splits both into
  a detail row by what each ray answered (`SdfWorldPackage.ReflectionOutcomes`: `hit`,
  `history-rejected`, `hit-unread`, `faded`, `behind-surface`, `open-sky`,
  `march-missed`, `march-exhausted`, `unmarched`; `sdfReflectAlong` names the outcome at
  each of its returns), then in `re-aimed` the pixels the last step answered (texels) and
  its re-aimed history reads (steps). The resolve carries a reflecting pixel's history by its
  receiver's motion, which a reflection does not share; what keeps a stale reflection
  out of it is the neighbourhood box narrowed by variance (`sdfResolveVarianceBox`), which
  holds only while the per-ray answers above stay continuous. A pixel without a complete
  stationary window blends its taps and its history each weighed by one over one plus its
  brightness on the display (`sdfResolveBrightnessWeight`, the stored light carried by the
  view's `exposure` over its `lightScale`), so an edge's bright samples do not carry the mean
  as the jitter moves them; its gathered weight still counts them whole, and a complete window
  stays the exact mean of its phases.
- **Glass is a material, a group and a pass, never a blend.** A palette slot's
  `glass` (`SdfGlass`, material row 21) makes its shapes bake into groups of
  their own (`SdfMeshBakeGroup.Glass`; the stampers emit them as instances
  apart from the opaque ones) and draw in the glass raster pass over the opaque
  image (`passes/sdf-mesh-glass.frag.hlsl`, `passes/sdf-glass.comp.hlsl`). The
  opaque mesh pass and the irradiance trace skip glass draws
  (`SdfMeshDraw.Glass`); cascades select their extinction pipeline. Thickness and RGB optical depth are the glass sums,
  integers the raster accumulates with atomics (`frame/sdf-glass.hlsli`,
  `sdfGlassAccumulate`): never read a glass shape's thickness from its mesh, and
  never accumulate a sum in floats, whose rounding follows raster order and whose
  per-face terms cancel badly against the far sky. Transmission integrates every
  glass material before the opaque hit; the nearest `SdfWorldPackage.GlassLayers`
  interfaces reflect, refract, emit and scatter: the sums’ layer list, nearest first, its first entry the near
  interface (`frame/sdf-glass-front.hlsli`), which the `glass-tiles` pass resolves once a pixel into the sums'
  front words (`sdfGlassResolveFront`: the plane distance cut at the opaque hit, the shading and geometric
  normals) and every later reader takes from them (`sdfGlassFrontAt`, `sdfGlassFrontDistanceOf`; the probe
  lookup's receiver, the reflections and the shading alike), never resolving the plane again, and the rest
  after it (`sdfGlassNextLayer`), one loop composing front to back. The raster draws with no attachment
  (`SdfMeshRasterPass.GlassRenderPass`, a framebuffer of the allocated render extent): an interface's distance
  is its triangle's plane along the pixel's ray (`sdfGlassInterfaceAt`), the entry's distance code where the ray
  grazes it. The key holds a 20-bit triangle, a 22-bit draw and a 22-bit distance code above them (the code's
  precision orders near-coplanar faces of different draws); a face of a draw past the first four million, or a
  triangle past a mesh's first million, absorbs but takes no entry, so it shows no interface. The list
  is 64-bit keys (distance code, draw,
  triangle) a visible front face inserts by 64-bit atomic maximum, carrying the entry it displaces on, so the
  pixel's words never depend on raster order; the raster writes them through `sdfGlassLayersRW`, a 64-bit view
  of the sums' buffer, which every mesh set binds beside the sums through `SdfWorldTables.WriteMeshAccumulation`
  and nowhere else. Vulkan devices are created with `shaderInt64` and `shaderBufferInt64Atomics` for it. DXC
  lowers `RWByteAddressBuffer.InterlockedMax64` to a 32-bit SPIR-V atomic, so a 64-bit atomic goes through a
  `RWStructuredBuffer<uint64_t>` (`ShaderValueType.Uint64`), never a byte-address buffer. Positive winding means a ray starts in glass. Its scatter and absorption compose in front of both entrances, through `sdfGlassTransmission`. The winding includes an exit hidden by opaque geometry. `SdfGlassSumsDeviceLawTests` runs the accumulation in many orders on
  both backends. The glass pass reuses the opaque path's mechanisms, never a copy:
  one probe gather an interface (`sdfMeshProbesAt`) for its reflection (`worldEnvironmentReflection`,
  `shade/sdf-sky-reflection.hlsli`, then `sdfMeshReflection`, the sky alone where
  `probes.share` is zero), the light walk (`sdfLightResponse`, uncascaded, probe
  shadowing) for its highlights and the light its medium receives, and the flow
  layer (`sdfShadeFlow`). The glass, sky and resolve recorders get the common
  frame values (`SdfWorldPackage.Values`) only by copy from
  `SdfFrameBlock.WriteInto`, which writes the irradiance volume beside the frame:
  a common value it leaves out reads zero in those passes (the glass gather once
  read the volume as off that way). A medium (`SdfGlass.Scatter`, `Scattering`, material row
  31) and a contact (`ContactReach`, `ContactCoverage`, row 20.w's halves) are
  functions of the thickness, `opaque - t` and that light alone: the pass reads
  the lit image once (`sdfGlassLitAt`, or the frost's disc, whose taps that land
  nearer than the glass are left out, `sdfGlassReadsBehind`). The lit image's
  coverage carries only the luminance of what the glass passes, so the sky the
  composite puts behind glass is tinted by the glass's sky filter
  (`frame/sdf-glass-sky-filter.hlsli`), a word a pixel of each shown tile in
  the tile's slot of the glass image.
  **The glass costs the tiles it covers.** The glass tiles
  (`SdfWorldPackage.GlassTiles`, `frame/sdf-glass-tiles.hlsli`) hold the counts, a
  marked and a shown mask of the render grid's 8 by 8 tiles, a tile list, each
  tile's slot word and its previous one, and a mask and list of the four by four
  blocks of tiles the glass lookup's groups cover. The sums, the glass image and
  the glass lookup's records and history are one pool, a slot each a tile the
  view's glass can cover (`ShaderPipelineCountBasis.GlassTiles`): the sums hold
  every slot's owner and spare words densely, then each slot's run of its
  pixels' sums (`sdfGlassSumWord`); an image slot holds each pixel's colour as
  four halves and its sky filter (`sdfGlassSlotPixelWord`, the address every
  per-pixel storage of the pool shares; a new one joins by its count,
  `SdfWorldPackage.PerGlassSlot`, and that address). The raster claims a tile's
  slot before it writes a sums word there (`sdfGlassClaimTile`, each lane for
  itself; never pass a slot or any other value a lane writes by out of a branch
  only some lanes took through a wave op such as `WaveReadLaneFirst`, since
  neither DXIL nor SPIR-V promises the lanes reconverge before it reads): it marks the tile, then walks at most 128 slots from
  the one the tile's hash names and takes the first free one by a
  compare-exchange of its owner word, or the one it owns, so no lane waits and
  no slot is spent but by its tile; a tile the walk refuses takes
  `SdfGlassSlotRefused`, which every later claimant stops at, and shows no glass
  that frame (`tiles-unslotted`). A pool of every tile the grid holds gives each
  tile its own number. Never claim by a counter a racing loser would spend a slot
  from. The host sizes the pool (`SdfGlassPool`): each prepared render bounds the
  tiles the frame's glass can write in (`SdfWorldTables.GlassBounds`,
  `CameraSnapshot.TryBound`, united at the grid the opaque mesh pass notes each
  frame), and the capacity is fitted to twice the bound in steps of a
  sixty-fourth of the tiles, grown past half (a claim walks a table at most half
  full, whose longest runs stay well inside the walk's bound) and shrunk after
  `SdfGlassPool.ShrinkRenders` decisions below a quarter, each move a preferred
  revision that rebuilds beside the installed graph, which keeps rendering
  (`IShaderPipelineStorageCounter.PreferredRevision`). Nothing holds a view for
  the pool: a frame that outgrows the installed pool misses glass only in its
  refused tiles until the grown graph lands. A new writer of the sums claims
  through `sdfGlassClaimSlot` and a new reader addresses them through the tile's
  slot word (`sdfGlassPixelWord`, `sdfGlassPixelSlot`). A glass draw whose box lies
  wholly beyond the near plane (`sdfGlassBeyondNear`) accumulates from the opaque
  hit, as a portal-cut draw does, so its faces behind opaque geometry write and
  mark nothing; only a draw a ray may start inside keeps the near-plane form with
  its winding and material key (the head of `frame/sdf-glass.hlsli` holds why the
  two forms sum alike);
  `glass-tiles` compacts the marked mask into the list in increasing tile order
  and writes one indirect argument record a job of the committed glass plan
  (`SdfWorldPasses.CommitShadePlan` and `ShadePlanOf` with `glass`,
  `SdfShadeDispatch.RecordIndirect`). Keep the list in tile order: `glass-shade`'s
  groups then walk the screen as a full-grid dispatch did, and the groups running
  together share the probes, triangles and image lines neighbouring pixels read;
  a list in the order the raster first touched each tile scatters the running
  groups over the screen. `glass-shade` runs a group a listed tile, shows a
  tile that holds a slot where some pixel needs glass (`sdfGlassPixelNeeds`) and
  writes the glass image and the filter into its slot for all of its pixels, and
  clears the shown bit of any other. The preceding `glass-probes` lookup resolves
  the nearest interfaces through the shared spatial lookup, a group for each block
  `glass-tiles` listed (dispatched from the arguments' last record), and writes
  their history, both numbered by slot. `glass-clear` (`SdfGlassTilesRecorder`,
  `passes/sdf-glass-tiles.comp.hlsl`) keeps each tile the last tiles pass listed's
  slot word as its previous one (the lookup's way to the preceding render's
  history), zeroes only those tiles' owners, runs and slot words, then the counts
  and the three masks. Two invariants hold it, each at one door: every
  slot word outside the listed tiles and every sums word of a slot none of them
  holds is zero (the clear; the raster's claim before any write; only the raster
  and the clear write the marked mask and the slot words; the host clears a
  buffer pair whole until a submitted recording has), and a shown tile's pixels
  all hold the glass image and the filter (the shading pass). The
  clear reads the raster's one input (the visibility records), so the two stand
  or record together. The sky, the resolve and every composite read the glass
  image and the filter only where `sdfGlassTileShownSlot` holds the pixel's tile
  (`sdfSkyPassRenderLit`, the resolve's sample load, `sdfCompositeGlassTint`);
  their recorders bind the glass image and tiles only while `GlassSeen` holds
  this frame, the tables' dummy otherwise, which shows no tile,
  since a frame that skips the glass passes leaves an earlier frame's tiles. A
  new reader of a glass product downstream of the glass passes keeps that rule,
  and a new reader of the lit image after views selects through the tiles the
  same way. The handbook's
  [glass section](../../../../docs/rendering/sdf/handbook/frame-rendering.md#glass-after-the-opaque-image)
  states the limits. A frame in which no glass draw's host box meets the view's
  frustum (`SdfWorldPasses.GlassSeen`, decided once per instance and frame for
  the glass passes, as the render is prepared) skips every glass pass. The sums,
  the tiles and the glass image are never read on such a frame, so a new reader
  of any must not run on one.
  `world.counters gpu pass sdf.world$glass-shade counter texels` counts the
  pixels of the tiles it shaded, `$glass-tiles` the pixels of the tiles it
  listed, and `$glass-clear` the pixels whose slots it zeroed; `glass-tiles`'s
  detail rows (`SdfGlassTilesRecorder.ListDetails`) count the pool's `slots`, the
  `slots-claimed` and the `tiles-unslotted` (zero but in the frames a grow is
  building through), and `world.counters sdf.glass` the host's decisions, bounds,
  fitted capacities, grows and shrinks (`SdfGlassWork`); `glass-shade`'s
  detail rows (`SdfGlassRecorder.WorkDetails`) count the tiles listed and shown
  and its spatially served pixels, far gathers and starting-medium gathers.
  `glass-probes`'s rows (`SdfWorldPassRecorder.GlassProbeDetails`) count temporal hits
  and fresh representative gathers separately. Store failures count incomplete and empty
  gathers; camera/grid failures count requests; geometry, empty-entry, reach, plane,
  facing and window failures count rejected candidates; projection failures count
  requests or candidates outside the previous grid. Multiple candidates can fail per
  request, including before a later candidate succeeds.
  A timing window keeps a skipped pass's last samples: toggle
  `world.gpu-timing off` and `on` before reading the glass passes at a stop.
- **A flow moves shading, never geometry, and never reads a clock.** A palette
  slot's `flow` (`SdfFlow`, material rows 27 to 30) runs `sdfApplyFlow`
  through `sdfShadeFlow` (`shade/shade-flow.hlsli`) in the light stage after the
  weathering and in the glass pass: two
  half-cycle layers of the lattice noise advected along the velocity's
  tangential part, revealing a surface and tilting the shading normal. Its
  phase enters only through the pass block's `flowClock`, which
  `SdfFrameBlock` integrates from `SdfFrame.Clock` and writes zero for a program
  without flow (`SdfAppearance.ResolveShadeReads`), so a still world's views keep standing;
  the clock is a lighting value of the cadence signature, so only the shading
  passes rerun as the flow moves. No `sdf-*` kernel reads the Frame group's
  `time` or `timeDelta`: `puck search -M 0 "frameGroup\.(time|timeDelta)"
  src/Puck.SdfVm/Assets/Shaders/Sdf` finds nothing. An `Object` velocity on a
  draw shading in world space (a static copy) turns by the draw's matrix;
  `World` keeps the velocity and the pattern in world space. On glass the
  revealed coverage covers the glass as a diffusely lit surface. `SdfFlow.Region` blends the velocity inside a world-space sphere before its lane multiplier and projection onto the surface.
- **A shading-time lane is a slot's or the world's.** Lanes 0 to 3 are the
  draw's frame-slot lanes (a body's look lanes; zero on a static copy or an
  animated placement), lanes 4 to 7 the world's `render.lanes`, which
  `WorldEnvironmentResolve` resolves at the presented tick into
  `SdfFrame.WorldLanes` and the pass block carries as `worldLanes`
  (`SdfLanes`). Every consumer (emission, weathering, a flow's velocity and
  coverage, a volume's intensity) reads a lane through `sdfLane`
  (`frame/sdf-lanes.hlsli`), the one reader of `worldLanes`; never index
  `s.lanes` directly. `SdfFrameBlock.WorldLanesOf` writes zero for a frame
  that reads no world lane, so a still world stands. Erosion and morph are
  bake-time and read slot lanes only.
- **Camera history uses the camera's sample grid.** The first recorder can be
  a shadow cascade, so `TemporalOf` receives the recording's `RenderWidth` and
  `RenderHeight`, never its pass-local `Width` and `Height`. A still camera's
  `world.debug-view motion` stays stationary with shadows both on and off.
- **A settled capture holds its residency's frame.** Under
  `world.debug-view motion` the held frame keeps the motion it was presented
  with (`SdfWorldTables.HoldsFrame`, the `held` argument of
  `SdfTemporalHistory.Prepare`); every other view settles it as a still frame,
  so a temporal view converges over the held renders. Settling motion history
  on a held upload makes every capture of the motion view read still. A frame
  held for a settled capture rates no work (`WorldFramePresenter.RatesOf`),
  but preserves the selected culler: the second phase resolves disocclusion
  in the same frame, and a capture must exercise the mode being diagnosed. Under
  `world.lockstep` every frame also presents the completed tick and advances
  presentation by the ticks completed, and its frames (`SdfFrame.TickLocked`)
  have the residency trace the irradiance window to the end before rendering
  (`SdfMeshIrradiance.Stage`; the asynchronous trace otherwise lands probes at
  wall-clock moments as the window follows the first view's camera) and adapt
  exposure over the frame's own presentation time
  (`SdfViewExposures.SecondsOf`); an ordinary settled still under lockstep
  converges over a fresh history (`SdfWorldPackage.ConvergedRenders`,
  `FrameCaptureRequest.ConvergeOver`), since without it a temporally resolved
  view's still depends on how many frames the display rendered before the hold.
  Together these make stills of one tick repeat across Worlds to a 1-level
  per-render residue. A settled still's first capture frame discards history
  that read external content the capture gate fills (a screen showing the
  desktop or a camera, `DiscardTaintedState`), so a still that does not converge
  already converges over the renders the discard reports
  (`RenderGraphRuntime.AwaitDiscardedState`): a still served on the render that
  restarted the epoch is one unjittered sample, aliased and with no screen-space
  reflection. `ConvergedRenders` is a period and one more because the epoch's
  first render reads no preceding frame, so it reflects nothing on screen; a
  temporal view stands only after that many renders too. After its inputs
  change it settles again over a period (`SdfTemporalHistory.Changed`), or over
  `SdfTemporalHistory.MovedRenders` when only draws it shows moved (the views
  signature without its motion scope's revision stood, `PassSignature`'s
  `motionless`), only those draws and the lights table changed (a light that moved
  or changed its output, whether or not its own draw is in view: `PassSignature`'s
  `lightless`, which leaves the lights table out as well) or only the shadow layers it reads changed
  (`SdfWorldShadows.ContentRevisionOf`, a caster moving in view or out of
  it; a layer only other views read leaves it standing): the resolve carries each moved pixel's reprojected history,
  restarts a disoccluded one, and while `passGroup.temporalMoved` is set
  restarts the window and history of a still pixel whose phase changed past
  `SdfResolvePhaseChange` (a shadow, a body or a light's pool carried across it), so
  an occasional pose step costs two renders, not a period. Standing is for
  stillness, not for the gaps between the steps of a motion: a moved change
  that comes within `SdfTemporalHistory.RecurringSeconds` of the last (after a
  gap longer than one settle) makes the motion recurring, and the view renders
  every frame until that long passes with no moved change
  (`SdfTemporalHistory.Recurring`, counted in the display's frames by
  `RecurringFramesAt`). A view that stands through each gap leaves the device
  idle long enough for the driver to lower its clock, and each step's renders
  then miss their refreshes.
- **A named-camera layout slot reconstructs; a screen's camera does not.**
  `world.temporal` reaches every view `WorldFramePresenter.ViewQuality()`
  dresses: seat views, the operator pose and `views.layouts` slots that name a
  camera. A camera view a screen films and a session view take the nested
  quality (`WorldRenderSettings.NestedRestriction`, `NestedViewQuality`): the
  presentation's own, with what the presentation's nested table gives up at
  the view's presented share of the display, and `Temporal` off, which
  `SdfViewQuality.Restrict` ANDs, so they never jitter. The table is the running
  quality preset's or device table's `nested`, else the world's `render.nested`
  (`WorldRenderSettings.NestedRows`, chosen by the `nested-table` lever a preset
  writes). Each named view holds its row until its share falls to
  `NestedHysteresis` of a lower row's bound (`NestedRowIndex`), since a row change
  rebuilds the view's graph and redraws its cascades cold. Every nested view's
  render-scale ceiling is the presentation's own, and its row's `renderScale`
  below it (`WorldRenderSettings.Ceiling`, through `DressResolution`). With no
  table a nested view gives up nothing else, so a portal is lit as the room
  behind it.
- **A live render-scale change moves the grid, not the graph.** A view's storage
  is allocated at the largest ceiling it asked since its fragment last changed
  (`SdfWorldPasses`' `Entry.Ceiling`, which the extent's revision and the temporal
  epoch read), and falls to a lower ceiling only while the device's pool stands
  past its limit (`SdfResidencySelector.Excess`, the signal parking reads, printed as
  `[world.render] allocation-shrink … for device pressure`); below it the ceiling
  and a pin move the grid as dynamic resolution does. Only a ceiling raised past the
  allocation, one that moves a view that does not reconstruct over time across native
  (its fragment changes), or a shrink under pressure rebuilds: a rebuild allocates
  every storage again and restarts the view's history, a GPU stall of a frame or two.
  The glass pool (`SdfGlassPool`) is not bound by that rule: it shrinks once the
  glass has left the view for about a second, since its rebuilds keep the extent
  and hold nothing, so the new graph carries the view's history and every storage
  of unchanged size that only the view's graph reads
  (`ShaderPipelineRenderNode.CarriedStoragesOf`) and allocates the pool's
  storages anew, the glass lookup's history among them, which the next render
  gathers afresh. The shade bins' light pool (`SdfShadeLightPool`) moves the same
  way: its storage is cleared and filled every frame, so a rebuild for a grown or
  shrunk pool carries the view's history whole. A grid change still costs every view's probe lookup its
  history (`sdfProbeHistoryReads` needs the preceding render's grid), so each cell
  gathers afresh that frame.
- **A settled capture cannot show what changes between frames.** Flicker
  (jitter moiré on a screen, a still scene whose pixels change), ghosting and
  trails show only in a presented capture (`FrameCaptureMode.Presented`:
  `puck_capture_frame` with `mode: "presented"`, `frames: 8`, or
  `world.screenshot <path.png> presented 8`), which holds and settles nothing
  and reports each frame's changed pixels and luma change against the one
  before. A still scene with `world.temporal on` that changes in a presented
  burst is flickering; a clean settled still proves nothing about it. The
  report's changed-pixel counts include every moving body in frame (the Moth's
  idle, the companion's hover, the lawn's grass), which reads as half a percent
  of the frame changing: frame a view that holds none
  (`view.override camera look`), or read the burst's files and take each
  pixel's luma range over the still region. A world whose day runs on the
  engine's clock shows different sun, haze and exposure in captures minutes
  apart (the gallery roots' day, through `day-alone.puck`, lasts
  `sharedDaySeconds` of `worlds/gallery/moon-frame.puck`): compare captures taken
  within a minute, or hold the day.
- **A `views.graphs` pane is not an SDF image.** It is a render-graph instance
  with its own shader; it reloads with `pipeline.reload`, not
  `world.shaders.reload`.

## Editing kernels

- **A hit read from GPU data goes through the mesh hit door.** A draw and triangle a pass reads from a target texel,
  a visibility record or the glass sums' front records name a record only through `sdfMeshResolveHit`
  (`frame/sdf-mesh.hlsli`), which accepts a draw below `passGroup.meshDraws` whose triangle lies below the record's
  level table word less its index word, and otherwise answers a miss and counts `gpu.mesh-hits.rejected`
  (`puckCountRejectedHit`). Every reader of a hit's record, indices or triangle material takes the `SdfMeshHit` it
  returns (`sdfMeshSurfaceNormal`, `sdfMeshMaterial`, `sdfGlassInterfaceAt`, `sdfShadeStamp`, `sdfShadeFlow`,
  `sdfMeshHitFrameSlot`), so a new reader that skipped the door does not compile; filling one by hand is review's to
  catch. Only raster stages, whose draw the selection kernel emitted, index `sdfMeshRecord` and
  `sdfMeshRasterMaterial` directly. A rejection is a miss, never a clamp to an in-bounds triangle. The door cannot tell
  an in-bounds wrong occupant, which `sdf.instances.targets.stale` counts (`SdfWorldPasses.RecordHits`: hit writers note
  the records' revision they recorded under, hit readers compare it). `world.rows force hit-bound [<frames>]` zeroes the
  bound for frames, so every hit is rejected and counted; both counts read zero on an ordinary run.
- **A probe kernel that traces has two builds of one body.** The trace, relight and camera sample live in
  `passes/sdf-probe-*-stage.hlsli`; `sdf-probe-*.comp.hlsl` includes it after the software interface and
  `sdf-probe-*-rays.comp.hlsl` after the ray-query interface with `SDF_PROBE_RAY_QUERY` defined, which swaps
  `sdfProbeWalk` (`shade/sdf-probe-trace.hlsli`) for an inline `RayQuery` over the scene's top level. Edit the stage or
  the walk, never one wrapper; a hit's normal and material stay `sdfProbeSurface`'s in both. The client takes the
  variant per job (`SdfMeshProbeGpuWork.TopFor`), and the structures' lifetime rule is the header of
  `SdfMeshProbeGpuWork.Rays.cs`: a structure is disposed only through `Retire` and `DrainRetired`.
- **Every residency's probe scene shares one buffer.** `SdfMeshProbeScenes` (one per mesh region store,
  `SdfMeshRegionStore.ProbeScenes`) places each trace geometry once, claimed by every probe client whose scene names it,
  beside each client's prefix, whose first two words are its root words. A traced dispatch pushes the published
  export's root word base, and the kernels read the root through `sdfProbeRootWord`, never `sdfProbeScene[0]`. Chunks
  ride whichever residency's upload opens next (`SdfWorldTables.OpenUpload`, after the mesh region's owed copies), and a
  client publishes only once the upload carrying its root words has completed (`SdfMeshProbeScenes.Upload.Rooted`).
  Nothing a view's signature reads moves while those copies wait, so a frame whose views all stand opens an upload for
  them anyway (`SdfWorldPasses.StageOwedCopies`, counted in `sdf.captures.copies-staged`); without it a still view left
  the volume `settling=worker` for good. A volume's `settling=worker-device:<why>` names why its head query was last
  refused (`SdfMeshProbeGpuWork.DescribeWait`). A trace scene holds only meshes whose words stand in the region when it
  is built (`SdfMeshIrradiance.TraceDraws`; a floor that does not stand gives way to the drawn mesh), and one that left
  a mesh out is built again once it stands (`scene-omitted=` on `world.probe`); a scene the region took a mesh of back
  since is refused as `scene-placement`, its head cancelled after `AdmissionWait`, and built again whatever the draws'
  key says (`NoteScenePlacement`); every query queued on that scene is cancelled with the head, and until the rebuild
  installs neither the worker nor a camera sample starts (`world.exposure` reads `wait=scene-rebuild`). `region-copies` is the region's copies in flight, and `scene-upload-stalled` the end
  stop of a scene upload the store moved nothing of for `AdmissionWait` (`UploadStalled`). The answers a probe call
  reads (`SdfMeshProbeGpuWork.Answers`) are the volume's, disposed only after its worker stops, and a fault of the
  worker or camera sample is contained (`SdfMeshIrradiance.ContainFault`: reported, counted in `sdf.mesh-gi.faults`,
  the volume rebuilt), never thrown at the frame. The
  region unmaps every chunk no live allocation touches (`SdfMeshProbeScenes.Cover`). `world.residency`'s mesh-store line
  ends with the `probe-scenes` reading (`live-bytes`, `geometries-shared`, `unmapped-bytes`).
- **Mesh words go through one door.** `frame/sdf-mesh-words.hlsli` reads a draw's record through
  `sdfMeshRecordWord` and a mesh's own words (triangle materials, indices, level table, members) through
  `sdfMeshWord`, and a vertex of a vertex section through `sdfMeshVertexPosition` and `sdfMeshVertexNormal`, the one
  decoder of `SdfMeshVertexGrid`'s layout, and then makes `sdfMeshRegion` an undeclared name, so a read around it does
  not compile.
  Both reads use the one region binding.
- **Check screen eligibility before reading a screen table.** A material is
  not a screen index: `sdfScreenSurfaceShades` checks the sentinel, bounds and
  source before `material - SDF_SCREEN_MATERIAL - 1` names a screen. Temporal
  ray helpers need that check before their own table reads too; a later sample
  function's guard cannot protect them. An ordinary material becomes a huge
  unsigned index otherwise, which can lose the Vulkan device while Direct3D 12
  returns zero for the out-of-bounds read.
- **A fragment stage addresses per-pixel storage only from a covered lane.** A
  quad that straddles the last row or column of a grid with an odd height or
  width runs helper lanes outside the grid, and a helper's `SV_Position` names a record
  past the end of the visibility records or glass sums. Read or write a buffer
  addressed by the pixel only under `!IsHelperLane()`, as the glass raster
  (`passes/sdf-mesh-glass.frag.hlsl`) and the cascade glass
  (`passes/sdf-mesh-shadow-glass.frag.hlsl`) do; a texture `Load` there is
  bounded. Vulkan on NVIDIA loses the device on the read once it passes the
  allocation's slack, while Direct3D 12 returns zero, so an even-sized window
  and Direct3D 12 both hide it.
- **One `mapCore` call site a kernel.** The bake's two samplers
  (`passes/sdf-mesh-bake-stage.hlsli`) are the only GPU kernels that walk the
  field, each through one call site: the value sampler once a sample, the
  gradient sampler (`SDF_FIELD_DUAL`) through one rolled `[loop]` that ends after
  its forward-mode walk unless the walk was uncovered. Every call site is a full
  inlined copy of the interpreter, costing register pressure, compile time and a
  driver translation on every cold boot, so more samples go through that loop,
  never through a new call. Never add `[noinline]`: a real SPIR-V call loses the
  device on NVIDIA's Vulkan driver.
- **A walk arm keeps its derivatives or says it does not.** Under
  `SDF_FIELD_DUAL` the walk carries `localJacobian` beside `localPosition` and
  `SdfHit.gradient` beside `distance`. A formula arm gets its dual from the
  generator (`SdfShaderAction.Map`, `Part`); a hand-written arm that changes the
  point or the distance updates both under `#ifdef SDF_FIELD_DUAL` and sets
  `Dual = true`, or the generator marks it `SDF_FIELD_DUAL_UNCOVERED` and every
  sample whose walk runs it takes the stencil. Setting `Dual` on an arm whose
  derivatives are wrong is silent: `SdfFieldDeviceLawTests.Gradients` is what
  sees it.
- **Keep each pixel kernel's include closure its own.** A pixel kernel includes
  the common head (`passes/sdf-pixel-pass.hlsli`), only its own stage module,
  then the entry; a stage module includes what it reads beyond
  `passes/sdf-world.hlsli` itself. The shader cache keys, and a reload
  recompiles, by include closure, so routing a stage module through another
  wrapper makes an edit to it recompile both kernels.
- **The bake kernels include `passes/sdf-bake-world.hlsli`, never
  `sdf-world.hlsli`.** Their compiled bytecode keys the stored meshes
  (`SdfMeshBakeIdentity`), so their closure holds only what the bake reads:
  their own interface (`isa/sdf-mesh-bake.interface.hlsli`: a pass block of
  `SdfWorldPackage.BakeValues` alone, stamped with the field's fingerprint), the
  field interpreter (with the 2D box distance and glyph decode it shares with the
  overlays, `Puck.Shaders/Assets/Shaders/Shared/msdf.hlsli`) and the field's
  generated vocabulary (`isa/sdf-isa.hlsli`).
  A light, exposure, view, pass-block value, pass resource or World table goes
  in `isa/sdf-render.hlsli`, the world interface or after
  `SdfWorldPackage.FieldTables`, and leaves the bake's bytecode byte for byte as
  it was on both backends. SPIR-V orders its constants by first use in the whole
  source, dead code included, so a lighting, screen or view module in the
  closure would move a stored mesh's key. Add to the bake's closure only what
  the bake reads, and check with `puck mesh identity --against`.
- **A shared header is included as `Shared/<name>.hlsli`.** It resolves
  through an include directory: the build passes the checkout's
  (`$(PuckShaderIncludeDirectory)`, `src/Puck.Shaders/Assets/Shaders`), and a
  runtime reader (`SdfKernelSource.Read`, a reload) asks
  `ShaderIncludeDirectories.Of` for the deployment's `Assets/Shaders`, where
  `Puck.Shaders` deploys `Shared` as content; a reload of a checkout tree
  therefore reads the World's deployed headers. Never climb out of a
  project with `../`: the deployed tree (`Assets/Shaders/Sdf`) cannot reach it,
  its sources are refused, and every specialization stays interpreted. A
  source refused at load is named by `SdfKernelSet.SourceRefusalOf`, printed
  as `[world.shaders: <kernel> source refused ...]` and carried into each
  specialization refusal.
- **Keep control flow uniform around barriers and groupshared gathers.**
  Inactive lanes still reach the barriers.
- **Hot reload compiles kernel sources only.** With `Puck.World` running:
  `world.shaders.reload` (a World run from a checkout reads that checkout's `src/Puck.SdfVm/Assets/Shaders/Sdf`), then
  `world.shaders.status` (`unchanged` means no shipped kernel compiles the code
  you edited). A host ABI, buffer-layout or C# ISA change needs a rebuild: the
  reload keeps the previous kernels when a tree's kernels do not match the
  host's interface, so a kernel reading a field the C# side just gained keeps
  running its previous build. The instruction-set stamp covers layout, so a value only
  the shader reads is declared `Tuning` in `SdfIsaHlsl.DeclareRender` and changing it
  reloads; a real the host packs, decodes or shares with the CPU evaluator stays an
  ordinary `Real` ([classification](../../../../docs/reference/shaders.md#pass-interfaces)).
  Change the C# layout and the HLSL layout together
  ([sync pairs](sync-pairs.md)).
  Mesh raster and cascade vertex/fragment stages are composition-owned (`SdfMeshRasterPass`), so
  edits to them need a rebuilt boot too. A shared `frame/sdf-mesh.hlsli` edit can reload its compute
  readers while the raster stages keep their deployed bytecode; a successful reload is no proof
  that a vertex-stage performance experiment took effect.
- **No signed `%` of a value that can be negative.** NVIDIA's Vulkan driver
  answers a signed remainder (`OpSRem`, which DXC emits for `%` on `int`) of a
  negative operand wrongly where Direct3D 12 answers it right: lift the value to
  non-negative and wrap it as `uint`, as `sdfMeshIrradianceSlot` does.
- **One walk in `mapCore`.** NVIDIA's Direct3D 12 driver on Turing (the RTX
  2060) takes a second walk chosen by a program-uniform flag (a linear
  all-segment walk beside the instance merge) for instanced programs too, so
  every bake group samples the whole program; Vulkan on the same card does not.
  A program with no instance lists every segment as a world segment, so the
  merge covers it. When one backend's bake disagrees, compare
  `[sdf.mesh-bake] done` on both: a group that empties on one backend alone (an
  axis line under the floor) is the walk ignoring its mask.
- **Index local arrays by constants only.** NVIDIA's Vulkan compiler keeps a
  dynamically indexed local array, a `static const` table included, in
  per-thread local memory. Unroll the loop to the array's length and guard the
  body (`if (i < count)`), or pick the element by comparison; DXC's SPIR-V
  unroller leaves a loop with a `break` rolled. RenderDoc's pipeline-executable
  statistics show the spill as "Local Memory Size" (the low 32 bits).
- **Bindings are generated.** No kernel declares a binding or register by hand;
  a new resource is a member of `SdfKernelInterfaces`.

## Changing the instruction set

First check whether the new behavior composes from existing instructions. If it
does, emit that program from a builder method.

For a new instruction, primitive, blend or relief row, add one entry to
`SdfFieldOps`, `SdfFieldShapes`, `SdfFieldBlends` or `SdfFieldReliefRows`.
Each abstract facet asks for an explicit choice, including an identity action
or a refusal. The Roslyn generator emits the packed enums and static selectors.
The CPU walks consume those selectors. Admission checks the lanes, and bake
keys take the external dependencies through `SdfFieldOps.ResourcesOf`.

A primitive's or blend's arithmetic is a formula in `SdfFieldFormulas`, which
the entry's `Formula` facet names: the generator lowers it to the evaluator's
fixed-point method and `puck shaders generate` to the kernels' precise function,
so neither reader is written by hand. A shape whose readers need a side table, a
texture or a loop is a target escape (a null `Formula`, hand-written `Shader`
and `ShapePoint`) and takes a case in `SdfFieldDeviceLawTests`; [sync pairs](sync-pairs.md#instruction-semantics-shared-by-both-interpreters)
lists the escapes and where generation's guarantee stops.

An op's effect on the walk is a formula too. A point op's `Formula` maps the
local point (and `DistanceFormula` gives the factor a scale puts on the
distances read through it), a field op's `Formula` maps the running distance,
a blend's `Winner` says whose material stands and its `Operand` computes what
a scope pop passes to both, and a relief row may carry one. The op's `Shader`,
`RigidShader` and `PartShader` arms are then `SdfShaderAction.Map`, `Rigid` and
`Part` over those formulas, which bind the walk's state to the name each
kernel holds it under, and the evaluator's `MapPoint`, `MapDistance`,
`EditField`, `BlendShape`, `CandidateWins` and `PopOperand` are generated. The
warps are formulas like any point map (twist and bend, flare, shear, domain
warp, Gaussian push), as is the sine relief: a point op's `SdfPointAction.Map`
runs `MapPoint`, and `MapScaled` (the flare) runs `MapPoint` then
`MapDistance`. A formula reads an axis a header lane names through
`Component` and `WithComponent` (the kernels' `puckComponent` and
`puckWithComponent`), and an arm that must refuse a malformed lane puts its
guard ahead of the generated arm (`SdfShaderAction.After`). An op with no
formula (a reset, a scope, a join, a dynamic transform, the folds that stride
materials, the lane erosion) keeps a hand-written arm and a hand-written case
in the evaluator's walk.

Every formula lowers three ways: fixed-point C#, HLSL, and the wide C# a
regional evaluator reads normals through (`SdfFieldEvaluator.TrySurfaceNormal`,
double precision, one point a lane). A node added to `SdfFormulaOp` states all
three in `SdfFormula.Render`; the wide form is the fixed form's text unless the
node says otherwise, so a new fixed carrier call needs the same member on the
evaluator's `Wide` carriers. The wide reader refuses a tape that holds an op
without a formula and the fixed-point gradient answers instead. The dual reader
lowers every formula a fourth way, for two targets from one emitter
(`SdfFormula.EmitAllDual`, `EmitAllFixedDual`): the bake's `SdfDual` overloads and
the query evaluator's `FixedGradient` ones (Puck.Maths' `FixedGradients` names
each function as `field/sdf-dual.hlsli` does), which
`TryExactGradient` walks once over the point's tape or the culled stream (`SdfFieldEvaluator.Gradient.cs`):
the field's own slope, unnormalized, which `TryFieldGradient` normalizes and every CPU bake answer
(`SdfMeshCpuField`) takes as the gradient kernel takes its dual walk.
A node with no fixed-point dual (a varying exponent, the ellipse's root, the cell noise)
leaves its formula without one, and a tape that reaches it takes the six taps (the
CPU bake's four, which it marks).
A new dual rule goes in both libraries ([the decision](../../../../docs/decisions/engine-design.md#a-field-formula-lowers-once-per-carrier)).
The affine reader (`SdfFormula`'s affine lowering, the box walk's `SdfBoundsReading.Affine`) lowers each formula
twice: over the instruction's raws, and over its lanes' enclosures (the `...Enclosed` dispatches, every lane a
`FixedAffineForm` of `CompiledInstruction.Bounds0X` and the rest), which the walk reads for an instruction whose floats
lie off the raw grid. An operand the enclosed dispatch cannot lift (`SdfFormula.EnclosureOf`: a rotation, a side
table, a new operand spelling) leaves its formula no enclosed overload, so the walk takes the interval rule there;
lifting a new operand spelling is a line in `EnclosureOf`.

One formula is read in float on the device and in 2⁻¹⁶ m steps on the CPU, so
write it for the coarser reader: a product of two lengths of a few centimetres
keeps only a few dozen steps, and a square of one, or a difference of two such
products, can round to a step or none. Scale the lengths to unit size first, and
prefer a form whose sign survives rounding (`SdfFieldFormulas.SweepParameter`
finds its bracket roots on the centreline scaled by `|u| + |w|`, as
m ∓ √(m² − Q)). A precision loss there is silent: the device draws the true
surface, while the CPU bake, `mesh preview` and the audit's oracle read another,
so the audit flags a correct stored mesh across its whole extent and a `--cpu`
bake of the same group audits clean against its own wrong field. A stored mesh
whose every sample reads off while `--cpu` reads clean is this case first.

`ShaderDeclarations` regenerates the field switch includes and operand readers
under `Assets/Shaders/Sdf/isa/`, and `SdfIsaHlsl` stamps both the field and whole
interfaces. Resolve merges in the catalogues and regenerate with the shader
generator build or `puck shaders generate`. Use `puck shaders generate --check`
to check the resulting tree.

Cover every packed lane in `SdfEncodingProbe` and check evaluator agreement on
Direct3D 12 and Vulkan with `SdfFieldDeviceLawTests`. Keep the fixed-point and
HLSL formulas in agreement until the shared formula emitter replaces the
paired arithmetic. Carry author-facing parameters through
`CreationCanonicalizer` and the stamp emitters, then regenerate the schema.

## Field contracts that bite

- **One accumulator.** `mapCore` carries one running distance for the whole
  program. An intersection-family blend annihilates every earlier shape it does
  not overlap; field ops (`Onion`, `Dilate`, `Displace`) grow every earlier
  solid once the accumulator holds more than one object.
- **A subtraction is exact only where its subject is nearest.** Inside a carved
  void the contact field reads phantom surfaces; extend the carve past every
  point a body can reach, or build the void from union geometry.
- **An instance bound is an influence sphere** tested per sample. It must cover
  the primitive's reach, its field ops and its blend halo, or the bake clips the
  geometry at the sphere.
- **A field scope is a real per-sample cost.** Scoped segments skip the segment
  early-out, every push saves the whole running field, and every pop runs
  through the generic loop even where the rigid plan carries the chain around
  it (as the plan's head and tail). Never wrap one primitive in a scope for its
  Lipschitz factor; make the primitive 1-Lipschitz. Scope clamps
  (`SdfProgram.FieldScopeClamps`, `world.budget`) are field bounds, not measured
  GPU cost.
- **The CPU evaluator's rounding is part of its Lipschitz bound.** A product of
  two lengths rounded to the carrier keeps `2⁻¹⁶` of its value, a few bits at
  centimetre sizes, so a ratio, projection or nearest-sample comparison built on
  one reads a millimetre of noise and the field overstates its own distance.
  Round such quotients once
  (`maths-usage`'s Choose table). `SdfPrimitiveLipschitzLawTests` samples every
  door primitive at a centimetre and a metre; run it after changing a shape, and
  read `puck mesh audit --cpu --field-levels`' `lower/upper` witness (value and
  bracketed upper bound) to trace a group whose step scale fails.
- **Unbounded is a state, not a number** (`SdfBoundAlgebra.Unbounded`); bounds
  compose through the set operations in `SdfBoundAlgebra`.
- **CPU cull certificates live in `SdfFieldEvaluator.Cull.cs`.** A scoped
  instance's lowering candidates include its finite `FarDistance` seed after
  slack and pop scaling, not just its shapes, and slack accumulation must fit
  independently of the point carrier.
  `SdfProgram.RequireSegmentsStartAtTheWorldPoint` rejects inherited moved
  points across segment and instance boundaries; `ClosesAtScopeEdge` checks
  reads within the segment. `SdfCullAdversarialLawTests` compares cull
  certificates with the cull-off walk.
- **An interval rule whose width compounds shrinks the whole evaluator.** The
  CPU evaluator's frame (`SdfFieldEvaluator.Frame`) is the widest cube its box
  walk keeps bounded, and every query outside it is refused, which a sphere
  cast reads as an obstruction at its origin. A blend rule that reads its
  operands twice grows geometrically along a chain on one accumulator, and a
  few unscoped smooth unions can shrink the frame to under a metre. Bound a monotone blend by its corners instead (`SmoothUnionBounds`), and
  read `Frame` when every query far from geometry fails.
- **Deterministic versus presentation geometry:** use
  [sdf-authoring](../../sdf-authoring/SKILL.md#render-only-versus-deterministic);
  the fixed-point evaluator supports `SdfShapeType.Path` through `SdfPathSolid`.

## Capacity and emission

- Program words and instances grow on upload, and the dynamic-transform region
  grows to the frame's table, whose rows are the program's slots plus one root
  per rigid copy (a body), so a `world.reload` or a new body grows it mid-run.
  A frame that supplies fewer transforms than
  `RequiredDynamicTransformCapacity` throws, because a slot rendering at
  identity is a bug. Fix the emission so the frame supplies the transforms it
  needs; increasing a reserve cannot supply missing transform rows.
- A `GpuRegion` grows under whichever policy `GpuResidency.Select` gave it
  (`GpuRegion.Grow`): a staged region carries its destination on the GPU, and a
  ring or in-place region replaces its host-visible buffers and owes each the
  whole region; the owner retires what it returns after the following upload's
  fence, which also covers earlier readers and a staged carry. Create replacement
  buffers, retirement bookkeeping and the CPU shadow before publishing growth;
  a failed allocation preserves the old buffers, contents, capacity and bindings.
  `SdfWorldTables.EnsureDynamicTransformCapacity` prepares motion history before
  growing the region and publishes capacity only after both succeed.
  A Direct3D 12 buffer or image placed by `DirectXHeapArena` keeps its range
  until its owner calls `DirectXDeviceMemory.CountReleased` before the last
  `Release`; an owner that only releases the resource leaks its range and
  keeps the heap for the run. A device with
  a large host-visible device-local heap (resizable BAR) gives a small per-frame table a ring, while the CPU fake
  device's default profile stages every region, so a region path written or
  tested for one policy alone passes the device-free suites and fails on such
  a device. Test a region path under every policy, as
  `GpuResidencyLawTests.ARegionGrowsUnderEveryPolicyAndEverySlotReadsItExact`
  does.
- Large GPU buffers give their memory back. Both arenas (`DirectXHeapArena`,
  `VulkanMemoryArena`) are one `GpuMemoryPool` each, which holds the policy:
  first fit across a key's shared blocks, a block of its own for a resource
  past half a block that no shared block holds, freed as it empties, and one
  empty shared block kept spare per key outside pressure. `MemoryAccount.TrimRequested`
  reaches both arenas through `IGpuMemoryOwners` and `GpuDeviceMemoryWork`.
  `GpuMemoryPool.Trim` frees empty blocks and marks the existing live blocks
  for release on their last return, including a delayed fenced return. It
  never revokes a live placement; new blocks do not inherit an old request.
  A backend supplies only the native
  allocate, free and bind calls and finds a resource's placement again (a
  private-data token on Direct3D 12, a handle map on Vulkan). The pool reuses a
  range only once its resource's release returns it and sees no fence: a range
  a queue may still read stays held only because the owner retires the
  resource after those submissions. A staged `GpuRegion` slot's
  staging buffer shrinks to twice its flush (`GpuRegion.StagingFloorBytes`
  floor) once it holds four times more, and a relocated mesh region shrinks to
  its need (`GpuRegion.Shrink`). Upload heaps are system memory: a staging
  buffer kept at a whole region's size costs the process that much working set.
- Vulkan enables `sparseBinding` and `sparseResidencyBuffer` together only
  with a nonempty sparse queue family, preferring graphics. The device owns
  a separate binding queue when needed. `VulkanLogicalDevice.QueueSparse`
  takes a binding (or a checkpoint) from any thread and puts nothing on the
  queue: the store maps chunks from a residency's pack, which runs beside the
  frame thread. The queue's door (`GraphicsQueue`, `PresentQueue`, `WaitIdle`
  and the batch's hand-over) issues every queued operation in order before it
  hands anything else over (`IssueSparse`): one graphics checkpoint, each bind
  waiting the value before it, one graphics wait on the last. That wait is on a
  binary semaphore the last bind signals, never on the bind's timeline value:
  synchronization validation does not model `vkQueueBindSparse`, so a graphics
  wait on a value only a bind signals stalls its model of the queue for good,
  after which it checks no submission and reports `WRITE_AFTER_PRESENT` on
  presents (`VulkanQueueTimeline.BindSparse`). Keep any new GPU wait on a
  bind's signal binary for the same reason. A checkpoint
  reads the door before it takes its value (`GpuQueueTimeline.BeforeCheckpoint`),
  and the door issues nothing inside a checkpoint's signal (`Signaling`), so
  the timeline's values reach the queue in order. Both signals share the
  device's retirement timeline; a failed bind or join prevents further
  retirement proofs until teardown. `VulkanSubmissionBatchLawTests` covers
  both queue arrangements, an open batch and a binding queued from another
  thread. `VulkanGpuMappedBuffer` is the one caller: it returns a chunk's pages
  and destroys the buffer only through the arena's sparse retirement
  (`VulkanMemoryArena.RetireSparse`), behind the timeline value the issue
  answered, and a bind whose outcome is unknown strands what it covered until
  the device is torn down. Its unbound chunks are read by no kernel: a mesh
  word is read only through a record that names a placed mesh.
- The mesh region keeps no host copy of its meshes. Its host copy is the draw
  records alone (`GpuRegion.Shadow`). A landing job's words are packed from the
  `SdfMesh` buffers on a worker into a buffer of the landing's own and gathered into
  the region (`GpuRegion.TryOweGather`); a mesh moved on the GPU
  (`GpuRegion.TryOweMove`) passes through no host buffer, and the mesh region
  stages no word from the host at all (`SdfMeshRegionStore`). A region's moves record first, then its gathers, then its
  staged words, in one recording door (`GpuRegion.RecordCopy`), so a word written
  after a move never races it. A mesh's planes (positions, indices, normals, triangle materials and every
  level's) are a cache of its store entry: they are private to the mesh, and the one door to them is
  `SdfMesh.Held`, which only `SdfMesh.Hold` makes (a need, waiting for or running the restore). A mesh the
  library published from its store lets every plane go once it has stood unneeded for
  `SdfMesh.IdleSeconds` (`SdfMesh.ReleaseIdle`, run by each residency's store service, every unneeded one
  at a trim) and brings them back from the store when next held (`SdfMesh.Restore.cs`); the members,
  vertex members and influences stay. The entry numbers triangle materials by place, so a restore writes them in the
  ids the mesh carries (the `Restorable`'s materials, from `SdfMeshStorage.WritesMaterialsIn`), never the entry's, or a
  restored mesh shades with another program's materials. Read the planes under a hold and keep no view past it: a long-lived
  reader retains a mesh claim and borrows its planes for each query, as the irradiance scene does
  (`SdfMeshIrradianceScene.Geometry`); it keeps hierarchy metadata, with no vertex/index/material copy. A
  count comes from the mesh (`VertexCount`, `IndexCount`, `HasNormals`, `HasTriangleMaterials`), never a
  plane's length. `SdfMeshRegion.WriteMesh` takes a hold, so every region write, a coarsened copy run's
  included, reads resident planes; the owed set (`OwedMeshes`) holds a need for the owed meshes the latest
  list names so landing never waits on the frame thread. A hold of a released mesh on the frame thread
  reads and decodes its entry there (a renumbering does), so a frame-thread reader holds rarely. A
  published chunked mesh keeps no joined indices: read its chunks. Laws read planes through
  `tests/Shared/SdfMeshPlanes.cs`, which copies them through a hold.
- A scoped creation emits one instance, a scope-free one an instance per shape
  (`CreationStampEmitter.PerCopyInstanceCount`). `world.budget` prints the live
  cost sheet.

## The baked mesh

Every view renders meshes the program is baked into, with no field walk in the
frame. Read [mesh bake](mesh-bake.md) before changing the bake, the
contour, grouping, the mesh region or the store, or when a baked mesh looks
wrong. The contracts that bite most often:

- **One contouring:** `SdfSampledLattice` through `SdfDualContouring`; never
  write a second mesher.
- **A landed mesh is its planar polygons** (`SdfMeshPlanarMerge`, in
  `SdfMeshPathBake.Land`): a flat face's interior vertices go and every outline
  vertex stays, so no pixel changes. A change that moves or renormals a vertex
  there, or drops an outline vertex, does change pixels.
- **A landed mesh carries a chain of coarser levels** (`SdfMeshCollapse`, after the
  merge in `Land`; `SdfMesh.Levels`): half-edge collapses over the mesh's own
  places, one each doubling of the error from a quarter cell to 32 cells, each
  with its measured error. A corner's third face may take a vertex made at the
  neighbour's place with its own normal, past the mesh's own vertices
  (`SdfMesh.VertexCount` counts them; the mesh's own triangles name none), so read
  a level's vertices from the levelled mesh, never the contour it came from, and
  audit level zero through `SdfMeshAudit.Surface`, which leaves them out. A vertex
  within a level's error of a sharp turn keeps that level's distance bound but not
  its normal bound (`SdfMeshCollapse.SharpDegrees`). The region lays a level's indices and
  materials after the merged ones', so its triangles are numbered after them. A
  draw pushes its level above its index (`SdfKernelInterfaces.MeshLevelShift`,
  in a counted indirect draw's identity too), its record points at the mesh's
  shared level table (`SdfMeshRecord.LevelTableWord`). Every raster draw is
  indexed, the mesh region its index buffer (`SdfMeshOcclusion.RecordDraws`):
  the selection writes the level's indices' place in the region as the draw's
  first index (`sdfOcclusionEmit`, the draw's index word plus `sdfMeshLevelIndex`)
  with a zero vertex offset, so a vertex stage's vertex id is the vertex the
  mesh's index names (`sdfMeshWorldPositionOf`) on both backends, and a vertex
  several triangles share runs once where the hardware reuses it. Keep the draws'
  vertex offset zero: the vertex stage takes its vertex id as the mesh's own
  index, and the region's indices are each mesh's, counted from its first
  vertex. A fragment names its triangle as the level's first, which the
  vertex stage hands on flat, plus its `SV_PrimitiveID` (`sdfMeshRasterTriangle`),
  which on Vulkan needs the required `geometryShader` feature. A region copy hands
  the region to the draws' index reads (`SdfMeshRegionStore.Readers` holds
  `GpuStage.VertexInput`, `GpuRegion.ReaderAccess`), so a new writer of the
  region hands it on the same way. The surface pass reads the triangle the pixel names with
  no level of its own. The audit reads the merged mesh, level zero. The
  irradiance trace reads each static mesh's coarsest level within
  `SdfMeshIrradiance.TraceError` (`SdfMeshIrradianceScene.GeometryKey.Of`): its
  geometry borrows that level's indices for CPU queries; its instance records and bottoms
  address the level's indices and materials past the finer levels' in the region
  (`Geometry.FirstTriangle`), a hit's triangle is the level's own, and the
  diagnostics' nearest query adds the level's error to its budget. A scene built
  with no `traceError` (the offline field-level audit) traces level zero. Each pass's choice runs beside the box cull in
  `frame/sdf-mesh-selection.hlsli`, from `SdfMeshDetail`'s packed controls;
  `world.detail <level>` forces one level
  everywhere, and `world.detail auto` restores the choice.
- **Large static unions have independently drawn chunks** (`SdfMeshChunks`, before the merge). Their contour edges
  partition the surface, and every seam edge stays fixed at every level. The store holds the pieces; only those pieces
  enter the region. See the [mesh bake](mesh-bake.md#groups-poses-and-materials).
- **The field views are the one per-pixel field walk, and they are debug views.**
  The shading kernels (surface, views, glass) walk no field. The field pass
  (`passes/sdf-world-field.comp.hlsl`, `SdfKernel.FieldView`, acquired on demand
  only by a view whose fragment holds it, `SdfWorldPasses.Entry.RequestsField`)
  holds the one other `mapCore` call site: every query it runs (the visible
  surface, its march, the plane's four taps) goes through one rolled loop and
  one `sdfFieldQuery`, which walks each kept entry's run with `SDF_INSTANCE_RUNS`.
  Keep it that way: a second textual call of `sdfFieldQuery` inlines a second
  interpreter. Its entries are the last member of
  `SdfKernelInterfaces.LightAndSkyTables`, and `SDF_INSTANCE_RUNS` is behind an
  `#ifdef`, so the bake kernels' bytecode is unchanged by either (compare the
  deployed `sdf-mesh-bake*` bytes before and after an edit to them). A template's
  instructions stand at its own origin, so a per-pixel walk of the program alone
  shows every template stacked there and no copy where it is placed; the entries
  are what put each copy's field where its draws are. `SdfFieldSlice`
  (`world.slice`) still samples a square through the bake's points lattices for
  its PNG and statistics.
- **Winding is one contract across three places.** The bake winds outward
  faces counter-clockwise (`SdfDualContouring`), both backends declare a
  counter-clockwise face front (`GpuGraphicsPipelineDescription`, the two
  pipeline factories), and the opaque mesh pass culls back faces
  (`SdfMeshRasterPass.Description`; a cascade's exit layer culls front faces
  seen from the light, and its depth and the glass pipeline cull nothing). An
  authored mesh whose triangles close a volume is wound outward like the bake's;
  any other authored mesh is drawn in both windings and does not enclose
  (`WorldPlacementStamper.MeshOf`, `SdfMesh.Encloses`). Probe facing with `SV_IsFrontFace` in the
  mesh fragment stage and `world.debug-view depth`, on both backends.
- **A sampled field moves without a program rebuild.** `SdfProgramBuilder.SampledValues`
  names an `SdfSampledField` by handle; the frame carries its snapshots (`SdfFrame.Sampled`),
  the geometry hashes them, and the bake compares only `SdfSampledSet.Baked` (the handles an
  instruction samples), so a height field's heights moving restart nothing. A moved baked snapshot
  resamples only the reader groups (`SdfMeshPathBake.Revisit`, replanned from each group's
  planned box); a reader still baking keeps its bake and the newest plan waits as its
  `Successor`, so a field republished every frame still lands. Never compare the whole set
  in the bake, and never replan from `Low`/`High`, which the lattices narrow. Batch tickets
  leave `Taken` once through `SdfMeshPathBake.MoveTicket`, which both `Complete` and `Abandon`
  call, so a partial answer returns exactly its unanswered lattices. Each bake job writes the snapshots its groups sealed into
  its own `sdfSampledValues` table, so a lattice never samples a newer publication; never
  put sampled values back into program words or a shared GPU buffer the bake reads
  ([sampled fields](../../../../docs/rendering/sdf/handbook/sampled-fields.md)).
- **A displaced draw moves as it is drawn.** An instance's `SdfInstanceRange.Displacement`
  (`SdfDisplacement`) moves its draws' vertices with no rebake: a height field
  (`SdfHeightField`) bakes a reference (every raised column at `ReferenceCells` above the
  origin) and displaces it by its heights; a sheet (`SdfSheetDisplacement`, a placed net,
  emitted inside `SdfProgramBuilder.BeginDisplaced`) bakes its creation at rest and moves each
  vertex by the bilinear blend of its cell's node offsets. Instances carrying one
  displacement share its handle (`SdfProgram.Displacements`). The frame's sampled table
  (`sdfFrameSampled`) carries each entry's header (`SdfDisplacement.WriteHeader`, its kind
  first) and values, and every vertex read (`sdfMeshWorldPosition`, `sdfMeshWorldNormal`,
  `sdfMeshPreviousPosition`) displaces through `sdfMeshDisplaced`, which switches on the
  kind. A new reader of mesh vertices goes through that resolver, or it draws the rest
  mesh; a draw's box is `SdfDisplacement.Bound` of its mesh's (a sheet grows by its
  reach, to which every published offset is clamped), and a displaced draw is
  `IsDynamic`, out of the irradiance volume's static scene. A pack that moved displacement
  values notes every static displaced row as moved where it stands (`NoteDisplacedRows`,
  `conceals`), so the world's shadows redraw its rectangle though its box stood.
- **A mesh is a function of its geometry.** Groups are keyed by
  `SdfMeshGeometryBuilder`; anything the bake samples that the instructions do
  not hold leaves a stale mesh drawing after an edit until the builder hashes
  it.
- **Baked meshes persist across runs** (`SdfMeshStore`), keyed by geometry and
  the bake's identity: the bake kernels' bytecode and the IL of every method
  the bake's code reaches, across the `Puck` assemblies, read from the build
  (`SdfMeshBakeClosure`), and the entry format's version. No list names the bake's files: code it calls is
  covered, code it does not call is not, a checkout's path is not, and a miss
  logs the part that changed (`[sdf.mesh-bake] miss …`). The stage keys cover
  the decoders that restore their products. A hot-reload update to
  a type the closure declares members of folds into the code identity
  (`SdfMeshBakeClosure.Reads`, `CodeRevision.AppliedTo`), and the residency
  follows it before each plan and stage; an update anywhere else keeps the
  store. `puck mesh identity
  --build <dir> --against <dir>` names the changed members and the stages that
  can reuse products before any boot.
- **`puck mesh audit --world <file>` checks a bake without a GPU or a person
  looking**, against the CPU field; `--cpu` bakes offline so a contour or field
  change shows with no boot. Run it before calling a bake change done. A seam
  where two parts meet is judged at the level a close view draws, not at level
  zero: `puck mesh preview --level <n>` draws every group at that level, and
  `mesh audit --level <n> --images <dir>` draws a group's worst clusters there.
  A hard union of two curved shapes in one group contours its crease as teeth
  ([mesh bake](mesh-bake.md#contouring)).

## Performance and cost

Judge cost by counted work, code and disassembly; a wall-clock or GPU-timestamp
reading is evidence beside the counts of the same run on a quiet machine, never
the verdict alone. What a kernel costs on the hardware (registers, occupancy,
banks, coalescing, waits) and how to read it is
[gpu cost](gpu-cost.md).

```text
world.cadence off      # a still scene otherwise skips frames and reads near zero
world.rates off        # far or small work (far cascade, small windows, screens, bodies) otherwise updates at least 30 or 15 times a second, far bodies and tiny windows down to 5
world.debug-view rates # tint each rated item by its tier; world.rates lists each one's size and tier (the prior-art experimental/debug-world/range.md)
world.counters gpu     # per-pass counted work: dispatches, shape evaluations, texels, uploads
world.gpu-timing on    # per-pass timestamps; `world.gpu-timing timeline` orders each node's latest span on the queue's clock with the idle gap before it; every readout opens with the adapter's graphics clock over its window and the render scale, and a clock under 80% of the maximum (vsync lets the driver idle a light scene) means the milliseconds read high
world.budget           # program words, instances, scopes, segments
world.counters gpu.queue      # native executes, lists, signals and presents by category and split cause
world.counters render.record  # record jobs' host time per phase, serial sum and per-frame critical path
```

The bodies lever rates every stamp pool the presentation packs: the boot world's
and each routed scene's (a shared session scene among them), each by the views and
shadow cascades of its own frame (`WorldCreationInstances.ShadowBy`). A pool no view
rates poses every awake registration every frame and re-stages each of its mesh rows, which
shows as `capture` and `pack` in `host.frames` and as `sdf.creations.slots.posed` far
above the transform rows `sdf.transforms` packs. `world.rates` lists the bodies as of
the frames after its previous read: the pool rates only what it must pose, and rates
every body for the listing only for `SdfUpdateRateReadings.FramesPerRead` frames after
a read or while the tier tint is on, so read twice and keep the second.

Divide `gpu.queue` and `render.record` deltas by their `frames` deltas; [gpu
cost](gpu-cost.md#count-queue-work-and-record-jobs) reads them, and
[runtime contracts](runtime-contracts.md#1-image-lifetime-is-leased-per-image-and-per-reader)
owns the record job (`gpu.faults record <n>` fails one to exercise abandonment).

`world.counters gpu` runs to hundreds of kilobytes in a world with many graph
instances, past the 1 MiB an MCP result carries, so ask for what you need:
`world.counters gpu summary` (one `draws vertices texels dispatches` line per
node), `node sdf:world` (a node and the nodes under it), `pass sdf.world$mesh`
(a pass label, or its prefix by whole segments, in every node that has it; it
drops the lifetime, owned-bytes and outside lines) and `counter vertices` (a
count-name prefix). They combine, and `--json` takes them too. A text reading
past `WorldCountersCommandModule.GpuTextBudget` characters prints the summary
under a note. A pass label is not a node name: `node sdf.world$mesh` is refused
with a hint to use `pass`. The counts are read back a few frames late: the first
reading after a camera pose or a lever change can still show the previous
frames' work, so read twice and keep the second. A settled capture disables rated
updates but retains two-phase occlusion. Staged order is preserved within each
phase; an exact coplanar depth tie across phases can depend on prior visibility.

Attribute shading cost by toggling the live levers (`world.shadows`, `world.ao`,
`world.indirect`, `world.render-scale`) and isolate the raster with
`world.debug-view depth`. Compare the whole frame, not one pass. `puck counters`
boots a workload offscreen on both backends and `puck counters compare <before>
<after>` holds two reports to each other; a deterministic count must agree on
both backends. It has no default workload: `--world` and `--script` are required
(`tests/Puck.Counters/debug.puck` with `shadow.script.txt`, or the seated-avatar
`avatar.puck`). Both kept workloads are based on the fresh debug world
(`worlds/debug/debug.puck`); no workload is based on the gallery or the official
world yet. `world.debug-view` lists the
diagnostic images.

The frame bar, its devices, sizes and topologies are AGENTS.md's ("The bars").
`puck benchmark` takes its world with `--world` (default `worlds/official`) and a
`--route` that world authors (a `routes` row, or a `.puck` source whose test
blocks are the chapters); omitted, `--route` runs the standing set, whose legs
play the gallery module's `gallery-quick` and `gallery` routes. It opens the device profile's bar size
unless `--width` and `--height` name one. `bench frames` takes its world as a
positional argument (default `worlds/debug`) and opens 2560 by 1440 unless
given `--width` and `--height`. A reading at a smaller window says where time
goes and is not a bar reading, and it can hide a defect that shows only at the
bar's size. No gallery root authors a benchmark route yet: a gallery reading needs
one written first, as a `.puck` route source passed with `--route`. The
benchmark plays the authority in process unless `--remote` names one, and a
verdict names the device, size, backend and topology it read. The route runs in
the lead's quiet window: a lane that claims frame time names the passes,
counters and `host.frames` split it expects to move, with frozen builds from
before and after its change, as a measurement request for that window.

What the device can do is read at device creation (`GpuDeviceCapabilities`,
printed on `world.counters gpu`'s `capabilities` line), and each device meets
its bar by the path its authored quality table enables. A path that needs a
capability is a second implementation, held to AGENTS.md's "Upper hardware
enhances": it reads the same data, gives the same result within the still
tolerance, is measured to pay, and falls back automatically where the
capability is missing. A device's table is its `render.devices` row's own `table`, or
its tier's preset (`WorldDeviceProfile.TableIn`); a windowed boot applies it once
the device names its adapter, and the benchmark applies it again before its first
chapter (`--profile`). A table sizes storage through the levers it sets: its
indirect tier sizes the irradiance volume, its hit cache and its one device
table, the probe service's feedback table the views bind (`SdfMeshIrradiance.LevelsOf`),
all reserved as the volume first stages (`SdfLightingHold`), and its distant map's
texels size that map. The output-sized temporal history (`SdfWorldPackage.HistoryWindowWords`)
follows the display, not the table.

For a frame-time bar,
`host.frames` on the windowed host gives produce, simulate and their sum per
iteration (avg, p50, p99, max) and the worst iterations split into their
phases (simulate, begin, produce, present, wait) with their collections and the
pacer's lateness ([Puck.Launcher](../../../../src/Puck.Launcher/README.md)).
Produce is split into `produce-work`, the frame thread's own work, and
`produce-fence`, its time blocked on submission fences (`GpuFenceBlocking`,
counted in `GpuBatchedSubmissionFence`'s one wait door): a produce that grows
by its fence share is GPU back-pressure, not CPU work. Its usual home is the
upload's ring wait (`SdfWorldTables.SubmitUpload` waits the previous upload's
fence, so the frame thread waits for the GPU to finish the frame two back). That
holds only because an upload's fence answers from a hand-over of its own
(`GpuQueueWork.OwnsSignal`); a fence answered from the frame batch's last
signal makes the frame thread wait for the frame it just submitted, and the
CPU and GPU take turns (`produce-fence` near the GPU's frame time, interval
near CPU plus GPU). `host.frames` does not name the waiting site; a stack
sample taken inside `GpuBatchedSubmissionFence`'s wait does. `begin` holds the
process account's memory service (`DeviceMemoryReadings.Refresh`, printed beside
it in the worst iterations as `memory read … reserve … owners … trim …`, the
device reading, the device reservation, the sampled owners and a pressure trim)
and the presenter's own wait for the previous frames: begin less the memory
parts is that wait, GPU back-pressure. Direct3D 12's reservation
(`SetVideoMemoryReservation`) is passed in whole granules
(`DirectXVideoMemory.ReservationGranuleBytes`), so a draw-record growth moves
nothing. The `produce-work
parts` are `HostFrameWorkPart`s: `capture` is the residency's scene capture
(`SdfWorldResidency.Capture`: the composition's pose and transform pack, the
creations' drivers and effector surface probes, and the mesh dresser), never a
screenshot, so it costs whatever the scene animates with nothing armed; `pack`
is `SdfWorldTables.Pack`, mostly the changed mesh records
(`sdf.instances.records.changed` per frame; `records.posed` of them moved their
matrix alone and wrote only their pose words through `StagePose`). A draw riding
its frame slot moves with the slot's row and packs no record, so a moving body
counts in `sdf.transforms`, never in `records.posed`.

- **Shadow cost is per world, in the upload; read what each entry drew.** A world's shadows draw in its
  residency's upload (`SdfWorldShadows`), so `world.gpu-timing` shows no shadow pass; read the reports the
  shadows' [evidence](#the-worlds-shadows) bullet lists. A whole redraw draws every caster in a
  light box at each mesh's coarsest level whose error fits a texel, or a group's floor where its cell does
  (`sdfSelectionBandKeeps`); the entry's `ended-` counts say whether the turn or the cell ends its holds, and `owedall`
  means a change no box bounds (`MovedEverywhere`) redraws it whole. The measured `tri` counts each phase a caster draws
  in (entry and exit layers), about twice the selection marks' triangles. The selection marks (`world.residency`'s selection line) name each drawing.
- **A window whose extent swings rebuilds on a backoff.** A window a moving
  camera crosses requests a new
  extent every few frames; a resize build the request outran is discarded, and
  each discard doubles the advances the node waits before the next resize build
  (at most 32), cleared by an install (`ShaderPipelineRenderNode.Build.cs`,
  `AnExtentSwingingFasterThanItsBuildsBacksOffAndASettledOneInstallsAtOnce`).
  Without the backoff such a window builds and discards a graph every frame.
  Never hold a window's larger allocation instead (a shrink delay in the
  scheduler's footprint quantisation): that keeps full-resolution windows
  rendering and makes the frame GPU-bound.
- **One decision schedules a session view.** `WorldViewGraphHost.PortalSightOf` decides every
  session footprint and every root a filming camera gives a session it films (`RootFilmedViews`):
  the frustum test (`WorldPortalVisibility.Sees`, no facing test, since a slab's back and sides
  sample its image) against the consumer's current composed camera, then the views lever's hold of a glass
  whose larger dimension falls within an authored zero-refresh row (`WorldRenderSettings.NestedRefresh`).
  `PublishPanes` finishes demand after camera placement; display shares are measured before small-glass pruning.
  A reappearing view releases its rate floor immediately. Visibility reads `IWorldViewScenes.TryVisibilityCamera`,
  never the last-rendered camera retained for picking; an unknown current camera keeps demand conservatively.
  A session rendering
  where nothing shows it is a demand that bypasses this decision: `world.budget`'s live frame line
  names each instance's demand (`root` for a filmed root), and `world.rates` lists held views as
  `@held`. A settled capture (`IRenderGraphInstances.SettledCapturePath`) turns the graph host's
  levers off. `SdfPortalSight` supplies completed per-consumer slab tests from the mesh pass's existing
  farthest-depth pyramid. `SdfMeshOcclusion` dispatches one additional workgroup through `sdfOcclusionMaySee`
  and reads its result only once its node proves the frame slot complete. A verdict reaches the host frames after
  its camera, so each test also asks `sdfOcclusionHiddenWithin` whether the slab stays hidden from every eye within a
  reach (`SdfPortalSight.Capture`: eight of the eye's latest steps, 5 cm to 2 m), reading the pyramid's nearest chain
  (header flag 64, built beside the farthest only for a pass with portal sight): it widens the slab's region by the
  parallax an occluder at the region's nearest depth can show across the reach, and needs that region whole on
  screen. `SdfPortalSight.Occluded` is the one door: a slab is hidden only for the camera its test ran for, or for a
  later eye inside that test's reach. The test takes the occluders' depth surface as closed across its steps, so a hole
  a nearer occluder hides from the tested eye is assumed absent; that is where the guarantee stops. A changed slab,
  unknown result, or replaced view/program retains demand. Occlusion is presentation evidence from an earlier completed
  frame; moving occluders carry that delay. Settled captures and non-occlusion cull modes bypass it.
- **A hidden window renders until its world is resident.** `WorldViewGraphHost.ReserveArrivals` keeps one window,
  and the windows on the way to it, at `WorldPortalVisibility.ArrivalShare` for each world a rendered view leads to
  whose `SdfWorldResidency.MeshesFirstArriving` holds: a group owing its first mesh or the first detail over its floor (`SdfMeshPathBake.OwedGroups`), or a staged draw waiting for its mesh; a retier or another residency's landing is no arrival. A
  world the sight has not wanted for `SdfResidencyParking.PressedSeconds` (`SightLetGo`, disabled when 0) takes no window: the render
  observes its residency, so a kept window would hold a world nobody approaches from parking for good. A
  residency's bake samples, its meshes land and its probes trace only against an upload that binds the bake's program
  (`SdfWorldTables.BindsBackgroundWork`), and a pack moves what that binds without uploading it. So every residency the
  frame's minimum serves (`SdfWorldResidency.OwesPreparation`) is also staged, after the packs and before any render is
  scheduled (`SdfWorldPasses.StageMinimum`), and each frame's upkeep pumps its work against that upload between
  minimums: a routed scene no view renders still bakes and lights. An idle park passes over a residency whose meshes are
  making their arrival; pressure parks it. In `world.residency`, a residency whose `uploads` stand still while
  `unbound` in its `gpu-work` counts every pump and `owed` stays above zero names a staging path that skipped it.
  `gpu.faults lose` makes every residency land again, a quick check of that path.
- **A view's storage follows what is shown.** A session view no schedule renders for
  `WorldViewGraphHost.ParkedShrinkFrames`, while its glass asks no footprint (out of sight, held or occluded), renders
  at its least share until its node installs that extent (`ReserveShrinks`, which reads the node's installed `Extent`,
  never the schedule's, and keeps every window on the way to a nested one rendering with it), so a window walked
  through gives back the per-pixel storage of the extent it was last seen at; the small image stays for the face's
  emission. A view the display reaches through a consumer that asks nothing of it reads `waiting`, not `unread`, so
  the count is of schedules that did not render it. In `host.memory families 0` the `session` family falls a few
  seconds after its windows leave sight. A new view kind that renders into an image of its own takes the same rule, or
  it holds a display's storage for a glass nobody sees.
- **A pass that reads far above its kernel's cost names memory first.** When the process's device ledger
  (`host.memory`'s `pool device` `peak`, plus `usage-beyond-ledger`) passes what the system budgets it (`segment local`
  `budget`), passes that touch moved memory wait for it, and `world.gpu-timing` charges the wait to whichever pass
  touched it, so a pass can read many times its kernel's cost. Read
  `host.memory` and `host.memory families 0` beside any such reading before reading the kernel; `host.memory peak`
  orders the families by what each held when the device last stood at the most it ever held (`at-peak`), which names
  the holders of a benchmark chapter's `deviceMemory.peakBytes`, where each family's own `peak` is taken at a moment of
  its own
  ([the frame budget](../../../../docs/plans/frame-budget.md#where-the-memory-goes)).
- **A frame captures only what it reads.** `SdfWorldPasses.BeginFrame` serves every held residency's upkeep
  (`SdfWorldResidency.Upkeep`), captures the host residency, which places the cameras, and serves the minimum of the
  residencies that owe one (`SdfWorldResidency.OwesPreparation`): one residency a frame, the one longest past the
  slowest view tier's period without a capture, on a frame that rates views; every owed residency on a frame that
  rates nothing (the views lever off, a locked tick, a converging capture, an unpaced host). A day that turns keeps
  lighting settling for good, so a minimum served every frame captures every held world every frame. The runtime
  then seals its roots and footprints (`RenderGraphFrame.Seal`) and captures only the instances
  `RenderGraphScheduler.ReadersInto` marks (`IRenderGraphPackageFactory.PrepareRead`), in rounds until none is new, and
  asks `IsUnchanged` of those alone. The reader walk shares the scheduler's cadence and demand calculation. A rated
  view only asks for its residency when it is due. A graph installed mid-frame still stages
  late (`SdfWorldResidency.Staged`, counted). `world.counters sdf.captures` reads residencies held against captures
  run, the minimums served and held, and the residencies packed and uploaded beside others. A world the sight has let
  go (`SdfWorldResidency.SightLetGo`) owes no minimum and parks on the pressed wait, its arrival included.
- **A still world behind a window is not composed again.** A routed scene shown through windows alone answers a
  capture from the content it holds while the invariant in `SdfWorldResidency.ContentHold.cs` holds: two full
  captures in a row composed one content (`SdfWorldTables.CaptureContentSignature`, read after the pack), no early
  record of the frame source or its dresser moved (`SdfCompositionFrameSource.TryRefit`, `WorldRoutedScene.TryRefit`),
  and the latest full capture is younger than one period of `SdfWorldResidency.ContentHoldHertz`. A frame whose views
  stand reuses the packed frame; one whose window moved is the held content with the fitted views
  (`ISdfRefitDresser`), packed as any frame. `world.rates off` turns it off with the views lever. A new input a routed
  scene's dress reads joins `WorldRoutedScene`'s `DressRecord`, or it shows up to one period late. Each residency's
  `captures` line in `world.residency` and `sdf.captures.content-held|content-refit|content-still` count it.
- **Residencies pack and upload on the pool.** A captured residency's frame is packed in
  `SdfWorldPasses.ReadsPrepared` and its upload recorded in `SdfWorldPasses.RendersScheduled`, each as one
  `JobClass.Frame` fork with a residency a partition; the steps before and after each fork stay on the frame thread
  ([runtime contracts](runtime-contracts.md#1-image-lifetime-is-leased-per-image-and-per-reader)). A
  caller that needs a residency's packed frame before the fork calls `SdfWorldResidency.Prepare`, which packs it
  there and then. `host.frames`' `pack` part is the frame thread's wall time across the pack fork, its own partition
  and the join included; the workers' share is not in any part.
- **A camera cut costs an ordinary frame.** The irradiance volume's gate is never held across a scan of a window or a
  table (`SdfMeshIrradiance.Upkeep.cs`, `SdfMeshIrradiance.ProbeCache`): a window move publishes at once, and the
  refill and the probe caches' retention, growth and releases each take a bounded run of slots a hold.
  A layout replacement allocates and clears its host keys off the gate (`PrepareVolume`), then staging exchanges
  the ready buffer while readers retain the old one through the epochs. Until then the installed volume draws.
  `ForgetPublication` replaces the hit allocation state as a whole, with no owner sort or per-owner free.
  Runtime irradiance is device-owned: there is no CPU feedback mirror or full-volume upload. `RecordCommit`
  publishes both records and previous-light history after every job of the batch completed, and a trace places
  its hits in the hit cache, each as one scatter of the shared region-copy kernel
  (`GpuBufferStridedCopy.RecordScatter`), so a job records a fixed count of commands however many probes it holds.
  The service's overrun report names the probe job's kind (`ISdfGpuWorkClient.KindOf`). CPU queries read
  bounded cages through `SdfMeshProbeGpuWork.ReadRecords`; [mesh GI](mesh-gi.md) owns their pending state.
  A frame whose bake's demand measure still runs dresses what the groups hold instead of joining it
  (`SdfMeshPathBake.StandsWhileMeasuring`), and the demand points hold that frame's observation until the measure is
  collected (`SdfMeshDemand.MayChange`, `ApplyStaged`); a tick-locked frame, another program or a changed copy layout
  joins. `host.frames` names what is left as `lightingwait` and `demandwait` among the produce-work parts (measured
  on the frame thread only), beside `sdf.mesh-gi.gate-waits`, `refill-*`, `cache-*`, `query-readback-records` and
  `sdf.residency.demand.join-waits` and `frames-stood` in `world.counters`.
- **A dress walks only what moved.** `SdfMeshDresser.Dress` skips its group walk while the bake's product revision and
  copy layout revision stand; `SdfMeshPathBake.Replace` (the group list's one writer), Restart's clear, the
  `Group.Mesh` setter, `ShowOwn` and `FinishReplacements` move the product revision, so a new change to what
  `FrameAccess` exposes (a group's shown mesh, its tier, the list) moves it through one of them. Rigid copies come
  through the composition source's copy journal (`SdfFrame.MeshCopyChanges`, a `GpuChangedRows` read by a
  `GpuRowCursor`), which the dresser and the bake's layout check each read. `sdf.instances.dress.groups-visited`,
  `.groups-stood` and `.copies-visited` count it. A slot's rows read its units alone (`DrawBinding.Repose`), so a slot
  that moved at the units its bindings were posed at walks none of them (`SdfMeshDresser.m_slotUnits`,
  `sdf.instances.dress.slots-spared`), and binding a row to a slot forgets that record (`ForgetSlotUnits`); a row that
  came to read anything else of its slot would stand stale, so it goes through `Repose` and that record. A rigid copy's
  root slot is past every group's, so the walk stops before it.
  The host draws arrive with a journal too: `SdfMeshDrawComposer` composes each producer's draws (a scene's statics
  and stamp pool, `WorldSceneMeshDraws`; the composition's emitters) and copies and owes only the rows a producer's
  journal names, which the dresser's host cursor reads.
- **A response swaps copies, never the program.** A delivery that moved only placement holdings stays out of the
  readers' rebuild watch (`WorldClient.HoldingRevision`, `WorldSessionMirror.ComposingRevision`; the delivered rows are
  judged, before live values are bound). A responding static row, or one riding a body, is a rigid copy whose catalog
  holds a template for every creation it can show (`WorldRigidAssets.ReconcileStatic`), so the sweep moves its copies'
  template range and pose alone (`WorldRigidAssets.PresentHoldings`, `PlaceStaticCopies`, `PackRiding`). The program
  composes again only through `HoldingComposeRevision` (a responding row the catalog refuses: glass, a pattern of
  riding occurrences, a riding creation with volumes, or a row while it shows an animated creation, which the stamp
  pool registers by the creation it shows, `WorldCreationInstances.PoolOwns`) or `StaticTemplateRevision` (a template set the latest emission did not write); a new path that
  presents a response goes through one of the two. A solid row's response still rebuilds the presentation query field
  whole (`WorldFramePresenter.RebuildStaticField`).
- **A pack visits only what woke.** The stamp pool and its rigid bodies (`WorldRigidAssets.Pack`) each keep an awake set, so a frame costs the registrations something woke, never
  the pool: a body's presented inputs through the source's journal (`IWorldStampSource.BodyChanges`, which
  `WorldClient` fills as it resolves poses and admits snapshots), a leased state cell through the mirror's change log
  (`WorldLeaseWatch`, `WorldStateMirror.TryChangedSince`), a replay cursor or cue coming due (a deadline heap; nothing
  walks the pool to tick it), and the registration's own continuation. The header of
  `WorldCreationInstances.Awake.cs` lists every cause and its one door: an input a pose reads that neither the
  journal nor the change log carries must wake its readers there, or a sleeping registration draws a stale pose. A
  held pose (`RateOwed`) sits in a 32 m cell; each pack tests each occupied cell's box once against the views and
  cascades, leaves the members of a cell nothing may show asleep and wakes the rest to rate themselves.
  `WorldCreationInstances.VisitCount`, `WorldRigidAssets.VisitCount` and `sdf.creations.registrations.visited` count
  the visits. The composition reads only the rigid copies a pack names (`ISdfSceneEmitter.MeshInstanceChanges`) while
  every emitter's `MeshInstancesRevision` stands.
- **The pose pack forks by registration.** `WorldCreationInstances.PackTransforms` decides every visited registration in a
  serial pass (`BeginStep`), poses the woken ones across the `JobPool` as one `JobClass.Frame` fork, a run of
  registrations a partition (`PosePartitions`, through `Pose` and `PackRegistration`), and settles them in pool order (`EndStep`). A partition writes only its own
  registrations and slot ranges and keeps its scratch on its own stack; anything shared it would write (a list, a pool
  field, a counter that is not interlocked) belongs in `BeginStep` or `EndStep`. A rig that reads another body
  (`Registration.ReadsBodies`) poses after the fork, so a new read of another registration's pose goes through a body
  read or it races. The state mirror's slot table takes a lease's first acquisition from many partitions under one
  gate (`WorldStateMirror.Acquire`); its install, refresh and apply never run during the fork.
  `sdf.creations.registrations.forked` counts the forked poses.
- **A program's bake plan is made on its build thread.** The composition
  source hands each program its background build finishes to
  `ISdfFrameSource.ObserveBuilds`, the residency plans it there
  (`SdfMeshPathBake.PlanAhead`), and the first frame that draws it re-plans only
  the groups it cannot keep (`SdfMeshBakeGroup.Refresh`). Editing either file
  changes the bake identity: check `puck mesh identity` before booting.
- **Static placement emissions survive program rebuilds.** `WorldStaticPalettes`
  keeps each immutable row's `SdfProgramBuilder.Emission`: instructions and
  profile tables, plus its volumes and mesh draws. A response emits the swapped
  rows alone. The cache also checks the prototype, palette ids and extent,
  resolved frame, text catalog and isolation mask. Retained recolor windows
  bind to the new builder's material scope; never retain the old builder through
  a scope. A same-sized mesh draw list stages changed records even when meshes
  swap, while the arena leaves existing mesh addresses standing.

## Seeing a change

- A lockstep frame waits for its composition's program build and its mesh bake.
  A completed mesh is still pending until `Dress` includes it: a load can finish
  between dressing and preparation, and testing only the worker would certify
  the partial mesh list. `IRenderGraphPackageFactory.WaitingOf` keeps a rendered
  package incomplete while its residency's bake is pending. The host
  holds that tick; exposure adapts once the complete frame supplies its meter.
  A capture freezes the authored frame, then dresses newly completed meshes.
- Lockstep irradiance waits for both the current static scene's build and its
  probe trace (`SdfMeshIrradiance.Stage`). Waiting only for the trace can render
  no volume on the first frame, or the preceding scene on a replacement frame.
  The CPU irradiance law compares the first staging of each against a completed
  trace; looping staging calls until a write appears would hide that defect.
- An image source owns its extent even when a buffer graph consumes it. Propagate
  its demand without multiplying by the buffer consumer's zero pixel footprint
  (`RenderGraphScheduler`), or a cold conversion can finish building and never
  install. A package whose last frame is incomplete cannot stand unchanged
  (`RenderGraphRuntime.CollectUnchanged`): its pending sources still need renders.
  A retained "building" reason alone does not prove a worker is still building;
  inspect the live schedule and completed build as well.
- Screen-light reproduction must compare source bytes, not just graph publication
  numbers. `MachineVideoSourceUpload` numbers uploads, while a queued machine's
  video read takes the native frame due at the position its world's machines
  present (`WorldMachinePresentation.PresentedTicks`), which outside lockstep follows
  host time. Equal publications can therefore feed different images to
  `ScreenEmission`. Lockstep uses the existing
  synchronous machine advance before rendering. A fence wait, readback or GPU
  validation can mask this worker race by changing pacing; diagnose the CPU
  video bytes and native frame version before changing GPU barriers.
- Build: `dotnet build src/Puck.SdfVm -c Release -nodeReuse:false` runs DXC
  (needs `dxc` on `PATH`). A Windows build of one project builds DXIL only, and
  a World run of it refuses `--backend vulkan`; run Vulkan from a solution
  build or with `-p:PuckShaderSpirvEnabled=true`. A build of one suite under
  `tests/` builds SPIR-V (`tests/Directory.Build.rsp`). Shader outputs come
  from the per-user shader cache; never copy bytecode between trees.
- Run it and look: the lead starts a World with `puck_world_start`
  ([puck-world](../../puck-world/SKILL.md#the-live-world-is-shared); `windowed: true`
  under a GPU lease), edits, runs `world.shaders.reload`, captures, and ends it
  with `puck_world_stop`. A lane boots no World: it builds and asks for the run
  as a verification request (AGENTS.md, "Code first, verification after"). A
  claim about how something renders rests on an inspected capture of a settled
  scene; say which backends were looked at. The lead's batch pass adds a
  windowed Vulkan boot whenever the batch changed rendering or GPU code
  (AGENTS.md, "The bars"), on a gallery root while the debug world is not
  validated. A boot bakes the groups the mesh store does not hold; a reboot of
  an unchanged world loads its completed meshes, and an empty `--cache-dir`
  bakes all of them. A cold bake of a large world can span thousands of rendered
  frames, while simulation advances many ticks per frame. Before capturing the
  finished scene, use `world.wait bakes <seconds>` and require its settled
  result, then check for `[sdf.mesh-gi] done` in the log. A tick wait or
  `world.wait ready` alone does not establish that all meshes are present.
  A large world's full probe convergence takes minutes after the bakes
  settle, and before it a view shows the sky-only ambient: whites and shadowed
  faces read blue-grey where the converged lawn bounce reads warm green-yellow.
  A backend pair captured without lockstep at different convergence states
  looks like a colour divergence between backends; it is not one (`world.indirect off`
  reproduces the unconverged look). Compare backends under lockstep, which waits for the trace.
  A byte comparison sets `world.lockstep on` before the first tick in both legs,
  then waits for bake settlement before requesting the still. An ordinary settled screenshot converges temporal views
  but does not request `SdfFrame.ConvergesLighting`; it can capture before a background GI
  trace finishes. Pin the camera and tick in both legs and use lockstep's
  held scene/refill/trace drain for the comparison: the frame answers waiting with the
  stage it waits for (`SdfMeshIrradiance.Convergence`) while the loop holds the tick, and the console answers between.
  A program or presentation-field build answers the same way and never blocks the frame: a frame source names the
  build in `ISdfFrameSource.Waiting` (filming nothing while no program fits the slot layout), the residency keeps its
  frame and withholds its views (`SdfWorldResidency.SourceWaiting`), and `world.wait` releases naming it.
  Keep each code build's completed private mesh store for warm comparison
  legs: sharing one directory does not share payloads across changed bake
  identities, and silently turns the second leg into another cold bake.
  `world.rate pause` also stops tick waits: several timing reads separated by
  `world.wait` then repeat the same completed GPU window. Use separate control
  requests spaced in wall time when measuring a paused scene.
- Device-free suites: `dotnet test tests/Puck.SignedDistance.Tests -c Release --no-build`
  after a `-nodeReuse:false` build (ISA packing, Lipschitz, bakes) and `tests/Puck.Shaders.Tests`.
  Anything that answers a bake lattice on the CPU (`MeshCpuBake`, the SdfVm laws' kernel stand-ins) places
  each sample with `SdfMeshBakeRequest.SampleAt`, as the kernel does: a slab keeps its final lattice's
  origin and counts its planes from `SdfMeshBakeRequest.Slab`, so a copied grid formula answers a slab at the wrong
  planes. A CPU gradient is the fixed-point walk's exact one (`SdfFieldEvaluator.TryExactGradient`) wherever that walk
  covers the sample; only a sample whose walk meets an op without a dual takes taps, which lie
  `SdfMeshBakeRequest.TapSpacing` out as the kernel's do, widened only where the evaluator cannot resolve them
  (`SdfMeshCpuField.TapSpacing`), and `mesh audit --cpu` counts the tapped samples on a `cpu taps:` line. Cross-backend
  parity (`puck parity --world <file>`) needs a parity world with its
  `<stem>.contract.json` and `<stem>.sdf.json` beside it, and the only ones
  committed sit under `experimental/`, which is never run; until a live one
  exists, compare the two backends' captures and counts.
- A capture fixture in a sandbox without a desktop monitor replaces every
  authored desktop capture source (a desktop graph and the screen it produces
  for) with `source.color`, and removes that screen's `padPointer`. Offscreen
  hosting alone still tries to open the authored capture source. Today only the
  old debug world authored one (prior art in `experimental/debug-world/desktop.puck`);
  no live world does. Use a private copy of
  the whole package with the same entry filenames: a renamed wrapper changes
  document identity, so a back-reference into the package can instantiate a
  second copy of the world. Keep device-machine screens intact and disclose the
  desktop substitution in the capture report. After a suit change, allow its rule to run and check the
  residency's `[sdf.mesh-bake] done` log before capturing with
  `world.wait bakes <seconds>`: a tick wait alone can show the old form,
  which draws until every group of the new one has landed
  ([forms](mesh-bake.md#the-mesh-region)). Clear an operator camera with
  `view.override camera auto` before switching to a following motion layout.
- GPU captures, device faults and the validation layers:
  [kernels](kernels.md#captures-faults-and-validation).

