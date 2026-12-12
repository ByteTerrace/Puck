# Shading, ambient occlusion, and shadows

World shading runs on each pixel's visibility record, which the surface pass
writes from the rasterized mesh target. The record's normal, material, frame
slot, occlusion and shadow visibilities and the configured lights feed one
shader path on both GPU backends; no shading pass queries the field.

## Coverage

A rasterized pixel is wholly a hit or wholly sky, so the lit image carries no
partial silhouette coverage and the views pass adds no edge filter. Temporal
reconstruction antialiases silhouettes over a view's history
([antialiasing and filtering](antialiasing-and-filtering.md)).

## Sky lighting

The shared sky environment supplies second-order spherical-harmonic ambient
irradiance and map reflections with analytic panel highlights. Ambient and
reflection gains live in `render.environment`, default to one and skip their
respective work at zero. Lighting visibility decides which layers contribute;
camera visibility independently decides which layers appear behind geometry.
The [environment map](../handbook/frame-rendering.md#the-environment-map)
describes projection, refresh thresholds and counted work.

## Ambient occlusion

The surface pass estimates occlusion in screen space (`sdfMeshAmbient` in
`passes/sdf-surface-stage.hlsli`): the taps the view's tolerance asks for
(`SdfSurfaceQuality.AoSamples`, 32 at one level of value and 8 at two) over the disk that 0.75 metres or
a quarter of the hit's distance, whichever is smaller, projects to, each
rebuilding the surface point its pixel's ray reached and occluding by its
elevation above the hit's tangent plane. The occlusion is one of the surface
pass's jobs: at the cell the view's tolerance shares a smooth light term
across (`SdfTolerance.LightCell`: 2×2 or 4×4 pixels, or each pixel alone) each
cell of the 16×16 surface tile
elects a representative hit, turning through the cell's pixels from frame to
frame; the representatives' jobs, and the job of any pixel its own cell's
representative does not lie on the surface of, are compacted onto the group's
lanes; and every other pixel takes its cell's answer. A pixel lies on its
cell's representative's surface where the representative stands within a
cell's footprint of the pixel's tangent plane and its normal turns little from
the pixel's. `sdfViewsFilter` then averages the cells about each pixel over the
4×4 window around it by the same agreement, so the result carries
no screen-locked pattern with or without temporal reconstruction
([lighting and shading](../handbook/lighting-and-shading.md#ambient-occlusion-screen-space-obscurance)).
The result modulates ambient contribution
only; it does not darken direct light a second time. Occluders off screen or
behind a nearer surface do not occlude.

A creation that carries an `occlusion` also casts an analytic occluder (a
sphere, capsule or box fitted to its rest bound, `SdfOccluder`), which takes
its share of the ambient, indirect and reflected environment light of the
surfaces about it wherever they are on screen, and casts a soft shadow toward
every point, spot and tube light, screen and emitter face, never toward a
directional light
([analytic occlusion](../handbook/lighting-and-shading.md#analytic-occlusion-proxy-spheres-capsules-and-boxes)).

## Shadows

The first two stable shadow slots' directional lights cast shadows from the
mesh draws through their cascades
([the shadow cascades](../handbook/frame-rendering.md#the-shadow-cascades)).
The surface pass answers each with a percentage-closer soft shadow from the
first cascade holding the point (`SdfSurfaceQuality`), a job of each cell of
that same edge that the shadow serves, as the occlusion's jobs are: the cell's representative classifies its receiver against the shadow
blocks. Where the block leaves a choice of filter widths it searches the blockers
(the tolerance's shadow taps, `SdfSurfaceQuality.ShadowTaps`, rotating temporally with `sdfMeshPattern`) for the
penumbra's width, down to `shadowContactTexels` at contact, and filters it with
`GatherRed` taps (4 to the same count, at most fourteen texels wide),
one bilinear quad per spiral tap. A pixel takes its cell's answer where the
representative lies on its surface, as the occlusion's pixels do, and answers
alone otherwise, so no shadow crosses a silhouette or a crease. The `shadow-jobs` row (`world.counters gpu pass sdf.world$surface`)
counts the representatives' jobs as steps, the lone pixels' as texels and the
jobs that filtered as sky evaluations. The pass's steps count blocker taps
actually taken. The `opaque-filter` and `optical-filter` rows count jobs
as steps and weighted depth samples as texels (16 per spline and four per
spiral tap). The `ambient-jobs` row counts the occlusion jobs.
Filter taps follow the occlusion's 4×4 tap tile, and views averages the
visibilities over the same plane-aware window as the occlusion. The visibilities occupy the K word's 8-bit
lanes. A directional outside those slots shades unshadowed,
scaled by ambient occlusion. During a handoff the outgoing light's own
occlusion deficit fades to zero by the handoff's weight, keeping its radiance,
and the incoming light lights unshadowed until it holds the slot.

Each tap compares the cascade's depth against the receiver's own plane at that
tap's texel centre, the plane of the hit triangle rather than the smoothed
shading normal, so a flat or convex receiver never shadows itself however wide
the filter. A filter tap counts only a caster inside the light's penumbra cone
over the receiver, and within a texel and a half of it only one that rises
toward the light at least 2.5 times as steeply as it lies aside, so the foot of
a wall facing the light does not darken the floor before it. A receiver whose
own texels already hold a caster in front of its plane by more than that
clearance lies under a separate surface (a wall under its ceiling), and its
taps compare against its own depth, with neither plane nor clearance, so a
closed room's walls take no sun through their ceiling
([soft shadows](../handbook/lighting-and-shading.md#soft-shadows-cascades-and-a-penumbra-filter)). A cascade's texel
bounds the shadow's resolution, and a constant bias
(`SdfMeshShadowCascades.ConstantBias`) and a normal offset
(`SdfMeshShadowCascades.NormalOffsetTexels`) bound the rest of its acne; a body
thinner than a texel can miss its own shadow.

Only a receiver near a shadow's edge pays for those taps. Each layer pair keeps
bounds for every block of its texels (`SdfWorldPackage.ShadowBlockEdge` a side):
a plane fitted to the block, and the least and greatest depth the block's
texels, and those within the filter's reach of it, stand off that plane. The
world's shadows reduce them after each drawing into a pair
(`SdfWorldShadows`, `passes/sdf-shadow-blocks.comp.hlsl`), over the blocks the
drawing can change. The surface pass reads the record of the block its
receiver's texel lies in (`sdfMeshShadowClass`): where every caster a tap could
meet stands behind the receiver's own plane it is lit, where every one stands
in front of it by the filter's clearances and inside the light's cone it is in
umbra, and it filters otherwise. Both answers are the value the taps would sum
to, to the bit, so the bounds change no image; the plane is what lets open
ground under a slanted light classify, since its depth changes across a block
by more than any caster stands off it. A block within reach of glass
extinction proves nothing lit.

## Curvature and stylization

Curvature shading and edge weathering read the record's mean curvature,
estimated from the baked triangle's interpolated normal gradient in world
units. The sign follows the authored outward normal, before camera-facing
adjustment. Flat normals, meshes without normals and degenerate triangles
contribute zero. Split normals and bevels unresolved by the bake limit the
estimate; there is no field query in the surface pass. Keep diagnostic
controls explicit: normal source, AO contribution and shadow visibility should
be inspectable without changing simulation state.
