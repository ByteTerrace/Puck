# Field programs

The bake stays on one generic GPU interpreter (`mapCore`, driven by `SdfFieldOps` and `SdfFieldFormulas`) rather than per-creation shader compilation, because DXC compile times outweigh kernel savings by two orders of magnitude.

## The field algebra campaign

The owner wants the whole campaign, built to the highest performance and quality. Three families reviewed Mercury's `hg_sdf` against Puck's code and agreed on what follows; each recommendation also cites an independent source. Each step is built through to working, by one lane, in this order:

1. **One reflection-group fold.**
   - A point folds into one fundamental chamber by plane reflections alone: in 2D, `abs` and then at most ⌈log₂ n⌉ reflections; in 3D, the B3 and H3 groups. One edge or face query there gives the exact distance.
   - It replaces the `atan2` sector form of `RegularPolygon`, `Star` and the polar fold, so they gain a CPU reader, contact, both duals and real interval bounds. The standard queen's crown, eight 3 mm points as one polar fold, folds 33 triangles in a CPU mesh audit where the eight separate spheres folded 8; the sector form's duals are the likely cause, unverified.
   - It adds exact convex polyhedra (the Platonic and truncated solids). Their normal sets, dice and gem cuts are data in `worlds/standard/`.
   - A short design comes first, with the exactness proof and a law over each group, reviewed by another family.
2. **Folds from copies.** A canonicalizer pass lowers evenly spaced copies under a union to one shape and a fold, if it can be proved; the standard already writes its crown, rails and lattices as folds.

## Build order

1. **Device verification of built work (GPU leg):** run `SdfFieldDeviceLawTests` (including shape formulas, morph/stairs scopes, and superellipsoid infinities) and Vulkan `[pipeline-statistics]` for `sdf-mesh-bake` (confirming <=96 registers, 0 B local and 0 B shared), plus `puck mesh audit` on glacier, north valley sector, and stretch exhibits.
2. **Local cell admission:** compute per-cell local admission thresholds `(L_0 * R + min(L_g * R, 2 * A)) / L_scope` in `SdfSampledLattice.Refine` and `SdfMeshPathBake.Refine` from shapes and unmasked reliefs reaching the cell.
3. **Share remaining ops and lowerings:**
   - Move the last hand-written op, `RepeatPolar`, into `SdfFieldFormulas` with the reflection-group fold (step 1 of the campaign), so its CPU reader gains a dual. `WallpaperFold`, `LogSphere`, `CellJitter` and the lane erosion are formulas, and the bake's gradient walk carries the wallpaper fold, the lane erosion and a masked relief's weight (by local taps of the weight on the GPU) without the full-field stencil.
   - Move the hand-written rules in `SdfFieldEvaluator.Bounds.cs` onto `SdfFormula`'s `FixedInterval` lowering (which the blends already read) where enclosures stay as tight, and widen affine coverage (superellipsoid power, render-only warps) where counts pay.
   - Make the wide lattice noise wide: the wide carrier's `WideFbm3` (`SdfFieldEvaluator.Wide.cs`) still evaluates `Pcg3dLatticeNoise.Fbm3` once a lane, so foot probes and CPU bake and audit lattice fills that reach a relief still pay a per-lane loop. The wide dual carrier (`TryWideGradient`) stands.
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
