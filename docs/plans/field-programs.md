# Field programs

The bake stays on one generic GPU interpreter (`mapCore`) rather than per-creation shader compilation, because DXC compile times outweigh kernel savings by two orders of magnitude. Built: the shared op/shape/blend/relief catalogues (`SdfFieldOps`, `SdfFieldCatalogueGenerator`, `ShaderDeclarations`, `SdfFieldFormulas`), canonical field graph (`SdfFieldGraph.Admit`, `SdfStructuralKey`), root-frame hoisting (`SdfProgram.FindRootFrames`), local bake clamps, register/spill cleanup in `sdf-mesh-bake.comp.hlsl`, forward-mode bake and contact gradients (`SdfFieldEvaluator.Gradient.cs`, `SdfEdgeRoot`), interval/affine lattice block skipping (`SdfMeshPathBake.Bounds.cs`, `SdfFormula.EmitAllFixedAffine`), region tapes (`SdfFieldEvaluator.Regions.cs`) and wide double-precision normals (`SdfFieldEvaluator.Wide.cs`, `TrySurfaceNormal`).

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
