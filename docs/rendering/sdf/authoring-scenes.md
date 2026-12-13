# Authoring SDF scenes

`SdfProgramBuilder` turns shapes, transforms, domain folds, carves, and materials into a compiled `SdfProgram`. In a small test, a single method can build an entire scene; in a live world, independent `ISdfSceneEmitter` contributors share one builder while retained segments, dynamic slot seats, paints, attachments, and bounded volumes keep authoring modular and updates incremental.

This chapter walks through building a complete plaza step by step, then shows how to compose multi-emitter worlds, style surfaces with materials and paints, assemble creations dynamically with attachments, add bounded volumetric media, manage live transform seats, and avoid common authoring pitfalls.

## Point operations and shape operations

Every call you chain on `SdfProgramBuilder` belongs to one of two authoring roles:

- **Point ops** move, rotate, scale, fold, or warp the coordinate frame that *later* shapes evaluate against—`Translate`, `Rotate`, `Scale`, `Repeat`, `RepeatLimited`, `RepeatPolar`, `TwistY`, and friends. `ResetPoint` snaps the frame back to world space and clears any pending positional material offset.
- **Shape ops** emit a primitive—`Sphere`, `Box`, `Plane`, `Cylinder`, `Torus`, `Capsule`, and others—and immediately fold it into the program's running accumulator using a blend (`Union`, `SmoothUnion`, `Subtraction`, `Intersection`, and their chamfered or round variants).

A typical chain reads like a short sentence: reset to world space, position the frame, optionally rotate or fold it, then place a shape.

```csharp
builder
    .ResetPoint()
    .Translate(new Vector3(2f, 0.5f, 0f))
    .Sphere(radius: 0.5f, material: stoneId);
```

Because the entire program shares **one** running accumulator ([SDF program model](program-model.md)) and `ResetPoint` resets only the *point*, blend order matters:

> [!WARNING]
> Always author an `Intersection` pair **first** against an empty accumulator, or isolate it inside a `PushField`/`PopField` scope. An unscoped intersection erases every earlier shape it does not overlap—including the floor.

Whenever you want an `Intersection` or a field-editing op (`Onion`, `Dilate`, `Displace`, `NoiseDisplace`) to affect only one object in a populated scene, wrap that object in `PushField()` ... `PopField()` so it composes back into the parent field as a single candidate.

## Worked example: build a plaza

Let's assemble a small plaza with a ground plane, a smooth-blended statue, a repeated colonnade, and a carved window wall.

### The floor

Start with unbounded world geometry that every view and query should always see:

```csharp
var builder = new SdfProgramBuilder();
var stoneId = builder.AddMaterial(
    new SdfMaterial(Albedo: new Vector3(0.55f, 0.53f, 0.5f)));

builder
    .ResetPoint()
    .Plane(normal: Vector3.UnitY, offset: 0f, material: stoneId);
```

Because an infinite `Plane` has no finite bounding sphere, it belongs in the **world set**—instructions declared outside any `Instance`, always evaluated and never skipped by a bounding sphere.

### A shaped object

Finite objects belong inside `Instance` blocks. An instance pairs a contiguous slice of instructions with a world-space bounding sphere: field walks skip the slice whenever the sphere lies farther than the running distance, and the mesh bake groups instances by transform slot or range.

```csharp
var bronzeId = builder.AddMaterial(
    new SdfMaterial(Albedo: new Vector3(0.4f, 0.3f, 0.1f), Specular: 0.6f));

builder.Instance(
    boundCenter: new Vector3(0f, 1f, 0f),
    boundRadius: 1.6f,
    emit: b => b
        .ResetPoint()
        .Translate(new Vector3(0f, 1f, 0f))
        .Box(
            halfExtents: new Vector3(0.4f, 0.9f, 0.4f),
            round: 0.05f,
            material: bronzeId)
        .Sphere(
            radius: 0.6f,
            material: bronzeId,
            blend: SdfBlendOp.SmoothUnion,
            smooth: 0.25f));
```

Here a rounded pedestal (`Box`) melts into a finial (`Sphere`) via `SmoothUnion`. Make sure `boundCenter` and `boundRadius` enclose the finished solid—including any smooth-blend fillet—because evaluators trust the bound and clip geometry that protrudes past it.

### A repeated colonnade

Instead of emitting eleven separate column instances, use `RepeatLimited` to fold space onto a finite lattice of cells before evaluating a single `Cylinder`:

```csharp
builder.Instance(
    boundCenter: new Vector3(0f, 1.5f, 6f),
    boundRadius: 16f,
    emit: b => b
        .ResetPoint()
        .Translate(new Vector3(0f, 1.5f, 6f))
        .RepeatLimited(
            spacing: new Vector3(3f, 1f, 1f),
            start: new Vector3(-5f, 0f, 0f),
            stop: new Vector3(5f, 0f, 0f))
        .Cylinder(radius: 0.35f, halfHeight: 1.5f, material: stoneId));
```

`start` and `stop` are inclusive integer cell indices per axis:

- Along **X**, `-5..+5` produces **11 columns** spaced `3` units apart (spanning `x = -15` to `+15`).
- Along **Y** and **Z**, `start == stop == 0` clamps the fold to cell `0`, producing a single row.

All eleven columns execute as one shape instruction; the instance's bounding sphere simply encloses the outermost copies.

> [!IMPORTANT]
> **Keep repeated prototypes inside half their cell spacing.** `Repeat`, `RepeatLimited`, and `CellJitter` evaluate only the *current cell's* copy—they never check neighboring cells for a closer surface. A centered column whose radius is less than half its cell spacing (`0.35 < 1.5`) is exact. An oversized or off-center prototype creates an **overestimate crease** at the cell wall that no Lipschitz step clamp catches, causing grazing CPU marches to tunnel and baked meshes to tear.

### A carved detail

Because `Subtraction` is local, you can carve a doorway or window out of a wall anywhere after the wall is emitted:

```csharp
builder.Instance(
    boundCenter: new Vector3(-6f, 1.5f, 0f),
    boundRadius: 3.2f,
    emit: b => b
        .ResetPoint()
        .Translate(new Vector3(-6f, 1.5f, 0f))
        .Box(
            halfExtents: new Vector3(0.3f, 1.5f, 3f),
            round: 0f,
            material: stoneId)
        .ResetPoint()
        .Translate(new Vector3(-6f, 1.6f, 0f))
        .Box(
            halfExtents: new Vector3(0.5f, 0.8f, 0.6f),
            round: 0.05f,
            material: stoneId,
            blend: SdfBlendOp.Subtraction));
```

Notice the second `ResetPoint()`. Emitting a shape leaves no "local frame" behind—only point ops between resets carry transform state—so re-anchoring to world space positions the cutter cleanly relative to the same world origin.

## The composition layer combines emitters

Real worlds blend independent concerns—static architecture, interactive screens, animated creatures, streamed scatter, and editor previews—into a single `SdfProgram`. Putting all of them inside one giant builder method creates tight coupling and forces full rebuilds whenever anything changes.

`ISdfSceneEmitter` gives each contributor a clean boundary:

```csharp
public interface ISdfSceneEmitter {
    void PrepareFrame() { }
    SdfSlotSeats? Seats => null;
    void Emit(SdfProgramBuilder builder, in SdfEmitContext context);

    // Default emits Emit() as a single segment on every rebuild.
    void EmitSegments(
        SdfProgramSegments segments,
        in SdfEmitContext context) =>
        segments.Emit(
            emit: static (b, s) => s.Emitter.Emit(b, in s.Context),
            key: 0L,
            revision: segments.PassSerial,
            state: (Emitter: this, Context: context));

    void PackDynamicTransforms(
        DynamicTransform[] slots,
        in SdfEmitContext context,
        SdfMovedTransforms moved) { }

    int RevisionComponentCount => 0;
    void WriteRevision(Span<int> destination) { }
    bool OwnsMaterialScope => false;
}
```

Each frame, `SdfCompositionFrameSource` coordinates the active emitters so unchanged geometry stays untouched and still frames upload zero transform bytes:

```mermaid
flowchart TD
    Emitters["ISdfSceneEmitter list (PrepareFrame, revision)"]
    Segs["SdfProgramSegments (changed segments only)"]
    Pool["Thread pool (build SdfProgram and delta)"]
    Pack["PackDynamicTransforms (moved rows only)"]
    Tables["SdfWorldTables (delta and transform upload)"]

    Emitters -->|"Revision changed"| Segs
    Segs --> Pool
    Pool --> Tables
    Emitters --> Pack
    Pack --> Tables
```

Four architectural rules keep multi-emitter composition fast and reliable at world scale:

| Rule | Problem it solves | How Puck implements it |
| --- | --- | --- |
| **Elementwise revision vectors** | Server-snapshot counters are not guaranteed to be monotonic; summing multiple counters could let one rise cancel another drop and hide a stale scene. | Each emitter declares `RevisionComponentCount` and writes its counters side by side in `WriteRevision`. Comparing components elementwise makes missed rebuilds impossible. |
| **Retained segment emission** | Re-emitting an entire world when one character changes gear stalls the frame thread. | Emitters like `WorldSceneEmitter` implement `EmitSegments`, splitting output into keyed segments (static placements, rigid templates, per-body stamp-pool registrations). Unchanged segments keep their ordinals, materials, and seats while the new `SdfProgram` links and analyzes on the thread pool; the host keeps rendering the previous program until the build completes. |
| **Self-assigned transform seats** | Hand-computing dynamic-transform offsets across emitters breaks whenever one emitter grows or shrinks. | All emitters in a composition allocate dynamic-transform rows from one shared `SdfSlotSeats` space, so one owner joining or resizing never shifts another owner's rows. |
| **Dirty-only transform uploads** | Uploading thousands of unchanged rigid poses every frame wastes bandwidth. | The shared transform array retains its rows across frames. Ordinary frames repack only moving or settling owners—reporting modified ranges with `SdfMovedTransforms.Commit` and newly parked ranges with `Owe`. Full repacks (`BeginRepack`) park the table first and stage only rows whose bytes changed. |

> [!NOTE]
> `Emit` always means "contribute my geometry to the shared scene," never "replace the scene." For full-screen mode takeovers such as an SDF debugger view, the host swaps in a separate emitter list instead of branching inside `Emit`.

## Materials and scopes

An `SdfMaterial` controls surface shading alone—it never alters surface distance. Calling `builder.AddMaterial(material)` appends an entry to the palette and returns its zero-based material ID (up to `SdfProgramBuilder.ScreenMaterialId`, `65535`, where the reserved screen-surface sentinel band begins).

```csharp
var paintedBronze = new SdfMaterial(
    Albedo: new Vector3(0.45f, 0.32f, 0.14f),
    Specular: 0.6f,
    Roughness: 0.35f,
    Metal: 0.8f,
    Coat: 0.25f,
    Receive: 1f);
```

Material parameters group into four shading concerns:

| Shading concern | `SdfMaterial` fields | What they control |
| --- | --- | --- |
| **Base optics & PBR** | `Albedo`, `Specular`, `Roughness`, `Metal`, `Coat`, `Sheen` | Linear-RGB base color and GGX microfacet reflectance, metallic response, clearcoat, and fabric sheen. |
| **Emission** | `Emissive`, `EmissiveLane`, `EmissiveAdaptation` | Physical luminance in nits, optional per-slot or world render-lane modulation, and exposure-adaptive luminance scaling. |
| **Soft light & indirect bounce** | `Wrap`, `Soften`, `Fill`, `Inset`, `Bleed`, `Receive`, `CastsNoShadow` | Wrapped diffuse falloff, indirect bounce bleeding/receiving, cavity inset shading, and shadow-casting opt-out. |
| **Surface detail & special modes** | `Paints`, `Weathering`, `Glass`, `Styled`, `Shade`, `Flow` | Layered crisp vector paints, procedural wear, optical transmissive glass, stylized ink/cel shading, and animated flow. |

### Paints draw surface detail without the field

A painted stripe, panel outline, trim ring, or lettering is surface color—not 3D geometry. Modeling millimeter-thin relief in the SDF field pushes it below the mesh bake's voxel spacing, where it breaks into jagged stair-steps and speckled triangles.

A material's `Paints` list solves this by evaluating crisp vector shapes directly inside the **views pass** at each shaded surface hit. Paints never alter the distance field or trigger a mesh bake, and their edges stay razor-sharp—antialiased over the pixel footprint or feathered smoothly by `Softness`.

```csharp
var ring = new SdfPaint(
    Shape: SdfPaintShape.Of(
        type: SdfSolidPrimitive.Prism,
        scale: new Vector3(0.17f, 0.17f, 0.45f),
        profile: new SdfPrismProfile(Kind: SdfPrismProfileKind.Ellipse)),
    Origin: new Vector3(0f, -0.29f, 0f),
    Rotation: Quaternion.Identity,
    // 0 fills the shape; > 0 strokes its boundary.
    Stroke: 0.023f,
    Color: violet,
    // Or SdfPaint.WinningFrame to ride the hit's own slot.
    Slot: shinSlot);
```

`SdfPaintShape.Of` packs any supported primitive through the same path creation shapes use (`SdfSolidGeometry.AppendScaledPrimitive`), and the views shader runs the same `evaluateShape` function as the field interpreter. That gives you three versatile ways to project markings onto curved solids:

| Paint shape | `Stroke` | Visual result |
| --- | --- | --- |
| **Plane** | `Stroke > 0` | Draws a crisp stripe wherever the surface lies within `Stroke` of the plane. |
| **Extruded prism** (ellipse, polygon, rounded rectangle) | `Stroke > 0` or `0` | Projects an outline ring (`Stroke > 0`) or filled panel (`Stroke == 0`) along the prism's axis; extrusion depth controls which side of the solid receives the marking. |
| **Thin sweep** | `0` (filled) | Draws a curved line wherever the surface passes through the swept tube; the tube radius sets the line half-width. |

Each material holds up to `SdfAppearance.MaxPaintsPerMaterial` (`32`) paints, composited in order. Paints also support lattice tiling with per-cell color variation (`SdfPaintRepeat`) and crisp projected surface lettering (`Text` via `SdfSurfaceTextLayout`). To keep per-pixel shading fast, the views pass tests each paint's local bounding box after a single inverse rotation and skips misses immediately. Four shapes are refused for paints (`SdfPaint.Admits`): `Path`, `Glyph`, `SampledRegion`, and `ScreenSlab`.

> [!TIP]
> On a rigged creation, bind a paint's `parent` (or `Slot`) to the moving body part it belongs to. A paint left in the creation's root frame while a limb swings away from rest will no longer intersect that limb's surface.

### Material scopes guard positional recoloring

Positional folds—`WallpaperFold` and `RepeatPolar` with a nonzero `materialStride`, and `CellJitter` with `materialVariants`—let one shape instruction recolor cells or sectors across consecutive palette rows (for example, a checkerboard floor or alternating rotunda columns).

In a builder shared by several emitters, an unguarded stride creates a hazard: the fold adds its offset directly to the shape's base material ID, so an oversized stride could spill past one emitter's palette into another emitter's materials.

`BeginMaterialScope()` enforces isolation structurally:

```csharp
using (builder.BeginMaterialScope()) {
    var a = builder.AddMaterial(new SdfMaterial(Albedo: colorA));
    var b = builder.AddMaterial(new SdfMaterial(Albedo: colorB));

    builder
        .ResetPoint()
        .RepeatPolar(count: 8, materialStride: 1)
        .Sphere(radius: 0.3f, material: a);
}
```

While a material scope is open, any positional stride from `WallpaperFold` or `RepeatPolar` is clamped so it can address only materials added inside that scope. Setting `ISdfSceneEmitter.OwnsMaterialScope => true` instructs `SdfCompositionFrameSource` to wrap that emitter's `Emit` automatically—at zero runtime cost when no stride is used.

> [!TIP]
> Always call `AddMaterial` for every palette row a positional fold can reach *before* emitting the fold and its shapes. When you follow that order, the scope clamp acts purely as a safety net and never triggers.

## Attachments compose a creation at runtime

When a game supports worn armor, swappable hair and faces, vehicle modules, or creature colorways, authoring every combination as a separate creation asset causes a combinatorial explosion. Puck avoids that by composing what a body wears at runtime from a **base creation** plus zero or more **attachments**, chosen per body from that body's own simulation registers—without hard-coding clothing, armor, or cosmetics into the engine.

### How an attachment rides a base creation

An attachment is a creation prototype whose `attachesTo` field names its base creation. `CreationAttachments.Compose` merges attachments onto the base in choice order according to four clean rules:

| Attachment facet | Contract |
| --- | --- |
| **Allowed content** | May declare only `schema`, `name`, `shapes`, `drivers`, `volumes`, `frames`, `paletteAttach`, and `colors`. Its shapes, drivers, volumes, and frames append after the base's and may parent onto base shapes or reference base drivers. |
| **Shared palette (`paletteAttach`)** | Declares no `palette` of its own; its shapes reference the base's palette slots. Through `paletteAttach`, an attachment can layer extra `paints` over any base slot (`{ slot, paints [ ... ] }`), or replace a slot's full material definition (`{ slot, define { ... } }`) **only when the base marks that slot `open: true`**. If nothing defines an open slot, the base's default entry draws. |
| **Named colors and colorways (`colors`)** | A base creation can declare named colors (`colors [ { name, color } ]`) and reference them as `@<name>` across palette colors, fills, bleeds, glass scatter, weathering, flow, inset stops, and paints (`CreationColors`). An attachment's `colors` override matching base names, so a shape-free attachment cleanly recolors an entire figure as a colorway. Every overridden name must exist on the base, and no two choices may override the same color name. |
| **Standalone identity** | Never placed directly in a world. Validated composed onto its base (`CreationCanonicalizer.Validate(document, onto)`) and hashed from its own document so it keeps one stable identity across every composition. |

### Look choices and compile-time proofs

A creation look declares its attachment choices under `attachments`:

```text
attachments [
  {
    name: "helm"
    bodyState: "attachHelm"
    cases [
      { value: 1, prototypeId: "attach-helm-visor" }
      { value: 2, prototypeId: "attach-helm-crest" }
    ]
  }
]
```

Each choice reads one declared `state.body` register and matches whole-number values against its `cases` (`WorldRegisterCases.Find`; fractional values or unlisted numbers attach nothing for that choice).

At compile time, `WorldDefinitionValidator.ValidateLookAttachments` proves that **every reachable register combination is valid**, so live runtime writes never fail:

- Choice names are unique and every `bodyState` references a declared body register.
- Shapes, shape IDs, bake groups, drivers, and frames never collide between the base and different choices (mutually exclusive cases inside one choice *may* share names).
- No two choices `define` the same open palette slot or redefine the same named color.
- Even the worst-case combination stays within `CreationDocument.MaxPalettePaints` (`32`) per slot and the creation volume limits.

### Runtime composition and bake reuse

```mermaid
flowchart TD
    Auth["Authority (WorldPopulation.WearBody -> Wears)"]
    Worker["Client worker (CreationAttachments.Compose)"]
    Cache["Cache (WorldPrototype.Compose by content hash)"]
    ColorOnly["Same FieldKey: restyle appearance, zero bakes"]
    GeomChange["New geometry: share base and attachment meshes"]

    Auth --> Worker
    Worker --> Cache
    Cache --> ColorOnly
    Cache --> GeomChange
```

Because the authority resolves each body's worn cases into `EntitySnapshot.Wears`, every observer—the local view, a session screen, a remote seat, or a neighbor across a seam—draws the exact same composition without inspecting private body registers.

While `WorldLookCompositions` composes and warms a new combination on a worker thread, the body keeps drawing its previous worn form with no pop or stall. Two properties keep runtime swaps lightweight:

- **Colorway swaps bake nothing.** If only color or paint attachments changed, `WorldPrototype.FieldKey` stays identical, so the worn form restyles in place with zero geometry bakes.
- **Geometric attachments share meshes across bodies.** Every attachment shape hanging from a base shape or root owns a dynamic slot that tracks its parent (`CreationRigWriters.Attached`). Base groups bake identically regardless of what attaches, and each attachment's groups bake once and share across every body wearing them.

To inspect attachment choices and compositions:

- Run `world.looks` in the console to list every look's choices.
- Run `puck creation stats --prototype <base> --choose <register>=<value>` or `puck mesh audit --choose <register>=<value>` offline to measure one specific composition.
- Open the [attachment lab](../../../worlds/debug/labs/attachments.puck) to dress a figure interactively from the console.

## Bounded volumes add fire, smoke, and clouds

A creation's `volumes` list places bounded participating media—such as thruster plumes, torch flames, rising smoke, or drifting mist—directly alongside its solid shapes (`VolumeDocument` lowering to `SdfVolume`). Volumes are presentation-only: they add no distance field and no collision shape, and the views pass ray-integrates them over the opaque depth buffer.

Puck supports two density families:

- **`flow`:** an advected column running from its bounding box's **+Y face toward −Y** along `axis`, with radial Gaussian width `width` tapering or widening by `spread`, axial falloff `fade`, and modulated 3D noise (`noiseScale`, `noiseDepth`). Orient the box so −Y points where the plume travels, and place its center half an `axis` out from the emitter mouth; reversing it sends the plume backward into the nozzle.
- **`cloud`:** an ellipsoidal 3D noise volume shaped by `coverage` and `softness`.

Both kinds map local density through a 1-to-4-stop ascending color `ramp`, emit physical luminance (`intensity`, in nits per unit path), absorb light (`extinction`), and scatter ambient irradiance and sky lights toward the eye via Henyey-Greenstein anisotropy (`scatter`, `phase`).

| Field | Scope | Meaning and default |
| --- | --- | --- |
| `kind` | Required | `"flow"` or `"cloud"`. |
| `position`, `rotation`, `halfExtent` | Required | Local box frame (`halfExtent > 0` on all axes); optionally rides a named `parent` shape. |
| `ramp` | Required | 1–4 `{ density, color }` stops with strictly increasing density in `[0, 1]`. |
| `intensity`, `extinction` | Both | Emission in nits/unit (default `1`) and absorption coefficient (default `1`). |
| `scatter`, `phase` | Both | Single-scattering albedo in `[0, 1]` (default `0.9`; `0` = emissive only) and anisotropy in `(-1, 1)` (default `0`). |
| `steps`, `speed`, `seed` | Both | Ray-march steps in `[8, 64]` (default `32`), advection speed (default `1`), and 32-bit hash seed. |
| `axis`, `width`, `spread`, `fade`, `noiseScale`, `noiseDepth` | Flow only | Column length (`2 * halfExtent.y`), mouth radius (`halfExtent.x`), end radius ratio (`0`), axial decay power (`1`), noise cell size (`width`), and noise modulation depth (`1`). |
| `coverage`, `softness` | Cloud only | Density threshold in `[0, 1]` (default `0.55`) and edge transition width (default `0.18`). |
| `intensityLane` | Both | Optional render lane index (`SdfLanes`, `0..3` per-slot, `4..7` world lanes). A value `<= 0` disables the volume at zero table cost. |
| `pulseAmplitude`, `pulseFrequency`, `enabled` | Both | Periodic intensity modulation and static enable toggle. |

Every live frame selects up to `SdfProgramBuilder.MaxVolumes` (`64`) active volumes for the GPU table (`SdfWorldTables.HeldVolumesOf`). Volumes whose `intensityLane` evaluates to `<= 0` claim no entry—so idle damage smoke or muzzle flashes cost nothing. When more than 64 volumes are active, the table keeps the ones nearest the views with hysteresis (`SdfMeshDemand.HeldShare`) to avoid frame-to-frame popping. Inspect live usage with `world.budget` (`volumes held/entries (idle, dropped)`).

## Live seats define the table

An `ISdfSceneEmitter` never needs to pre-allocate a worst-case transform budget. Each frame, `SdfCompositionFrameSource` calls `PrepareFrame()` on every emitter so each can acquire seats for newly active owners (`SdfSlotSeats.Take`) and return seats for departed owners (`SdfSlotSeats.Give`).

- The composition host sizes the shared dynamic-transform table to at least `SdfSlotSeats.End` and parks every unheld row via `SdfSlotSeats.ParkUnheld` before emitters pack their moved poses.
- Taking or returning a seat never shifts any other owner's rows, and does not force a rebuild unless an emitter's revision vector moves.
- Every live composed frame runs with `SdfEmitContext.Probe == false`.

> [!IMPORTANT]
> Emit and pack **only** slots belonging to seats you currently hold, and advance a revision component in `WriteRevision` whenever your next `Emit` or `EmitSegments` would produce different content—including moving an object onto a different seat. An unchanged revision leaves the host rendering the previous program.

When a live edit grows past the current GPU buffer capacity, `SdfWorldTables.UploadProgram` grows the program region and instance table **on demand without stalling for in-flight frames**—retiring old buffers only after prior submissions complete, while leaving persistent images, screen bindings, and pipelines untouched. World admission checks still validate every composed candidate against engine ceilings (`MaxInstances`, `ScreenMaterialId`) or any tighter consumer limit before accepting it.

## Authoring rules

Keep these four contracts in mind whenever you write an `SdfProgramBuilder` chain or scene emitter:

| Rule | Do | Don't |
| --- | --- | --- |
| **Intersection & field-op scope** | Emit an intersection pair first against an empty accumulator, or isolate intersections and `Onion`/`Dilate`/relief ops inside `PushField()` / `PopField()`. | Place an unscoped `Intersection` after unrelated geometry—it silently erases everything it does not overlap. |
| **Domain repetition bounds** | Keep every prototype under `Repeat`, `RepeatLimited`, or `CellJitter` centered within half its cell spacing on every repeated axis. | Let a repeated prototype cross a cell boundary—single-cell folds skip neighbor checks, creating field overestimates that tear baked meshes and hole grazing marches. |
| **3D text labels** | Emboss text proud of its backing (`Union`) or engrave it cleanly into the surface (`Subtraction`). | Place a glyph face coplanar with its backing surface—shared zero-sets cause floating-point z-fighting speckles across samples. |
| **Builder exception recovery** | Discard an `SdfProgramBuilder` immediately if an `Instance` or `DynamicInstance` callback throws an exception. | Catch an exception and keep emitting into the same builder—no builder path rolls back partial state or open instances. |

## Next steps

Continue to Chapter 4, **[Queries and determinism](queries-and-determinism.md)**, to learn how simulation and physics query the exact same authored field in bit-identical fixed-point math—without ever reading back GPU state.

## Related resources

- [SDF program model](program-model.md) — the accumulator, field scopes, retained segments, and Lipschitz step clamps underneath `SdfProgramBuilder`.
- [Lipschitz and field correctness](lipschitz-and-field-correctness.md) — domain-repetition exactness and neighbor-cell discontinuities.
- [Text and glyphs](text-and-glyphs.md) — engrave/emboss rules, glyph atlases, and surface text tiers.
- [Materials and primitives](materials-and-primitives.md) — primitive conventions, seam material rules, and material ID bands.
- [`.puck` language reference](../../reference/dsl.md) — authoring creations, attachments, and worlds in `.puck` source.
- [Console commands reference](../../reference/commands.md) — `world.looks`, `world.budget`, and live world inspection commands.
