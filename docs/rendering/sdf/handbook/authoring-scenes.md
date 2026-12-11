# Authoring SDF scenes

`SdfProgramBuilder` turns shapes, transforms, repeats, and carves into one SDF
program. Independent emitters keep large scenes manageable, while coordinate
spaces, cull bounds, and blend order determine whether the result remains
correct from every camera angle and on each GPU backend. The builder follows
the flat instruction stream and running "nearest surface so far" accumulator
described in [SDF program model](program-model.md), with union, subtraction, and
intersection composing shapes into the scene.

## Point operations and shape operations

`SdfProgramBuilder` instructions come in two families, and the distinction
matters for ordering:

- **Point ops** move or warp the coordinate frame that the *next* shapes
  evaluate against—`Translate`, `Rotate`, `Scale`, `Repeat`, `TwistY`,
  `RepeatPolar`, and friends. `ResetPoint` snaps the frame back to world
  space, clearing any transform (and any positional material recolor) built
  up since the last reset.
- **Shape ops** emit an actual primitive—`Sphere`, `Box`, `Plane`,
  `Torus`, `Capsule`, and the rest—and immediately compose it into the
  program's running field with a blend (`Union`, `SmoothUnion`,
  `Subtraction`, `Intersection`, ...).

A typical chain reads like a sentence: reset the frame, move it somewhere,
maybe rotate or fold it, then place a shape there.

```csharp
builder
    .ResetPoint()
    .Translate(new Vector3(2f, 0.5f, 0f))
    .Sphere(radius: 0.5f, material: stoneId);
```

Remember the accumulator rule from [SDF program model](program-model.md):
there is exactly one running field for the whole program—`ResetPoint`
resets the *point*, never the accumulated distance—which makes `Union` and
`Subtraction` safe to emit in any order and `Intersection` a scene-wide
hazard. In authoring terms:

> **Rule: author an intersection pair first, against the empty
> accumulator.** An intersection annihilates every earlier shape it doesn't
> overlap—floor included—so it can never safely follow unrelated
> geometry. If you need "the part of A that's inside B," emit `A` then `B`
> with an `Intersection` blend as the very first thing in the program (or
> inside a scope—see below)—never after a floor or a wall already
> exists.

A scoped field accumulator (`PushField`/`PopField`) exists precisely so an
intersection, or a field op like `Onion`/`Dilate`, can be sandboxed to a
handful of shapes without threatening the rest of the scene—open a scope,
emit the shapes it should affect, close it, and the scope composes back
into the parent as a single ordinary candidate.

## Worked example: build a plaza

Start with the one thing every scene needs: unbounded world geometry that's
always evaluated, wherever the camera looks.

### The floor

```csharp
var builder = new SdfProgramBuilder();
var stoneId = builder.AddMaterial(new SdfMaterial(Albedo: new Vector3(0.55f, 0.53f, 0.5f)));

builder
    .ResetPoint()
    .Plane(normal: Vector3.UnitY, offset: 0f, material: stoneId);
```

A `Plane` has no natural bounding sphere—it's infinite by construction —
so it belongs in the **world set**: instructions declared outside any
`Instance`, always evaluated, never skipped by a bounding sphere.

### A shaped object

Most content isn't infinite, and a field sample is cheaper when it can skip an
object whose bounding sphere it provably cannot reach. `Instance` opens exactly
that: a bounding sphere, and everything emitted inside it belongs to that one
culling unit. The sphere serves the field walk at each sample (the evaluator
skips a segment whose sphere lies farther than the running distance); the bake
chooses which instances a lattice samples by transform slot or instance range,
not by sphere overlap.

```csharp
var bronzeId = builder.AddMaterial(new SdfMaterial(Albedo: new Vector3(0.4f, 0.3f, 0.1f), Specular: 0.6f));

builder.Instance(boundCenter: new Vector3(0f, 1f, 0f), boundRadius: 1.6f, emit: b => b
    .ResetPoint()
    .Translate(new Vector3(0f, 1f, 0f))
    .Box(halfExtents: new Vector3(0.4f, 0.9f, 0.4f), round: 0.05f, material: bronzeId)
    .Sphere(radius: 0.6f, material: bronzeId, blend: SdfBlendOp.SmoothUnion, smooth: 0.25f)
);
```

A pedestal (`Box`) with a rounded finial (`Sphere`) melted into it with
`SmoothUnion`—a shaped statue from two primitives and one blend. The
instance's bounding sphere (center, radius) must actually cover the finished
shape; the field walk trusts it completely, and understating it clips the
statue at the samples that wrongly skip it.

### A repeated colonnade

A row of columns is one column's instructions, repeated—not twelve
`Instance` blocks. `RepeatLimited` folds the point onto a finite lattice
before the column shape evaluates, so one `Cylinder` call becomes a whole
colonnade:

```csharp
builder.Instance(boundCenter: new Vector3(0f, 1.5f, 6f), boundRadius: 14f, emit: b => b
    .ResetPoint()
    .Translate(new Vector3(0f, 1.5f, 6f))
    .RepeatLimited(spacing: new Vector3(3f, 1f, 1f), start: new Vector3(-5f, 0f, 0f), stop: new Vector3(5f, 0f, 0f))
    .Cylinder(radius: 0.35f, halfHeight: 1.5f, material: stoneId)
);
```

`limit.X = 5` caps the lattice at columns −5..+5 along X (eleven columns);
`spacing.Y/Z = 0` means the fold never moves the point on those axes, so
there's exactly one row. The whole colonnade is one shape instruction; the
instance's bounding sphere just needs to be wide enough to cover the
outermost columns.

> **Rule: keep repeated content inside its own cell.** `Repeat` and
> `RepeatLimited` return the *current cell's* copy only—the fold never
> checks a neighboring cell for a nearer copy. An on-center column within
> half the spacing per axis is exact. An off-center or oversized prototype
> creases the field at the cell wall with an **overestimate**—the nearest
> real surface is one cell over, and nothing catches this (it isn't a
> Lipschitz violation, it's a missing neighbor check)—so a CPU query can
> march through it at grazing angles, and the bake's contour loses the
> neighbor's surface there. Size the prototype to fit inside half its
> spacing on every axis it repeats along, the same rule `CellJitter`'s
> in-cell containment follows.

### A carved detail

Subtraction is local, so unlike the intersection example above, a carved
window can be added anywhere after the wall it cuts into:

```csharp
builder.Instance(boundCenter: new Vector3(-6f, 1.5f, 0f), boundRadius: 3.2f, emit: b => b
    .ResetPoint()
    .Translate(new Vector3(-6f, 1.5f, 0f))
    .Box(halfExtents: new Vector3(0.3f, 1.5f, 3f), round: 0f, material: stoneId)
    .ResetPoint()
    .Translate(new Vector3(-6f, 1.6f, 0f))
    .Box(halfExtents: new Vector3(0.5f, 0.8f, 0.6f), round: 0.05f, material: stoneId, blend: SdfBlendOp.Subtraction)
);
```

The second `ResetPoint` re-anchors the frame at world space before
positioning the window box—a carve's own translate is relative to the
same world origin as the wall's, not relative to the wall's local frame
(there is no such thing as a shape's local frame once it's emitted; only the
point ops between resets carry state).

## The composition layer combines emitters

The plaza above was one method because it's small. A real world—a room
full of furniture, a creature pool, a diegetic screen, an editor's live
preview—is not one method; it's several independent concerns that all
need to land in the same program. `ISdfSceneEmitter` is the seam that lets
them:

```csharp
public interface ISdfSceneEmitter {
    void Emit(SdfProgramBuilder builder, in SdfEmitContext context);
    SdfSlotSeats? Seats => null;
    void PackDynamicTransforms(Span<DynamicTransform> slots, in SdfEmitContext context, SdfMovedTransforms moved) { }
    int RevisionComponentCount => 0;
    void WriteRevision(Span<int> destination) { }
    bool OwnsMaterialScope => false;
}
```

Each emitter owns one concern—a room's fixed geometry, a sculpted scene, a
pool of live creatures—and contributes to a *shared* builder instead of
building its own program. `SdfCompositionFrameSource` holds a fixed list of
these, lays its dynamic-transform table over the one seat space they take their
slots from, compares their revision components to know when to rebuild, and
rebuilds by calling every emitter's `Emit` in order against one builder. Emission
reads the emitters' live state, so it runs in the frame. The source packs and
analyses the builder on the thread pool and keeps rendering the held program
while the new one builds.

An emitter that watches several counters reports them *side by side* rather
than as one number, and the host compares the flattened vector elementwise.
That is not fussiness: not every counter is monotonic—one is assigned from a
server-supplied snapshot value and can move down—so a sum lets one counter
rising cancel another falling, leaving the host holding a stale program with
nothing to report it. A digest would only make that collision unlikely; keeping
the components apart makes it impossible.

Why bother, instead of one big hand-written `BuildProgram`? Three reasons
that only compound as a world grows:

- **Independent concerns stay independently testable and independently
  replaceable.** A debug takeover, a creator-mode preview, and the room's
  permanent furniture don't need to know about each other's instruction
  counts or material indices.
- **Dynamic-transform slots assign themselves.** Each owner of per-frame-movable
  slots takes a seat of the emitter's seat space (`ISdfSceneEmitter.Seats`, an
  `SdfSlotSeats`) and keeps it until it gives it back; every emitter of a
  composition takes from one space, so no emitter hand-counts where its slots
  start and no owner's slots move when another's come, go or grow.
- **A frame costs what moved.** The table keeps its contents between frames.
  On an ordinary frame an emitter repacks only the owners (an avatar's leaf
  range, a stamp's slots) whose inputs moved or that are still settling, and
  reports each through the frame's `SdfMovedTransforms`: `Commit` owes a range
  whose repack changed it, `Owe` a range the emitter parked. A rebuild repacks the
  whole table, which the host parks first, and owes only the rows whose bytes the
  repack changed, each seeded as a new owner's (`SdfMovedTransforms.BeginRepack`).
  The engine then stages exactly the owed rows, so a still frame packs and uploads
  no transform.
- **Positional material safety is structural, not a documentation
  convention**—see the next section.

An emitter that hard-codes a "takeover" mode (a full-scene replacement, like
a debugger view) doesn't express that inside `Emit`—the host swaps in an
entirely different emitter *list* for that mode instead. `Emit` always
means "add my content to the shared scene," never "replace it."

## Materials and scopes

A material is small and shading-only—it never affects distance:

```csharp
public readonly record struct SdfMaterial(
    Vector3 Albedo,
    float Emissive = 0f,
    float Specular = 0f,
    float Roughness = SdfMaterial.DefaultRoughness,
    float Sheen = 0f,
    // ... then Metal, Coat, Weathering, Wrap, Soften, Fill, Inset, Bleed, Receive and Paints
);
```

`AddMaterial` appends one and returns its index; shapes reference materials
by that index.

### Paints draw surface detail without the field

A stripe, a trim, a mouth line or a panel outline is surface colour, not
geometry, and a millimetre of relief sits under the mesh bake's cell, where it
frays into steps and speckled material. A material's `Paints` draw such detail
in the views pass instead, at the hit alone, so they never change the field or
the bake and their edges stay as sharp as the pixel. An `SdfPaint` is one
primitive of the shape vocabulary in a frame, a colour, and a stroke:

```csharp
var ring = new SdfPaint(
    Shape: SdfPaintShape.Of(type: SdfSolidPrimitive.Prism, scale: new Vector3(0.17f, 0.17f, 0.45f),
        profile: new SdfPrismProfile(Kind: SdfPrismProfileKind.Ellipse)),
    Origin: new Vector3(0f, -0.29f, 0f),
    Rotation: Quaternion.Identity,
    Stroke: 0.023f,                 // zero fills the shape
    Color: violet,
    Slot: shinSlot);                // SdfPaint.WinningFrame: the frame of the slot that owns the hit
```

The surface takes the paint's colour where it lies inside the shape, or, with a
positive stroke, within the stroke of the shape's surface; the edge is
antialiased over the pixel's footprint. `SdfPaintShape.Of` packs the primitive
through `SdfSolidGeometry.AppendScaledPrimitive`, the path every creation shape
takes, and the views pass evaluates it through the same shape dispatch
(`evaluateShape`) the field does, so a paint covers exactly the solid a shape
with the same fields would. That gives three ways to place a curve on a curved
surface:

- **A stroked plane** is a stripe: every surface within the stroke of the plane.
- **A stroked extruded profile** is that outline projected along the prism's
  axis: an ellipse prism paints a ring, a polygon prism a polygon outline, a
  filled one the panel inside it. The extrusion's depth bounds which side of a
  part the projection reaches.
- **A thin sweep, filled**, is a curved line wherever the surface passes
  through its tube; place the curve on the surface and its radius is the line's
  half-width.

A paint rides its `Slot`'s frame, so a body part's paint moves with that part
whatever slot the hit's mesh rides, and two parts can share a material: a paint
only colours the surface near it. A material carries up to
`SdfAppearance.MaxPaintsPerMaterial` paints, drawn in order, each over the one
before. The views pass skips a paint, after one rotation, wherever the hit lies
outside the shape's local bound box. A path profile, a glyph, a sampled region and a screen slab are
refused (`SdfPaint.Admits`).

Most of the time that's the whole story for a material. It gets more
interesting when a fold recolors *positionally*—`WallpaperFold` and
`RepeatPolar` can take a `materialStride`, so each lattice cell or each
sector of a repeated ring picks a different row of the palette (a
checkerboard floor, alternating column colors around a rotunda) from one
instruction instead of one shape call per copy.

The hazard: a positional stride's reach is computed from the *shape's own*
material index forward—it has no way to know where one emitter's palette
ends and another's begins in a builder several emitters share. Left
unguarded, a stride tuned for one emitter's four materials could reach into
the next emitter's first material and silently recolor the wrong thing.

`BeginMaterialScope` closes that hole structurally:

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

While the scope is open, any positional stride is clamped so it can only
ever land on a material *this scope itself added*—never an outer scope's
material, never a different emitter's. `ISdfSceneEmitter.OwnsMaterialScope`
tells the composition host to wrap that emitter's whole `Emit` call in one
of these automatically.

> **Rule: add every material a positional fold will recolor through before
> emitting the fold and the shapes that use it.** Followed, the scope clamp
> never triggers—it's a safety net for the case where it isn't, not a new
> step you have to think about on the happy path.

## Attachments compose a creation at runtime

A look can build the creation a body wears from a base creation and
attachments, choosing each attachment per body from one of the body's own
registers. The same mechanism serves equipment worn over a body, a character's
face and hair, a vehicle's swappable parts and a creature's variants; the engine
names none of them, and the standard builds each from the pieces below.

An attachment is a prototype row whose `attachesTo` names its base. Its document
rides the base's shapes, in the same sense as a placement's `attach` rides a body:

- It carries shapes, drivers, volumes and frames, appended after the base's. Its
  shapes may name the base's shapes as `parent` and the base's drivers in their
  swings, and its volumes and paints may hang from either.
- It carries no `palette`. Its shapes name the base's slots, and its
  `paletteAttach` entries change them: `{ slot, paints [ … ] }` draws its paints
  over the slot's own, and `{ slot, define { … } }` replaces the slot's values
  while it is attached. Only a slot the base marks `open: true` may be defined;
  the base's own values draw while nothing defines it.
- Its `colors` replace the base's named colours of the same names. A creation
  declares named colours as `colors [ { name, color } ]`, and any colour field
  of its palette (a slot's colour, fill and bleed, glass scatter, flow and
  weathering surfaces, inset stops, and each paint's colour and tone) written
  `@<name>` takes the named colour (`CreationColors`). A colour-only attachment,
  which carries colours and no shapes, therefore recolours every slot and paint
  that names them: a colourway is one choice of such attachments. A colour an
  attachment redefines must be one its base declares, and two choices never
  redefine the same colour.
- It is never placed or worn on its own, and it is validated composed onto its
  base, so a parent or driver living in the base resolves. Its hash is its own
  document's, so one attachment has one identity in every composition.

A creation look lists its choices under `attachments`:
`{ name, bodyState, cases [ { value, prototypeId } ] }`. The choices compose in
order. A body whose register holds a case's value wears that case's attachment;
a value no case names attaches nothing for that choice. The value rule is a row
selector's: a whole number matches, a fraction never does
(`WorldRegisterCases.Find`).

The compiler proves every register value composes, so no runtime write can be
refused. Each case composes onto the base alone. Choice names are unique, and
each register is a declared `state.body` counter. What different choices
attach, and the base, never share a shape name, shape id, bake group, driver
name or frame name, and no two choices define one slot. The cases of one choice
are exclusive, so they may share names. The worst combination stays within a
slot's paints (`CreationDocument.MaxPalettePaints`) and a creation's volumes;
an attachment adds no palette slots, so the palette's size is the base's.

The authority resolves the cases where it resolves the body's look, from the
registers its look's choices read, and delivers them on the body's snapshot
entry beside the look (`EntitySnapshot.Wears`). Every observer the body is
disclosed to draws the same appearance without reading the body's registers:
the local scene, a session screen, a remote seat, and a border seen across a
seam, which draws the composition at rest on the body's root.

A body draws its composition through the same form path a look switch uses. A
delivered change composes the new creation on a worker
(`WorldLookCompositions`), the body keeps drawing the creation it wears until
the new one's meshes land, and a composition is a cache keyed by the base's
hash and each attachment's hash in order. A composition that draws the field
the body already wears, because what changed is attachments that only colour
it (`WorldPrototype.FieldKey`), is no new form: the worn form restyles in
place, so a colourway switch rebuilds the program's appearance alone and bakes
nothing. Every
attachment shape that hangs from a base shape or the root owns a slot that
follows its parent exactly (`CreationRigWriters.Attached`). An attachment's
groups therefore bake once and are shared by every composition and every body
that carries them, and the base's groups bake alike whatever is attached.

`world.looks` prints each look's choices. `puck creation stats --choose
<register>=<value>` and `puck mesh audit --choose …` inspect one composition.
The [attachment lab](../../../../worlds/debug/labs/attachments.puck) dresses a
figure from the console.

## Live seats define the table

An emitter does not declare a worst case. Each frame the composition host calls
`ISdfSceneEmitter.PrepareFrame` on every emitter, in which each takes seats for
the slots its live content needs and gives back the seats of content that left
(`SdfSlotSeats.Take`, `SdfSlotSeats.Give`). The host grows the transform table
past the space's `End` and rebuilds the program when any revision counter
changed; a seat taken or given moves no other owner's slots, so it alone
rebuilds nothing. Every composed frame is emitted with `Probe` false.

> **Rule: emit only slots of seats you hold, and bump a revision when content
> changes.** Every slot an emitter bakes into the program or packs lies in a seat
> it holds, and `WriteRevision` must move whenever the next `Emit` would produce
> different content, a seat its content moved to included. An unmoved revision
> leaves the host holding the old program.

A live edit can exceed the buffers the program was uploaded into:
`UploadProgram` grows the program buffer, instance masks, culling bounds, and
frame-grid buffers together after waiting for in-flight frames. It allocates
replacements before changing descriptors and keeps persistent images,
pipelines and screen bindings intact. Growth happens only on a
program change, not on ordinary frames. The World admission check still
measures the entire composed candidate before accepting it. Growable renderers
enforce engine limits; a fixed-capacity consumer can still register a smaller
ceiling and refuse the edit.

## Authoring rules

- **DO** author an intersection pair first, against the empty accumulator
  (or inside a scope). **DON'T** place an intersection after unrelated
  geometry—it deletes everything it doesn't overlap, silently.
- **DO** keep a `Repeat`/`RepeatLimited`/`CellJitter` prototype within half
  its spacing per axis. **DON'T** let it overspill a cell—the fold has no
  neighbor check, so an oversized or off-center prototype creases the field
  at the cell wall with an overestimate that can hole a query's march at
  grazing angles and the baked mesh there.
- **DO** emboss (a proud union) or engrave (a subtraction) a text label
  against its backing surface. **DON'T** ever place a label's field exactly
  coplanar with a surface it sits on—two surfaces sharing the same
  zero-set speckle unpredictably where floating-point rounding decides
  which one "wins" a given sample.
- **DO** treat a builder as spent the moment an `Instance`/`DynamicInstance`
  callback throws. **DON'T** catch the exception and keep using the same
  builder—it's left with an instance open and partial state, and nothing
  rolls that back; discard it and start over.

---

## Related resources

- [Lipschitz and field correctness](../reference/lipschitz-and-field-correctness.md)
  —domain-repetition exactness and the neighbor-cell discontinuity this
  chapter's containment rule is built on.
- [Text and glyphs](../reference/text-and-glyphs.md)—the
  full engrave/emboss correctness case (C1/C2/C3) behind the never-coplanar
  label rule.
- [Materials and primitives](../reference/materials-and-primitives.md)
  —the material-blend-at-seams background behind the material-scope
  mechanism.
- [.claude/skills/rendering/SKILL.md](../../../../.claude/skills/rendering/SKILL.md)
  —the composition/anchor surface contract this chapter's emitter section
  summarizes, and the C#↔HLSL sync-pair table for every op named above.
