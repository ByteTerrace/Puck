# System unification work list

This finite work list consolidates the remaining unbuilt unification work for incremental change propagation, residency-driven scatter streaming, single labelled seed derivation, unified GPU work-rate estimation, and `DisplayShare` naming disambiguation. Items are ordered for landing within two streams with explicit cross-stream dependencies by item number. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands. A threshold marked *(proposed)* is an agent's estimate the owner has not confirmed: an agent working its item asks the owner to confirm or change it before treating it as the bar.

## Settled

- **One home answers each shared question; separate domains stay apart.** Presentation and simulation never merge contact fields (`WorldSolidField`, `WorldPlacementStamp`, `WorldPresentationField`, `WorldColliderSet`); memory admission (`MemoryAccount`) and frame GPU time (`SdfGpuWorkBudget`) stay separate schedulers; authority interest never reads client view demand; `SdfFarProduct` plans apart from `SdfMeshPathBake`; water simulation bed lattices stay apart from drawn ground and height fields; and irradiance trace scenes stay apart from staged shadow casters until trace scenes build incrementally.
- **Swap-remove scatter seating holds.** `WorldScatterView.LayOut` and `SdfCompositionFrameSource.SeatCopies` reuse slot identities via swap-remove and `SdfMeshInstance` references, so dropping a copy does not restage later copies.

## What exists

- `GpuChangedRows`, `SdfWorldTables.StaticCasterChanged`, and `SdfWorldTables.NoteMotion` drive draw motion scopes and distant-shadow dirty rectangles, while `SdfMeshIrradiance` still diffs static draw multisets; `WorldSolidField` builds whole on `WorldInstallKind.Full` (`IRegionalContactField.TryDifference` exists only on analytic `FixedStaticContactField`).
- `SdfProgram.Of`, `SdfProgram.SharesField`, `SdfProgram.Project` (`SdfFieldProjection`), lazy GPU packing (`SdfProgram.AppearanceSection`), and `WorldDocumentInputs` exist.
- `WorldFramePresenter` still feeds only boot-presentation host viewer positions via `NoteScatterViewers` to `WorldSceneEmitter` (`WorldSessionSceneEmitter` streams no scatter). `WorldScatterGenerator`, `Pcg3dLatticeNoise`, `ProgressiveBlueNoise`, `DigitalNetSampler`, `WorldFormPieces`, `FixedFlockSteering.IndexPhase`, and `worlds/standard/scatter.puck` derive seeds with separate constants (`Pcg3dLatticeNoise.NoiseSeedStreamZ` still exists). `SdfMeshBakeGpuWork` and probe Publish/Relight/Select/CameraSample jobs use `RobustDecayedRegression` via `SdfGpuWorkRate`, while probe Trace/RecordRead/Structures and uploads (`SdfGpuWork.UploadCopyBytesPerSecond`) still use fixed constants. `WorldRenderSettings.DisplayShare` names height share while `SdfFrame.DisplayShare` names pixel area share.

## Stream 1: Incremental change propagation

### 1. Irradiance trace scene reads `SdfWorldTables` changed boxes
- **Delivers:** `SdfMeshIrradiance` builds its trace scene incrementally and reads changed static-caster boxes from `SdfWorldTables`, deleting `SdfMeshIrradiance.ChangedBoxes`.
- **Done when:** On the RTX 4070 over the gallery benchmark route before removing the diff, `sdf.mesh-gi` changed box counts match the multiset diff identically, then `ChangedBoxes` is removed with 0 GI regression across wall-removal and moving-draw stills.
- **Touches:** `SdfMeshIrradiance`, `SdfWorldTables`, `SdfMeshIrradianceScene`.
- **After:** bake-and-residency 24.

### 2. Shared pure edit-reach box function across authority and presentation
- **Delivers:** One pure function computes the padded bounding box affected by a delivered edit, called independently by clearance, irradiance, dirty-page caches, and authority contact without sharing mutable state.
- **Done when:** Laws verify that edit-reach boxes enclose every voxel and surface changed between pre-edit and post-edit `SdfProgram` snapshots across hard cuts, fills, and placement moves.
- **Touches:** `src/Puck.SignedDistance/`, `WorldSolidField`, `SdfMeshIrradiance`, `WorldPresentationField`.
- **After:** 1.

### 3. Narrowed authority solid-field install and field-backed `IRegionalContactField.TryDifference`
- **Delivers:** Authority edits produce an incremental `WorldSolidField` update over the affected region instead of `WorldInstallKind.Full`, keeping existing `WorldPopulation` bodies and `WorldInputRuntime` configuration intact while `WorldSolidField` / `FixedFieldContactSolver` implements `IRegionalContactField.TryDifference` for localized navigation rebakes.
- **Done when:** Laws compare a partial navigation/contact rebake against a full rebuild across every construction-lab edit route with bit-identical contact answers and 0 population or input-runtime rebuilds on field-only edits.
- **Touches:** `WorldDocument`, `WorldSolidField`, `WorldPopulation`, `WorldInputRuntime`, `FixedFieldContactSolver`, `IRegionalContactField`, `NavigationRuntime`.
- **After:** 2.

## Stream 2: Shared demand, seeding, and cost fits

### 4. Scatter streams around residency demand points
- **Delivers:** Scatter streaming reads mapped viewer points from the residency demand (`SdfMeshDemand.Display`) through whichever scene emitter draws a world, fixing the confirmed defect where session-scene portals and screens draw no scatter and deleting `WorldFramePresenter`'s separate scatter viewer list (`NoteScatterViewers`).
- **Done when:** Captures through a session window onto a scattered world draw streamed foliage/rock scatter identically to a direct seat view, and laws verify `UpdateScatter` tracks `SdfMeshDemand.Display` observers with `NoteScatterViewers` deleted.
- **Touches:** `WorldScatterView`, `WorldRigidAssets`, `WorldSceneEmitter`, `WorldSessionSceneEmitter`, `WorldFramePresenter`, `SdfMeshDemand`.
- **After:** none.

### 5. Single labelled seed-derivation step in `Puck.Maths`
- **Delivers:** A stateless labelled seed-derivation helper joins `InvertibleBitMix` in `Puck.Maths` alongside a generated HLSL twin and `.puck` op for `scatterRandom`; `WorldScatterGenerator`, `Pcg3dLatticeNoise`, `ProgressiveBlueNoise`, `DigitalNetSampler`, `WorldFormPieces`, and `FixedFlockSteering` consume it while deleting the ad-hoc `0x11111111..0x55555555` constants, `WorldScatterGenerator`'s duplicate `scatter.Seed` XOR fold, and `Pcg3dLatticeNoise.NoiseSeedStreamZ` (re-recording affected replay hashes).
- **Done when:** Collision and determinism laws pass for the derive primitive across C# and HLSL, affected world replay hashes are updated and reproducible under `puck test --reproduce`, and zero duplicate derivation constants remain.
- **Touches:** `InvertibleBitMix`, `Pcg3dLatticeNoise`, `ProgressiveBlueNoise`, `DigitalNetSampler`, `WorldScatterGenerator`, `WorldFormPieces`, `FixedFlockSteering`, `worlds/standard/scatter.puck`.
- **After:** none.

### 6. Unified GPU cost fits on `SdfGpuWorkRate` and unambiguous `DisplayShare` names
- **Delivers:** Probe Trace/RecordRead/Structures and mesh/buffer uploads (`SdfWorldTables`) observe `GpuSeconds` through `SdfGpuWorkRate` (`RobustDecayedRegression` with fixed per-job intercept) removing `SdfGpuWork.UploadCopyBytesPerSecond`, and the confirmed naming conflict between height share (`WorldRenderSettings.DisplayShare`) and pixel area share (`SdfFrame.DisplayShare`) is resolved into distinct unambiguous names.
- **Done when:** Upload and probe estimators converge below 2x median estimate error on `world.residency` during cold gallery runs on the RTX 4070, `UploadCopyBytesPerSecond` is deleted, and `WorldRenderSettings` / `SdfFrame` compile and test cleanly with matching height/area terminology.
- **Touches:** `SdfGpuWorkRate`, `SdfMeshProbeGpuWork`, `SdfGpuWork`, `SdfWorldTables`, `WorldRenderSettings`, `SdfFrame`, `WorldFramePresenter`.
- **After:** bake-and-residency 15.

---

[Engine manual](../README.md) · [Bake and residency](bake-and-residency.md) · [Building in play](building-in-play.md)
