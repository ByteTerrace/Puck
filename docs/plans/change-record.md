# The change record

The change record is the one answer to "what changed since my endpoint": rows
through the journal (`GpuChangedRows`) and boxes through the residency's
staging (`SdfWorldTables.StaticCasterChanged`, `SdfWorldTables.NoteMotion`).
Its design, its invariant and what each system the
[system map](system-map.md#what-changed) listed became are recorded in
[the rendering decision](../decisions/rendering.md#one-change-record-answers-what-changed-since-an-endpoint).
This plan holds what remains. Construction's edits enter through the same
doors ([construction](construction.md), order step 3).

## Steps

How the distant map reads the box door is
[frame rendering's](../rendering/sdf/handbook/frame-rendering.md#the-distant-shadow-map).

1. **The light reads the box door.** Once the trace scene is built
   incrementally rather than whole, its changed boxes come from the staging's
   own view of what the light traces (a draw's `Trace`, and the standing of its
   words), named at the same door, and `SdfMeshIrradiance.ChangedBoxes` is
   deleted. Check: the `sdf.mesh-gi` scene line's `changed=` counts equal the
   diff's on the gallery route before the diff is removed.
2. **The edit's reach, one function on each side.** A pure function from a
   delivered edit to the boxes it reaches, which clearance, the light and the
   bake's dirty set call on their own data, narrows a relit or redrawn tile to
   the edit's padded box. It earns its place only with a second reader, so it
   is built with step 1 or with the dirty-page cache
   ([construction](construction.md), order step 5).
3. **The authority's install narrows.** An edit takes the full install
   (`WorldInstallKind.Full`): the solid field is compiled again whole, which
   hands the population a new field and so rebuilds it and reconfigures input.
   A field built from its predecessor and the edit, and a population that keeps
   its bodies when only the field changed, end that. Navigation over a field
   then needs the exact difference `IRegionalContactField.TryDifference`
   answers for the analytic field, proven by a law that compares a partial
   rebake with a whole bake after each edit of the lab's routes.

## Not yet known

- **What an edit costs, split by consumer.** The edit-cost factorial in the
  construction lab, before and after the distant map read the box door,
  decides which step comes next.
- **How many groups and casters one edit changes.** How few groups the bake
  builds again for one stroke, and whether a stroke or an attachment changes
  only the edited creation's copies or also gives other copies a new mesh (a
  rebuilt bake product of unchanged content), is read from the `static=`
  changes per edit in the construction lab, not from the code.

---

[Plans](README.md) · [System map](system-map.md) · [Construction](construction.md)
