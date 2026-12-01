# Rejected and conditional SDF techniques

This page records current non-goals and the evidence required to reconsider
them. It is not a chronology and it is not a work list; open rendering work
lives in the [rendering programme](../../../plans/rendering.md).

## Global voxel representation

**Current decision:** Not a replacement for the analytic SDF program.

A global voxel field or clipmap changes the content model, introduces update
and residency policy, and weakens exact analytic detail. `SampledRegion` already
provides a bounded cache for dense carve sets while leaving the analytic stream
authoritative.

**Reconsider when:** A distinct content source requires large volumetric data
that cannot be represented or cached as bounded regions.

## General BVH or hardware ray-tracing hierarchies

**Current decision:** Not applicable to the frame.

Every view rasterizes baked meshes, so a hardware field-ray hierarchy is not a
replacement for that frame path. CPU surface queries and mesh baking still
evaluate analytic fields. Certified range pruning or a hierarchy can serve
those consumers; assess it against `SdfFieldEvaluator`'s existing reach
certificates before adding another index.

**Reconsider when:** A shading view needs per-pixel field rays again. The field
views' debug pass walks the field per pixel over tile-culled entries, which a
debug view affords and the frame does not.

## Per-tile instruction pruning and march scheduling

**Current decision:** Not a GPU frame-rendering path.

No shading view performs per-pixel field marching; only the field views' debug
pass evaluates the field per pixel. That does not reject region-local
pruning for CPU surface queries or baking: those still pay to evaluate the
field. Their pruning must preserve exact fixed-point answers and certified
bounds. Use the [background work counters](../handbook/frame-rendering.md#what-each-pass-costs)
to measure the cost of field evaluation during a bake.

## Coverage rasterizers as geometry

**Current decision:** Rejected.

Coverage-from-outline systems produce excellent antialiased text, but coverage
is not a conservative distance field. Use such output in the decal or overlay
tier, not as marchable geometry.

## Negative authored scale as a mirroring spelling

**Current decision:** Rejected. A negative per-axis scale on a creation shape
is refused at the creation document validator.

Mirroring already has a spelling: the `SymmetryPlane` domain op, authored as a
`symmetry` entry in a shape's domain list, which reflects across an arbitrary
plane, is an exact isometry, and expands to rigid copies so contact matches
render: each mirrored copy is a proper pose followed by
`SdfProgramBuilder.MirrorX`, so a shape with no symmetry of its own, such as a
convex prism, still mirrors exactly. `MirrorX` is the program's one mirror
spelling, an existing scale op of (-1, 1, 1) that leaves distance unscaled, and a
mirrored placement uses it too, reflecting the point once after the stamp's
scale. A sign on a scale component would be a second spelling of the same
mechanism, and a strictly weaker one—it can only mirror across the shape's
own axis planes.

It also does not mirror anything today. Every emission path reads a scale's
magnitude (`SdfSolidGeometry.AppendScaledPrimitive`,
`CreationStampEmitter.EffectiveScale`), so the sign changes no geometry; its
only observable effect was that reach disagreed with the emitted surface, and
because reach folds into a running maximum seeded at zero, the placement
shipped a cull bound of nothing but its margin around geometry that was still
there. `SdfSolidGeometry.Reach` reads magnitudes for the same reason its
emission sibling does, so the two describe one object whatever the caller
hands them.

**Reconsider when:** A scale sign is given a meaning emission actually
implements, and that meaning is something the symmetry domain op cannot
express.

## Runtime chamfer distance transform

**Current decision:** Rejected.

Chamfer masks introduce directional distance error and require an extra safety
penalty. Coverage-to-distance conversion is not a supported replacement for
the managed outline generator: coverage is appropriate for decals, while
marchable glyphs require outline-derived fields with documented safety limits.

## Unbounded procedural displacement

**Current decision:** Rejected.

Noise without a range and derivative bound cannot produce a safe step scale or
instance bound. Procedural detail is acceptable only when its hash,
amplitude, derivative, and deterministic replay behavior are explicit —
`NoiseDisplace` is the admitted form (see
[Lipschitz and field correctness](lipschitz-and-field-correctness.md)); this rejection
continues to bar any unbounded basis.

## Backend-specific scheduling or shader features

**Current decision:** Rejected for the shared render contract.

Puck supports Vulkan and Direct3D 12 as equivalent backends. A feature may use
different low-level mechanisms only when both implementations preserve the
same document, shader, and observable behavior contracts and retain a portable
reference path.
