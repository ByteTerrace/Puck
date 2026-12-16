# Mesh irradiance

Start in `SdfMeshIrradiance` for probe windows and `SdfMeshProbeTrace` for trace semantics (`SdfMeshProbeGpuWork` for GPU submission, plus CPU reference paths). Keep nearest-hit and any-hit traversal on the same hierarchy and preserve the enclosed-light facing rule across hardware `RayQuery` and software BVH paths.

- Always hold a claim on the active scene/export during reads until replacements commit (including deferred or refused uploads), reusing mesh planes without copying.
- Use `puck bench scene` to inspect the acceleration tree and traversal diagnostics.

## What counts as a lighting change

- `RefreshLighting` projects only inputs read by relighting (and applies `SdfIndirectLightingGrid` snapping so stationary lighting keeps a stable version). Camera-only sky layers stay outside the lighting map.
- Sky radiance reads from the device's copied-back environment map (`SdfWorldTables.SkyReading`, never CPU sky rendering); while a newer copy is pending, the volume settles with `sky-reading-owed`. Read [Frame rendering](../../../../docs/rendering/sdf/frame-rendering.md#the-environment-map).
- `SdfMeshIrradiance.OwesRelight` owns update selection, and `Readiness` (`SdfMeshIrradiance.Readiness.cs`) is the single convergence verdict.
- **Lighting & window motion:** Continuous directionals, live sky updates (`SdfFrame.Clock` moving twice within the budget age target), or moving probe windows flag motion; local edits (lamps, materials, openings, exposure changes) trigger finite settling jumps. Exceeded deadlines report `moving-relight-behind` or `moving-geometry-behind:`.

## Eras, publication, and drains

- **Epoch floors & eras:** Readers ignore probes lit prior to the current epoch (`sdfMeshIrradianceShown` / `SdfMeshIrradiance.Current`). Label new light inputs so `SdfMeshIrradiance.Withdraw` can revoke undisclosed lighting cleanly. When starting an era (`SdfMeshIrradiance.StartEra`), advance the floor and retire old feedback tables via `SdfWorldTables.RetireBackgroundResource` (which signals `SdfWorldTables.RetirementOwesUpload` so `SdfWorldPasses.ReadsPrepared` flushes even if no view renders). Wrap retained camera probe caches in `SdfCameraSampleHold<T>` tagged with `SdfMeshIrradiance.CameraSampleReach`.
- **Single publication door:** Relight batches write only into staging buffers (`SdfMeshProbeGpuWork.Stages`). `SdfMeshIrradiance.Accept` chooses accepted rows on the host, and `SdfMeshProbeGpuWork.Publish` / `RecordPublish` is the sole writer into visible feedback, list, hit-cache, and light-mask tables (`EndPublication` drops invalid publications without clearing in place; count unaccepted listed rows via `NoteRefused`).
- **Lockstep drains:** Converged frames drain in window order (`CompareDrainOrder`) only when `DrainKey` (geometry, lighting version, windows, layout) moves or work is owed—camera movement inside steady bounds owes no full drain. Inspect `[sdf.mesh-gi] done` `owed-by` causes before guessing why relighting repeats.
- **Convergence checks:** With geometry and camera held, toggle one authored light under pinned exposure (`world.exposure pin`), read relight age in `world.budget`, hold a second until `settled`, and compare captures via [world-operator](../../world-operator/SKILL.md). See [Lighting and shading](../../../../docs/rendering/sdf/lighting-and-shading.md#the-mesh-paths-irradiance-volume).
