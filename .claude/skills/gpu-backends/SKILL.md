---
name: gpu-backends
description: >-
  Use when modifying Puck's Direct3D 12 or Vulkan GPU backends, presentation
  compositors, swap chains, GPU memory arenas, sparse virtual buffers, barriers,
  pipeline caches, ray-query acceleration structures, validation layers,
  cross-device D3D12/Vulkan surface sharing, or GPU crash forensics
  (Puck.DirectX, Puck.DirectX.Presentation, Puck.Vulkan,
  Puck.Vulkan.Presentation, GPU contracts in Puck.Abstractions). Do not use for
  SDF passes or HLSL kernels (use rendering) or OS windowing and desktop/camera
  capture (use platform).
---

# GPU backends

| Task | Start here |
|---|---|
| Backend-neutral GPU contracts, object naming, memory profile | `IGpuDeviceContext`, `IGpuRecorder`, `IGpuBindings`, `IGpuMappedBuffer`, `IGpuAccelerationStructures`, `ISurfacePresenter`, `GpuObjectName`, `GpuMemoryProfile`, `GpuResidency`, and `GpuPipelineCacheFile` in `Puck.Abstractions`. |
| Direct3D 12 runtime, WARP, Enhanced Barriers, arenas, DRED | `DirectXDeviceContext`, `DirectXBarriers`, `DirectXHeapArena`, `DirectXShaderVisibleHeaps`, `DirectXPipelineLibrary`, `DirectXSurfacePresenter`, and [Direct3D 12 contracts](references/directx-contracts.md). |
| Vulkan loader, command tables, arenas, swapchain, validation, faults | `VulkanRenderer`, `VulkanLogicalDevice`, `VulkanMemoryArena`, `VulkanGpuRecorder`, `VulkanFramePresenter`, and [Vulkan contracts](references/vulkan-contracts.md). |
| Cross-device D3D11/D3D12/Vulkan texture & fence sharing | `DirectXGpuSurfaceExportProvider`, `DirectXGpuSurfaceExportFactory`, `VulkanGpuSurfaceTransferFactory`, `VulkanSharedFence`. |
| PIX / RenderDoc capture hooks & object naming | `PixGpuCaptureTool`, `RenderDocCaptureTool`, `DirectXGpuObjectNaming`, `VulkanGpuObjectNaming`. |

## Cross-backend invariants

- **Strict backend quarantine (`PUCKARCH002`):** Native COM and Vulkan types stay inside `Puck.DirectX`, `Puck.Vulkan`, and their `*.Presentation` projects; shared callers use `Puck.Abstractions` contracts alone (`puck architecture --check`).
- **Thread-safe device teardown (`ReleaseGate`):** Every off-pump creation, buffer write, sparse map, or descriptor write must hold the device through `GpuCreationDoor`, `DirectXDeviceContext.HoldDevice()`, or `IVulkanDeviceContext.HoldDevice()` so `Recreate` / `Dispose` drains active workers without access violations.
- **No frame-thread heap stalls:** Frame-thread resource paths that can retry next frame enter `GpuMemoryProvisioning.Defer()`, defer native `CreateHeap` / `vkAllocateMemory` onto `"puck-gpu-memory"`, and handle `GpuMemoryRefusedException.Deferred`.
- **Queue doors:** Accessing `DirectXDeviceContext.CommandQueueHandle` or `VulkanLogicalDevice.GraphicsQueue` / `PresentQueue` automatically flushes open submission batches and pending sparse bindings so presents and drains respect submission order.
- **Profile-driven memory policy:** Never branch on GPU vendor/model strings—branch on `GpuMemoryProfile` through `GpuResidency.Select` and implement portable fallbacks for `--withhold-gpu` (`ray-query`, `mapped-buffers`).
- **No wall-clock fence timeouts:** Wait indefinitely in slices via `GpuFenceWait.Until` so WARP and GPU validation never falsely trigger timeout loss; disposal paths use `Drain` semantics where a removed device counts as drained.

## Verify

```text
dotnet test tests/Puck.DirectX.Tests/Puck.DirectX.Tests.csproj -c Release
dotnet test tests/Puck.Vulkan.Tests/Puck.Vulkan.Tests.csproj -c Release
```

For live hardware checks, launch `Puck.World` (via `world-operator`) with `--debug-layers basic` (or `full` for deep hunting), test fallback paths with `--withhold-gpu ray-query,mapped-buffers`, inspect `world.counters` (`gpu.queue`, `memory.directx`, `memory.vulkan`, `pipeline-cache.*`, `procedures.vulkan`), and capture with `--capture-tool pix` (Direct3D 12) or `renderdoc` (Direct3D 12 or Vulkan).

## References and routing

- Deep-dive checklists: [Direct3D 12 contracts](references/directx-contracts.md) and [Vulkan contracts](references/vulkan-contracts.md).
- Architecture manuals: [Direct3D 12 backend](../../../docs/rendering/directx.md), [Vulkan backend](../../../docs/rendering/vulkan.md), [Seam abstractions](../../../docs/reference/abstractions.md), and [Rendering overview](../../../docs/rendering/README.md).

| Skill | Use when the task involves |
|---|---|
| [rendering](../rendering/SKILL.md) | SDF passes, HLSL kernels, render graphs, mesh baking, and GPU counters. |
| [platform](../platform/SKILL.md) | Native Win32/Wayland/XCB window creation and OS capture feeds. |
| [world-operator](../world-operator/SKILL.md) | Booting Worlds with `--debug-layers`, `--capture-tool`, or `--withhold-gpu`. |
| [tooling](../tooling/SKILL.md) | Architecture gate (`PUCKARCH002`), builds, and packaging. |
