# Modeling authoring

Compiler lowerings and inspection tools that remove blind manual quaternion, sign-mirroring and absolute-coordinate arithmetic from SDF creation authoring. Every construct lowers to existing canonical shape rows at zero runtime cost and keeps a per-field inverse for `world.save` (or refuses by name). **Status:** language constructs wait for owner review ([open items](open-items.md#awaiting-the-owners-review)); Moth and swallow modeling stays held for a pair session.

**The Moth and the swallow are held (the owner's ruling).** Their remaining
modeling waits for a pair session with the owner, and no lane models either
until then. The slices use them only as sources to rewrite without changing
what they compile to; where a construct's output differs from the hand-written
row, the slice reports the row with its preview sheets for the pair session
and leaves the creation's look as it is.

## The decisions

Each construct lowers to the plain shape rows the compiler writes today
(ergonomic is optimal, proved by a corpus pair); a reflection, a quaternion
from an axis and an angle, and a rigid frame composition are mathematics the
compiler folds, while a convention such as which way a wing pitches stays in a
`.puck` library.

**Decision 1: symmetry is a construct.** Mirrored limbs were hand-applied sign
rules per field (the Moth's arm and leg templates, the swallow's `swallowSides`
table in `worlds/debug/birds.puck`), whose prism trick (`q_m ⊗ j`) is right
only for shapes symmetric in their local Z, and a hand-mirroring slip shipped
(a shin's side-panel cut flipped front to back). The `symmetry` domain fold
(`ShapeDomainOp`) stays for static symmetric detail, but it is one shape and
refuses its own swing or slide, so a limb cannot be a fold. Favoured: a
`mirror <x|y|z> as <name> [["a", "b"]] { }` block that expands twice like `for`
(`DocumentLowering.ExpandForStatements`), the second expansion's rows passing
through `CreationMirror`, the one classification of frame-bearing fields
(joining the creation frame migration's rule rather than duplicating it). The
plane is one of the creation frame's axis planes through its origin. Per
member: a position or direction reflects; a rotation becomes `q_m` (for the X
plane `(x, −y, −z, w)`); a swing keeps its angle because its axis reflects;
primitives symmetric under their local X take `q_m`; an extruded prism takes
`q_m ⊗ j`; a sweep takes `q_m` with its curve's local X negated; `taper` and
`flare` keep their values; a `shear` on the mirrored axis negates its odd
terms; a bump's centre reflects; `twist` and `bend` negate. A member with no
rule (`warp`, `displace`, `cells`, `erode`, `panel`, `trims`, a `jitter` or
`wallpaper` fold) is refused by name. The author writes side-dependent design
(`side.index`, `side.name`, `side.sign`) only where the sides differ by design.
Rejected: per-author templates and sign parameters, and a `mirrorOf` member
the engine resolves at load (every consumer would learn it). A mirror block and
a `symmetry` fold can mean one geometry at two costs, which is intended: the
fold is one bake member, the block two shapes with their own names and motion.

**The block replaces a recorded owner choice, and only if the owner accepts
it.** The language programme's G16
([state and language](state-and-language.md#designs-chosen)) records that the
owner chose to write each of the Moth's limbs once as a template over `side`,
with nothing new in the language, after choosing which of her halves is right
where they do not mirror ([owner decisions](open-items.md#owner-decisions)).
That is the per-author template this decision rejects. The two cannot both be
built: if the owner accepts the `mirror` block, it supersedes G16 and the
Moth's right half is authored through the block; until then G16 stands, S1 is
not dispatched, and no lane mirrors a creation by either route. Which half of
the Moth is right is the owner's question under both. The same goes for
decision 2's builtins and the language programme's S9, whose fourth wave's
"creation axes and rotations" is this plan's S2.

**Decision 2: orientation by intent.** The Moth's suits hold about two hundred
literal quaternions an author derived off the page, and two rotation libraries
were written on two branches under two names, neither landed. Favoured:
rotation builtins folded at compile time in double, as `DocumentScalars` folds
scalars, lowering through the one canonical door
(`WorldDocumentRowDefaults.CanonicalizeRotation`, called by
`WorldDocumentMembers` on every `DocumentQuaternion` member): `turn(axis,
degrees)`; `turns(first, then, …)` applied in order; `between(from, to)`, the
shortest turn; `frame(forward, up)`, taking local +Z onto `forward` and local +Y
toward `up`; `yawPitchRoll(yaw, pitch, roll)` about the creation frame's Y, X
and Z; and `turned(rotation, vector)`. Each normalizes and refuses a zero axis
or opposite vectors by name, which a `.puck` function cannot. The readout is
what stops a blade standing edge-on: `puck creation shape --frame` prints each
shape's local axes in creation-frame words and its oriented half-extents by
author axis, naming a thin axis. Rejected: raw quaternions, a `.puck` library
(already written twice, cannot refuse a degenerate turn), and Euler angles the
engine converts at load.

**Decision 3: parts placed relative to parts.** `parent` carries only animated
motion, never the rest pose, so a joint moved means rewriting every
descendant's absolute coordinate. Favoured: a source-level
`relativeTo: "<shape>"` member lowered to absolutes. `position`, `rotation`,
`joint`, each swing's `pivot` and `axis`, each slide's `axis` and a sweep's
curve points are read in the named earlier shape's lowered rest frame (never
its `scale`) and composed at lowering; a chain composes. The compiled document
carries no `relativeTo`, and `WorldDocumentMembers` refuses an unconsumed member
by name. A registered `relative-placement` migration rewrites a creation's
children with the composed inverse, and `puck migrate --check` proves the
compiled document unchanged apart from declared last-place float moves; the
Moth's arm template is the first subject. Named frames (`anchors { }`, S5) are
the same mechanism with a named origin, and the one home for a shape placed at
another's frame, a placement attached to a family's frame (lowering to
`WorldPlacementAttach`'s offset), and the editor's snap targets and measure
endpoints. Rejected: the engine composing rest frames at load (a second frame
composition beside the rig's).

**Decision 4: what the running World contributes.** A lowering keeps a
per-field inverse or `world.save` refuses it by name. A `mirror` block's
second-side row saves back through the reflection, its own inverse, so an edit
to the right wing lands in the one authored row; `relativeTo` saves through the
rigid frame's inverse; `turn` (axis kept) and `yawPitchRoll` save through their
inverses, and the other builtins refuse by name, printing the quaternion and
its `yawPitchRoll` decomposition. The console should take what the source
takes: `world.row.set` and `world.row.step` accepting a `.puck` expression with
units, and a live `world.flip` writing through the same `CreationMirror`; the
editor plan owns both verbs, and this plan the door. A rebake per edit takes
about 20 s in the debug world, so the headless checks stay the fast loop.

**What an edge-and-face editor teaches.** The owner handed the round one outside
source to weigh, [BenchUp3D/editor](https://github.com/BenchUp3D/editor), an
MIT-licensed SketchUp-style woodworking modeler. Its geometry is edges and
faces and carries nothing over. Its interactions do, rebuilt on a document
whose truth is a field: inference snapping becomes snapping to a shape's
frame, its bound's face centres and named anchors; typed numeric input with
units becomes the console taking `.puck` expressions; dimensions attached to
geometry become `world.measure` between anchors; gizmo anchors on a face
become a pivot chosen from a shape's anchors; flip through a plane becomes the
`mirror` block and `world.flip`. Linked instances already exist (prototypes,
templates, `with`), and push/pull and offset have no analogue in a field.
Every interaction worth having rests on anchors and on one spelling for a
value at the console and in the file.

| Design | Invariant | Enforced by | Where the guarantee stops |
|---|---|---|---|
| `mirror` block | A mirrored row carries no member the reflection has no rule for | `CreationMirror` is total over `ShapeDocument`'s members (handled or refused, by name, with a new PUCK code) | A new member without a rule, until `CreationMirrorLawTests` enumerates the record's members |
| `mirror` block | One classification of frame-bearing fields | The reflection lives in `CreationMirror` alone | A field mirrored elsewhere: the duplicate scan and review |
| Rotation builtins | Every spelling lowers to one canonical quaternion | `WorldDocumentMembers` canonicalizes every `DocumentQuaternion` member | Members typed otherwise (text runs, placements, frames) until their types carry it |
| Rotation builtins | A degenerate turn is refused by name at compile | The builtin's evaluation | None past compile |
| `relativeTo` | The compiled document holds absolutes only | `WorldDocumentMembers` refuses an unconsumed member | None |
| `relativeTo` and `mirror` | A live edit saves back to the authored row or refuses by name | `WorldSourceSave`'s generated-row refusal, extended with each lowering's inverse | A builtin without an inverse refuses, as designed |

**Systems considered:** the domain folds (`ShapeDomainOp`); the creation frame
migration's rule (`CreationFrameMigration`); `DocumentLowering`'s `for` and
template expansion; `DocumentScalars` and `DocumentBuiltins`;
`CanonicalizeRotation` and `WorldDocumentMembers`; `parent`, `joint`, swing
pivots and the rig's animated composition (`WorldCreationInstances`); `puck
migrate` and `PuckMigrations`; the live loop and `WorldSourceSave`; the editor
plan's E1 to E3, E7, E8 and E11; `puck mesh preview`, `MeshRaster` and `puck
mesh audit`; `puck creation shape`; the unlanded rotation libraries and the
Moth's `prismMirror` and limb templates, which the builtins and the block
replace; and `experimental/`, where "mirror" finds only emulator and bench
code.

## Proposed constructs & slices

1. **S1 — `mirror` block and `CreationMirror` (supersedes G16 if approved by owner).**
   - Add a `CreationMirror` helper taking `(ShapeDocument, axis)` as the single total classification of frame-bearing fields (mirroring position, quaternion `q_m`, extruded prism `q_m ⊗ j`, sweep curve points, shear odd terms, bump centre, twist/bend signs; refusing unsupported members like `warp`/`displace`/`cells`/`erode`/`panel`/`trims`/`jitter`/`wallpaper` by name with a new PUCK code, verified by `CreationMirrorLawTests`).
   - Add `mirror <x|y|z> as <name> [["a", "b"]] { }` lowered like a 2-step `for`, passing side 1 through `CreationMirror`, with `world.save` reflecting edits back through the inverse.
   - Verify with `mirror-block` corpus pairs (and one each for a prism's `q_m ⊗ j` and a sweep's negated curve points) and rewrite `worlds/debug/birds.puck` (reporting any hand-mirror discrepancies with `puck mesh preview` sheets); `worlds/standard/` gains no rotation library.
   - *Finish line:* `puck compile --validate worlds/debug/birds.puck` passes; the rewritten and committed swallow compile to the same document for every row whose hand quaternion was the exact mirror, and the hand-back names any row that differs, with preview sheets of both (the right wing first); a fixture with a `warp` inside a `mirror` block is refused by name.
2. **S2 — Rotation builtins & `--frame` readout (owns [S9](state-and-language.md#s9--the-authoring-consensus) wave 4 creation rotations).**
   - Add compile-time double-folded builtins (`turn`, `turns`, `between`, `frame`, `yawPitchRoll`, `turned`) in `DocumentBuiltins`, refusing zero axes / opposite vectors by name and canonicalizing via `WorldDocumentRowDefaults.CanonicalizeRotation`.
   - Extend quaternion sign canonicalization to text runs, placements and animation frames (`run-and-frame-rotation-sign`).
   - Add `puck creation shape --frame` printing local axes in creation-frame words and oriented half-extents (naming thin axes), plus `world.save` inverses for `turn` and `yawPitchRoll`.
   - *Finish line:* corpus pairs hold (`turn([0, 1, 0], 90)` against the literal, `turns(a, b)` against the hand product, `frame` against its literal, `yawPitchRoll(0, 0, 0)` against the identity); `--frame` on the swallow prints each wing's thin axis, pasted in the hand-back; a fixture compiling `between(a, -a)` refuses by name; a fixture `turn` edited live and saved writes the new angle into the call.
3. **S3 — `relativeTo` placement & `relative-placement` migration.**
   - Consume source-level `relativeTo: "<shape>"` during lowering (composing position, rotation, joint, swing pivots/axes, slide axes and sweep curves through the named earlier shape's rest frame, never its scale); refuse unconsumed `relativeTo` in `WorldDocumentMembers`.
   - Add `world.save` rigid-frame inverse, `relative-placement` corpus pair, and `PuckMigrations` `relative-placement` rewrite (`puck migrate --check` on Moth arms/legs).
   - *Finish line:* the corpus pair holds; `puck migrate relative-placement worlds/gallery/avatars --check` proves the Moth's arm and leg sources compile to the documents they did; a fixture child edited live and saved writes the relative offset.
4. **S4 — Shape-attributed preview compare.** Add `puck mesh preview --against <dir>` using `MeshVisibility.Triangle` and the triangle-to-shape map to report changed pixels and every affected shape name per view before taking captures, so an author who edited the hips reads that the thighs changed too. *Check:* a fixture edited in one shape reports that shape alone; an edit that moves a blend seam reports both shapes; an unchanged source reports nothing.
5. **S5 — Named frames (`anchors { }`).** Declare named local frames on shapes/creations usable by `relativeTo: "shape.anchor"`, `WorldPlacementAttach`, and [editor](editor.md) E3/E7 snap/measure/gizmo targets. *Check:* a placement attached to a family's named frame follows it when the family's height argument changes, with the lowered offset equal to the hand-typed one; a child placed at a named frame compiles to the document its absolute placement did.

Open: whether the `mirror` block replaces G16's `side` template is the owner's, with this plan's review; whether the swallow's right wing renders edge-on is settled by S1's finish line.

Remaining engine limits outside this memo: moving-blend material coordinates (open items), thin tips `< 1.5` cells ([bake detail](open-items.md#bake-detail)), true distance under non-uniform scale ([rendering](rendering.md)), and live `.puck` expression console input / `world.flip` / shape selection ([editor](editor.md)).

---

[Plans](README.md) · [Editor](editor.md) · [State and language](state-and-language.md) · [Open items](open-items.md#awaiting-the-owners-review)
