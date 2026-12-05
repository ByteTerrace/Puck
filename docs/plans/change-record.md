# The change record

Several systems each work out what changed since they last looked: the GPU
tables, the shadows, the indirect light, the bake, navigation and the
authority's install. The owner's rule is that one mechanism answers a shared
question in its home and every consumer reads it
([AGENTS.md](../../AGENTS.md#how-code-is-written)). This plan is that answer
for "what changed since my endpoint": the questions it covers, the one door
each change passes, how a consumer that skipped frames still reads every
change, and what each of the systems the [system map](system-map.md#what-changed)
listed became. Construction's edits enter through the same doors
([construction](construction.md), order step 3).

## The questions

The record answers two questions, at two granularities:

- **Which rows of a table changed since my endpoint?** Asked every frame by
  each GPU table's consumers (the residency's tables, each view, the dresser),
  which may skip frames.
- **Where did the static scene's casters change since my endpoint?** Asked by
  a consumer that holds a drawing of the static scene across frames and must
  redraw only where a caster changed: today the distant shadow map.

Three questions look like these and are not, so the record leaves them out:

- **Is this the same field?** `SdfProgram.Of` and `SdfProgram.SharesField`
  answer identity, not change: a program built again with equal content is the
  same program, and the bake's `Adopt` and the far product's `Take` read that.
  Nothing there has an endpoint to read a change since.
- **Which compiled products does a document edit reach?**
  `WorldDocumentInputs` names the parts of a document a product read and the
  parts an edit changed, on the authority, at the granularity of document
  members. It is the authority's own door for an edit (below) and stays one
  mechanism.
- **Where does the authority's contact differ?**
  `IRegionalContactField.TryDifference` runs in fixed point on the authority,
  and navigation trusts its answer to rebake only part of a domain. That answer
  must be exact: a partial rebake must equal a whole bake, or a replay from the
  document diverges from the live session (AGENTS.md rule 4). The analytic
  field answers it exactly, since a query visits only the colliders near it.
  The SDF field (`WorldSolidField.StaticField`) does not implement it, so a
  navigation domain over a field rebakes whole. Bringing it in needs a field
  part whose difference is proven exact against a whole bake, which is
  navigation's own work, not a presentation record's.

## One door for each granularity

**Rows.** A table's producer writes one bounded journal of the rows each
frame changed (`GpuChangedRows`, in `Puck.Abstractions.Gpu`): a ring of
frames, each a set of row runs or "every row". A frame publishes only the
read-only face (`GpuRowChanges`) with its serial. Each consumer keeps its own
endpoint (`GpuRowCursor`, or `GpuSharedChangedRows` across threads) and collects
the union of the frames in `(endpoint, captured serial]`; a frame owing every
row, an extent change on a dense table, or an endpoint older than the ring
answers with the whole table. A consumer commits its endpoint only after it
consumed the runs. This is already the one mechanism for the scene emitters'
draw rows (`ISdfSceneEmitter.MeshDrawChanges`), the dynamic transforms
(`SdfMovedTransforms`), the row table (`SdfMeshRows`), the composition's copy
roots and the bodies' rows. An emitter's per-pack list of rewritten copies
(`ISdfSceneEmitter.MeshInstanceChanges`) is that journal's input: the
composition reads it in the same capture and owes those rows into its own
journal.

**Boxes.** The residency's tables stage every draw record a frame changed in
one place (`SdfWorldTables.StageChangedDraws`, with `Unname` for a row that
goes), and every change to the static scene's casters is named there once,
with the box the caster held and the box it holds
(`SdfWorldTables.StaticCasterChanged`): a static draw added or removed, one
whose placement, material, clip or mesh changed (`SdfMeshDraw.SameCaster`,
which leaves out a bake group's tier swap), and a landing a drawing of the
casters may lack (the caster state beside each row, which `CastersRead` keeps).
The same staging names each record's change with its selection boxes
(`SdfWorldTables.NoteMotion`), which the motion scopes and the cascades read.
One staged change therefore carries two views of itself, and each consumer
reads the view it shows:

- the motion scopes and the near, far and secondary cascades read every change,
  tier swaps and poses included;
- the distant map reads only caster changes, so a tier swap the view or the
  memory budget makes, an eviction and a moving body cost it nothing.

**How a consumer that skipped frames reads every change.** A row consumer
collects through its cursor, as above. A box consumer is attached to the door
for its whole life and accumulates what the door hands it until it draws: a
cascade entry's owed rectangles (`OwedRects`) are its record since its last
drawing, a whole redraw is a new endpoint that answers everything before it,
and what changes while a redraw is under way is owed to that redraw and becomes
owed when it lands. An entry no view reads keeps accumulating, so it owes on
its return what changed while it was idle. A change no box bounds (a caster
riding a slot, whose record holds the slot's pose, or a mesh the host cannot
box) owes the whole layer.

**The invariant.** No consumer misses a change to what it holds. For rows the
journal enforces it: a cursor never collects a window the ring cannot prove,
and anything unproven is the whole table. For boxes, the staging is the only
writer of a staged draw (`m_stagedDraws`) for a changed or removed row, and the
caster test sits beside that write, so every change that moves a held drawing's
casters passes the door. Where it stops: a static draw that rides a slot moves
with the slot without a staging (`SdfMeshDrawDifference.Slot`), so no caster
change is named for it, and the distant map does not follow that motion
([not yet known](#not-yet-known)).

## The edit door

An edit (an attachment, a stroke, an undo or a redo) is a mutation through the
authority's one install door (`WorldDocument.TryStageDocument`, then
`InstallRequest`). On the authority it is recorded once, as a journal entry,
and the parts of the document it changed (`WorldDocumentInputs.Changed`)
choose which compiled products are built again (`WorldDocument.PlanProducts`).
Clearance reads the material the edit adds (`WorldConstructionClearance`).

On a client the edit arrives as the delivered document. The emitters compose
the changed creation again, the bake builds again each group whose key the
change moved (how few that is for one stroke is unverified; the factorial below
reads it), and each draw whose mesh changed is a staged change through the box
door. So every
presentation consumer reads the edit through the one door: the motion scopes,
the cascades, and the distant map, which now redraws only the rectangles of
the changed groups instead of its whole layer. The indirect light reads it
through its own trace (below).

## What each system became

| System | Became | Why |
|---|---|---|
| Scene emitters' change lists (`MeshInstanceChanges`, `MeshDrawChanges`) | Readers and writers of the row journal | Already one mechanism (`GpuChangedRows`) |
| Scene emitters' revisions (`RevisionComponentCount`, `WriteRevision`) | Left out | They say a program must be composed again, which is the field-identity question |
| `SdfMovedTransforms` | Reader and writer of the row journal | Already one mechanism |
| `SdfWorldTables.NoteMotion` | The box door's selection view | Named once at the staging, read by scopes and cascades |
| `SdfWorldTables.StaticDrawRevision` | Deleted | The box door's caster view replaces it: the distant map owes the changed casters' rectangles rather than redrawing whole on a counter |
| `SdfMeshIrradiance.ChangedBoxes` | Left out, for now | It compares what the light traced, which holds a group's floor where the floor stands and leaves out meshes whose words do not stand (`TraceDraws`); the staged casters are another set. The diff runs beside a whole scene build on the worker, so it costs no more than the build it rides |
| `SdfProgram.Of`, `SharesField` | Left out | Identity, not change |
| `WorldDocumentInputs` | Left out, as the authority's edit door | Document parts, on the authority |
| `IRegionalContactField.TryDifference` | Left out | An exact answer on the authority, which the SDF field cannot yet give |

## Steps

1. **Built: the distant map follows caster changes.** The box door names each
   static caster change with its boxes (`SdfWorldShadows.CasterChanged`), and
   the distant entry takes owed rectangles as the other entries do, drawing
   static casters alone. `StaticDrawRevision` and the revision it put into each
   view's still signature are deleted; a view signs with what it reads of the
   shadow layers instead (`SdfWorldShadows.ContentRevisionOf`). Check: in the
   construction lab at a quality whose preset draws a distant map, a cut
   shows `static=` caster changes in `world.residency`'s `shadows` line, the
   distant entry's `rect-tri` counts rectangles and its `ended-static` stays
   still, and the shadow of the cut reads correctly from every side once
   settled.
2. **The light reads the box door.** Once the trace scene is built
   incrementally rather than whole, its changed boxes come from the staging's
   own view of what the light traces (a draw's `Trace`, and the standing of its
   words), named at the same door, and `ChangedBoxes` is deleted. Check: the
   `sdf.mesh-gi` scene line's `changed=` counts equal the diff's on the gallery
   route before the diff is removed.
3. **The edit's reach, one function on each side.** A pure function from a
   delivered edit to the boxes it reaches, which clearance, the light and the
   bake's dirty set call on their own data, narrows a relit or redrawn tile to
   the edit's padded box. It earns its place only with a second reader, so it
   is built with step 2 or with the dirty-page cache
   ([construction](construction.md), order step 5).
4. **The authority's install narrows.** An edit takes the full install today
   (`WorldInstallKind.Full`): the solid field is compiled again whole, which
   hands the population a new field and so rebuilds it and reconfigures input.
   A field built from its predecessor and the edit, and a population that keeps
   its bodies when only the field changed, end that. Navigation over a field
   then needs the exact difference above, proven by a law that compares a
   partial rebake with a whole bake after each edit of the lab's routes.

## Not yet known

- **What an edit costs, split by consumer.** The edit-cost factorial in the
  construction lab, before and after step 1, decides which step comes next.
- **Whether any emitter draws a static mesh riding a slot that moves.** Such a
  draw moves without a staging, so the box door names no change for it, and
  whether the light's scene key follows it is unread. If one exists, either it
  is made dynamic or its slot's motion is named at the door.

---

[Plans](README.md) · [System map](system-map.md) · [Construction](construction.md)
