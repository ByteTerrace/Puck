# Mesh baking, sampled fields, and GPU residency

Evaluating a complex Signed Distance Field (SDF) at every pixel through raymarching is too expensive for real-time multi-view scenes with soft shadows, reflections, and global illumination. Puck decouples field evaluation from frame rendering: a background pipeline asynchronously bakes SDF programs into watertight, feature-preserving triangle meshes, places each distinct geometry once in sparse GPU memory, and shares both the meshes and per-frame scene tables across every view of a world. Once a scene finishes baking, a settled frame evaluates zero SDF instructions on the GPU.

This guide explains how Puck turns mathematical distance fields into compact triangle meshes, computes exact gradients without blurring creases, brings data-driven voxel grids and dynamic water surfaces into the pipeline, manages sparse VRAM without frame-thread stalls, and overlaps CPU table uploads with GPU rendering.

## The bake

An SDF program describes a scene implicitly as a distance function *f*(**p**). Rather than rebuilding the whole world whenever a single prop moves or a player steps through a portal, Puck splits every program into independent **bake groups**: all active shapes riding one dynamic transform slot, one static placement union, or the unowned world segments. Each residency schedules its groups in group order on a background GPU queue so finished groups land one by one into the shared mesh library—if a view leaves mid-bake, completed groups stay cached and never re-bake on return.

```mermaid
flowchart TD
    PROG["SDF program (bake groups)"]
    GPU["GPU sampling (mask, value, dual gradient, root)"]
    DUAL["GPU crossing selection and smooth dual solves"]
    CPU["CPU topology, sharp or bounded solves and material cuts"]
    OPT["Planar merge and LOD collapse"]
    CACHE["RAM library and 8 GiB disk store"]
    ARENA["Priority arena (3-word vertices)"]
    VRAM["1 MiB sparse mapped VRAM"]

    PROG --> GPU
    GPU --> DUAL
    DUAL --> CPU
    CPU --> OPT
    OPT --> CACHE
    CACHE --> ARENA
    ARENA --> VRAM
```

A field dispatch holds up to **192 lattices** and **2²¹ samples** inside the portable 16 KiB uniform buffer limit. The value kernel walks the group's ordered instance runs directly, or the world directory for a world lattice. Each 64-sample range splits across two 32-lane groups. The walk retains only distance and material for each parent field and reduces work counters within each wave. Batches with derivatives also build instance masks (`sdf-mesh-bake-mask`) for the gradient and edge-root walks.

Geometry dispatches use the same point and result buffers. The lattice skips cells whose eight corners have one sign. It submits every mixed cell in traversal order, including those whose neighbours own all the crossing edges. The crossing kernel reads two faces' signs and ownership flags, then writes the cell mask and edge starts. The lattice restores the original cell order and sorts its 64-bit edge keys. The contour kernel solves three to six tangent planes around the crossings' mean in the cell's local frame. The host builds world-space crossings only for interpolation, merges and crease placement. A nearly parallel system keeps its small pivots by aligning one axis with the first plane normal. A clipped solution, a crease or a residual near the acceptance limit passes to the CPU solver. Small batches stay on the host.

> [!WARNING]
> The shader interpreter merges world segments and selected instance ranges in a single loop with no uniform-flagged fast path. Keeping a separate linear all-segment walk beside it causes NVIDIA's Direct3D 12 compiler on Turing GPUs to miscompile the branch and evaluate the entire program for every group, baking nested shapes empty or stealing neighbor materials.

### Adaptive refinement, dual contouring, and material cuts

Standard Marching Cubes places mesh vertices strictly on grid edges, which inevitably bevels sharp corners and hard mechanical creases. Puck instead uses **manifold dual contouring**: inside every cell whose eight corners straddle the zero surface, Puck solves the tangent planes of its edge crossings with a quadratic error function (QEF) to place one vertex per surface patch directly onto sharp edges and corners, then emits one quad per sign-changing grid edge linking the four surrounding cells.

Each group goes through five stages on the engine's job pool, as background `Bake` jobs ranked by the group's demand, between GPU sampling rounds:

1. **Coarse-to-fine lattice.** A coarse bounding lattice tightens the group's surface box. A single member normally fits up to **65 samples along its longest axis** at a minimum spacing of **1.5 cm** before refinement. Unions use budgets for the volume and each XY sample plane, allowing longer runs along a narrow shape. Creations can specify an authored `finestDetail` spacing (default **2 mm**, clamped to 1–50 mm) for thin plates, bevels and relief. Folded shapes emit per-copy bounds so thin rails cannot slip between coarse samples.
2. **Adaptive refinement:** Coarse cells subdivide down to **5 mm** (up to 4× per axis, or 8× inside declared detail regions) wherever a cell holds multiple surface patches or an edge crosses a thin sheet or narrow gap measured relative to the field's local slope. Ordinary sharp box corners stay unrefined so they remain crisp, transition cells contour smoothly without T-junctions, shallow-angle gap cells fit lines (`ClosingPoint`) reported as `ClosedCrossings` in `SdfMeshAudit`, and thin sub-cell sheets close before contouring so knife-edge rims never fray into holes.
3. **Roots and outward facing.** The surface pass brackets measured sign changes. If a gradient points against the change from inside to outside, the contour keeps the root and discards its tangent plane. The lattice edge fixes the quad's outward direction. Within 15° of edge-on, the sum of the cell patches' directions decides. Both fine and merged cells also reject a triangle that faces against all three of its mutually agreeing corner normals. The contour discards a disconnected speck only when its bounding diagonal is shorter than two contour-cell diagonals and it holds fewer than 1% of the largest component's quads. Refinement therefore protects small pieces and cavities that the original grid could barely resolve.
4. **Welding, field projection, and crease splitting:** Solved vertices not pinned by a crossing are checked against the field in a second round and projected back onto rounded fillets along the gradient. Nearby vertices closer than 0.15 fine cells weld shortest-edge-first without breaking manifold topology or flipping quads inward, quad diagonals choose the best outward split, and shared vertices split wherever adjacent faces turn past **25°** so hard edges shade cleanly without dark smoothing fringes.
5. **Material boundary cutting:** A final pass samples materials 0.5 mm off the surface at each vertex and quad quarter center. Mixed quads bisect their edges over four GPU rounds to pin the material seam to 1/32 of an edge and split triangles cleanly across creases. Before planar merging, `SdfMeshShell` checks edge incidence at welded positions across normal and material splits. When two creases would share a stored position, the second can take an unused adjacent grid point within 80 µm, moving each copy at that site together. The same pass separates coincident diagonals and splits straight T-junctions at their existing vertices. A missing patch stays open for the mesh audit to report.

An air gap can narrow to a line inside a cell. A thin solid can also end in a crease there. The two sharpest opposing tangent planes determine a common line. The contour joins the sides of a thin solid only if that line enters the cell.

A thin sheet next to another solid can hide a gap between two inside samples. The planner looks for a steep approach on neighbouring lines. At an exposed corner it can also check the midpoint against the projected field. Where a gap still falls between fine samples, the lattice probes the predicted opening and keeps it only if the field confirms air. It uses the sheet's measured depth to place the nearer face. A touching pair stays joined.

Two outside samples can straddle a taper beside a thick cell. Where the neighbouring rows give no evidence of a thin sheet, the planner can probe the projected field at the predicted meeting of two steep approaches. When the greater fall alone spans both outside distances, it sets the slope for both approaches. A negative reading asks for fine samples around that edge.

Final closure requires the two local slopes to meet inside the solid. It extends the far face through its zero to estimate the near sample's depth and joins consecutive rows where a taper changes sides. A crossing displaced by closure keeps its lattice position. If the measured normal lies across that edge or points inward, the crossing uses the edge's outward direction.

After welding a small field program, `SdfContourRims` checks suspect faces against the projected field at their centres. Opposite sign changes on the same axis at two corners trigger a check even when the normals agree. The solver first tries moving one corner, including along the tangent that increases signed area. If that fails it can slide the entire triangle along a lattice axis. It tests the displaced vertices against the field and every incident face against the field and its lattice direction before applying the move. Larger programs with regional indexes use their measured crossing normals throughout placement, welding and the choice of diagonal.

After the material cut and shell repair, an indexed program checks each triangle centre against the field in mesh order. Even a smooth fan with consistent shading normals can lie on the wrong side of a thin sheet. For meshes with at least 256 triangles, a GPU bake submits up to 16,384 faces per gradient request. It measures the fixed-point centre and a point on each side along the geometric normal. Only a clear outward slope at all three points with strictly increasing distance can pass directly. The CPU checks all other centres, including every centre of a small mesh or an offline bake, and builds the list of neighbours at each welded site only for a correction. The bake's `kinds` line counts all three GPU rows per face under `fan`.

A material cut can put the centre of a newly split triangle on the other side of a sharp rim. Compact fields check those triangles after bisection and check opposing faces at each welded site once the shell closes. If a turn and an axis slide both fail at a narrow crease, the solver tries half its usual signed-area margin once per corner. It can move the corner along the field normal to bring it back within the surface tolerance while preserving that projected area. A correction must pass the field and winding tests on both sides of the seam. All shading copies of the position move together.

On the RTX 4070 with Vulkan driver 621.47, `puck shaders statistics --kernel sdf-mesh-bake` reports 96 registers, 0 B private and 0 B shared memory at subgroup size 32. The stored water-arc mesh and the twelve stretched gallery exhibits have zero open or non-manifold edges, flipped triangles and uncovered samples.

### Work across bake units

A group retains its refinement plan, sign blocks, sorted crossing keys and contour planes between worker turns. The same lattice and contour operations also run synchronously for offline consumers. Refinement follows the original cell order, including the sheet pass's sorted distinct revisit list. Crease projection builds adjacency once and moves vertices in order, so later projections see earlier moves.

One iterator owns each geometry packet through submission, readback and consumption. It suspends with no worker held. The continuation keeps the stage's CPU clock across the device wait. At most 65,536 sign rows or 8,192 patch rows travel together, and the GPU service fits each kernel's cost to its measured time per row. When a larger slot needs provisioning, the service retries the same packet under the next deadline. The residency census reports queued packets, the retry count and the oldest working group.

A group's surface search issues one row per distinct crossing. The GPU processes disjoint windows of each request. If a program rebuild keeps the group, the windows already issued still count. Each new window waits for the current program and glyph bindings and uses its sampled field handles. Replacing the group retires the request.

The crossing plan stores keys and cell signs. On a uniform grid the high-side cell owns a shared edge, including the outer face where the grid ends. At a change of spacing the sort coalesces duplicate keys. The surface row count includes both gradient samples and crossing edges. Only the distinct edges price the contour.

Once these counts are known, a visible bake under a host bar reserves the larger of two peaks before allocating crossing answers or issuing a surface window. The surface needs the answers and one input window. Extraction keeps the answers and needs contour scratch and a geometry packet, after returning the input vectors, edge rows and sample keys. Offline work can still resize its slot between stages. A refused increase holds only the live inputs. Under an active host profile, the selector sees the denied workspace alongside blocked reads and unstored copies. It can give back detail to fund the request. A stage still blocked after the exchange window drops its work, returns the previous draw or tries a coarser tier. `parked-stages` and `workspace-refusals` distinguish current waits from abandoned stages.

After a refusal the previous mesh keeps drawing. An arrival tries a cheaper rung and stays pending if it has nothing to draw. The bake keeps the request for each affected rung, including followers, shared bakes, floors, lighting traces and ladder fills. A ladder spends no attempt on a host refusal. `SdfMeshPathBake.ResumeRoomWaits` checks `MemoryAccount.ReadHostRoom` even when demand stands still. The last runnable job can use the headroom within the profile. A lattice needs its workspace and the shared readback window together. A parked copy into the library reserves play workspace while it holds its source. A fresh publication charges the mesh planes directly against the bar.

Even a completed mesh needs room for one staging word to land. That reservation leaves the host headroom intact. If the minimum transfer cannot fit, a coarser mesh would face the same refusal. An arrival stays named in the region and the transfer resumes in place. A replacement can give the draw back to its predecessor and request its tier again once staging fits.

`world.residency` separates temporary shortages (`room-waits`, `room-wait-peak`) from requests too large even for an empty allowance (`capacity-refused`). The latter name a group, requested tier, operation, allowance, required bytes and capacity. These requests stay refused until the settings permit them. Both cases keep uncovered arrivals pending (`room-wait-arrivals`) and appear in the reasons for an unsettled bake. `room-read` shows current room and `room-refused` counts listed groups whose CPU product lacked room. The cumulative `room-refusals` counts producers, while `room-resumed` counts individual rungs restarting, including followers. The `[sdf.mesh-bake] room-refused` and `room-resumed` lines identify the requests.

A bake group charges both scratch and completed planes to its memory owner. Welds, fan edges, reverse witnesses and sample tables belong to the stage that uses them. As each plane's count becomes known, the stage writes directly into `SdfMeshStorage`. The group keeps those native planes through publication, including any planes read from a checkpoint. Parallel pieces take child scopes so one worker can grow its tables without changing another worker's list of allocations.

Weld tables store the first vertex index at each position. Each lookup reads the current position span, so a growing buffer can move between calls. Indexed positions stay fixed until the last lookup. Before the material cut builds its mesh, the group reserves space for edges whose endpoint materials disagree. It also reserves space for faces where all corners agree but the quarter centres reveal a material island. Each such face adds a centre and needs midpoints on its edges. The cut counts each welded edge once, including edges that two quartered faces share.

Bake groups and irradiance scene builds use the process account's authoring workspace. The admission window covers one second of the landing rate per GPU slot, currently 960 MiB across all producers. A new producer counts live workspace and promised work. A bake prices its admitted lattice, then the retained contour, then the mesh's placement size. The physical pool reserves every continuation's full scratch space and the entire readback capacity. Only the estimated output and live answers count toward the bake's share of the landing window. The first runnable job and continuing stages still use the pool's progress rules. A scene reserves space for the selected triangle levels and then replaces that estimate with the actual number of braid entries in its top level. A refused rebuild leaves the upload pending.

The material cut, flattening, merge, chunk split and level builders validate immutable planes in blocks through `SdfMesh.Construction`. Cluster selection partitions centroids at the median, preserving the paired sort's equal-key decisions. A pass over the original ordinals restores each half's triangle order.

Welded sites retain their vertex grid through planar merging, chunking and simplification. Shrinking a level's bounds leaves the grid unchanged, so a surviving site decodes at the same position. When a level grows past that grid, the joined mesh uses the bounds of all pieces to fit a common grid.

Releasing the final lattice reduces the group's reservation to the inputs still held. Each split, material cut, merge and storage step reserves its next peak on that same slot. If growth has to wait, the pool holds the continuation and keeps its input reservation. Material query buffers return before the cut builds the mesh.

`puck bench startup worlds/debug --bake` creates an empty `cold-cache` directory per sample, verifies the private mesh root and selects demand policy. Neither the package nor an installed player's writable store participates. The report records the root and each residency's granted rows, actual GPU field rows and loads, including views that retired before the last census. A load in this sample reuses a mesh produced earlier in the same run. The shared `sdf.mesh-cache` counters `samples-granted`, `field-rows` and `fine-samples` include later fills through the final census. Returned tickets still count as grants. Each completed GPU value, gradient or surface window contributes its rows once to `field-rows`, independently of timestamps.

The [bake on the pool](../../reference/jobs.md#the-bake-on-the-pool) describes ownership during readback, checkpoint capture, shared loads and asynchronous publication.

### Dynamic frames, skinning, portals, and terrain source tiles

Static groups bake in world space, while dynamic groups bake in their transform slot's local frame using hashed relative poses so a moving object produces one deterministic mesh and renders at its live transform. When a single smooth blend spans multiple transform slots, a final classification round tags each vertex with its owning slot; during each frame's upload, the `pose` compute pass transforms skinned vertices once into a shared posed buffer ahead of all views and shadow cascades. Moving boolean cutters outside the skin act as quantized operands that replan the group when stepped once `OperandSettleFrames` (6) holds; relief currently refuses operand owners (`CreationMotionPlan` / `PUCK030`), `WorldPlacementStamper.SourceTilesOf` splits static relieved creations while pooled root surfaces emit unclipped operand keys, solid contact reads rest cuts, and lane erosion/morph frame inputs are not yet revisited by `SdfMeshPathBake`. Scattered placements stream copies out to `WorldPlacementScatter.StreamReach` (`thinTo` when thinning is authored) and tag each instance (`WorldScatterInstance.ThinRank`, `SdfMeshThin`); live camera views size copies smoothly by distance in `sdfMeshThinScale`, while irradiance and distant shadows read streamed copies unthinned.

When a dynamic body straddles a portal whose destination lies in the same world, its draw clips against the portal plane (`SV_ClipDistance0`) and emits a carried copy transformed onto the counterpart side.

Large static terrain with procedural relief does not bake as one giant group or voxel grid. Instead, Puck partitions any static relieved creation wider than one tile into overlapping world-axis **terrain source tiles**. Each tile clips the field to its padded cell so neighboring tiles close seamlessly without cracks ([source tiles and their seam rule](#source-tiles-and-their-seam-rule)) and prunes away shapes whose padded bounds cannot change sign inside the tile. An octree affine enclosure check discards wholly air or wholly solid tiles (`SdfFieldEvaluator.TryBoundsBeforeClosingBox`, reporting `SdfBakeBoxSign.Empty` or `SolidWithCaps` and `SdfFieldEvaluator.ChartSlopeBounds` single-crossing surface metrics when surface reporting is enabled) before emission and certifies an interior solid core so distant tiles hidden behind a hill or horizon never request fine bake tiers.

#### Source tiles and their seam rule

Each terrain source tile (`WorldPlacementStamper.SourceTilesOf`) is an ordinary bake group with its own tier, demand box, floor, and content identity—never assuming a height field, so overhangs and caves follow the same rule:

- **Overlap margin**. Each tile's surface hull grows by one thirty-second of the grid edge, clipped to the creation. Only the parts of a cut inside an adjacent tile's box are eligible for coarser closing faces.
- **Buried faces**. The bake checks the tile's own field before intersection with its box. The interval must stay solid across the complete slab, padded for gradient taps and rounding. A rectangle with consistent crossing signs can share one contour block up to the tile's coarsest spacing. The surrounding certified margin must span half the longer side in cells, rounded down. The planner splits a longer run until the margin fits. This leaves at least one full cell next to an uncertain rim and prevents a long strip from pulling neighbouring triangles across a crease. The CPU audit reports the number of grouped cells.
- **Independent tiers**. The overlapping face rectangles are part of the tile's geometry key. Changing a neighbor's current tier or visibility leaves the key unchanged.

A closed mesh can still leave a gap beside another closed mesh. `SourceTileSeamLawTests` uses the CPU audit bake to check a tilted wall stamped with the standard 1.5625 m relief spacing. It checks every rung's open and non-manifold edges, then pairs the rungs independently. Rays along the wall test whether the solid intervals overlap. Rays across the wall and through the crest test whether at least one side encloses each interior point in the border strip. This samples the fixture's geometry. It does not bound the error of every relief field or measure its appearance in motion.

### Planar merging, LOD chains, and content-addressed caching

Dual contouring emits one quad per grid cell even across flat walls. Before publication, **planar merging** finds contiguous coplanar regions with matching material, skin owner, and bit-identical vertex normals, strips interior vertices, ear-clips holes with exact orientation predicates, and flips edges toward Delaunay triangles while leaving region boundaries edge-for-edge intact—cutting triangle counts by roughly 40–60% on typical worlds.

An **LOD collapse chain** then simplifies each mesh across doubling error budgets (from 1/4 cell to 32 cells, bounding surface error, normal deviation from 2° to 30°, and crease/material fidelity), keeping only levels that save at least 25% of triangles. Raster passes pick the coarsest level whose projected error fits 0.45 display pixels when coarsening, 0.5 when holding a level, or 1 shadow texel; glass and unboxed draws always render at level 0.

Every finished group is keyed by a 128-bit geometry hash covering its instructions, side tables, canonical material order, bounds, and relative poses, then cached in two tiers:

- **In-memory library (`SdfMeshLibrary`):** Shared across every residency in the process so portal worlds and returning bodies reuse meshes instantly, remapping only triangle materials when palette IDs differ.
- **Persistent disk store.** `SdfMeshStore` keys a finished mesh by geometry and bake identity. A later boot can read it without sampling again. A newly requested detail tier can still require a bake. The store retains complete sets, protects those leased by running processes and replaces corrupt entries by baking again.

By default, the store leaves a sixteenth of its volume free, up to 16 GiB. Below that reserve the bake can still record its identity, but the store skips new mesh files. A lone `.identity` file therefore does not prove that a set was evicted. The store logs a pause with the directory, available bytes, reserve and shortfall, then logs recovery when a later write sees enough space.

In `world.residency`, `store-finished-written` counts completed file writes, `store-finished-skipped` counts writes skipped for the volume reserve, and `store-finished-failed` counts failed attempts. `store-volume-available`, `store-volume-reserve` and `store-volume-shortfall` report the last volume reading in bytes. `store-writes-dropped` counts discarded background work such as sampling and contour checkpoints. It cannot tell whether a finished mesh was saved.

The RTX 2060 player at `fc80c83abb` completes `world.wait residency` with only 14.6 GB free against a 17.1 GB reserve. It skips 1,357 finished writes and lands all 1,424 groups in 849 seconds, ending at `owed=0B` and `holes=0`. With writes enabled the first landing takes 1,044 seconds. Restarting loads 1,315 meshes with no misses in 26 seconds. These counts describe the settled state.

When a write is skipped the host can hold the entire mesh. The selector includes outstanding copy requests in host demand. If the host cannot admit one, unstored detail can yield to a standing floor even before its own landing completes. The library releases its cache claim after the replacement takes the floor. Draw and transfer leases retain the old payload through their last reader. `evicted-unstored` counts the bytes offered back through these replacements.

A stored read needs space for the entry, its expanded payload and the native mesh planes at the same time. If the host declines a read, the bake keeps the entry valid and reports the known demand to the selector. Each retry checks scratch and output together. A lone reader can use headroom for scratch while its output must still fit under the bar. After 120 prepared frames of shortage, an interactive replacement gives the draw back to its predecessor. An arrival without a predecessor can try the next coarser stored tier. When none remains, the group reads the entry again as soon as it can fit. Offline bakes and ladder builds keep the requested tier.

Cache-only native planes count as cached memory. A residency claim moves them to live memory. Trimming removes the cache claim while leaving the mesh discoverable for as long as another consumer holds it, even with a zero-byte retention budget. The library shares in-flight disk reads across trims. The counter `sdf.mesh-cache.duplicate-decodes` records any completed decode that finds the geometry already published.

A landing holds a need on its planes until the copy finishes. Released planes return in place. The frame pump requests missing planes and continues with ready work. A refusal of scratch memory or destination planes leaves the entry valid and queues a retry under memory admission. A missing or damaged entry invalidates the geometry. `world.residency` reports restore deferrals, misses and frame waits separately.

The mesh region reserves its host-visible requests, packing buffers and staging ring under `SdfResidencySelector.RegionStagingOwner`. Its request headers form the floor. A flush reserves a replacement before it allocates, including any old ring that submissions still read. Retirement returns that reservation with the last reader. A refused flush leaves the copy owed.

GPU services share wall-clock credit. A busy service can bank one display period per slot or 100 ms, whichever is longer. It may still queue only one frame allowance ahead of the next frame. Each split lattice uses its own latest timing alongside the service estimate. The host measures the submission interval from before the call into the driver so a short job that completes inside the call has a valid timing.

The irradiance scene borrows positions and level indices directly from mesh storage. Once upload chunks own the GPU data, the last reader releases the CPU traversal nodes and triangle ordinals. Placement descriptors and braid bounds remain available for reuse. A later CPU query or replacement device reconstructs the tables it reads. `trace-scene-cpu-array-bytes` reports traversal storage and `trace-scene-descriptor-bytes` reports the retained descriptors.

Probe placement writes directly into each batch's native result rows. Relighting consumes those rows in place. Each in-flight stage owns its input words, origins, ray counts and answer buffers through the last device call. The memory account reports these under `sdf.mesh-gi.batch-results` and `sdf.mesh-gi.probe-staging`. A completed listing releases their capacity. If the volume closes first, the probe service holds the buffers that outstanding calls can still reach.

### Which cells the surface can enter

The coarse search narrows a group's box to the samples the surface can lie within half the finest spacing of (`SdfMeshPathBake.Refine`), and a final lattice refines the region cells the surface can enter, those whose nearest corner lies within half the cell's diagonal $R$ of it (`SdfSampledLattice.Plan`). A corner within $R$ of the surface reads no more than the field's **local modulus** over the cell at $R$: the most the field can change between two points of the cell $R$ apart. A unit-Lipschitz field's is $R$, but a creation scope that applies a trailing relief or smooth blends across warped shapes is clamped at its pop by its worst bound $L_{\text{scope}}$, so its field changes by far less than $R$ across most cells.

For a static group, both refine paths read one `SdfLatticeAdmission`, built from each instance's `SdfAdmissionProfile` (`SdfProgram.AdmissionOf`). For a scope whose shapes compose to the bound $L_0$, carrying a relief of slope $L_g$ and amplitude ceiling $A$, a cell's threshold is

$$\frac{L_0 R + \min(L_g R,\ 2A)}{L_{\text{scope}}}$$

A coarse cell beside a relieved wall therefore admits by the relief's true swing $2A$, not by its slope across the whole cell. The profile composes this per instance exactly as `SdfProgram.AnalyzeLipschitz` composes bounds, then takes the greatest value over the whole instances whose bounds meet the cell (rather than individual shapes inside a scope):

- A relief counts only where its masks can be nonzero—within a ball about its mask regions when its chain maps them to world space by a similarity; a relief whose chain is not a similarity or whose masks are unbounded counts across every cell.
- A source tile's closing box counts only in cells that meet the box's boundary.
- A cell that no instance's bound meets, and every cell of a dynamic, world, clamped, glyph, sampled or operand group, keeps the unit-Lipschitz threshold $R$.

### A region cell in two rounds

Before reserving fine samples, `SdfSampledLattice.Plan` uses the curvature stencils of ordinary detail regions to test for a crossing inside each coarse cell that passed the modulus test. If the corners agree on the sign and their smallest magnitude exceeds half the sum of the largest absolute second differences on each axis, the cell requests no fine samples. The comparison uses field units, so scaling the field also scales the threshold. Detected thin sheets and gaps, their face and edge neighbours, multi-patch cells, glyph bounds and explicit gap supports keep their own sampling rules.

When a coarse cell is marked for refinement solely because it overlaps a detail region, fine union member, or narrow gap—with no thin sheet or multi-patch topology detected at coarse spacing—most of its interior is usually empty air or deep solid. Evaluating every fine sample inside it wastes GPU work, so eligible region cells refine in **two rounds**:

1. **Round 1:** Halves every axis whose split is even and at least 4 (keeping full splits on smaller axes) and samples the corners of the resulting sub-cells.
2. **Round 2:** Measures at full resolution only the sub-cells the surface can actually enter; every remaining sub-cell interpolates linearly from its Round 1 corners.

Inside a sub-cell of edge lengths *h*ₐ, trilinear interpolation error is bounded by $\frac{1}{8}\sum_a h_a^2 \max|\partial_a^2 f|$. Puck estimates curvature directly from Round 1 second differences: a sub-cell stays interpolated only when every measured sample in its closed box lies strictly on one side of the surface and the smallest distance magnitude exceeds half the sum of the largest second differences at its corners. That threshold is **4× the smooth error bound**, guaranteeing that thin sheets kinking between Round 1 samples trigger refinement while flat planes refine only where crossed, regardless of field scale.

In periodic stacks of slats or planks separated by narrow gaps, opposing field kinks inside neighboring solids can cancel out in Round 1 second differences. Gap regions therefore carry an explicit geometric support, and Round 2 measures every sub-cell intersecting that support while applying the second-difference test everywhere else.

The planner reserves essential cells and finds the finest common split that serves every region within `SdfSampledLattice.MaxFineSamples`. Spare samples go to finer gaps first, then smaller regions in order of cell count. Each upgrade doubles the available grid along each axis while keeping coarser grids nested. The planner counts shared samples once for equal grids. Rejecting an upgrade restores the earlier strides, including finer splits already admitted for overlapping regions.

The unmeasured ring around a finer region contours on the same grid. Its outer faces can contain a neighbour's measured samples, so the crossing walk tests those faces directly. Inside, each of the four lines bounding a row interpolates linearly along X. The walk uses their minima and maxima at each end to skip spans that cannot cross zero, with a margin for rounding. The remaining work scales with the shell and the crossed surface. `SdfSampledLattice.RingCellsVisited` counts the fine cells it tests.

Three invariants keep two-round refinement crack-free:

1. Thin-sheet cells always refine densely. A neighbouring sheet can flatten one approach to a valley. Where both outside samples fall inward, one slope spans both distances and adjacent lines agree, the planner asks for fine samples. Where the next solid covers one flank, the planner also measures a steep fall and rebound if the predicted depth exceeds both outside distances and nearby lines agree along each transverse axis. At a taper, it follows the sheet into its first thicker cell when the depth inferred from both flanks exceeds the sideways change at both samples. Sheet closure keeps the stricter two-sided test and changes measured samples only.
2. Glyph bounds, thin cells, multi-patch cells and single-round splits always measure their full grids. Multi-patch cells also measure their face and edge neighbours so both patches retain their crossings before the transition ring starts. A thin sheet keeps its direct measurements and any measured neighbour at the rim takes its full grid.
3. Every fine cell the surface can enter has all eight corners measured within the sub-cell bound, and sign-block marking stays a strict superset aligned to whole sub-cells.

The main bake and the field-level oracle share `SdfFieldCertificate`. When the interval walk costs more than the GPU samples it saves, the last coarse search can still certify a final slab block. `SdfMeshBakeRequest.TryEnclose` tries the nearest sample to the block's centre first. If that reading leaves the result uncertain, it checks the other corners of the surrounding coarse cell. One reading must cover the farthest corner of the block with allowances for rounding on both grids.

Both proofs keep a surface band of three cell diagonals in field units. When the field's certified step scale turns that band into at least one diagonal of spatial clearance, every cell touching a skipped sample is clear of zero. Otherwise the proof includes one extra cell on each side of the block. A pulled-back last block counts its overlapping samples against the saving.

A coarse sample can also answer a fine vertex when the field's reciprocal Lipschitz bound proves its sign through every incident edge. The planner keeps exact queries for thin sheets, multiple patches, glyphs, interpolation grids and first-round stencils. A compact list maps the remaining GPU replies back to shared sample slots. At crossing selection, a refined cell with the same certified sign throughout its interpolation support needs no gradient rows of its own. The bake report's `certified` counts omitted slab samples, fine queries and uniform cells separately.

### Floors, eviction and one placement per world

Large worlds with portals, mirrors, and split-screen seats must fit inside a bounded VRAM pool without popping holes or duplicating geometry across views.

#### Tier ladder and safety floors

A release fills each ladder from coarsest to finest. Temporary workspace shortages keep the fill pending. Once a group draws its own geometry, a rung that exceeds the host's entire capacity sets the limit for this profile. The fill can settle there. The request stays visible under `capacity-refused` and resumes if the profile grows. An arrival still missing its first draw stays pending even at that limit.

Every bake group lives on a power-of-two spacing ladder starting at 1 mm ($\text{cell}(t) = 1\text{ mm} \times 2^t$, up to *t* = 24). For each group, Puck picks the coarsest rung whose cell stays below **0.5 display pixels** at the nearest demand point, guarded by √2 hysteresis and an 8-frame hold so cameras parked near a threshold never thrash between tiers.

An arriving group bakes a floor before its first detail. A window adds demand through its fitted aperture at the height visible on the display. A shared scene takes the union of its own seats and windows. A second scene for the same authority does not inherit the boot camera. Hidden groups wait behind readers. When the library or a replan supplies detail directly, the bake fills its missing floor through the replacement queue while the detail stays on screen.

On a compact body with declared detail, the initial floor lattice can split the longest axis of the nine-sample grid once more. If every axis already fits within eight 1.5 cm cells at the body's scale, the spacing can tighten further to keep the longer cell dimensions within 1.5 times the shortest. Both adjustments stop at the declared detail.

Below `SdfMeshTier.Floor`, the ladder continues to `SdfMeshTier.Coarsest`. Each step doubles the requested spacing. A single solid or a blend whose member bounds all overlap keeps at least nine samples along its longest axis. A group whose members are spread apart can coarsen across the gaps. The lattice adds exterior samples around the original box.

The bake measures an outer shell half a cell diagonal thick in field units using the median surface slope. A solid keeps its original surface when its interior spans a pair of neighbours on every axis and every sample added by the shell can reach a lower value through faces inside that shell. Each descending chain must end inside the original solid. A bounded search checks local minima on folds. An isolated minimum or an inconclusive search keeps the shift available for subcell parts.

An interior witness allows half the shift if every sample the full shift would add remains inside or next to a surviving sample across a face. A lattice with no crossing estimates the field scale at its nearest measured approach. The shift stays below the first exterior sample so the contour has an outside ring. A shifted surface skips the additional closure used for unshifted thin sheets. The coarse band, fine answers and CPU and GPU edge searches use the same surface.

After connectivity is fixed, the bake checks solved vertices and creases. It also checks ordinary vertices on a rung whose certified offset places the shell over half a contour cell from the original surface. An eligible vertex can move back toward that surface within the winding limits of its incident faces. The projection aims for a quarter contour cell of support. Solved vertices and creases keep at least a quarter of the original offset. Ordinary vertices keep at least half. Where the measured slope falls below half the lattice's typical slope, the full offset stays in force.

An empty rung that a view needs steps toward the floor. If the nominal floor is empty too, the bake checks one finer rung where available and promotes a recovered surface.

`SdfMeshTraceJudge` checks coverage in both directions. At its closest eligible view the floor cell spans half a pixel, so the draw test allows two cells of separation. The lighting test uses a quarter of the finest probe spacing. `SdfMeshLibrary` keys each verdict by the bake, geometry pair and tolerance. A witness stops at the first triangle within reach. A floor that misses coverage yields to the finer product, even if the coarse mesh remains usable for lighting. An unpredicted cut or motion that outruns a previously complete view keeps its image while missing visible geometry lands. On first arrival the composite fades the scene, including sky seen through missing geometry, to full haze at the nearest missing floor's demand box. The selector still sees the entire requested view. `floor-missing` counts groups waiting for coverage. `haze-frames` counts visible preparations covered this way. `holes` and `hole-frames` count missing groups and frames left without coverage. Withheld frames show no new image. `floor-hold` and `floor-held-frames` identify the current hold and the number of preparations withheld for floors.

`world.residency` reports groups still awaiting their floor in `floor-not-ready`, terminal bake failures in `floor-bake-failed`, refused floor placements in `floor-evicted` and coverage promotions in `floor-promoted`. A device loss clears the old tables' resident counts and completion stamps. The CPU products remain available for landing on the next device.

#### Choosing the static geometry that probes trace

The lighting check first tests the group's existing floor against the finer surface. A static, opaque, non-emitting shape whose floor fails can keep one additional mesh for lighting, **trace tier B**. The bake picks a cell at most a quarter of the smallest spacing of the finest probe window whose rays reach the group's box. Before publication it uses the finest configured level. The candidate must be finer than the rejected floor and stay on the shape's available ladder. It can skip several rungs.

The bake reuses an available product or fills the requested rung behind visible work. The candidate has to pass the same two-way witness check as the original floor, including the quarter-metre tolerance and witness limit. It gets no display row. The trace scene uses the drawn mesh until every piece of the accepted candidate stands in the mesh region. A failed check, an unavailable candidate or a reclaimed placement leaves the drawn mesh available to lighting. A camera-driven change of display tier carries the checked product with the same shape when the material numbering still matches.

In `world.residency`, `trace-admitted` and `trace-declined` count lighting verdicts on ordinary floors. `trace-tier-b` counts groups using the alternative and `trace-tier-b-bytes` counts their distinct mesh payloads. `trace-tier-b-pending` counts groups awaiting a product, verdict or placement. `trace-tier-b-refused` counts refused placements. The separate `trace-tier-b-admitted`, `trace-tier-b-declined` and `trace-tier-b-unavailable` counts distinguish successful checks, failed checks and missing products.

#### Device pressure

The region budget moves demand in half-rung steps up to the floor. `SdfMeshTier.BiasQuietFrames` is the quiet interval before the bias steps down. `SdfMeshPathBake.TakeLandedRungs` adopts a finer rung only after the bake lands it.

- **Parking and budget split:** `SdfWorldPasses.ParkUnobserved` parks unobserved residencies (`SdfWorldResidency.Park`) through the device-loss table-release path after `SdfResidencyParking.IdleSeconds` (or `SdfWorldResidency.PressedParkAfter` under pool pressure), keeping last images while waking. The parked bake keeps completed meshes and returns interrupted replacements to their last complete draw. Unless another residency still depends on the work, it retires unfinished groups and releases their reservations when the last job or GPU ticket returns, even if no further frame arrives. Waking replans the missing groups. `SdfResidencySelector` divides elastic room under `MemoryAccount.SpendLimitOf` (9/10 of a segment's budget) by what each residency last asked for (`SdfResidencyGrant.Wanted`, evenly when none asked), while `SdfMeshStore.RetainedSets` retains the 4 most recently used sets whole.

#### One placement per world

Regardless of how many seats, portals, or diegetic screens view a world, each distinct geometry occupies GPU memory once through four mechanisms:

1. **One shared mesh buffer per device:** Every residency attaches to the same presentation mesh region and owns only its own lightweight draw records and look entries.
2. **Unified scene demand.** Routed scenes choose tiers from all seats, windows and sky layers that draw the live scene. A camera reading a settled far product adds no demand for live detail.
3. **Material-only renumbering:** When a second program assigns different palette IDs to an already-resident mesh, only its triangle material words are uploaded; vertices, indices, and skins reuse the resident words.
4. **Live revival:** Even after the RAM cache evicts an entry, lookups check meshes still resident in any active world before decoding a duplicate from disk.

#### Compact 3-word vertex layout

Each vertex in the shared mesh region occupies just **3 `uint` words (12 bytes)**, preceded by a 12-word (3×4 transform) header encoding the mesh's bounding box:

| Word | Contents | Precision & dual-use role |
|---|---|---|
| Word 0 | High 16 bits of signed-normalized `X` and `Y` | Read directly by ray-tracing BLASes as `R16G16B16A16_SNORM` (`X`, `Y`) |
| Word 1 | High 16 bits of `Z` + low 5 fine bits each of `X`, `Y`, `Z` | Gives rasterization full **21-bit** precision per axis; ray tracing ignores the fine bits and reads `Z` |
| Word 2 | Signed 16:16 octahedral unit normal | Decoded in shaders; zero for meshes without vertex normals |

Because the disk store, published CPU planes, GPU mesh region, and irradiance probe acceleration structures all share this exact layout—with zero buffer duplication—a closed mesh of *T* triangles with LOD levels takes roughly 9.5*T* words instead of 11*T*, saving about 14% of VRAM and upload bandwidth.

#### Priority placement and eviction

Every placement and eviction runs through one strict priority order:

1. **Floors named ahead** (never displaced by other work).
2. **Newly named draw meshes**, ordered by measured priority whenever required words exceed free space—displacing ahead-products (largest first) before ever refusing a draw.
3. **Ahead-products** (refinements and body form swaps landing beside active draws so transitions never show holes; dormant body forms stay outside VRAM).

Unreferenced meshes remain as retained slack up to **32 MiB** so returning bodies reuse them without re-uploading, and arena compaction moves at most **32 MiB** per plan.

When a fixed pipeline replacement needs room, the account can promise it the held elastic bytes above the floor once. The region counts the union of required draw meshes and kept floors, including shared geometry. Each bake offers its lowest-ranked replaceable detail to `SdfResidencySelector`. A winning bake exchanges only as far as the next world's offer and only while both the detail and its floor have current device placements. The floor remains drawable through the change.

Every eighth upload, opaque, glass and shadow consumers return selection marks keyed by table epoch, row and entry generation. A selection by any consumer protects the mesh. The view that could draw each placement must report 128 uploads of continuous disuse before that detail becomes speculative. Dropped or stale evidence returns the classification to unknown. The rendered eyes protect nearby geometry in every direction.

The selector budgets observed tiers first. Only a standing detail with a drawable floor can offer its bytes back. A mesh shared with another client or a floor contributes no reclaimable bytes. Speculative detail yields first, and returns only when spare capacity has covered its footprint for twice the bias quiet period. Each repeated eviction doubles that wait. Entering reach or using the surface in a new view restores observed demand. Read `speculative-bytes`, `speculative-evictions` and `speculative-returns` alongside `detail-bias`.

If either the draw or look table cannot grow, the tables keep the highest-priority placements, breaking ties by distance and then source row. They compact rows and shared looks together. Pick readbacks retain the original row map. `draws-shed` counts missing capacity, and `reach-shed` counts rows entirely outside the occupied reach.

After detail eviction, sustained pressure releases unseen worlds first (rung 4), then observed windows in increasing order of display area (5). Their consumers see the authored fallback. A displayed root protects its world even when a seat has crossed into a routed scene. Pressure then shortens the occupied world's reach from the outside in (6). The outer fifth fades into sky haze, leaving the document's interaction and targeting range clear. At the minimum (7) the selector retains coverage and reports `minimum-shortfall` in bytes. Queued retirements reduce the outstanding pressure. Recovery restores occupied reach before windows, with a quiet interval between returns.

For a contiguous region replacement, `gpu-carried` counts the live mesh bytes that follow the submitted device copy into the new buffer. A stale page lease or unfinished landing cannot follow that copy. `gpu-moved` counts moves within the region. Read both beside `written`, `owed`, `owed-frames` and `hole-frames` to distinguish relocation from a new landing.

#### Approaching a portal

`WorldPortalReach.TryForecast` intersects the seat's delivered velocity with the facing rectangle of a mapped door. The body must reach the opening within `render.residency.lookAheadSeconds` (default 1.5 seconds, zero disables the forecast). A parked destination gets extra wake time. A navigation domain that rules out the walk vetoes the prediction. Of several predicted crossings, the earliest one per seat wins.

The window's route maps the predicted eye and basis by the crossing isometry. After host camera placement, `SdfWorldPasses` rechecks the delivery spans and appends the arrival to the destination's immutable demand snapshot. The rendered prefix still owns its camera slots. Mesh tiers and probe lighting read the additional eye in the destination's ordinary residency without a simulation step. The approach requests every probe level and full background weight while the window retains its actual display share for pressure decisions. A world with authored `render.residency` also projects its current seats ahead locally. Only the rendered eyes mark an area occupied.

When a seat turns away, the next capture drops that prediction. Three seconds without another claim makes an unused predicted residency eligible for parking, even if idle parking is disabled. Its lighting can retire one second after parking. A rendered seat, another current reader or a shared bake can keep its work. `world.residency` reports `predictions`, `predicting`, `cancellations` and the latest wake reason. See the [controlled paintings walk](../../../worlds/debug/labs/README.md#paintings-walk).

#### Authored residency areas

Each `render.residency.areas` row has a world-space `center`, positive `halfSize` and a nonnegative `detailReach` margin, all in metres. A mesh box wholly inside an area beyond the margin asks for coarse detail. A camera inside or approaching protects detail. An overlapping area keeps the stronger claim. A mesh crossing a boundary keeps the ordinary demand, and a shared shape gives up detail only after every copy is in reserve. Occupied floors land first. Spare detail from distant areas gives way first under memory pressure. Visible boxes still use the drawable-floor check.

Ambertide authors one such area around the waiting pool below the shore. Moving a unit onto the board restores ordinary projected detail without changing collision, play state or the scene's far plane.

#### Routed scenes, demand snapshots, and draw replacement

Routing, demand capture, far products, and staged replacements share one owner chain per invariant:

- **One routed scene per authority and disclosure class:** `WorldFramePresenter.AttachWindow` and `AttachSharedWindow` route seats, windows, cameras, and full-scene skies through one registry; `WorldScreenBinder.FramesShared` (`CoversDrawnFrames`, `CoversInfinityFrames`) gates every draw on its delivery proof, and `WorldScreenBinder.GroupSharedScenes` keys shared scenes by authority proof within one policy generation (`WorldDisclosureClass.Holds`, `WorldRecipientView.DisclosureClass`, `WorldDisclosureImages.PolicyGeneration`).
- **Far products require whole-scene access.** A product can include every static placement in the world. `ReplanInfinity` and `FarWindowOf` require proof that the session receives the whole scene. If access narrows, the viewer loses the product and can draw only what the current delivery permits.
- **Immutable demand snapshots and hold suppression:** `SdfDisplayDemand.Capture` publishes one observer snapshot from the views and anticipated cameras of the scene itself; `SdfMeshDemand.Observe`, `ApplyStaged`, and `FrustumMotion` update demand only when the snapshot changes (`SdfWorldResidency.PublishCaptured`, `ParkDemand`). `SdfMeshPathBake.StoodHold`, `SdfResidencySelector.Decide` (`FallPending` / `DetailHold`), and `SdfMeshRegionStore.MemoryRefused` distinguish waiting provisioning threads from true memory refusals and prevent still views from thrashing tiers.
- **Single-door replacement and exchange packs:** `SdfMeshBakeShare` shares one CPU bake attempt and `SdfProductOutcome` across waiters (`HasSharedDemand`) until leader retirement; `SdfMeshPathBake` decides draws through one path with at most one CPU retry (keeping a compatible predecessor), confirmed placement refusal that coarsens or retains the coarsest name ahead, and timeout-free form handovers. Per-client exchange packs in `SdfMeshRegionStore` pack into the landing pool without pre-reserving destination ranges, re-prove exclusive range use at submission, and swap rows atomically. `SdfResidencyReadiness` (`SdfLightingReadiness.CameraRevision`), parked-table retirement, shader-reload following (`FollowShaderReload`), and `TryHoldContent` keep bindings, kernel generations, and source revisions synchronized across park and wake.

#### Drawing a far product in a routed residency

While the sky waits for its first CPU mesh, the producer shares the minimum scheduling turn with visible surfaces. This also applies when a different residency is baking that mesh for the same library. The request ends when the product is available or its reader withdraws. It needs neither a live camera nor a device placement.

If the host refuses a readback window, the GPU work service checks again at the account's sampling interval. An increase in available memory can restart the bake even when its tables are still and no other job finishes.

A portal and a sky layer can show the same destination at different distances. In the debug world, a portal can show people moving on the moon while `sky$moon` draws its settled ground. If a seat or window already holds that destination's authority, `WorldRoutedScene` can append the product's palette and mesh draws once for all compatible sky views. The sky view keeps its own camera, far distance and output. Closing the last live reader lets the routed residency go.

The product must match the authority's current document version. A viewing session may lag an install within the same activation if the authority's whole-scene proof covers both frames it reads. `WorldScreenBinder.InfinityEndpointOf` checks that the layer requests geometry coverage with shadows and ambient occlusion off. Bounded media, particles, analytic occluders and lights attached to slots or faces require a dedicated product source. Even a geometry-only view integrates media along the ray up to the surface. A layer without a suitable live reader also keeps a dedicated source. A product never opens an authority residency on its own.

After the views latch, `WorldRoutedWindow.DrawsProduct` checks the product identity, reader, audience and material range. `CoversInfinityFrames` checks both the captured frame and the frame the GPU tables hold. If only the packed frame is stale, the view stays withheld and the residency prepares a replacement. This prevents a window whose index just changed from displaying another reader's view.

The mesh selection pass compares `SdfMeshRecord.FarOverlayFlag` with the view's requested layer before emitting any draw. Even neutral draws belong to exactly one layer. Product rows contribute neither casters nor probes to the live world. The product view uses the destination's authored lights and leaves the background and exposure to the consuming sky. It reads no live screen lights, shadow maps, camera meter or irradiance levels, including when the residency shares a lighting table. Its selection feedback applies only to product rows.

To check a shared view, find its `overlay=` line under far products in `world.budget`. The `residency=` and `view=` fields identify the routed table and slot. `captured=True` and `packed=True` show agreement on the product in both frames. A `dedicated=` line gives the reason a layer still needs its own source. Check `world.residency` for the corresponding residency and its allocation totals.

### Staging without a view

A residency can serve a predicted arrival, an emitting screen outside the camera, a pick or a lighting trace without a new display image. The sight walk requests preparation separately from rendering. After the pack jobs join, `SdfWorldPasses` stages pending programs and binding changes before recording views. A reader held by cadence can keep sampling the previous image while the next one prepares.

Missing coverage takes priority over refining a usable surface. A waiting copy passes its coverage requirement to the producer of its shared mesh. The GPU budget shares turns equally among consumers ready to submit required work. When a consumer has nothing to submit, it gives up its place. Remaining work divides the same budget by display share.

`world.wait residency` waits for admitted geometry and its device publication across all held residencies, including arrivals without scheduled views. It lists unloaded worlds separately. `world.residency` shows the outstanding minimum, the quiet trim polls in `upkeep-quiet`, serviced requests in `upkeep-trims` and polls that deferred a cold follower's kernel update in `reload-deferred`. `world.nesting` reports filmed and registered boot sessions separately.

### Measuring residency under pressure

The warm RTX 2060 player with the `rtx2060` profile stays within the 4,608 MiB device budget over two consecutive Vulkan `gallery` loops at 1920×1080. At `fc80c83abb`, the ledger peaks at 3,873 MiB and the total including the driver's additional use peaks at 4,214 MiB. The second loop sustains 102% of the first loop's frame rate against a 95% target. The readings are in `.tmp/perf-9/item2/` on the RTX 2060 host.

With a profile active, `host.memory names` shows the sampled peaks of resident holdings and private commitment in bytes as `private-resident-peak` and `private-commit-peak`. Private commitment is available on Windows. A profile charges bake workspaces and unstored meshes to the same host budget as play, including in a checkout. Admission subtracts the private resident excess over host owners and host-visible device blocks. Discrete block growth and promises forecast driver commitment separately until the next process reading. `held-at-commit-peak` and `device-at-commit-peak` show the two holdings at the same sample. `device-commit-growth` gives the current forecast in bytes. Each `host.memory` reading reports the nonresident portion of write-combined and uncached private mappings as `driver-nonresident` in bytes. The owner and family censuses query residency only for those mappings. The chapter report and startup readings show it in MiB alongside the private resident and commitment peaks. The host profile check compares the private resident peak with the bar. Reservations also leave room for allocator overhead and fixed storage. A source build that budgets authoring separately uses resident excess to trigger cache trims.

[The lakeside gallery](../../../worlds/debug/residency-pressure.puck) boots at `meadow`. The `gallery-approach` route follows the nave line into the gallery. `debug.go glacier` faces the lake from the near bank.

For a cold measurement, start with an empty mesh store. Set `world.target 10` or `world.target 5` and run `world.slice y 0.1 -32 36 30 approach.png res 512` to keep field sampling ready during the bake. Read `world.residency` and `host.memory` together before and during sampling. Divide the change in `gpu-charged` by the change in uptime, both in milliseconds. This counter measures the background service. `owed-gpu` measures work the frame needs separately.

For a device-budget check on a warm build, use the same world and display size. The budget command takes bytes. The following sequence requests 4,096 MiB and captures the lake after the view settles.

```text
debug.go meadow
world.wait residency 600
world.residency
host.memory budget device 4294967296
world.wait 150
world.wait residency 600
world.residency
debug.go glacier
world.wait 180
world.wait residency 600
world.residency
world.screenshot glacier.png presented
world.wait captures 60
```

Read `detail-bias`, `over-limit` and `region-refused` at each stop and inspect the water from `glacier`. The RTX 2060 benchmark build at `ca460676ec` started with an empty cache. The original set fit under 4,096 MiB. At `meadow` it settled with `over-limit=0B` and `region-refused=0`, and the lake drew from `glacier`. This reading did not exercise coarsening. A lower limit can exercise the transition to coarser meshes. For example, `host.memory budget device 3288334336` sets a 3,136 MiB limit.

### The mesh region's mapped backing

Growing or compacting a large contiguous GPU buffer normally forces the engine to allocate a second giant buffer, copy every byte on the GPU, and absorb driver allocation stalls. Puck avoids monolithic buffer copies by backing the shared mesh region (and probe scenes) with **sparse virtual memory** paired with off-frame-thread allocation:

- **1 MiB sparse chunks:** Both Direct3D 12 (Reserved Resources Tier 2+, binding runs of 16 × 64 KiB tiles via `UpdateTileMappings`) and Vulkan (sparse residency buffers via `vkQueueBindSparse`) map and unmap physical VRAM in uniform **1 MiB chunks** fitted directly to active arena ranges. Evicted meshes free physical memory anywhere inside the buffer—not only at its tail.
- **Off-frame-thread provisioning:** Native heap allocations (`CreateHeap`, `vkAllocateMemory`) can stall 10–66 ms near the memory budget. Frame-thread allocations defer missing pool blocks to a background provisioning thread and retry on the next service while emptied blocks linger briefly for fast reuse.
- **Queue-ordered bindings and timeline retirement:** Pack workers prepare missing chunks off-thread, while the queue submitter executes sparse bindings in strict queue order—flushing earlier work first so in-flight readers keep valid backing and unbinding vacant chunks only after the device timeline retires every reader.

Each sparse region caps its virtual extent to `GpuRegion.MostBytes` (held under 2 GiB because NVIDIA's Vulkan driver returns zero from `GetDimensions` past 2 GiB despite advertising a 2^32 − 1 `maxStorageBufferRange`). Only a failed contiguous placement can trigger virtual packing. A region can return unused pages at any address.

Each mesh store charges its own child of `sdf.mesh-region`. After placement the store counts missing pages once, including pages shared by several meshes, and reserves only the extra coverage beyond reusable pool space. The pool admits each native block at full size, applying credit for only the pages in that request. An unused portion of a shared block remains held as pool slack. The memory report sums each child's promise separately. Cancelled and refused growth retains the previous mappings and releases unused promises.

Staged external destinations retain exact host word ranges. Rebinding a page restores the intersection with those ranges, preserving gaps another owner wrote. Page leases use the newest mapping revision over their own range, so unrelated rebindings need no linear scan of a large lease.

Under memory pressure, the mesh store releases unused pages and tries to empty fragmented physical blocks. The pool reserves existing holes for **every** live page in a candidate block before moving the first one. Only a block whose pages all belong to this buffer is eligible. The reservation prevents new placements in the block until it empties.

The store admits one scratch page and two command lists at creation. Each move seals earlier submissions, copies a page to scratch, rebinds the same virtual address, copies the bytes back and restores reader access. Mesh rows and page leases stay valid. After the copy-back checkpoint completes the old range can return to the pool, which frees a drained block immediately. Neither trim nor a move creates device allocations. A failed transfer retains both ranges and scratch until device teardown.

The mesh-store report separates the virtual extent (`region-held`), backing (`region-mapped`), retiring bytes (`region-retiring`) and reusable pool space (`page-slack`). `pages-copied` counts submitted moves. `page-packing=Waiting` means a reader or copy still holds the work. `NoWorkspace` means the scratch page was unavailable at admission. `LiveTails` means other live placements or a shortage of compatible holes prevented a complete block release.

### Sparse memory checks

The native ledger holds a separate workspace promise for each sparse virtual buffer through its final queue retirement. The `gpu.directx.page-tables` and `gpu.vulkan.page-tables` owner rows cover the whole virtual extent, including empty pages. A refused promise leaves the contiguous path available. The promise never increments the native allocation counter.

`SparseBackingDeviceLawTests` in `Puck.World.Tests` runs against a discrete adapter with ray queries and native validation. It measures DXGI local usage or `VK_EXT_memory_budget` device-local heap usage for one and three empty and fully mapped buffers at 64 and 256 MiB each. On the RTX 4070 both APIs reported **zero additional bytes** beyond the tracked blocks in all four configurations. In a control sweep, increasing a 33 MiB allocation by 256, 4096 or 65536 bytes increased reported usage by 65536 bytes in each case on both APIs. Vulkan's native ledger recorded the exact small increases. Direct3D 12 rounded the allocations up to a tile. The **86** bytes reserved per 1 MiB of virtual space are a rounding allowance of one observed reporting step across the largest 768 MiB sample, rounded up per mapping. Driver costs outside those readings remain unknown.

The pressure test fills two 4 MiB blocks and lowers the device budget by one block. With 6 MiB live, two 1 MiB holes strand the remaining 2 MiB. With 4 MiB live, two page moves release one whole block after the copy-back fence. The test checks the allocation counter, every live word at its original address and a bottom-level acceleration structure built from the sparse region before and after the moves.

The RTX 4070 validation run used 64 KiB native pages. Vulkan bound on queue family 1 and rendered on family 0. Both backends copied 2 MiB, verified 4 MiB at the original addresses, reported a compacted acceleration structure size of 1024 bytes before and after, and created zero new device allocations during relief.

| RTX 4070 backend | Held before | Held after retirement | Pinned by other allocations | Empty blocks kept |
| --- | ---: | ---: | ---: | ---: |
| Direct3D 12, 32.0.16.2147 | 107563008 B | 103368704 B | 99174400 B | 0 |
| Vulkan, 621.47 | 75497472 B | 71303168 B | 67108864 B | 0 |

Run the two device methods individually under an exclusive GPU lease with matching Release outputs. Inspect `[sparse.calibration]`, `[sparse.l2]`, `[sparse.obstructed]` and `[sparse.released]`. A skipped feature or unavailable validation layer gives no hardware result. In the player enable `world.rows check on`, wait for `world.wait residency`, and check `world.rows status`, `world.residency` and a presented frame for missing surfaces. See [Direct3D 12](../directx.md) and [Vulkan](../vulkan.md).

## Gradients and normals

For any smooth SDF *f*(**p**), the outward surface normal on the zero surface is the normalized gradient:

$$\mathbf{n}(\mathbf{p}) = \frac{\nabla f(\mathbf{p})}{\|\nabla f(\mathbf{p})\|}, \quad \nabla f(\mathbf{p}) = \left(\frac{\partial f}{\partial x},\; \frac{\partial f}{\partial y},\; \frac{\partial f}{\partial z}\right)$$

Classic SDF renderers approximate gradients with **finite differences**, evaluating the entire field four times on a tiny tetrahedron (or six times along ±*x*, ±*y*, ±*z*). Finite differences cost 4–6× more work and smear sharp creases into rounded bevels whenever the stencil straddles an edge.

Puck uses **forward-mode automatic differentiation (dual numbers)** on both the GPU and CPU. A single field walk propagates every scalar together with its 3D gradient and every 3D point with its 3×3 Jacobian matrix, yielding the exact distance and analytic gradient in one pass.

During live frame rendering, views never evaluate the SDF for normals; they interpolate baked mesh vertex normals transformed by each draw's **inverse-transpose normal matrix** (falling back to the face normal if a mesh omits vertex normals). During baking, gradients are evaluated only where dual contouring needs them—at sign-changing cell corners and crossing edges—across three compute kernels sharing one stage:

- **`sdf-mesh-bake`:** Evaluates distances and materials only.
- **`sdf-mesh-bake-gradient`:** Walks the field in forward-mode dual arithmetic (`SdfDual`, `SdfDual2`, `SdfDual3`) generated from the same formulas as the plain evaluator. Piecewise branches (`min`, `max`, `clamp`, `select`) forward the winning branch's derivative, preserving exact crease normals.
- **`sdf-mesh-bake-surface`:** Runs the shared edge-root search directly on the GPU, returning each edge crossing's exact position and analytic gradient in one round trip.

Primitives evaluated through side tables, atlases, or inner searches (`ConvexPolygon`, `Path`, `Glyph`, `SampledRegion`, and bulging/multi-strand `Sweep` searches) take **four local tetrahedral taps of that single primitive alone** and transform the local slope through the walk's Jacobian without re-evaluating the rest of the program. A **masked `NoiseDisplace`** takes the same four local taps of its mask weight alone (`sdfMaskProductDual`), since a dual mask walk costs RADV a third of the kernel's occupancy. `RegularPolygon`, `Star` and `RepeatPolar` (over the dihedral reflection fold), `WallpaperFold`, `LogSphere`, `CellJitter`, and `LaneErode` are shared formulas whose generated duals carry the Jacobian and the erosion's slope. An op whose arm keeps no derivatives falls back to four full-field tetrahedral taps at the call site; the bake start log reports any such opcodes via `stencil-ops=[…]`.

## The CPU's gradients

Every CPU consumer that needs a bake gradient—offline mesh audits (`puck mesh audit --cpu`), field-level evaluation, skin splits, and `puck mesh replay-bake`—uses one deterministic forward-mode dual walker (`SdfMeshCpuField` over `SdfFieldEvaluator.TryGradient`) built on Q48.16 fixed-point arithmetic:

| Primitive or operation | CPU gradient strategy |
|---|---|
| Formula-backed shapes (`RegularPolygon`, `Star` and `Polyhedron` over their reflection folds among them), warps, folds (`RepeatPolar`, `WallpaperFold`, `LogSphere`, `CellJitter`), lane erosion, blends, reliefs, and masked reliefs | Single forward-mode fixed-point dual pass (including analytic mask-weight slopes); hard branches propagate the winning face. |
| `Ellipse`, `CellDisplace`, `Sweep` | Analytic projection, winning Voronoi feature/bisector, or winning curve sphere normal. |
| `ConvexPolygon`, `Path`, `Glyph`, `SampledRegion` | Four local tetrahedral taps of that primitive alone at the lattice spacing, pulled back through the point's Jacobian. |
| Operations without a fixed-point dual | Full-field four-tap stencil fallback clamped to at least `ResolutionSpacing`. |

> [!IMPORTANT]
> Because `SdfFieldEvaluator` quantizes positions and distances to a 2⁻¹⁶ m fixed-point grid, placing finite-difference taps too close amplifies quantization noise into large slope errors. `SdfMeshCpuField.ResolutionSpacing` clamps full-field fallback taps to at least 8 / 65536 m (≈ 0.122 mm), bounding single-quantum directional error to 1/8 radian (`GradientDirectionBound`) on unit-slope fields (wider on loose fields whose slope is below 1).

Keep four normal pitfalls in mind when authoring fields or debugging shading with `world.debug-view normals`:

- **Domain transforms rotate the gradient basis:** Warps, rotations, and reflections must pull derivatives back through the Jacobian rather than treating local gradients as world vectors.
- **Non-uniform scaling skews forward normals:** Surface passes always transform vertex normals by the inverse-transpose normal matrix.
- **Folds and repetitions create true C⁰ creases:** Do not smooth across domain seams; dual contouring splits vertices across sharp creases automatically.
- **Smooth blends do not blend materials:** A smooth union produces a continuous normal across its fillet, but material ownership remains a hard winner comparison per sample.

## The mesh bake samples what it hashed

Most Puck geometry is analytic, made from compact mathematical shapes and blends. Data-driven surfaces such as dynamic water or simulation lattices, however, come from per-cell values. A **sampled field** brings a bounded 3D cubic-voxel grid (up to 1023³ finite `float` distances, laid out X fastest, then Y, then Z) into an SDF program by storing only an integer **handle**—alongside the grid's box origin, cell size, packed dimensions, and outside boundary floor—inside the `SampledRegion` instruction.

> [!NOTE]
> **Two distinct kinds of baking:** CPU *producer baking* happens when a system like `SdfHeightField` fills a sampled voxel grid from simulation data. Background GPU *mesh baking* samples the composed SDF program into triangle meshes that every view rasterizes.

The live voxel values ride *beside* the program as immutable snapshots (`SdfSampledField` → `SdfSampledSnapshot` → `SdfSampledSet`). Publishing fresh voxels atomically swaps the snapshot without touching a single program word, leaving compiled programs, static analysis, GPU program uploads, and unrelated meshes untouched. `SdfSampledSet.Capture` returns the previous set reference when nothing changed for O(1) equality checks, and exposes a `Baked` sub-identity covering only handles actually sampled by SDF instructions—so draw-only displacement handles can change every frame at zero cost to the bake.

```mermaid
flowchart TD
    PROD["Producer PrepareFrame (water or net)"]
    PUB["SdfSampledField.Publish()"]
    CAP["SdfSampledSet.Capture()"]
    BAKED["Baked handles (topology voxels)"]
    DISP["Displacement handles (live heights or sheets)"]
    BAKE["Hermetic mesh bake (sdfSampledValues)"]
    DRAW["Draw deformation (sdfMeshDisplaced)"]

    PROD --> PUB
    PUB --> CAP
    CAP --> BAKED
    CAP --> DISP
    BAKED --> BAKE
    DISP --> DRAW
```

Because baked meshes are content-addressed in both RAM and disk caches, the GPU bake must sample the **exact** voxel snapshot that the mesh key hashed, never a newer snapshot published concurrently by the next tick:

1. **Snapshot content hashing:** Geometry hashing reads each sampled instruction's snapshot floats in place of its handle index and seals those exact snapshot references onto the bake group.
2. **Selective revisit and coalescing:** When `SdfSampledSet.Baked` changes, only groups reading the moved handle replan. If a group is already baking an older snapshot when more ticks arrive—such as a wetting front advancing across water cells—the active bake finishes while newer snapshots collapse into a single **coalesced successor** that starts as soon as the first lands.
3. **Hermetic bake table (`sdfSampledValues`):** The mesh bake is the only GPU kernel that defines `SDF_SAMPLED_REGIONS` (all other kernels return `SDF_FAR_DISTANCE`). Each batch writes one offset directory plus the sealed snapshot payloads hashed by its groups, guaranteeing every sample matches its mesh hash.

### The √3 Lipschitz rule and bit-exact interpolation

An exact SDF is **1-Lipschitz** ($\|\nabla f(\mathbf{p})\| \le 1$), which guarantees conservative step bounds never overshoot a surface. Sampling a 1-Lipschitz field onto a regular grid and reconstructing it with trilinear interpolation breaks that guarantee. Consider the valid 1-Lipschitz 2D corner $f(x, y) = \min(x, y)$ sampled on the unit square: corners (0,0), (1,0), (0,1) store 0 and (1,1) stores 1, so every edge slope is at most 1, yet the bilinear interpolant $g(x, y) = xy$ has gradient $(y, x)$ of magnitude √2 at (1,1). In 3D, all three axis slopes can align along a voxel's body diagonal:

$$\|\nabla g_{\text{trilinear}}\| \le \sqrt{1^2 + 1^2 + 1^2} = \sqrt{3}$$

To restore the 1-Lipschitz bound at **zero runtime cost**—and without lowering the program's global `stepScale`—**the producer multiplies every stored voxel distance by 1/√3 ≈ 0.57735026** (`SdfSampledField.DistanceScale`) when writing the snapshot. Scaling an SDF by a positive constant keeps its zero surface in the exact same position while dividing its gradient by √3 everywhere.

Outside the voxel box, `sdfSampledRegion` returns $\text{dist}(\mathbf{p}, \text{box}) + \text{boundaryFloor}$ as a conservative lower bound (producers inset surfaces slightly from box faces to prevent boundary seams). Inside the box, `sdfSampledRegion` performs eight clamped buffer loads and interpolates manually along X, then Y, then Z using `precise` intermediate operations instead of `lerp`:

```hlsl
precise float sdfSampledInterpolate(float left, float right, float weight) {
    precise float difference = (right - left);
    precise float weighted = (weight * difference);
    precise float result = (left + weighted);
    return result;
}
```

Marking only a `lerp` result `precise` does not stop SPIR-V from lowering `lerp` to contracted `FMix`, which can round differently than DXIL. Spelling out each `precise` step guarantees Direct3D 12 and Vulkan compute bit-identical distances from the same voxel snapshot.

> [!IMPORTANT]
> Sampled fields are strictly presentation data. `SdfFieldShapes.SampledRegion` forbids deterministic contact queries (`SdfFieldReading.Contact`), ensuring authoritative physics and hydrology always read fixed-point simulation grids rather than floating-point voxels ([Queries and determinism](queries-and-determinism.md)). Voxel snapshots are transient and are never persisted to `.puck` documents or replays.

### Draw-time height and sheet displacements

Re-baking a 3D mesh every frame whenever ripples cross a pond would burn GPU time unnecessarily. Instead, `SdfHeightField` separates **rare topology changes** from **per-frame motion** using two separate sampled fields:

- **`Reference` (baked):** A 3D distance lattice where every active column (`height > 0`) stands at a uniform reference height. The bake hashes and meshes `Reference`, republishing only when a column transitions between absent and raised.
- **`Heights` (displaced at draw time):** A flat 2D height table registered *after* baked handles so no SDF instruction samples it and mesh identity never hashes it.

Each frame, changed height words stream into `sdfFrameSampled` alongside their previous-frame values (for accurate temporal motion vectors). Every pass that reads displaced vertices—`mesh`, residency `shadows`, `glass`, `surface`, and temporal `resolve`—passes object-space positions and normals through one shared resolver (`sdfMeshDisplaced`): the top face and rounded rim translate vertically by a raised-column bilinear height blend so shorelines stay crisp, column walls scale linearly from the base without stretching rim bevels, and vertex normals transform by the displacement's inverse transpose. The same `sdfFrameSampled` pipeline also drives **`SdfSheetDisplacement`** for deforming 2D node grids such as cloth or nets with zero rebaking.

## Frames in flight

To keep the CPU preparing frame *N* while the GPU renders frame *N* − 1 without overwriting live scene tables, each residency maintains a **two-deep upload ring** (`FrameRingSize = 2`). Every ring slot owns its own command pool, upload buffers, and submission fence.

```text
GPU queue (FIFO):
  [Upload N-2 (slot 0)] -> [Views N-2]
    -> [Upload N-1 (slot 1)] -> [Views N-1]
    -> [Upload N (slot 0)]

CPU frame N (reusing slot 0):
  OpenUpload waits on slot 1's upload fence.
  That proves Views N-2 finished reading slot 0
  without stalling on Views N-1.
```

Before reusing slot `N mod 2`, `OpenUpload` waits on the **previous upload's fence** (`(N - 1) mod 2`). Because GPU queues execute in FIFO order, that fence signals as soon as every submission queued ahead of upload *N* − 1—including all views from frame *N* − 2 that read slot `N mod 2`—has completed, without stalling on frame *N* − 1's views.

Per-view device-local scratch targets (`MeshTarget`, `MeshDepth`, `Visibility`, `MeshPyramid`) stay single-allocated and retained across ring slots, serialized automatically by render-graph barriers. Only the view's published `Color` output allocates per frame slot so consumers can read the previous frame while the next renders. Rebuilding globally shared resources (a program outgrowing its region, a new glyph atlas, or reloaded shaders) drains the device idle; growing the shared mesh region or previous-transform tables retires old buffers asynchronously on the device timeline without draining.

### What a frame uploads

Copying entire scene tables every frame wastes bandwidth. Every host-written GPU table—program words, dynamic transforms, screens, lights, volumes, glyph decals, draw records, and look entries—is backed by a `GpuRegion` that keeps a host mirror and transmits only contiguous dirty word runs (scalar per-view uniforms ride the per-pass block):

- **Staged (discrete GPUs):** Each ring slot packs a compact header plus dirty words and runs the shared `region-copy.comp` compute shader into device-local VRAM, leaving untouched words in place.
- **Ring (Resizable BAR / unified memory):** Each ring slot owns its own GPU-readable buffer and writes only the words it lagged behind since its last turn, eliminating device copy dispatches.

Every view reads these tables through one World descriptor set per ring slot, updated lazily only when a buffer reallocates. Because host-integrated clocks drive sky drift and volume advection inside uniform parameters, a completely still frame uploads **zero** table bytes.

One residency upload runs ahead of all views and records five work-counted passes:

| Upload pass | Purpose |
|---|---|
| `fillers` | First upload only: transitions and clears dummy filler resources. |
| `upload` | Records owed mesh-region and probe-scene copies, copies previous-frame transforms, flushes dirty `GpuRegion` runs (using move serials and precomputed program deltas with zero whole-table scans), and dispatches `region-copy.comp` when staged. |
| `still` | Runs `sdf-mesh-still` to classify unmoved draws into 4 stillness bits once per upload so motion readers skip moved-check math. |
| `pose` | Runs `sdf-mesh-pose` to deform skinned and displaced vertices once into `MeshPosed` ahead of shadows and views. |
| `shadows` | Draws scheduled directional cascades, exit layers, 32×32 block bounds, optical depth, and cover windows ([Lighting and shading](lighting-and-shading.md#the-shadow-cascades)). |

To keep mesh tier swaps and look changes from rewriting every placed copy, Puck separates per-instance **draw records** (**52 words** in `sdfMeshDraws`: pose, palette offset, look entry index, flags, portal carry/clip, displacement handle, and bounds) from shared **look entries** (**24 words** in `sdfMeshEntries`: mesh region word offsets, bounds, detail band, and entry generation). Temporal reprojection keys on the combined record-plus-entry generation, so swapping a look or detail tier updates only the look entry. Stable owner runs and incremental row journals update only changed rows each frame, reserving full rebuilds for compaction or tick-locked canonical order.

## Diagnostics and code map

Use these console and CLI commands to inspect baking, residency memory, row packing, and gradient quality:

| Command | What it inspects or verifies |
|---|---|
| `world.residency` | Live bake budget, resample/coalesce counts, shadow `gpu-steps`, motion scopes, and 128-upload selection-mark surveys (triangles by LOD/tier, slack, floors, and evictions). |
| `world.budget` | Program segments, glass/shadow budgets, and stamp-pool reconciliation work. |
| `world.counters [gpu \| gpu.blocks \| sdf.residency \| sdf.mesh-inputs]` | Per-pass upload bytes, folded commands, off-thread block allocations/deferrals, and dynamic mesh input steps. |
| `world.detail <level>` | Locks all draws to a single LOD collapse level for visual or triangle-count checks. |
| `world.rows check on` / `world.rows status` | Verifies incremental draw-record and look-entry packing live against canonical rebuilds. |
| `world.debug-view normals` | Displays shading normals to verify creases, non-uniform scale transforms, and smooth fillets. |
| `puck mesh audit --world <path> [--cpu]` | Measures stored or offline CPU-baked meshes against the field (off-surface error, normal error, folds, flips, slivers, uncovered surface). |
| `world.shaders.bake-capture <path> [crossings\|contour] [miss] [lattice <selector>]` | Arms one dispatch during a cold bake. Omit the kernel name to capture the gradient and surface passes. Add `miss` to wait for a discrepancy against the CPU. Use `world.shaders.bake-capture status` to check the outcome. |
| `puck mesh replay-bake <path> [--kernel <module.spv>] [--lattices]` | Replays the captured dispatch on headless Vulkan with the matching deployed kernel or the named SPIR-V module. Reports the original device's and the replay's errors against the CPU. |
| `puck mesh identity --against <dir>` | Compares build bake identities across directories. |

Crossing replay checks every corner mask and owned edge against `SdfSampledLattice.CrossingsOf` exactly. A packet retains the input signs and outer-face flags, so the replay does not need the original lattice. Contour replay feeds each patch's local planes to the double-precision CPU solve and scales the position difference to metres along each cell axis. A vertex defaults to a 0.1 mm tolerance. The CPU resolves patches that the device returns for host processing. The field distance tolerance defaults to 1 mm. `--distance-tolerance` sets either metric tolerance in metres.

### Key types and shaders

| Subsystem | Primary C# types | Primary HLSL shaders / headers |
|---|---|---|
| Bake scheduling & caching | `SdfMeshPathBake`, `SdfMeshGeometryBuilder`, `SdfMeshLibrary`, `SdfMeshStore`, `SdfMeshTier` | `passes/sdf-mesh-bake-mask.comp.hlsl`, `passes/sdf-mesh-bake.comp.hlsl`, `passes/sdf-mesh-bake-stage.hlsli` |
| Refinement, contouring & LOD | `SdfSampledLattice`, `SdfGeometryPackets`, `SdfDualContouring`, `SdfContourFacing`, `SdfMeshMaterialCut`, `SdfMeshShell`, `SdfMeshPlanarMerge`, `SdfMeshCollapse` | `passes/sdf-mesh-bake-crossings.comp.hlsl`, `passes/sdf-mesh-bake-surface.comp.hlsl`, `passes/sdf-mesh-bake-contour.comp.hlsl`, `isa/sdf-edge-root.hlsli` |
| Gradients (GPU & CPU) | `SdfMeshCpuField`, `SdfFieldEvaluator` (`TryGradient`), `SdfFieldFormulas` | `passes/sdf-mesh-bake-gradient.comp.hlsl`, `field/sdf-dual.hlsli`, `isa/sdf-field-map.hlsli` |
| Sampled fields & displacements | `SdfSampledField`, `SdfSampledSnapshot`, `SdfSampledSet`, `SdfHeightField`, `SdfSheetDisplacement`, `SdfFrameSampled` | `field/sdf-shapes.hlsli` (`sdfSampledRegion`, `sdfSampledInterpolate`), `frame/sdf-mesh.hlsli` (`sdfMeshDisplaced`) |
| Terrain source tiles | `WorldPlacementStamper` (`SourceTilesOf`, `SurfaceOf`), `SdfSolidCore` | — |
| Sparse VRAM & arena | `SdfMeshRegionStore`, `SdfMeshRegionArena`, `SdfMeshVertexGrid`, `GpuMappedBuffer`, `DirectXGpuMappedBuffer`, `VulkanGpuMappedBuffer`, `GpuMemoryProvisioning` | `frame/sdf-mesh-words.hlsli` |
| Frame ring & uploads | `SdfWorldTables`, `GpuRegion`, `GpuResidency`, `SdfMeshRecord`, `SdfMeshDresser`, `SdfMeshRows` | `Residency/region-copy.comp.hlsl`, `passes/sdf-mesh-still.comp.hlsl`, `passes/sdf-mesh-pose.comp.hlsl` |

## Related resources

- [SDF frame rendering](frame-rendering.md) — how live views rasterize, shade, resolve, and composite baked meshes.
- [Lighting and shading](lighting-and-shading.md) — irradiance probe tracing over the shared 3-word vertex layout.
- [Bounds and LOD](bounds-and-lod.md) and [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — conservative bounds and derivative rules behind safe refinement and sampling.
- [Queries and determinism](queries-and-determinism.md) — Q48.16 fixed-point evaluation and why contact queries forbid sampled voxel fields.
- [SDF performance](performance.md) — measuring upload bytes, bake budgets, and pass costs.
- [Bake and residency](../../plans/bake-and-residency.md) and [Rendering and water](../../plans/rendering-and-water.md).
- [CLI reference](../../reference/cli.md), [Direct3D 12](../directx.md), [Vulkan](../vulkan.md), and [`src/Puck.SdfVm/README.md`](../../../src/Puck.SdfVm/README.md).
