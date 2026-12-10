# Probe lighting: what the rebuilt scheduler still owes

The probe lighting system (`SdfMeshIrradiance`, its partial files and
`SdfMeshProbeGpuWork`) is the mesh path's indirect light. Its one priced work
list, one publication door and one readiness verdict are built, and
[the rendering decisions](../decisions/rendering.md#the-probe-volumes-work-list-publication-door-and-readiness)
describe them. This plan holds what is left: three checks read in a World, the
merges into the change record and the light grid, two bounds that are still
unbounded, the copies the device path still makes, and the reader defects a
review found.

## Checks owed in a World

The publication door, the live readiness, the priced list, emitter identity and
the lockstep drain stand; three of them owe a check read in a World:

2. **Readiness.** *Check:* with a day-driven light and a small relight grant
   (a quality table whose `indirectBudget` is small, since a device's table
   replaces the world's budget), the settled stamp first turns partial at the
   first stale probe's deadline (`debt-due=` reaching zero in `world.budget`),
   not at the next listing.
3. **The priced list.** *Check:* after a local scene edit, the trace counter
   rises only by the cells the edit's boxes reach.
4. **Emitter identity.** *Check:* in the light lab's night room, a material
   edited from no emission to emission lights a nearby surface on the edit
   alone (`world.probe` at the receiver), with `sdf.mesh-gi.traced` unchanged.

## Steps

Each step deletes what it replaces and builds the projects it changes.

6. **The light reads the change record** (with the incremental trace scene).
   The change tree (`ChangedBoxes`, `m_changes`) answers what a scene change
   reached, a duplicate of the change record's box door; it is read from that
   door once the trace scene builds incrementally
   ([change record](change-record.md#steps), step 1). The reservation's trace
   roster still comes from its own cursor (`TraceEstimate`) until the
   incremental trace scene gives one roster.
8. **The light grid answers which lights reach a probe.** `SdfLightGrid` bins
   the frame's shaded lights (`m_shadedLights`) by range into a world-space grid,
   with dynamic-slot and unbounded lights in a global prefix. Lighting's
   candidates are its capture's traced lights, tested by `VisibilityReach` plus
   a receiver reach (`ReachesProbeReceivers`); face lights' reach comes from the
   face packer. The query needs three things before it can replace the scans
   (`LightTablesOf`, `SelectProbeLights`, `Lighting.Capture`'s walk, the hit
   shading's walk):
   - a host box query on the grid (global prefix, then the cells the box meets,
     each light once by `IsFirstVisit`);
   - a proof that a light's binned extent covers its `VisibilityReach`, or a
     separate grid of the capture's lights binned by that reach;
   - emitting patches and openings entered at their range.

   The device half (the hit shading's walk in `sdfProbeShade`) reads the same
   grid as the views do.
9. **Retired storage is bounded.** Reader epochs retire tables and blocks with
   no byte limit or backpressure. The reader epochs refuse a retirement past a
   byte limit, and the cache writes it would back wait, as a missing table does.
10. **The frame thread is bounded by a figure.** The scene snapshot
    (`StartSceneBuild` copying every static row under the gate) and the lighting
    capture are bounded by content today. Step 6's incremental trace scene keeps
    the snapshot as the row journal changes, so a build copies only the rows that
    changed. That bounds the snapshot by the journal's run limit
    (`GpuRegion.MaxCopyRuns`). The capture is bounded by `MostLights` a level
    once step 8 reads candidates from the grid.

Steps 6 and 8 merge this system into others. Each needs the other system's
owner to agree its query, so each is built when its owner's area is ready.

## Other open work

- **A publish step the device refuses room for is unbounded.** The service
  hands the step back and offers it again each deferral interval with no
  expiry, and the worker waits for it as it leaves a listing
  (`FinishPublishing`). A refusal that persists should end the publication
  (`LosePublication`) after a bound. That changes memory admission, which
  [bake memory](bake-memory.md)'s pool now owns.
- **The publish step's cost is unmeasured:** its GPU time, and the delay of one
  service take between a batch's answer being read and its light being shown.
- **The device path duplicates memory and copies.** A CPU copy of the feedback
  region as large as the volume (`trace-feedback-shadow-bytes`); `Record` reads
  back every result word, `SdfMeshProbeRelight.ResultWords` (12 MiB a full
  batch), though the host reads only each row's light list and moved flag; a
  relight that traces nothing stages and publishes its record's surface map
  though it only copies it from the published record (`sdf-probe-cache`), which
  a publish step of the lit words alone would halve; and with ray queries the
  device holds both the acceleration structures and the software walk's scene
  (about a gigabyte): keep one, after a device law judges their hits against
  each other.

## Open defects

A cross-family review found these reader defects in the source.

- `[medium]` Held camera and medium light outlive their publication: a camera
  sample read under an ended publication no longer answers, but
  `CameraSampleReach` does not move, so `SdfCameraSampleHold` and
  `SdfVolumeLight` keep what they derived from it until a new sample lands.
- `[medium]` On the host path a camera sample (`TrySampleCamera`) and
  `LightVisibility` read cache entries `AcceptRows` changed before
  `StoreLanded` shows their generation.
- `[medium]` The readers-filled certificate (`m_readersFilled`) does not count
  a bounded medium's sample point: a medium whose centre stands just outside the
  views' support can have its cage's corners left unwritten while the camera
  sample gathers them.
- `[low]` A camera answer of several origins is enqueued part by part, so a
  publish step can fall between its parts and the answer mix two generations.

## The readings that decide it

- The audit's two lab checks (steps 2 and 4) on the light lab.
- The gallery exhibits probe lighting reaches, read as their plaques say: the
  flaw's tube lights on each storey, the lamps and the emissive marquees (the
  nave's sunlit bounce reads as its plaque says).
- On the debug world's benchmark route:
  - frame time, with `sdf.mesh-gi.gpu-*-nanoseconds`;
  - `sdf.mesh-gi.traced` and `relit`;
  - the readiness verdict per chapter.

---

[Plans](README.md) · [Illumination](illumination.md) · [System map](system-map.md) · [Change record](change-record.md)
