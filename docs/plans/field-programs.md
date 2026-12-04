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
4. **Certified skipping and sparse final lattice:** extend `SdfMeshPathBake.ContourLevel`'s certified skipping (`TryCertified`) to the main bake's refinement and crossing stages with per-vertex field certification, and replace dense fine-sample allocation with a sparse adaptive final lattice.
5. **GPU crossing search and contour (after CPU-stage attribution):** move crossing choice and contouring onto the GPU if CPU stage seconds remain dominant, keeping the CPU mesher as the oracle. (Per-brick GPU tape pruning stays deferred unless per-group GPU-time readings put `mapCore` back on the critical path.)
6. **Authored field functions:** build a lab for author-written field functions with interval/affine derivative bounds certifying safe stepping and skip spheres (unbounded ops get unknown proof, never trusted author constants).
7. **Wide march bounds (conditional):** only if live `world.counters sdf.regions` / `sdf.point` readings show marches still dominate presentation queries.

---

[Plans](README.md) · [Rendering](rendering.md) · [Iteration](iteration.md) · [Open items](open-items.md#bake-proportional-to-change)
