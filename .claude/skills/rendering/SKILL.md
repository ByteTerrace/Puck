---
name: rendering
description: >-
  Use when modifying Puck's backend-neutral SDF renderer, HLSL shaders, render
  graphs, mesh baking, shadows, irradiance probes, glass, sky, temporal resolve,
  bloom, overlays, font atlases, or GPU profiling (Puck.SignedDistance,
  Puck.SdfVm, Puck.SdfVm.Model, Puck.Shaders, Puck.Shaders.Model, Puck.Overlays,
  Puck.Text). Do not use for Direct3D 12 or Vulkan backend code (use
  gpu-backends), authoring .puck creations (use sdf-authoring), or running and
  capturing live Worlds (use world-operator).
---

# Rendering

| Task | Start here |
|---|---|
| Field ISA, bounds, Lipschitz, fixed-point parity | `SdfOp`, `SdfFieldOps`, `SdfFieldShapes`, `SdfFieldFormulas`, `SdfFieldEvaluator`, and `mapCore` in `field/sdf-map.hlsli`. |
| Mesh baking, dual contouring, sparse residency | `SdfMeshPathBake`, `SdfDualContouring`, `SdfMeshStore`, `SdfMeshRegionArena`, and [Mesh baking](../../../docs/rendering/sdf/mesh-baking-and-residency.md). |
| Per-view passes, culling, resolve, sky, bloom | `SdfWorldPasses`, `SdfWorldPassRecorder`, `SdfWorldPipelines`, and `Assets/Shaders/Sdf/passes/` in `Puck.SdfVm`. [Frame rendering](../../../docs/rendering/sdf/frame-rendering.md) |
| Shadows, AO, probes, glass, exposure, cel/ink | `SdfMeshShadowCascades`, `SdfMeshIrradiance`, `SdfMeshProbeTrace`, `SdfGlassPool`, `SdfPhotometry`, and [Mesh GI](references/mesh-gi.md). |
| Retained program segments, seats, reconcile | `SdfCompositionFrameSource`, `SdfProgramSegments`, `SdfProgramDelta`, `WorldSceneEmitter`, `WorldCreationInstances`, and [Runtime contracts](references/runtime-contracts.md). |
| Draw records, look entries, staged tables | `SdfMeshRecord`, `SdfMeshDresser`, `SdfMeshRows`, `SdfWorldTables`, and `frame/sdf-mesh-records.hlsli`. |
| Render graphs, post packages, pass interfaces | `RenderGraphRuntime`, `RenderGraphCompiler`, `ShaderPipelineRenderNode`, `PostProcessPackage`, `ShaderFrameInterface`, and [Shader docs](../../../docs/reference/shaders.md). |
| Font atlases, surface text, screen overlays | `ManagedFontAtlasGenerator`, `SdfSurfaceTextLayout`, `OverlayFrameComposer`, `OverlayPackage`. |
| GPU cost, spikes, occupancy, reloads | `world.gpu-timing`, `world.counters`, `puck kernel-statistics`, and [GPU profiling](references/gpu-profiling.md). |

## Changing the instruction set

1. Edit `SdfFieldOps` / `SdfFieldShapes` and the shared formula in `SdfFieldFormulas` (`Puck.SignedDistance`).
2. Regenerate HLSL declarations from `SdfIsaHlsl`, `SdfRenderHlsl`, and `SdfKernelInterfaces` (`ShaderDeclarations`), then verify with `puck shaders generate --check`.
3. Wire every side in lockstep: lane contract (`SdfProgram.LaneContractOf`), fixed-point evaluator (`SdfFieldEvaluator`), conservative bounds (`SdfProgram.AnalyzeLipschitz`, `SdfBoundAlgebra`), and GPU interpreter (`mapCore`).
4. Preserve conservative step bounds and winning distance/material on every skipped or culled branch. See [Lipschitz and field correctness](../../../docs/rendering/sdf/lipschitz-and-field-correctness.md).

## Editing kernels

Build with `dotnet build src/Puck.SdfVm -c Release -nodeReuse:false`. Single-project builds on Windows emit DXIL only; pass `-p:PuckShaderSpirvEnabled=true` (or build the test suite/solution) when testing Vulkan.

- Iterate on kernel edits in a checkout World with `world.shaders.reload <tree>` and verify `world.shaders.status` does not read `unchanged` (raster stages like `SdfMeshRasterPass` are composition-owned and require a rebuilt host).
- Always include shared headers as `Shared/<name>.hlsli`, never `../`.
- Respect non-negotiable compiler/driver hazards: keep one `mapCore` call site with zero `[noinline]`, keep one unified walk loop, avoid signed `%` on negative values, index local arrays by constants only, guard fragment storage writes with `!IsHelperLane()`, use `and()`/`or()` (not `&&`/`||`) before groupshared barriers, keep every wave loop lane-uniform and bounded by `WaveGetLaneCount()`, avoid `WaveIsFirstLane()`/`WaveReadLaneFirst()` on keyed branches, and check loop weight via `puck shaders loop-weight <kernel>.dxil`. Read [Shader and driver hazards](references/shader-hazards.md) before modifying compute or fragment passes.

## Performance and cost

Measure the **entire frame** on an unbounded, steady view before optimizing one pass ([GPU profiling](references/gpu-profiling.md)):

- Compare wall cost (`world.gpu-timing` with `world.unbounded on`, `world.cadence off`, `world.render-scale auto off`) alongside deterministic counts (`world.counters gpu`, `puck counters compare`, `world.budget`, `world.residency`).
- Keep `views` off the interpreted shade fallback: `world.counters sdf.residency.shade` should show `interpreted.held == 0` in steady play while `SdfShadeKernels` builds replacements in the background.
- Keep compute kernels under **16 KB** of `groupshared` memory to avoid NVIDIA occupancy cliffs, and check `registers` / `waves` / `spilled` via `puck kernel-statistics` for RADV VGPR pressure.
- Never allocate GPU heap memory on the frame thread; retryable paths enter `GpuMemoryProvisioning.Defer()` and handle `GpuMemoryRefusedException.Deferred`.
- Pass `held-spike` and 10 ms+ stderr lines (`[sdf.pack] long`, `[sdf.bake] long`, `[sdf.dress] long`, `[sdf.capture] long`, `[sdf.gpu-work] long`, `host.frames`) pinpoint long host ticks without guessing.

## Deep-dive references

| Reference | Covers |
|---|---|
| [Shader and driver hazards](references/shader-hazards.md) | DXC, WARP quadratic JIT, NVIDIA Turing/Vulkan SPIR-V defects, wave/barrier invariants, and build/reload traps. |
| [Runtime contracts](references/runtime-contracts.md) | Render-graph image lifetime, `DeliveryLabel` disclosure/withdrawal latches, retained `SdfProgramSegments`, seats, and look records. |
| [Mesh irradiance](references/mesh-gi.md) | `SdfMeshIrradiance` eras, lighting/window motion classification, single `RecordPublish` door, and convergence checks. |
| [GPU profiling and spikes](references/gpu-profiling.md) | Unbounded test harness, `world.gpu-timing` / `world.residency` fields, long-frame logs, shader A/B reloads, and `puck kernel-statistics`. |

Full architecture docs: [SDF renderer](../../../docs/rendering/sdf/README.md), [Shader manifests and pipelines](../../../docs/reference/shaders.md), [Text and atlases](../../../docs/reference/text.md), [`Puck.SdfVm` README](../../../src/Puck.SdfVm/README.md), and [`Puck.SignedDistance` README](../../../src/Puck.SignedDistance/README.md).

## Route adjacent work

| Skill | Use when the task involves |
|---|---|
| [gpu-backends](../gpu-backends/SKILL.md) | Direct3D 12 / Vulkan substrate, Enhanced Barriers, arenas, swap chains, validation layers, or GPU fault forensics. |
| [sdf-authoring](../sdf-authoring/SKILL.md) | Authoring `.puck` creations, primitives, blends, paints, rigs, attachments, or bounded volumes. |
| [world-operator](../world-operator/SKILL.md) | Starting/attaching to Worlds, `puck_capture_frame`, `puck look`, `puck counters`, or running benchmarks. |
| [puck-world](../puck-world/SKILL.md) | World document schema, server tick, authority/disclosure, presentation feed, or probes. |
| [physics](../physics/SKILL.md) | Fixed-point contact fields sharing SDF geometry. |
| [platform](../platform/SKILL.md) | Native OS windows, display timing, desktop/camera capture. |
| [dotnet-performance](../dotnet-performance/SKILL.md) | Managed CPU allocations, SIMD, and cold-path tuning. |
