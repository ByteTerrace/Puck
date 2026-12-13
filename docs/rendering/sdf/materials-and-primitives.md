# Materials and primitives

Every SDF shape instruction produces two answers at any sample point: a **signed distance** (where the surface sits) and a **material identity** (how that surface looks and behaves). While blend operators define how two surfaces merge, bevel, or carve, a single deterministic winner rule decides which material—and which dynamic transform frame—owns the resulting surface.

This reference specifies Puck's material composition rules, the 21-primitive ISA contract, curved path profiles, fixed-point degenerate-profile admission, screen surface frames, operand finiteness validation, and material identifier bands.

## Material composition

When two objects sit flush against each other—such as a crate resting on a floor—an entire contact face shares identical distances. Without a strict tie-breaking rule, floating-point noise makes adjacent pixels flip chaotically between materials. Likewise, because Puck renders palette-indexed materials through a visibility buffer, interpolating discrete material IDs across a smooth fillet produces meaningless indices rather than blended color.

Puck solves both problems with one strict winner rule (`SdfFieldBlends.MaterialShaderActions`) shared across hard and smooth blends:

| Rule | Behavior | Why it matters |
|---|---|---|
| **Strict tie-breaking** | `candidate < current` (union), `candidate > current` (intersection), `-candidate > current` (subtraction) | Ties are 100% deterministic and the incumbent always keeps its material, preventing Z-fighting or speckle on flush faces. |
| **No material blending at smooth seams** | Smooth blends (`SmoothUnion`, `SmoothSubtraction`, `SmoothIntersection`, and cubic/circular variants) round *distance* over the authored radius while keeping the exact same strict material-winner test as their hard counterparts | The mesh bake point-samples each quad's winning material ID cleanly; views never interpolate discrete material indices across seams. |
| **Dynamic frame-slot handoff (`HandsSlot`)** | Only a union winner forwards its dynamic transform slot to surface paints and shading | A subtraction or intersection carves an existing solid whose surface still belongs to its subject's local frame. |
| **Field scopes (`PushField` / `PopField`)** | Up to `SdfProgramBuilder.MaxFieldScopeDepth` (`4`) nested scopes save and restore both distance and material, composing the scoped result back through the pop's blend and the same strict winner rule | Isolates local `Intersection`, `Onion`, `Dilate`, or relief edits from the parent accumulator. Every scope's outward reach must fit inside its enclosing instance bound. |

## Primitive contract

Every ISA primitive has a fixed numeric identifier (`SdfShapeType`, values `0..21`) and a uniform 8-lane payload (`Data0.xyzw`, `Data1.xyzw`) shared across `SdfInstruction`, `SdfProgramBuilder`, and `SdfFieldShapes`.

| Category | ISA shapes (`SdfShapeType`) | Lift and evaluation notes |
|---|---|---|
| **3D solids** | `Box` (0), `Capsule` (1), `Sphere` (2), `Torus` (3), `Cylinder` (4), `Plane` (5), `Vesica` (6), `RoundCone` (10), `ScreenSlab` (13), `Superellipsoid` (17), `Polyhedron` (21) | Inline exact formulas—except `Superellipsoid`, which evaluates an exact 1-Lipschitz gauge for exponent $e \in [2, 8]$ ($e = 2$ is Puck's sole ellipsoid on a `pow`-free fast path). `ScreenSlab` shares `Box`'s distance core. `SdfSolidGeometry.AppendScaledPrimitive` lowers equal-XZ spheroids (`IsSpheroid`) onto revolved `Ellipse` and non-circular capsules (`CapsuleRadii`) onto elongated $e=2$ gauges, while mismatched-scale cones, toruses, and round cones currently fall back to `SdfOp.Scale` bounds charged `SdfSolidGeometry.DilationGain`. `Polyhedron` draws the Platonic, truncated and rectified solids (`SdfPolyhedron`) exactly: the point folds into one chamber of the solid's tetrahedral, octahedral or icosahedral reflection group by plane reflections alone, and the faces about the solid's one vertex there give the distance, with an edge rounding that erodes the vertex and offsets the solid back out. In `puck.creation.v2`, `SdfSolidPrimitive.Polyhedron` authors a unit circumradius (`1`), uniform scale evaluates exact distances for both rendering and field contact, non-uniform scale rides `SdfOp.Scale` as a conservative render-only bound, dynamic colliders (`WorldCollider.FromCreation`) compile uniformly scaled polyhedra to exact `FixedBodyColliderVolume.Polyhedron` volumes (circumradius `UniformScale * PolyhedronRadius`, rounding `Rounding * StampScale`; non-uniform stays `Box`), circular capsules (`radii.X == radii.Z`) compile to `FixedBodyColliderVolume.Capsule` volumes, static colliders (`WorldColliderSet`) stay conservative bounding boxes padded by `margin` for polyhedra, and field-backed contact evaluates exact `SdfShapeType.Polyhedron` distance. |
| **Lifted 2D profiles** | `RoundedRectangle` (7), `RegularPolygon` (8), `Star` (9), `Trapezoid` (11), `Ellipse` (12), `ChamferedRectangle` (16), `ConvexPolygon` (18) | Lifted to 3D via `SdfLift.Revolve` (mode `0`, around Y) or `SdfLift.Extrude` (mode `1`, along Z). `ConvexPolygon` stores its clockwise vertices in the program's side table. `RegularPolygon` and `Star` fold their profile by the dihedral reflection fold and measure one edge. |
| **Table and texture shapes** | `Glyph` (14), `SampledRegion` (15), `Sweep` (19), `Path` (20) | `Glyph` samples the bound font atlas; `SampledRegion` trilinearly samples a voxel snapshot; `Sweep` sweeps 1–4 strands along a quadratic Bézier curve (single-strand supports contact, multi-strand is render-only); `Path` evaluates a compiled 2D edge table extruded along Z. |

Domain folds currently admit only the four continuous mirror wallpaper groups (`Pmm`, `P4M`, `P3M1`, `P6M`) in `SdfWallpaperFold` (while all 17 crystallographic groups are defined in `SdfWallpaperGroup`).

Adding a new primitive to the ISA requires all six pieces:

1. A stable `SdfShapeType` entry in `SdfFieldShapes` with a documented lane layout and a lane contract row in `SdfProgram.LaneContract.cs`.
2. Host-side domain validation and conservative local/instance bound analysis.
3. A shared distance formula in `SdfFieldFormulas` (generating HLSL, fixed-point C#, and dual-derivative readers)—or, for shapes backed by side tables or textures, hand-written readers in `field/sdf-shapes.hlsli` and `SdfFieldEvaluator` (or an explicit refusal by name in `SdfFieldEvaluator`).
4. Lipschitz analysis whenever the field is not natively 1-Lipschitz.
5. An interval enclosure for `SdfFieldEvaluator`'s box and bounds walk.
6. Cross-backend verification in `SdfFieldDeviceLawTests`.

## Curved path profiles

Analytic 2D profiles handle boxes, ellipses, and convex polygons cleanly, but real scenes also need silhouettes, emblems, curved bands, and lettering with holes. Evaluating cubic Bézier curves inside an SDF inner loop on every GPU sample and CPU physics step would be slow and numerically fragile. Instead, a `Prism` with `profile.kind: "Path"` lets you author vector outlines—lines, quadratic and cubic Béziers, circular arcs, and multiple contours—and compiles them once into a compact, 1-Lipschitz edge table (`SdfPathProfile`, `SdfPathCompiler`).

Set `profile.cornerRadius` to `0` and place the outline inside `profile.path`:

```json
{
  "kind": "Path",
  "cornerRadius": 0,
  "path": {
    "tolerance": 0.001,
    "stroke": {
      "radiusStart": 0.08,
      "radiusEnd": 0.025,
      "smooth": true,
      "from": 0.2,
      "to": 0.95
    },
    "contours": [
      {
        "start": [-0.3, 0],
        "segments": [
          { "control": [0, -0.6], "end": [0.3, -0.15] }
        ]
      }
    ]
  }
}
```

### Segment kinds and coordinates

Every segment carries an `end` point plus optional curve controls (mixing curve types on one segment is refused):

- **Line**: `end` only.
- **Quadratic Bézier**: `control` and `end`.
- **Cubic Bézier**: `control`, `control2`, and `end`.
- **Circular arc**: `arcCenter`, `end`, and optional `clockwise` (default `false`). Start and end points must lie equidistant from `arcCenter` within $10^{-6} \cdot \max(1, r)$; equal start and end points trace a full circle.

All coordinates use normalized profile units in $[-1, 1]^2$, and the finished outline—including any stroke radius—must remain inside $[-1, 1]^2$. Shape `scale.x` and `scale.y` stretch the outline across the XY plane, while `scale.z` sets the extrusion half-depth along Z.

### Fill, stroke, and shear modes

- **Fill** (omit `stroke`) — Contours close automatically and use **even/odd fill**, so nested contours carve clean holes regardless of winding order. Every filled contour must enclose nonzero area with at least 3 edges. Compiled boundaries may nest, but cannot cross, overlap, or touch except at adjacent endpoints.
- **Stroke** (`stroke` present) — Forms the union of round disks swept along each curve with positive finite endpoint radii (`radiusStart`, `radiusEnd`). Width transitions linearly—or with smoothstep when `smooth` is `true`—over `[from, to]` inside $[0, 1]$, where every authored segment occupies an equal share of $[0, 1]$ (segment-uniform, not arc-length parameterization). Stroked contours stay open unless `closed` is `true`, and closed strokes require `radiusStart == radiusEnd`.
- **Shear** (`shear` on filled paths only; cannot combine with `stroke`) — Deforms the compiled boundary at compile time without introducing a runtime field warp. Setting `target` to `0` (X) or `1` (Y) clamps the orthogonal coordinate to `d` in `[from, to]` (within $[-1, 1]$) and adds $\text{offset} + \text{linear}\cdot d + \text{quadratic}\cdot d^2 + \text{cubic}\cdot d^3$ (each coefficient in $[-4, 4]$). `SdfPathCompiler` folds the polynomial's slope and curvature directly into its subdivision error bound.

### Compilation budgets and determinism

`SdfPathCompiler` flattens curves once during composition—never at field sample time—and caches compiled edge tables by immutable `SdfPathProfile`:

| Constraint | Value | Reason |
|---|---|---|
| Contours per path | `1..16` | Bounds compilation time and fill validation. |
| Segments per contour | `1..128` | Matches edge-table capacity. |
| `tolerance` | `[0.00001, 0.1]` | Maximum local geometric chord error (apart from float rounding); world-space error scales by at most `max(scale.x, scale.y) * placementScale`. |
| Emitted edges (`MaxEdges`) | At most `128` | Exceeding 128 edges (or subdivision depth `24`) refuses the profile rather than silently loosening `tolerance`. Each edge packs into two `uint4` table entries. |
| Minimum edge length (`MinEdgeLength`) | `0.000001` profile units | Prevents segment-projection denominators from underflowing on the GPU. |

There is no surface-expanding safety margin: both GPU shaders (`sdfPathSolid`) and `SdfFieldEvaluator` evaluate the compiled 1-Lipschitz edge table directly (exact polygon distance for fills, exact endpoint disk-hull distance for strokes). `Path` currently supports extrusion only—rounding, chamfer, panel, and trims are refused—and participates as a full deterministic contact shape.

## Degenerate profile admission

Whenever an exact primitive formula divides by a quantity derived from its own dimensions, guarding only against floating-point zero is unsafe. Because Puck's deterministic physics evaluator (`SdfFieldEvaluator`) operates in **Q48.16 fixed point**, a small positive dimension that stays nonzero in IEEE float32 can quantize to **exactly zero** once squared on a $2^{-16}$ grid. That mismatch opens a window of near-degenerate shapes where GPU rendering succeeds while CPU collision divides by zero or diverges.

Admission floors are therefore always sized to the coarsest numeric format that evaluates the field.

### Worked example: the trapezoid slant floor

`sdfTrapezoid2D` projects query points onto the slanted side by dividing by the squared length of the slant vector $k_2 = (\Delta r,\; 2 \cdot \text{halfHeight})$. Because `FixedVector2.Dot` accumulates both squared products exactly before rounding once to Q48.16, the squared slant collapses to zero whenever:

$$\text{round}(2^{16}\Delta r)^2 + \text{round}(2^{17}\text{halfHeight})^2 \le 2^{15}$$

Allowing up to half a quantum of rounding per component, the longest real-valued slant that can round to zero is:

$$\frac{\sqrt{2^{15} + 2 \cdot 181 + 0.5}}{2^{16}} \approx 0.002778$$

`SdfProgramBuilder.MinTrapezoidProfileSlant` therefore refuses any trapezoid whose slant vector length falls below **`0.003`**. Because the check measures the combined 2D vector length:

- Equal half-widths with nonzero height (a cylinder) pass.
- Zero height with unequal half-widths (a flat disc) pass.
- Only a degenerate sliver vanishing in *both* profile directions at once is refused.

All three admission doors enforce this exact floor:

1. `SdfProgramBuilder` (including the inset slant left after edge rounding).
2. The `SdfProgram` constructor (`RequireTrapezoidProfileSlant`), reading `Data0.xyz` directly just as `sdfTrapezoid2D` does.
3. Creation document validation (`SdfSolidGeometry.TryValidateScaledPrimitive`), because a `Cone` lowers to a revolved `Trapezoid` whose dimensions come from per-axis scale.

By contrast, `SdfProgramBuilder.Ellipse` admits circles freely—equal semi-axes are handled natively by `FixedEllipsoidProjection` and `sdfEllipse2D` without any vanishing denominator.

## Screen surface frames

A screen surface (`SdfScreenSurface`) carries an `Origin`, two world-space axes (`Right`, `Up`), and positive face half-extents (`HalfWidth`, `HalfHeight`). Three independent subsystems read that frame:

- The display shader computes UVs by projecting surface hits directly onto `Right` and `Up`: $\text{dot}(\text{local}, \text{right}) / \text{HalfWidth}$ and $\text{dot}(\text{local}, \text{up}) / \text{HalfHeight}$.
- The `ScreenSlab` geometry rides an orthonormal rotation quaternion built from that same axis pair.
- The server's collider projects the slab half-extents onto that frame.

If `Right` and `Up` are merely linearly independent instead of **unit-length and orthogonal**, every equation still executes, yet the displayed UVs, rendered slab, and physics collider describe three different skewed objects. Likewise, a zero `HalfWidth` or `HalfHeight` divides by zero and yields non-finite UVs on every hit.

Every admission door—`SdfProgramBuilder`, `SdfAppearance.RequireScreenFrame`, and the world document validator—therefore refuses:

- Non-finite origins.
- Non-positive `HalfWidth` or `HalfHeight` (the slab's *depth* half-extent remains unconstrained because nothing divides by it, permitting flat panels).
- Non-unit or non-orthogonal axes exceeding `ScreenFrameUnitTolerance` (`1e-3`) or `ScreenFrameSkewTolerance` (`1e-3`, $\approx 0.057^\circ$).

The identical orthogonality rule applies to `SdfProgramBuilder.Text` runs, where the layout pen advances along `right` and `up` while each glyph solid rides the quaternion derived from them.

## Operand lane finiteness

Every instruction's eight float payload lanes (`Data0.xyzw`, `Data1.xyzw`) copy bit-for-bit into GPU words with no arithmetic normalization. A stray `NaN` or infinity would corrupt `AnalyzeLipschitz`, poison bounding spheres, and propagate through every downstream blend.

`SdfProgram.RequireFiniteOperands` validates all eight lanes of every instruction before the lane contract runs. However, five primitives store **reinterpreted integer bit patterns**—such as packed `unorm2x16` UV corners or side-table offsets—inside float lanes, and valid integer bit patterns can legally coincide with IEEE `NaN` encodings. Each shape's `Reinterpreted` mask (`SdfOperandLanes`) in `SdfFieldShapes` therefore exempts *only* those exact integer-packed lanes by name and checks every remaining lane as finite float32:

| Shape (`SdfShapeType`) | Exempt reinterpreted lanes | Packed integer meaning |
|---|---|---|
| `Glyph` | `Data0.x`, `Data0.y` | `unorm2x16`-packed atlas UV min and max corners. |
| `SampledRegion` | `Data1.y`, `Data1.z` | Packed $3 \times 10$-bit voxel dimensions (`<= 1023` per axis) and `SdfProgram.SampledFields` handle. |
| `ConvexPolygon` | `Data0.x` | Packed `(tableOffset << 5) \| (vertexCount - 1)` side-table reference. |
| `Sweep` | `Data0.x` | Side-table offset (in `uvec4` units) to the 3-vector curve record. |
| `Path` | `Data0.x` | Side-table offset to the compiled edge table. |

## Material identifier bands

Rather than storing separate flags or extra words per shape to distinguish ordinary materials from diegetic displays, `SdfProgram` partitions unsigned material identifiers into three contiguous bands anchored at `SdfProgramBuilder.ScreenMaterialId` (`65535`):

| Material ID range | Meaning | Host and shader bounds |
|---|---|---|
| `0 .. 65534` (`< ScreenMaterialId`) | Palette material index | Must be `< m_outline.Materials`. Every palette entry is validated finite and non-negative by `SdfProgramBuilder.AddMaterial` and `SdfAppearance`. |
| `65535` (`== ScreenMaterialId`) | Unbound procedural screen sentinel | Selects default screen shading without reading a screen-surface table. |
| `65536+` (`> ScreenMaterialId`) | Indexed screen surface | Decodes to `screenIndex = material - ScreenMaterialId - 1`. Validated on the host against declared `ScreenSurfaces` and bounds-checked in HLSL before any table load, preventing out-of-range driver reads. |

Because material tables, paints, shade programs, and screen surfaces live inside `SdfAppearance`—packed into the stream's tail *after* every geometry table—`SdfAppearance` validates all material components and screen frames independently of the instruction finiteness sweep. That separation also means editing appearance values never invalidates cached mesh bakes. `SdfProgram` separately validates finite instance centers and finite non-negative (or `SdfBoundAlgebra.Unbounded`) instance radii.

## Text tiers

Puck separates 3D geometric lettering from shade-time text so each tier pays only for the invariants it actually needs:

- **`Glyph`** creates extruded, marchable 3D geometry from the glyph atlas's true single-channel alpha distance field.
- **`GlyphDecal`** shades crisp, multi-line text onto an emissive `ScreenSlab` display surface without entering the distance field.
- **Surface text paints** draw dynamic, state-driven lettering and live math formulas onto any lit material surface.

See [Text and glyphs](text-and-glyphs.md) for the complete specification of all three tiers.

## Related articles

- [Authoring SDF scenes](authoring-scenes.md) — practical guide to palettes, paints, and field scopes.
- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — full instruction lane contract and blend seam profiles.
- [Text and glyphs](text-and-glyphs.md) — glyph atlases, stroke thickening, decals, surface text, and math typesetting.
- [Puck DSL reference](../../reference/dsl.md) — authoring syntax for creations, profiles, and materials.
- [`Puck.SignedDistance` README](../../../src/Puck.SignedDistance/README.md) — instruction catalogue, primitives, and fixed-point evaluation.
