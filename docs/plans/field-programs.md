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

### Step 1's design: role × seam profile

A blend joins the running field `a` and the candidate `b`. It is a **role**, which says how the two solids join, and a **seam profile**, which says what happens where their surfaces meet.

**Roles.** A role is a pair of signs (σa, σb): union (+, +), intersection (−, −), subtraction (−, +). It reads its profile in the polarity frame `x = σa·a`, `y = σb·b` and answers `f = σa·H(x, y)`. Union is the profile's own form; subtraction is `−H(−a, b)`, the union taken through the subject's complement.

**The profile contract.** A profile supplies `H(x, y)` over its radius `r` (and the stairs' step count), the union in the polarity frame, written once in `SdfFieldFormulas`; every cell's formula is a one-line polarity of it, lowered to every reader. There are three kinds:
- A **join** joins both solids and fills the polarity frame's concave corner, `H ≤ min(x, y)`: hard, smooth (quadratic), cubic, circular, chamfer, round and stairs. Union fills the corner; intersection and subtraction round the edge they cut.
- A **seam feature** is the role's hard join with a round channel cut (groove) or bead laid (pipe) along the seam, the circle `|(a, b)| = r`. It does what its name says in every role, so its polarity-frame form takes the role's outer sign: cutting the composed solid is adding in the frame of its complement.
- A **guide** reads the candidate only as a guide surface: a square or 45° section of size `r` along it is raised on the subject by the union role and cut into it by the subtraction role. It reads `|b|`, so its intersection would repeat its subtraction and is not a cell.
- Xor and the tube (the seam's round section alone, `|(a, b)| − r`) have one role each; morph stays a scope pop with its own operand.

`SdfBlendOp` is every cell the profiles admit, generated from the profile table; each name is its profile then its role (`RoundUnion`, `StairsIntersection`, `VeeSubtraction`), a one-role profile its own name, and `Union` is the default.

**What a profile declares**, in the polarity frame and as multiples of `r`. Each is a property of `H` that a law checks against the formula through its own fixed-point and dual readers:
- its **slope class**, bounding `(∂H/∂x, ∂H/∂y)`: a convex pair (`Maximum`), a unit vector (`RoundSeam`: round, groove, pipe, tube) or the chamfer's diagonal (`Chamfer`: chamfer, vee);
- its **reach**: `H(x, y) = x` to the raw wherever `y ≥ max(x + α·r, γ·r, β·r − x)`, or nowhere;
- its **lower envelope**: `H ≥ min(x, y) − D` and `H ≥ min(min(x, y), max(x, y) − R)`, or none;
- its **upper envelope**: `H ≤ x` to the raw, or `H ≤ max(x, R′ − y)`, or none;
- its **outward depth** `G`, the most `min(x, y) − H` reaches where `H ≥ 0`, and its **halo**, how far past the candidate's surface the composed solid can differ from the hard role's;
- whether it is **monotone** (rising with `x` and `y`), with its rounding allowance;
- its material rule, its operand and its radius floor.
A seam feature declares its reach and envelopes for each outer sign.

**Derived facets**, in one function over the profile and the role:
- **Winner**: `σb·b < σa·a` (nearer, farther, cut) for joins and features, the section term for a guide, always for the tube, the weight for morph. Only a union winner hands its frame slot on.
- **Lipschitz**: the slope class. A role flips signs, never magnitudes.
- **Cull guard** (a chain skip): the union role skips a candidate at least `answer + α·r`, `γ·r` and `β·r − answer`; subtraction swaps α and β; intersection never skips, since a far candidate is its answer.
- **Cull bound** (inside an instance's scope): a union role with a lower envelope is a lowering member, slack the sum of its `D` or its widest `R`; another role with `H ≤ x` is local; one with `R′` lowers by `R′`; otherwise the instance is not cullable.
- **Distance gain**: the same envelopes give union (sag `D` or `R`), subject, smaller or uncertified.
- **Growth** is `G` for a union and `R′` for a lowering role. **Halo**, **pop admission**, **scope-only** (a profile that reads an operand only a pop carries), **hard** (no radius) and the **zero-radius form** (a join collapses to its hard role) follow from the declaration.
- **Interval rule**: the cell formula lowered to intervals, every step rounded outward, which also proves no step leaves the carrier; a monotone profile's answer is intersected with its two corners, read by the point reader and widened by its allowance.

**Invariants and what enforces each.**
- *A cull skip leaves the answer bitwise identical* (`SdfFieldEvaluator.Cull.cs`). The guard's margins and the bound's slacks are exactly the reach and envelopes. A law sweeps every cell on the fixed-point reader: wherever the reach says neutral the answer is the subject's to the raw, and the envelopes hold within the allowance.
- *An interval encloses the point reader.* The interval reader is generated from the cell's formula; the corner rule rests on the monotone claim and the allowance, which the bounds sweep checks over every cell in both readings.
- *The Lipschitz class bounds the slope.* A law reads each profile's partials through its fixed dual reader over a sweep and checks the class.
- *No cell is written by hand.* The generator emits the enum, every reader's dispatch and the shader arms from the profile table, and one function derives every facet, so a facet has no per-cell line to forget.

**The gap-form smooth minimum.** `min(a, b) − k·w(h)` with `h = 1 − min(|a − b|, k)/k`, over the quadratic `w = h²/4`, the cubic `h³/6` and the circular `½(1 + h − √(1 + 2h − h²))`, whose depths are `k/4`, `k/6` and `k(1 − √½) ≈ 0.293k`. Out of the band `h` is zero and the answer is `min(a, b)` to the raw, so the endpoint branches, the lerp's hull and the widened identity margin go; the quotient cannot overflow, even against the far seed. Every kernel's weights `(1 − w′, w′)` are a convex pair (`w′ ≤ ½`), so each is `Maximum`, and at a tie both duals read `½(a′ + b′)`. The subtracted term is a product of non-negative factors, each rounded to nearest and none above its exact cap, so the blend never reads above `min(a, b)`.

**Risks.** A `RoundSeam` profile composes its operands' Lipschitz bounds by `hypot`, so N chained round seams in one scope charge `√(N + 1)` to its step; scope each joint so the pop's `1/L` rescale stays local. Chamfer, round and vee sag without bound deep inside both operands, so a scope holding one in its union role is not instance-cullable, as chamfers are today.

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
