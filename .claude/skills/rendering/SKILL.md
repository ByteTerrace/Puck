---
name: rendering
description: "Maps Puck's SDF renderer, HLSL dispatches, SdfOp, mesh bake, shadows, probe lighting, GPU residency, shader reload, frame captures, and GPU cost on Direct3D 12 and Vulkan."
---

# Rendering

| Task | Start here |
|---|---|
| Change a field operation or its bounds | `SdfOp`, the catalogues and `SdfFieldFormulas` in SignedDistance. Trace the fixed-point reader through `SdfFieldEvaluator` and the GPU reader through `mapCore` in `field/sdf-map.hlsli`. |
| Change contouring, bake identity or mesh storage | `SdfMeshPathBake`, `SdfDualContouring`, `SdfMeshStore` and `SdfMeshRegionArena`. [Sampled fields](../../../docs/rendering/sdf/handbook/sampled-fields.md) |
| Change a frame pass or its resources | `SdfWorldPasses`, `SdfWorldPassRecorder`, `SdfWorldPipelines` and `Assets/Shaders/Sdf/passes` in `Puck.SdfVm`. [Frame rendering](../../../docs/rendering/sdf/handbook/frame-rendering.md) |
| Change instances, streaming or work admission | `WorldSceneEmitter` and `WorldPlacementStamper` in Client. Follow `SdfWorldTables`, `SdfWorldResidency`, `SdfMeshRegionStore` and `SdfGpuWork` on the GPU side. |
| Change a render graph or authored shader | `RenderGraphRuntime` in Shaders and `SdfShadeProgram` in SignedDistance. [Runtime contracts](references/runtime-contracts.md) |
| Change irradiance, exposure or probes | `SdfMeshIrradiance`, `SdfMeshProbeTrace` and the views shaders. [Mesh irradiance](references/mesh-gi.md) |

## Changing the instruction set

Edit the catalogue and shared formula. Derive dispatch and layout from the C# definitions in `SdfIsaHlsl`, `SdfRenderHlsl` and `SdfKernelInterfaces`. Verify the generated declarations with `puck shaders generate --check`. Follow a shape through operand packing, the fixed-point evaluator, the GPU bake and conservative bounds. A marching optimization must preserve the step bound, and a rejected branch must preserve the winning distance and material. [Field correctness](../../../docs/rendering/sdf/reference/lipschitz-and-field-correctness.md)

## Which dispatch owns the code

Resolve the dispatch in `SdfWorldPasses` before editing an include. Mesh visibility, surface reconstruction, ambient occlusion, view shading and resolve have separate dispatches. Inspect both the writer and reader of an intermediate image. Shadow cascades, retained updates and the distant map each have a separate producer. [Lighting and shadows](../../../docs/rendering/sdf/reference/shading-ao-shadows.md)

## The world's shadows

Follow shadow anchors, retained refresh and cascade planning in `SdfWorldPasses` before changing a shadow reader. Inspect the planned cascade and updates with `world.budget` and a pass capture. [Shadows](../../../docs/rendering/sdf/reference/shading-ao-shadows.md)

## Editing kernels

Use `world.shaders.reload` for kernel edits against a checkout World. Check live shader status after reload. Host layout, generated interfaces and pipeline registration changes require a rebuilt World. Keep bindings and access transitions on the existing generated interface and recorder paths. Review both backend paths for barriers, buffer ranges and resource lifetime.

## Performance and cost

Use `world.gpu-timing`, `world.budget`, `world.residency`, and `host.memory owners` to find the work and charge. Use `world.counters` to compare the amount of work submitted at matching endpoints. Use driver-native statistics for registers and spills. Occupancy is a capacity measure. Compare dispatch time and work on the target device before changing a register budget or workgroup shape. For bake diagnosis, use `puck mesh audit` and a private cache to reproduce a cold run. [GPU measurement](../../../docs/rendering/sdf/handbook/performance.md)

For PIX or RenderDoc, select the capture tool before device creation and use `gpu.capture <path>`. Use a presented frame sequence for temporal defects and a settled capture for still comparisons. Name pass, view and resource in the lead's run request. [Verification](../verification/SKILL.md#readings-and-measurement)

## Route adjacent work

| Skill | For |
|---|---|
| [sdf-authoring](../sdf-authoring/SKILL.md) | Creation geometry, blending, materials and rigs. |
| [puck-world](../puck-world/SKILL.md) | Scene inputs and World attachment. |
| [physics](../physics/SKILL.md) | Contact against authored fields. |
| [platform](../platform/SKILL.md) | Window, display and external capture seams. |
| [dotnet-performance](../dotnet-performance/SKILL.md) | CPU hot paths. |
| [verification](../verification/SKILL.md) | GPU leases, captures and verdicts. |
