# Gradients and normals

A view's normal is the baked mesh's: the surface pass interpolates the mesh's
vertex normals at the hit, carried to world space by the draw's
inverse-transpose normal matrix, or takes the face normal where the mesh
carries none. The mesh's vertex normals come from the bake's gradients, which
the dual contouring reads at each cell's corners.

## The bake's gradients

The bake measures a gradient only at the corners of cells whose corners
disagree in sign and at the crossings it places vertices by: the samples
`SdfDualContouring` reads a normal at. A cell's normal reads its own eight
corners, so no other sample needs one.

A gradient lattice runs its own kernel, `sdf-mesh-bake-gradient`, which walks
the field once in forward mode (`SDF_FIELD_DUAL`, `field/sdf-dual.hlsli`):
every point is carried with its Jacobian over the world point and every
distance with its gradient, so the walk returns the value and its analytic
gradient together. The same walk source serves both bake kernels. Each shared
formula is generated a fourth time as an HLSL overload over duals
(`SdfFormula.EmitAllDual`), so a shape's, blend's or point map's arm resolves to
its dual by the types it is handed, the warps (twist, bend, flare, shear, domain
warp, Gaussian push) and the sine relief included; the few hand-written arms
that keep derivatives (a dynamic transform, a polar repeat, a log-sphere, a cell
jitter) carry the Jacobian themselves; a hard minimum, a clamp or a select takes
its active branch's derivative, so a crease reads one face's gradient where a
stencil would blend both. An arm that keeps no derivatives (`SdfShaderAction.Dual`) marks the
sample uncovered, and only that sample takes four tetrahedral taps around it
(`SdfMeshBakeTaps`), through the same call site. The bake's start line names
the program's ops that do so (`stencil-ops=[…]`). A primitive the formulas do
not carry (a polygon, a path, a glyph, a sampled region, a sweep) takes four
taps of itself alone, never of the program. `SdfMeshBakeRequest.GradientCost`
weights derivative samples in the
[bake's field work estimate](../handbook/frame-rendering.md#what-each-pass-costs).
A dynamic group's sample is
carried through its slot's transform, and its gradient comes back along the
group's own axes.

`SdfFieldDeviceLawTests.Gradients` holds the dual gradient to the stencil on
both backends wherever no crease passes through the taps.

## The CPU's gradients

Every CPU answer of a bake gradient (`puck mesh audit --cpu`'s offline bake,
the field levels, a skin's split and a bake capture's oracle) takes the same
rule through `SdfMeshCpuField`: the fixed-point evaluator walks the field once
in forward mode (`SdfFieldEvaluator.TryGradient`), over the same formulas
lowered to `FixedGradient` carriers (`SdfFormula.EmitAllFixedDual`), and answers
the field's unnormalized slope. Ellipses use their projection normal, cell
noise uses the winning feature or bisector, and the sweep search uses the
winning sphere's normal. Polygons, stars, paths, glyphs, and sampled regions
take four local taps at the lattice's spacing, rounded to the fixed-point
grid. The walk transforms those slopes with the point's Jacobian. An operation
without a fixed-point dual falls back to four taps of the whole field, at no
less than `SdfMeshCpuField.ResolutionSpacing`. The CPU bake counts those
fallbacks. A
four-tap gradient's direction is good to about
`SdfMeshCpuField.GradientDirectionBound` (one 2⁻¹⁶ step across that spacing),
more on a loose field. `puck mesh replay-bake` judges an exact CPU gradient
against the device's within its tolerance and a tapped one within that bound.

## Failure modes

- A domain transform changes the gradient basis as well as the sample point.
- Non-uniform scaling requires the inverse-transpose relationship, which the
  draw's normal matrix carries.
- Repetition and fold boundaries are intentionally non-differentiable. Do not
  infer a smooth normal across them; the contour splits a cell there.
- Smooth field blends and material blends are related but distinct operations.

Validate normal changes with `world.debug-view normals`, hard and smooth
blends, transformed primitives, and captures on both backends.
