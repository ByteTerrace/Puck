# Mesh irradiance

Start in `SdfMeshIrradiance` for probe windows and `SdfMeshProbeTrace` for trace semantics. `SdfMeshProbeGpuWork` submits GPU work. CPU tracing and relighting supply reference paths. Keep nearest-hit and any-hit traversal on the same hierarchy and preserve the enclosed-light facing rule across software and hardware ray queries.

A reader holds a claim on its scene or GPU export throughout the read. Keep the installed scene available until a replacement completes, including a refused or deferred upload. Reuse the scene's mesh planes through their hold rather than copying them. `puck mesh scene` exposes the tree and traversal diagnostics.

## What counts as a lighting change

`RefreshLighting` projects the inputs the relight actually reads into its capture. Add new inputs to that projection and apply the authored `SdfIndirectLightingGrid` so stationary inputs yield a stable version. A camera-only sky layer stays outside the lighting map. `SdfMeshIrradiance.OwesRelight` and `MeasurementPending` own update selection and convergence.

Every reader, the bounce included, treats a probe relit under an epoch before the volume's floor as unwritten, through one door (`sdfMeshIrradianceShown` on the GPU, `SdfMeshIrradiance.Current` on the CPU). The floor rises when the frame's settled latch refuses the label of what lit the volume (`SdfMeshIrradiance.Withdraw`); keep a new light input labelled, or a cut cannot withdraw it. The key word wraps the epoch to 20 bits, and the comparisons stay exact because every probe a reader reaches and the floor lie within one epoch era of 2^18 lighting jumps: `SdfMeshIrradiance.StartEra` is the one place an era begins, withdrawing the publication, laying the volume out afresh and raising a standing floor to the era's first epoch, and the device's first relight of the era clears the feedback table (`SdfMeshProbeGpuWork`'s cleared era). A new reader of the key word's epoch reads it within that bound or goes through the same door.

## Lighting-switch convergence checks

In a settled test view, hold geometry and camera, change one authored light, and read the relight age and pending work through `world.budget`. Hold a second still after convergence and compare its pixels with the settled starting frame. For a fast-changing light, check the age budget and geometry readiness in the same measurement window. Exposure meters the view image. Test with fixed exposure when isolating changes in irradiance. [Measurement](../../verification/SKILL.md#readings-and-measurement)
