# Field programs

The bake stays on one generic GPU interpreter (`mapCore`, driven by `SdfFieldOps` and `SdfFieldFormulas`) rather than per-creation shader compilation, because DXC compile times outweigh kernel savings by two orders of magnitude.

## The field algebra campaign

The owner wants the whole campaign, built to the highest performance and quality. Three families reviewed Mercury's `hg_sdf` against Puck's code and agreed on what follows; each recommendation also cites an independent source.

1. **What the reflection-group fold leaves.** The fold, the regular polygon, the star, the polar fold and the exact convex polyhedra are built ([program model](../rendering/sdf/program-model.md), [queries and determinism](../rendering/sdf/queries-and-determinism.md)). Left:
   - The polyhedra reach programs through `SdfProgramBuilder.Polyhedron` alone: give them a creation primitive (`SdfSolidPrimitive`, its unit-size law, its collider decision and `puck schema`), and their dice and gem cuts as data in `worlds/standard/`.
   - An in-repo law over each group's chamber (the exactness was checked numerically outside the repository), and the design's review by another family.
   - Audit the standard queen's crown again: as eight separate spheres it folded 8 triangles in a CPU mesh audit, and as one polar fold 33.
2. **Folds from copies.** A canonicalizer pass lowers evenly spaced copies under a union to one shape and a fold, if it can be proved; the standard already writes its crown, rails and lattices as folds.

## Build order

1. **Device verification (GPU leg):** read Vulkan `[pipeline-statistics]` for `sdf-mesh-bake` (confirming <=96 registers, 0 B local and 0 B shared, now that the lane erosion carries a slope and a masked relief taps its weight in a loop), and run `puck mesh audit` on the glacier, the north valley sector and the stretch exhibits.
2. **Local admission's reach:** a cell's admission counts the instances whose bounds meet it, not the shapes within a scope, and a relief whose chain is no similarity or whose masks are unbounded counts everywhere; dynamic, world, clamped, glyph, sampled-snapshot and operand groups keep the half diagonal.
3. **Lowerings and jets:**
   - Widen affine coverage where counts pay: the superellipsoid's power over enclosed parameters needs an affine power and ratio in `FixedAffineForms`, and `DomainWarp` and `GaussianPush` need affine `Sin` and `Exp2` rules.
   - Explore degree-2 jets (`MonogenicAlgebra`, `x³ = 0`) for bake simplification/detail curvature and dual walks for physics/motion/effector Jacobians when profiles show differencing costs.
4. **Certified skipping and sparse final lattice:** extend the field levels' certified skipping (`TryCertified` in `SdfMeshPathBake.FieldLevels.cs`) to the main bake's refinement and crossing stages with per-vertex field certification, and finish the sparse adaptive final lattice: region cells measure in two rounds ([the handbook](../rendering/sdf/mesh-baking-and-residency.md#a-region-cell-in-two-rounds)), and the rest of the dense fine-sample work is listed under [the sparse final lattice](#the-sparse-final-lattice).
5. **GPU crossing search and contour (after CPU-stage attribution):** move crossing choice and contouring onto the GPU if CPU stage seconds remain dominant, keeping the CPU mesher as the oracle. (Per-brick GPU tape pruning stays deferred unless per-group GPU-time readings put `mapCore` back on the critical path.)
6. **Authored field functions.** Build a lab for author-written field functions with derivative bounds certifying safe stepping and skip spheres. Use `FixedDual<FixedInterval>` from `Puck.Maths` for interval derivatives. A certificate requires bounded value and slope enclosures.
7. **Wide march bounds (conditional):** only if live `world.counters sdf.regions` / `sdf.point` readings show marches still dominate presentation queries.

## The sparse final lattice

A region cell's two rounds (`SdfSampledLattice.RefineNear`,
[the handbook](../rendering/sdf/mesh-baking-and-residency.md#a-region-cell-in-two-rounds))
measure only the sub-cells the surface can enter. These still measure work in
proportion to volume, and each is a candidate for the same test:

- **Thin and patch cells** keep their dense grids, and so do bound regions (a glyph's).
- **The coarse level.** The sub-cell test also applies to the coarse samples themselves: most region cells lie within half a diagonal of the surface without the surface crossing them, and the test could decide at plan time that such a cell needs no refinement at all.
- **The split a plan buys.** `Plan` tries a lattice-wide split against `MaxFineSamples`. A graded plan would serve each region at the best shared split, then spend the remaining budget raising the regions that ask for finer spacing, with gaps first. Further sampling rounds still have to measure the band the surface crosses at the finest split.
- **The transition ring.** A gap can request a much finer virtual lattice than its neighbours measure. `MaxGapContourCells` bounds the fine walk around those cells and can refuse a split whose measured samples fit. Make the ring's contour work grow with the surface it crosses so a small gap can use its requested spacing.

---

[Engine manual](../README.md) · [Rendering](rendering.md)
