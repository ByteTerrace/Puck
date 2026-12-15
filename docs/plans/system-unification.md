# System unification work list

This finite work list consolidates the remaining unbuilt unification work for residency-driven scatter streaming, single labelled seed derivation, unified GPU work-rate estimation, and `DisplayShare` naming disambiguation. Dependencies refer to the numbers assigned to each item. An item's number is its name: a landed item's section goes, and the rest keep theirs. Delete this file when the last item lands. A threshold marked *(proposed)* is an agent's estimate the owner has not confirmed: an agent working its item asks the owner to confirm or change it before treating it as the bar.

## Settled

- **Shared inputs and independent decisions.** Presentation and simulation maintain separate contact fields. `MemoryAccount` governs memory admission and `SdfGpuWorkBudget` schedules GPU time. Authority interest is independent of client view demand. `SdfFarProduct` plans separately from `SdfMeshPathBake`. Water simulation bed lattices stay separate from drawn ground and height fields. Irradiance and shadow updates share static caster changes while keeping separate spatial indexes.
- **Swap-remove scatter seating holds.** `WorldScatterView.LayOut` and `SdfCompositionFrameSource.SeatCopies` reuse slot identities via swap-remove and `SdfMeshInstance` references, so dropping a copy does not restage later copies.

## What exists

- `SdfWorldTables` reports static caster changes to the irradiance trace scene and distant shadows. `GpuChangedRows` records draw motion ranges. `WorldSolidField` builds the whole field on `WorldInstallKind.Full`. Only the analytic `FixedStaticContactField` implements `IRegionalContactField.TryDifference`.
- `SdfProgram.Of`, `SdfProgram.SharesField`, `SdfProgram.Project` (`SdfFieldProjection`), lazy GPU packing (`SdfProgram.AppearanceSection`), and `WorldDocumentInputs` exist.
- `WorldFramePresenter` still feeds only boot-presentation host viewer positions via `NoteScatterViewers` to `WorldSceneEmitter` (`WorldSessionSceneEmitter` streams no scatter). `WorldScatterGenerator`, `Pcg3dLatticeNoise`, `ProgressiveBlueNoise`, `DigitalNetSampler`, `WorldFormPieces`, `FixedFlockSteering.IndexPhase`, and `worlds/standard/scatter.puck` derive seeds with separate constants (`Pcg3dLatticeNoise.NoiseSeedStreamZ` still exists). `SdfMeshBakeGpuWork` and probe Publish/Relight/Select/CameraSample jobs use `RobustDecayedRegression` via `SdfGpuWorkRate`, while probe Trace/RecordRead/Structures and uploads (`SdfGpuWork.UploadCopyBytesPerSecond`) still use fixed constants. `WorldRenderSettings.DisplayShare` names height share while `SdfFrame.DisplayShare` names pixel area share.

## Shared demand, seeding, and cost fits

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
- **After:** none.

---

[Engine manual](../README.md) · [Bake and residency](bake-and-residency.md) · [Building in play](building-in-play.md)
