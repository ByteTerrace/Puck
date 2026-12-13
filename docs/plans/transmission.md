# Transmission and self-shadow

Wrapped materials currently self-shadow inconsistently past the terminator and cascade boundaries jump softness ~7× because filter radii clamp in cascade texels (`SdfMeshShadowMaxTexels`) with no blend band.

## The owner's calls

The owner confirmed the first four choices below, and the plan proceeds on
them. The Steam Deck's budgets wait for hardware readings ([for the
owner](owner.md#deferred)).

- **A body's own overhangs and hollows shadow its dark side** (the
  next-surface rule): the mech suit's wing pod shadows the torso's dark
  side as it shadows its lit side, a hollow box's outer back is dark, and overlapping
  components of one authored mesh over-shadow each other. The alternative
  (own matter never shadows own dark side) is one layer cheaper and shows a
  seam of `wrap / (1 + wrap)` at the terminator under every overhang.
- **An unresolved receiver reads its neighbours, or shadow.** Where a
  wrapped body's terminator cannot be placed against the cascade across a
  whole 4×4 window, it reads dark rather than lit. The alternative, reading
  lit, is the leak every round has chased.
- **Wrap stays thickness-independent.** A physically attenuated transmission
  is a different look and could be a separate authored material term later.
- **`solid: true | false` is author-facing vocabulary** on a prototype's
  `mesh`, for the geometry the test cannot settle.
- **The Steam Deck's budgets.** The Deck is measured at Full quality for
  three cascades inside its 22.2 ms frame, with a live-byte budget at the
  portal stop. These come back to the owner, who confirms or sets the budgets
  once `transmit-identity` measurements exist on the hardware.

## The design

**What the look means.** Wrap is transmission through the receiver's own
matter, independent of thickness. Any other body in front of the receiver
shadows it, however thin, at any distance. The receiver's own body shadows its
dark side by its next surface along the light: light that has left the body
once (through an arm, an eave, the near wall of a hollow box) and must enter
it again is stopped, so the arm's shadow on the torso stays continuous across
the terminator. For geometry contoured from the field every surface is an
occupancy transition, so "the body's next surface along the light" is the
physical chord rule; for an authored mesh whose components overlap, a surface
inside the union counts as a chord, an accepted over-shadow of one body by
itself, never a leak. The term does not infer occupancy.

**A body** is what one placement draws as one solid, under one canonical key
the stampers supply on `SdfMeshDraw` (`Body`), beside `Identity` (picking) and
`MotionIdentity` (history) and neither of them:

| Draw | Body key |
|---|---|
| A static group and every chunk of it | the group (`SdfMeshPathBake` records chunk owners) |
| A rigid copy, every retained group of it, and its authored mesh | the copy's entity, `WorldRigidAssets`' `(target, address)` without the pose epoch |
| A skinned creation with all its members | the copy's entity |
| A portal-carried copy (`SdfSlotClip`, `Identity = Copy(Of)`) | `(the original's key, carry)` |
| A mirrored draw, an authored prototype mesh on a placement | its placement's key |

**The body index and its lifetime.** Each residency's tables (`SdfWorldTables`)
own one body table mapping a key to an index and a generation, written into
every draw's record as `SDF_MESH_BODY_WORD` (index in the low 24 bits,
generation in the high 8). Every cascade and surface pass of the residency's
views reads this one table. An index is retired only when its body has not
been drawn for longer than any reader may hold a cascade or history that names
it (each shadow entry's hold, rectangle redraws, the caster culling's held verdicts, V1's
history): an index freed at frame F is reused only once every hold drawn at or
before F has been redrawn, and reuse advances the generation, so an
unaccounted hold reads "another body" (shadow), never "mine" (leak). A held
cascade needs no remap; a residency reset invalidates every held cascade with
its table.

**The term.** Each cascade holds, per texel along the light: **L1**, the depth
of the nearest surface, and **B1**, the body word of the draw that wrote it
(the depth pass gains an `R32_UINT` attachment written under
`[earlydepthstencil]`, so L1 and B1 are one pair); and **L2**, the nearest
surface whose body is not B1 or whose depth lies more than `ε` beyond L1, a
peel keyed by identity. A receiver `P` of body `b` turned from the light reads,
at each filter tap: B1 ≠ b, another body that shadows where it lies in front of
`P`'s surface; B1 = b, then L2 for a `Solid` body (another body behind `b`'s
entry, `b`'s own next chord, or `P`'s own surface, lit) or L1 for a sheet. The
cross-body term depends only on which body the nearest surface belongs to,
never on winding, closure, deformation, level of detail or thickness; `ε`
never merges two bodies; the only inference left, `Solid`, confines its errors
to one body shadowing itself.

**`ε`.** Its one purpose is to recognise the same triangle rasterized by the
L1 pass and the peel. Both pipelines use one vertex stage
(`sdf-mesh-shadow.vert`), one viewport and one rasterizer state; the position
is `precise` and the SPIR-V output carries `Invariant`. `ε` is 4 ulp of the
stored `D32_FLOAT` depth at L1, compared in the stored encoding (56 µm and
111 µm at the default near and far cascades). *Device witness, on both
backends:* one triangle drawn through both pipelines leaves the peel target
clear at every texel it covers, up to 10^4 m from the origin and at 1° and 89°
to the light; a backend that fails has a compile or state defect, not a
tolerance to widen.

**The `Solid` bit.** `SdfMesh.Encloses` becomes `Solid`; `SdfMeshDraw.EnclosesSolid`
is deleted. Baked meshes are `Solid`; an authored mesh is `Solid` when a
geometric test passes (weld equal positions; split edges at on-edge vertices
within `10^-5` of the edge's length through a spatial hash; every undirected
edge in exactly two triangles; each edge-connected component consistently
orientable with non-zero volume), and `solid: true | false` on its `mesh`
outranks the test. `WorldPrototypeMesh` gains `Solid: bool?`; `puck lint`
reports a `solid: true` whose mesh fails, naming the first unpaired edge or
zero-volume component. Authored meshes draw two-sided to the camera, the
cascades draw the authored winding only, and `ClosedOutward`'s volume-sign
flip is deleted.

**The receiver plane and the unresolved footprint.** The receiver-plane
comparison is kept and its `lightNormal.z` clamp removed outright; the
gradient `g` is exact for the rasterized triangle (with a `10^-6` floor on
`|n·l|`). Each tap is **Inside** (the texel centre lies in `T`'s projection:
exact, tolerance `u0` of a few ulp), **Near** (outside `T`, but the surface's
deviation from `T`'s plane within distance `d` is bounded by
`u1 = (d · tan θ_T + e_ℓ) / n_z ≤ S · texel`, with `θ_T` the largest angle
between `T`'s face normal and its vertex normals, `e_ℓ` the drawn level's
collapse error and `S` the resolvable span, 4 at first) or **Far**. Another
body at an Inside or Near tap shadows where `L1 < plane - u`; at a Far tap it
shadows only inside the light's cone over `P`. The own body at an Inside or
Near tap reads its layer against the plane (on it, lit; in front, a chord); at
a Far tap it is excluded. A receiver with no known tap is **unresolved**
(`SDF_SHADOW_UNRESOLVED`): the views filter fills it from measured
body-compatible neighbours, and where none exist it decodes as shadow. A tap's
offset along `ĝ` is clamped to `± S / |g|` before rounding. The toward-light
offset (`NormalOffsetTexels`), `ConstantBias` and `SdfMeshShadowSlopeBias` are
replaced by `u` and this rule. The remaining floors are near contact within
`u + soft` (one texel's soft ramp), unresolved receivers, an own chord thinner
than `ε`, and concave creases of a wrapped dark side; none leaks a blocker at a
distance.

**Composition.** The cascades' two-phase caster culling (`SdfMeshOcclusion`) carries B1; the
peel runs once, after L1 and B1 are final, over every box-kept draw, and no
prior frame's L2 may cull it. The views filter carries each pixel's body word
and averages a slot only over pixels of the same body. In GI, a cached hit
carries its scene instance and triangle; the sun ray starts on the surface and
skips its originating triangle, hits within `ε_r = max(10^-4 m, 2^-20 · |hit|)`
on one instance merge, and the ordered hits decide: no hit, lit; nearest of
another body, shadowed; nearest of the receiver's own sheet body, shadowed;
otherwise drop the own entry and shadow if anything remains. The far
cascade's hold keeps L1, B1 and L2 together; each nested view runs the same
passes against its own residency's table. A world with no wrapped material
records no peel and writes no body attachment.

**Cost: a measurement plan.** Each bar device is measured at Full (2048
texels): the RTX 4070 first on both backends, the RTX 2060 and Steam Deck once
the 4070 meets both bars. Stops: `debug.go stage`, the meadow,
`debug.go portals`, `valley-rim`. Readings: `world.gpu-timing` for
`shadow-near`, `shadow-far`, `shadow-second` and `surface`;
`world.counters gpu pass sdf.world$shadow-*`; owned attachment bytes per view
and in total at the portal stop. Budgets: RTX 2060 at Full, the three cascades
within 1.5 ms and the surface pass within 0.3 ms of today's reading; Steam Deck
at Full, the cascades within 3.5 ms in its 22.2 ms frame; live bytes at the
portal stop within today's headroom (remedy: transient aliasing of the peel
and body images across views recorded in sequence). Two peel implementations
give identical bits: a depth-tested raster with a discard-only fragment stage,
and a raster with no depth attachment that `InterlockedMax`es the reversed-Z
bits into an `R32_UINT` image; the lane keeps whichever is cheaper on each
device. Storage per cascade at Full rises from 32 MiB to 48 MiB. The peel may be
confined by a tile mask built from the current frame's final B1, never from a
previous frame's receivers. A missed budget is fixed at its cause, never by
restoring the exit layer.

**Rejected:** depth order alone; frame-local body indices; `MotionIdentity` as
the body; a bounded plane reference at grazing angles; the exit layer; a body
rule without the next-surface rule; inferring occupancy from two surfaces;
thickness baked from the field; field visibility in a pixel kernel; shadow-map
thickness as transmittance; ray-traced shadows; stencil shadow volumes.

## Open implementation steps

1. **`transmit-identity` — body key, body table and two cascade depth layers:** supply a per-draw `Body` key through stampers and bake into `SDF_MESH_BODY_WORD`; add `R32Uint` to `GpuPixelFormat` (`DirectXGpuFormats`, `VulkanGpuFormats`) and integer clears on `GpuColorAttachment`; write primary body id (`B1`) under `[earlydepthstencil]` and peel a second depth layer (`L2`) in one `RecordMeshPhase`; read `L1`/`B1`/`L2` through one `sdfMeshShadowCaster` decode; delete `SdfMeshDraw.EnclosesSolid` and rename `SdfMesh.Encloses` to `Solid`. Skip the extra attachment and peel when no palette uses positive wrap. *Check:* device witness on both backends, body-table reuse law, atomic vs raster L2 equivalence, and wrapped cheek/straddle captures.
2. **`transmit-plane` and metre-sized shadow filter:** replace constant/slope shadow offsets with footprint-clamped exact-gradient resolution (`Inside`/`Near`/`Far`/`SDF_SHADOW_UNRESOLVED`) and a metre-sized filter driven by authored `angularRadius` and blend band in `render.shadowCoverage`. First prototype a min/max shadow depth pyramid (carrying depth, body and layer per reduced texel) behind a switch against a brute-force reference on four blockers (deep overhead, displaced sideways, thin moving, spanning pyramid levels); merge into `transmit-plane` if within bound, otherwise keep the blend band and increase near-cascade taps.
3. **`transmit-authored` — authored mesh classification:** draw authored meshes two-sided, replace `ClosedOutward` with a spatial-hash closure classifier and optional `Solid` on `WorldPrototypeMesh` (`puck schema`), classifying 100k triangles in <100 ms.
4. **`transmit-gi` — probe trace rule:** add a third hit word in `SdfMeshIrradianceScene` resolving body and `Solid`, skipping originating triangles and enforcing the same terminator/wrap rule on sun rays.
5. **Glass facing and zero-add skips:** skip atomic additions of zero in glass accumulation, and replace per-fragment 3-vertex triangle-facing reconstruction with unified rasterizer facing or a per-triangle value coordinated with [visibility](visibility.md#open-build-order)'s indexed-draw experiment.

---

[Plans](README.md) · [Illumination](illumination.md) · [Visibility](visibility.md)
