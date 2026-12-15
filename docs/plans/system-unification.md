# System unification work list

The remaining work covers residency-driven scatter streaming and labelled seed derivation. Keep the item numbers stable when removing completed sections. Delete this file when the last item lands.

## Settled

- **Shared inputs and independent decisions.** Presentation and simulation maintain separate contact fields. `MemoryAccount` governs memory admission and `SdfGpuWorkBudget` schedules GPU time. Authority interest is independent of client view demand. `SdfFarProduct` plans separately from `SdfMeshPathBake`. Water simulation bed lattices stay separate from drawn ground and height fields. Irradiance and shadow updates share static caster changes while keeping separate spatial indexes.
- **Swap-remove scatter seating holds.** `WorldScatterView.LayOut` and `SdfCompositionFrameSource.SeatCopies` reuse slot identities via swap-remove and `SdfMeshInstance` references, so dropping a copy does not restage later copies.

## What exists

- `SdfWorldTables` reports static caster changes to the irradiance trace scene and distant shadows. `GpuChangedRows` records draw motion ranges. `WorldSolidField` builds the whole field on `WorldInstallKind.Full`. Only the analytic `FixedStaticContactField` implements `IRegionalContactField.TryDifference`.
- `SdfProgram.Of`, `SdfProgram.SharesField`, `SdfProgram.Project` (`SdfFieldProjection`), lazy GPU packing (`SdfProgram.AppearanceSection`), and `WorldDocumentInputs` exist.
- `WorldFramePresenter` still feeds only boot-presentation host viewer positions via `NoteScatterViewers` to `WorldSceneEmitter` (`WorldSessionSceneEmitter` streams no scatter). `WorldScatterGenerator`, `Pcg3dLatticeNoise`, `ProgressiveBlueNoise`, `DigitalNetSampler`, `WorldFormPieces`, `FixedFlockSteering.IndexPhase`, and `worlds/standard/scatter.puck` derive seeds with separate constants (`Pcg3dLatticeNoise.NoiseSeedStreamZ` still exists). `SdfGpuWorkRate` now fits fixed overhead and per-unit costs for bake, probe and upload jobs. `WorldRenderSettings.DisplayHeightShare` sets nested quality and `SdfFrame.DisplayAreaShare` weighs the background budget.

## Shared demand and seeding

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

---

[Engine manual](../README.md) · [Bake and residency](bake-and-residency.md) · [Building in play](building-in-play.md)
