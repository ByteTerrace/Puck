# Field programs

The bake stays on one generic GPU interpreter (`mapCore`, driven by `SdfFieldOps` and `SdfFieldFormulas`) rather than per-creation shader compilation, because DXC compile times outweigh kernel savings by two orders of magnitude.

## The field algebra campaign

The owner wants the whole campaign, built to the highest performance and quality. Three families reviewed Mercury's `hg_sdf` against Puck's code and agreed on what follows; each recommendation also cites an independent source. Each step is built through to working, by one lane, in this order:

1. **The blend algebra.**
   - The catalogue becomes role (union, intersection, subtraction) × seam profile. Each profile's facets come from the profile: Lipschitz class, halo, growth, depth, cull rule and interval rule. Today about 360 facet lines in `SdfFieldBlends` and the `BlendBounds` arms are written by hand.
   - The smooth minimum is written in gap form, `min(a,b) − k·w(h)` with `h = max(1 − abs(a−b)/k, 0)`, as one helper over the quadratic, cubic and circular kernels. That deletes the `ReturnIf` endpoint branches, `QuadraticSmoothMinimumHull` and the widened identity margin.
   - New profiles: the round seam (`r − BoxDistance2(r−a, r−b)`, Lipschitz `RoundSeam`, with its own cull rule `b ≥ max(current, r)`), the rectangular groove and tongue, engrave, a standalone pipe, and stairs in every role.
   - It starts by fixing stairs subtraction at its cause:
     - the formula computes `max(a, −b, −T(a, −b))`, where the correct field is `−StairsUnion(−a, b)`;
     - `StairsSubtraction.IntervalBlend` is `Union`.
   - Done when the gallery tree's bake counts are read before and after (bound walks, priced-out lattices, samples), the same blends read the same, and each new profile reads as itself in a lab from every side.
2. **One reflection-group fold.**
   - A point folds into one fundamental chamber by plane reflections alone: in 2D, `abs` and then at most ⌈log₂ n⌉ reflections; in 3D, the B3 and H3 groups. One edge or face query there gives the exact distance.
   - It replaces the `atan2` sector form of `RegularPolygon`, `Star` and the polar fold, so they gain a CPU reader, contact, both duals and real interval bounds.
   - It adds exact convex polyhedra (the Platonic and truncated solids). Their normal sets, dice and gem cuts are data in `worlds/standard/`.
   - A short design comes first, with the exactness proof and a law over each group, reviewed by another family.
3. **Cell folds with a key.**
   - `RepeatLimited` takes integer `[start, stop]` per axis with a packed reciprocal, giving even and one-sided counts and three divides fewer per sample.
   - Every fold returns its cell, sector or side index, and one consumer stage reads it for material, hashed variants and jitter, so `CellJitter` stops re-implementing the repeat fold.
   - A fractional limit is refused.
4. **The standard uses the folds.** The chess crown's eight unrolled spheres and the unrolled copies in `architecture.puck` become one shape and a fold. A canonicalizer pass that lowers evenly spaced copies under a union to a fold follows if it can be proved.

## Build order

1. **Device verification of built work (GPU leg):** run `SdfFieldDeviceLawTests` (including shape formulas, morph/stairs scopes, and superellipsoid infinities) and Vulkan `[pipeline-statistics]` for `sdf-mesh-bake` (confirming <=96 registers, 0 B local and 0 B shared), plus `puck mesh audit` on glacier, north valley sector, and stretch exhibits.
2. **Scale-invariant curvature and local cell admission:** normalize `SdfSampledLattice.CurvedSplit` by `SdfSampledLattice.Slope`, and compute per-cell local admission thresholds `(L_0 * R + min(L_g * R, 2 * A)) / L_scope` in `SdfSampledLattice.Refine` and `SdfMeshPathBake.Refine` from shapes and unmasked reliefs reaching the cell.
3. **Share remaining ops and lowerings:**
   - Move remaining hand-written ops into `SdfFieldFormulas`: `RepeatPolar`, `WallpaperFold`, `LogSphere`, `CellJitter`, `LaneErodeAmount` (and add dual rules for wallpaper fold, masked reliefs and lane erosion so bake gradients stop falling back to stencils).
   - Add an `FixedInterval` carrier lowering to `SdfFormula` replacing hand-written rules in `SdfFieldEvaluator.Bounds.cs` where enclosures stay as tight, and widen affine coverage (superellipsoid power, render-only warps) where counts pay.
   - Add a wide lattice-noise primitive (`Pcg3dLatticeNoise.Fbm3`) and wide dual carrier (`TryWideGradient`) so foot probes and CPU bake/audit lattice fills run without per-lane fallbacks.
   - Explore degree-2 jets (`MonogenicAlgebra`, `x³ = 0`) for bake simplification/detail curvature and dual walks for physics/motion/effector Jacobians when profiles show differencing costs.
4. **Certified skipping and sparse final lattice:** extend `SdfMeshPathBake.ContourLevel`'s certified skipping (`TryCertified`) to the main bake's refinement and crossing stages with per-vertex field certification, and finish the sparse adaptive final lattice: region cells measure in two rounds, and the rest of the dense fine-sample work is listed under [the sparse final lattice](#the-sparse-final-lattice).
5. **GPU crossing search and contour (after CPU-stage attribution):** move crossing choice and contouring onto the GPU if CPU stage seconds remain dominant, keeping the CPU mesher as the oracle. (Per-brick GPU tape pruning stays deferred unless per-group GPU-time readings put `mapCore` back on the critical path.)
6. **Authored field functions:** build a lab for author-written field functions with interval/affine derivative bounds certifying safe stepping and skip spheres (unbounded ops get unknown proof, never trusted author constants).
7. **Wide march bounds (conditional):** only if live `world.counters sdf.regions` / `sdf.point` readings show marches still dominate presentation queries.

## The sparse final lattice

A region cell is one the final lattice refines only because a region asks for detail there (a member's declared detail, a union member finer than the lattice, or a gap narrower than a cell between two members' flat faces), with no thin sheet or second patch the coarse samples caught in it. The surface crosses only a few of its fine cells, and many region cells it never enters at all, so a region cell measures in two rounds (`SdfSampledLattice.RefineNear`):

1. **The first round** measures the cell at half its split. Its samples are the corners of the cell's sub-cells, each sub-cell two of the cell's own fine cells a side.
2. **The second round** measures, at the full split, the sub-cells the surface can enter. Every other sub-cell interpolates its corners, as a cell of a coarser stride interpolates its stride cells.

**The sub-cell test.** Inside a sub-cell of side h, a field differs from the trilinear interpolation of its corners by at most an eighth of the sum over the three axes of h² times the field's largest second derivative along that axis. The first round's second differences, each about h² f″, estimate those terms. A sub-cell stays interpolated only when every value measured in its closed box lies on one side of the surface (each below `SureInside`, or each above zero), and the smallest magnitude among them exceeds half the sum over the axes of the largest second difference about the sub-cell's corners. Those values are its eight corners and any finer sample a neighbouring cell measured on its faces.

That bound is four times the smooth field's error estimate. The factor is what a sheet thinner than a fine cell needs. Its field kinks between two first-round samples at distances d₁ and d₂ from it, which gives second differences of 2d₁ and 2d₂ about them. Half the larger, max(d₁, d₂), is never less than the nearer sample's value, min(d₁, d₂) − t/2, so the sub-cell refines wherever such a sheet passes, as the full split's sample between the two samples would catch it. A plane refines only the sub-cells it crosses, and the test is free of the field's scale, so a scoped or flared field that is no true distance reads the same.

**A gap region's cells.** A gap of width w between two solids' faces is the sheet's mirror image: between two inside samples its field rises to w/2 at the gap's middle plane. Alone, that kink bounds the sub-cell as a sheet's does. In a stack (planks, slats, panes), each solid's field kinks the other way at its own middle plane, and over the first round's spacing the two kinks can cancel in a second difference, so the sub-cell reads as flat and far from the surface while the gap's air crosses it. A gap region carries its support, the box between the two faces widened by half the gap's width on each side (`SdfLatticeRegion.Gap`), so a gap region's cell measures every sub-cell that support may meet (`GapSupport.Meets`, the same test `Plan` uses for a whole cell), and the second-difference test decides the rest of the cell, where only ordinary surfaces lie.

**Invariants.**

1. **`CloseSheets` never reads or closes an interpolated sample of a two-round cell.** Its first pass closes measured samples only in cells `Refine` saw a thin sheet cross (`m_thin`), and every such cell is essential and keeps its dense grid. Its slit pass visits the measured samples of both rounds that a cell of `MarkCells`' mixed plane holds (a sample no such cell holds has neighbours of its own sign only), and it reads a face only when every corner of the face is a coarse or measured sample, so it passes every face with a corner in an interpolated sub-cell. Both passes read the values beside a sample through `FineValue`, which interpolates an unmeasured place from the stride cell its finest holder names: in a two-round cell, the sub-cell itself where the second round left it interpolated.
2. **Bound regions never take the two-round path** (a glyph's, whose samples prove nothing between them). Neither do essential cells (a thin sheet or gap the coarse samples caught, or two patches), the thin split's reach, a cell sharing a face or edge with a thin cell, nor a split that is odd or under four. One predicate in `RefinePlanned` decides it from the plan's per-cell masks, and the plan marks every cell a bound region holds. A gap region's cells take two rounds, and their samples are counted apart (`FineCauses.Gap`).
3. **Every fine cell the surface can enter has all its corners measured, to the sub-cell test's bound, and `MarkCells`' superset stays a superset whatever the test decides.** A fine cell lies in exactly one sub-cell, which stays interpolated only where its measured values put the surface farther away than the bound. Every fine sample's value is still a measured one, or a sum of measured values in its coarse cell's closed box by weights of one sign summing to one: an interpolated sub-cell's corners are first-round samples of that cell. `MarkSignBlocks`' argument holds because a two-round cell's sign blocks are a whole number of its first-round stride, so each holds whole sub-cells.

**What enforces them.** One test decides every sub-cell (`SdfSampledLattice.RefineNear`), and a gap region's support adds the sub-cells it meets. One door interpolates an unmeasured place: `StrideHolder` reads each holder's sub-cell mask. One shape (`NearShape`) gives a two-round cell's sub-cells along each axis and its mask's layout, a bit each in a run of words (a gap cell's split of 32 holds 4096 sub-cells), and every reader of a mask takes its sizes from the shape. One accessor gives the widest stride a cell interpolates at, and `SignBlockSide` and `ForgetSigns` both read it. `SurfaceRows` and `Contour` refuse a lattice whose second round is still to choose, so no region cell contours undecided. `MarkSignBlocks` reads every measured value into each interpolated sub-cell holding it as it reads the sign blocks, and counts a sub-cell whose closed box holds both signs as one the test passed over (the missed count of `SdfSampledLattice.NearCells`), whatever the sign blocks' size.

**Admission.** The plan still counts the dense grid, so the refinement queue's door reserves the dense bound. The reservation holds it through the first round and narrows to both rounds' samples once the second round is chosen.

**Still dense.** These measure work in proportion to volume, and each is a candidate for the same test:

- **Thin and patch cells** keep their dense grids, and so do bound regions (a glyph's).
- **The coarse level.** The sub-cell test also applies to the coarse samples themselves: most region cells lie within half a diagonal of the surface without the surface crossing them, and the test could decide at plan time that such a cell needs no refinement at all.
- **The split a plan buys.** `Plan` takes one split for the whole lattice and drops a region it cannot serve whole at that split, so the gallery tree, whose detail asks eight, takes four: at eight its dense count is five times `MaxFineSamples`. Counting what two rounds measure would not change that. The near-surface band a second round measures grows with the surface's area at the finer split, and a third round (a quarter, a half and the whole) would still measure that band at the whole split. A graded plan would refine past four: every region served at the split the budget allows for all of them, as now, then what is left of the budget spent raising the regions that ask more (gap regions first) toward the split they ask, so no region is dropped.
- **The slot index.** Every measured cell holds a block of (split + 1)³ slots, whatever the rounds measure. The rounds walk only the places they measure (`NumberPlace`), but the block is filled and held whole. [Per-axis splits and a sparse slot index](#per-axis-splits-and-a-sparse-slot-index) plans its replacement.

## Per-axis splits and a sparse slot index

The next step of the sparse final lattice. Two measurements on `mesh audit --cpu` drive it:

- **A slab's thin axis splits for nothing.** A final lattice fitted to a slab's box has cells far shorter across the slab than along it, and the plan's split divides every axis alike. The light lab's stained glass (`light-stained`) is a lattice of cells 56 mm square and about 2.4 mm deep, split eight times, so its fine cells are 7.0 × 7.0 × 0.3 mm; the gallery bay's glass contours at 15.7 × 15.8 × 0.3 mm and the balustrade's (`gallery-rail-50800-01`) at 10.8 × 10.1 × 0.6 mm. Their short axis was already finer than the spacing the split aims for. The three glass meshes hold 31,607, 17,871 and 2,715 slivers, 1,803, 380 and 61 folds, and 4,682, 1,463 and 323 flipped faces.
- **The slot index holds every measured cell whole.** At a split of 32 every measured cell holds 35,937 slots whatever its rounds measure, so the gap caps refuse such a plan past 445 measured cells (`MaxGapBlockSlots`) or 1,953 cells contoured fine (`MaxGapContourCells`, which counts each at 32³ fine cells): the tree's plan fails at a split of 32 with 264,281 fine samples counted. At the split of four it takes, the tree holds 18.6 MB of slots for its 1,940,670 fine samples.

### The rule: a split keeps its spacing along the axis that asked for it

Every reason a cell refines names a split s along one axis of the coarse cell, its reference axis r, and so a fine spacing c_r / s, where c_a is the coarse cell's side along axis a. Each axis a takes the fewest splits that reach that spacing, and never more than s:

> n_a = min(s, ⌈s × c_a / c_r⌉)

The law: along its reference axis, a reason's fine spacing is what it is now; along every other axis, its fine cell is no shorter than along the reference axis, to within the rounding of a whole split. An axis the coarse lattice already samples finer than the reason asks is split no further than it needs. For a cubic lattice every side is equal, so n_a = s on every axis and nothing changes (the gallery tree contours at 72.4 × 72.1 × 72.7 mm). Since a split moves along the factor's chain by halves (below), an axis splits fewer times only where its side is at most half the reference axis's. In the light lab's glass, c_z / c_r is 2.4 / 56, so a reason measured along a long axis asks one split along z.

| Reason a cell refines | Its reference axis |
|---|---|
| A region's detail (`SdfLatticeRegion.Factor`, which `RegionFactor` measures against the coarse cell's longest side) | The longest axis |
| The plan's factor, which a cell two patches cross takes, where the lattice has regions (`FactorOf` takes their largest) | The longest axis |
| The plan's factor where the lattice has no region (`FactorOf`'s FineCell rule, measured against the shortest side) | The shortest axis, so every axis keeps that split |
| A thin sheet or gap the coarse samples caught (`Plan` marks it along the axis of the line that caught it, which `m_thin` is to keep per axis) | That line's axis |
| A gap region (`SdfLatticeRegion.Gap`, which is to carry the axis `AddGapRegions` found the gap along) | Each lattice axis the gap's normal leans on |

`Plan` is to take its factor with the axis it was measured along, since only the caller knows it; a thin split is read along the sheet's own axis.

### Per-axis factors and strides

- **The lattice's factor along each axis.** The plan still searches one split F against the budget. The lattice's factor along axis a, F_a, is the fewest of F's chain (F halved while it stays whole) at which every measured cell's split along a (below) reaches its need there. That split never shrinks as F_a grows along the chain, so the fewest is well defined. A cubic lattice keeps F_a = F, and the light lab's glass, whose every cell needs one split along z, takes F_z = 1, its fine z coordinates the coarse ones. Fine keys, `FineCell`, `CoarseIndex`, `HoldersOf`, `PlaceIn`, `CrossingKey` (whose coarse edge along axis a is F_a long) and the contour's `Refinement` take F_a per axis.
- **A cell's strides.** A measured cell keeps one stride σ, a power of two chosen from its reasons as `SplitOf` chooses it now. Along axis a its stride is σ_a = min(σ, the largest power of two dividing F_a), and its split F_a / σ_a reaches its need along a. Two cells' strides are therefore ordered alike on every axis: σ ≤ σ′ gives σ_a ≤ σ′_a. The finest holder of a place on a shared face is the finest along each axis, every other holder's grid on that face is part of its grid, and `StrideHolder`'s argument holds as it stands. `m_strides` keeps σ_a per axis, as three base-two logarithms in one word.
- **The two-round shape.** `NearShape.Of` takes F_a and σ_a per axis. A two-round cell halves each axis whose split is even and at least four and keeps the rest whole (Step_a is 2σ_a or σ_a, Count_a the split over two or the split), and it measures in two rounds only when some axis halves. A sub-cell is measured or interpolated whole, so the cell interpolates a place at its σ on every axis or at its Step on every axis, and both stay ordered alike with every neighbour's (a cell of a smaller σ has a Step no wider than a coarser neighbour's σ).
- **Stride cells are boxes.** `StrideCorners` takes the holder's stride along each axis, `CoarsestStride` returns a triple, `ForgetSigns` reaches the widest stride along each axis, and `SignBlockSide` sizes the sign blocks along each axis, a whole number of the widest stride along it.
- **The contour.** `ISdfRefinedContourLattice.Refinement` and `Stride` return triples. `ExtractRefined` contours a whole coarse cell as F_x × F_y × F_z fine cells, a merge block (`OwnerOf`, `Block`) is σ_x × σ_y × σ_z fine cells, and `Place`, `TopologyAt`, `MaskAt`, `Crossing` and `GatherNeighbourCrossings` take a stride per axis: one for a fine cell, F_a for a whole coarse cell.

**What it leaves for later.** A cell whose reason is measured along a short axis, in a lattice whose other cells ask little along it (a film thinner than the glass's 2.4 mm cell, beside glass split only across), lifts F_a for the whole lattice: a cell of stride σ asking n splits along an axis needs F_a of at least n × σ there, and every finer cell then splits that axis F_a / σ_a times. Strides chosen per cell and per axis would keep that local, but two neighbours' strides need no longer be ordered alike on their shared face, and a place on that face could interpolate past a sample the other measured. That step needs one pass at the end of the plan that narrows such a pair on their face's axes, in cell order until nothing changes, and the invariant that every holder's grid on a face is part of the finest holder's. Per-axis curvature (`CurvedSplit` already measures each axis's bend) belongs to the same step.

### The sparse slot index

A block holds slots for its own grid, not for every place of its closed box:

- **A one-round block** holds a slot per place of its stride grid, the product over the axes of (split_a + 1), in x, y, z order.
- **A two-round block** holds its first round's grid, the product of (Count_a + 1), and a table per sub-cell its second round measures, over the places of that sub-cell's closed box off the first round's grid, the tables in the order of the mask's set bits. A place shared by measured sub-cells lives in the first of them in bit order, which `NearShape.Holding` and the mask find, and a sub-cell's table is found by the rank of its bit in the mask (`m_nearWords`), counted from a prefix kept per mask word.
- **A place a neighbour measured off the block's grid** (a finer neighbour's sample on their shared face) stays in that neighbour's block, and `FineSlot` finds it through the holders, as it finds an unmeasured cell's places now.

The numbering does not change. `NumberPlace` asks `FineSlot` whether any holder numbered a face place before numbering it, the answer the dense block gave, and keeps the slot it finds in its own block where its grid holds the place, so the fine samples, their order and the answers stay as they are. The index's bytes follow the samples it holds, a copy per holder block whose grid holds a sample (at most four, on a coarse edge), so the admission charges them per fine sample and `MaxGapBlockSlots` and `PlannedGapSlotBytes` go with the dense blocks. `MaxGapContourCells` stays: it bounds the transition ring's fine walk, not the slots, and its count takes the product of the F_a. The hot lookup is `FineSlot` under `FineValue` and `FineInside`: `m_cellBlocks`, the block's header (its kind, first slot, strides and grid sides), then the slot, and for a second-round place the mask word and its prefix too.

### Invariants

1. **The numbering is deterministic and the same in every CPU pass.** It is a function of the plan and the first round's answers alone: cells in index order (z, then y, then x), each cell's places along each axis's stride in z, y, x order, the second round in cell order and each cell's sub-cells in mask-bit order, and a place's holders in `HoldersOf`'s z, y, x order. Per-axis splits change which places are numbered, alike on every machine; the index changes where a slot is kept, never which place is numbered. `NumberPlace` is the one door that numbers a place and `FineSlot` the one that answers it.
2. **Neighbours' strides are ordered alike on every axis.** Every cell's per-axis strides derive from its one stride and the lattice's per-axis factors (σ_a = min(σ, the largest power of two dividing F_a)), so no pass can break it. The per-cell step above must enforce it with its pass instead.
3. **Every reason keeps its spacing along its reference axis.** One formula (n_a above) gives each reason's need per axis, read by `SplitOf` per axis.

### Steps, each with its check

1. **Per-axis coordinates, every axis equal.** Fine coordinates, keys, strides, `NearShape`, the stride cells, the sign blocks and the contour take triples, with every F_a = F. Check: the tree's and both rails' (`gallery-rail-53667-11`, `gallery-rail-52083-11`) meshes are identical on `mesh audit --cpu`, the one kind of change equality judges.
2. **The rule.** Per-axis needs, F_a and σ_a. Check: the tree is identical (its lattice is cubic); the three glass meshes' triangles, folds, flips and slivers, and their fine samples by cause (`FineCauses`), on `mesh audit --cpu` with thin-glass's planar merge (`SdfMeshPlanarMerge`) applied in a scratch tree.
3. **The sparse index.** Check: every mesh identical to step 2's; the index's bytes against the dense blocks'; the generated assembly of `FineSlot` and `FineValue`, and the lead's timing of the tree's crossings and contour stages.
4. **The caps.** Delete `MaxGapBlockSlots` and `PlannedGapSlotBytes`. Check: the largest gap split the tree's plan now takes, the fine samples it counts, and which cap refuses the splits above it. Where `MaxGapContourCells` does, the transition ring's fine walk is what to make proportional next.

---

[Plans](README.md) · [Rendering](rendering.md) · [Iteration](iteration.md) · [Open items](open-items.md#bake-proportional-to-change)
