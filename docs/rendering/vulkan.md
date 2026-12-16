# Vulkan backend

Vulkan is Puck's cross-platform GPU backend, driving Windows, Linux, and any other platform with a Vulkan 1.3 loader. Together with the [Direct3D 12 backend](directx.md), it implements the neutral GPU contracts in `Puck.Abstractions` so worlds, shaders, and the SDF renderer run identically across operating systems without depending on Vulkan-specific types.

Where `Puck.DirectX` leans on CsWin32 to generate COM bindings, `Puck.Vulkan` takes a deliberate "from scratch" philosophy: **no binding generator, no third-party Vulkan wrapper, and no hard dependency on `Puck.Platform`**. Every Vulkan structure is hand-mirrored against `vulkan_core.h`, every function pointer is resolved dynamically into compact command tables, and every subsystem sits behind a small C# interface so the renderer can be tested without touching a physical driver.

This guide explains how `Puck.Vulkan` and `Puck.Vulkan.Presentation` work from the native loader all the way up to swap-chain presentation, sparse virtual memory, ray queries, and GPU fault forensics.

## Architecture at a glance

Puck divides its Vulkan implementation across two projects that mirror the Direct3D 12 split:

- **`Puck.Vulkan`** (`ByteTerrace.Puck.Vulkan`) is the low-level GPU substrate. It resolves the platform Vulkan loader, mirrors native structs, manages device memory arenas, sparse buffers, descriptor pools, render passes, pipelines, ray-tracing acceleration structures, timestamps, and queue submission. It carries **no windowing** (native window handles arrive as `NativeSurfaceBinding` and `NativeDisplayKind` from `Puck.Abstractions`) and **no shader compilation** (compiled SPIR-V arrives as `ShaderStageInfo` from `Puck.Shaders`). Unmanaged marshalling memory comes through an injected `IAllocator`, keeping `Puck.Vulkan` completely independent of `Puck.Platform`.
- **`Puck.Vulkan.Presentation`** connects that substrate to a host window or headless runner. It owns `VulkanRenderer` (the backend's `IGpuDeviceContext`), `VulkanHeadlessDevice`, `SurfaceCompositor`, `VulkanSurfacePresenter`, command-buffer recording for the swap chain, and dependency-injection registration (`AddVulkanPresenter`). Like its Direct3D 12 counterpart, it carries no shaders of its own—it leases `Puck.Shaders`'s precompiled `SurfaceEncoder` from `GpuPassPipelineCache`.

```mermaid
flowchart TD
    Host["Puck.Launcher / Puck.Cli.Worlds"]
    Abstractions["Puck.Abstractions (neutral GPU contracts)"]
    Shaders["Puck.Shaders (SPIR-V, SurfaceEncoder)"]
    Pres["Puck.Vulkan.Presentation (renderer, presenter)"]
    Substrate["Puck.Vulkan (loader, arenas, VulkanGpu*)"]
    Loader["Native Vulkan loader (vulkan-1 / libvulkan)"]

    Host --> Abstractions
    Host --> Pres
    Pres --> Abstractions
    Pres --> Shaders
    Pres --> Substrate
    Substrate --> Abstractions
    Substrate --> Shaders
    Substrate --> Loader
```

| Property | `Puck.Vulkan` | `Puck.Vulkan.Presentation` |
|---|---|---|
| **Target framework** | `net11.0` (`x64`, `AllowUnsafeBlocks`, `IsAotCompatible`) | `net11.0` (`x64`, `AllowUnsafeBlocks`, `IsAotCompatible`) |
| **Project references** | `Puck.Abstractions`, `Puck.Shaders` | `Puck.Assets`, `Puck.Hosting`, `Puck.Shaders`, `Puck.Vulkan` |
| **Platform dependency** | None (uses injected `IAllocator`) | None directly (`Puck.Hosting` provides host wiring) |

### The six-layer structure of `Puck.Vulkan`

Think of `Puck.Vulkan` as a six-layer stack—raw C-compatible data at the bottom, owning handles and factories at the top—plus the backend-neutral `VulkanGpu*` adapters sitting at the project root:

| Folder | Namespace | Prefix | Responsibility |
|---|---|---|---|
| `Bindings/` | `Puck.Vulkan.Bindings` | `Vk*` | 121 blittable, ABI-faithful mirrors of `vulkan_core.h` structs and enums (`VkResult`, `VkImageCreateInfo`, `VkPhysicalDeviceType`, …). |
| `Messages/` | `Puck.Vulkan.Messages` | `Vulkan*` | Immutable `readonly record struct` parameter and result bundles (`Vulkan*Request`, `Vulkan*Result`, `VulkanBufferHandles`, barrier structs). |
| `Interfaces/` | `Puck.Vulkan.Interfaces` | `IVulkan*` | Dependency-injection and mocking seams (`IVulkan*Api`, `IVulkan*Factory`, `IVulkanDeviceContext`, `IVulkanFramePresenter`). |
| `Apis/` | `Puck.Vulkan` (and `Puck.Vulkan.Apis` for `VulkanSwapchainSupportApi`) | `VulkanNative*Api` | Thin wrappers invoking `vk*` function pointers through command tables, grouped by concern. |
| `Factories/` | `Puck.Vulkan.Factories` | `Vulkan*Factory` | Orchestrate one or more APIs to turn typed request messages into owning `Interop` handles. |
| `Interop/` | `Puck.Vulkan.Interop` | `Vulkan*` | `IDisposable` native handle owners (`VulkanInstance`, `VulkanLogicalDevice`, `VulkanSwapchain`, `VulkanPipelineCache`), loader/command tables, and fault diagnostics. |
| Project root | `Puck.Vulkan` | `VulkanGpu*`, `Vulkan*` | Implementations of `Puck.Abstractions` contracts (`IGpuRecorder`, `IGpuBindings`, `IGpuBufferFactory`, `IGpuPipelineFactory`, `IGpuQueueSubmitter`, `IGpuAccelerationStructures`, `IGpuTimestampFactory`) plus helpers (`VulkanFramePresenter`, `VulkanPhysicalDeviceSelector`, `VulkanMemoryArena`, `VulkanShaderCapabilities`). |

Every major resource follows the same factory pipeline:

```text
IVulkan{Thing}Factory.Create(request)
  -- drives --> IVulkan{Thing}Api (vkXxx)
  -- returns -> Vulkan{Thing} (IDisposable)
```

> [!NOTE]
> **Wide public visibility is intentional.** Almost every type in `Puck.Vulkan` is `public` by design so higher layers, diagnostics tools, and unit laws can reach the low-level plumbing directly. Every public type and member carries XML documentation validated against the official Vulkan specification; only a few internal batching/timeline mechanics stay `internal`.

---

## Quick start: strict bootstrap order

Vulkan requires you to bring objects up in an explicit dependency order and tear them down in the exact reverse order. Assuming your factories are wired up via dependency injection, here is the full sequence from an empty process to a presentation-ready pipeline:

```csharp
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Windowing;
using Puck.Vulkan;
using Puck.Vulkan.Bindings;
using Puck.Vulkan.Interop;

// 1. Instance: enables OS surface extensions and optional validation.
VulkanInstance instance = instanceFactory.Create(
    applicationName: "Puck.World",
    displayKind: NativeDisplayKind.Win32,
    validation: GpuValidation.Basic
);

// 2. Surface: binds to an OS window handle from Puck.Platform.
VulkanSurface surface = surfaceFactory.Create(
    instance: instance.Commands,
    binding: nativeSurfaceBinding
);

// 3. Physical device: scores GPUs supporting graphics, present, and 1.3+.
var selector = new VulkanPhysicalDeviceSelector(physicalDeviceApi);
VkPhysicalDevice physicalDevice = selector.Select(
    instance: instance,
    surface: surface
);

// 4. Logical device + queues: verifies features and opens pipeline cache.
VulkanLogicalDevice device = logicalDeviceFactory.Create(
    instance: instance,
    physicalDevice: physicalDevice
);

// 5. Presentation chain: swapchain, render pass, and framebuffers.
VulkanSwapchain swapchain = swapchainFactory.Create(
    logicalDevice: device,
    surface: surface,
    supportDetails: supportDetails,
    desiredWidth: width,
    desiredHeight: height
);
VulkanRenderPass renderPass = renderPassFactory.Create(
    logicalDevice: device,
    swapchain: swapchain
);
VulkanFramebufferSet framebuffers = framebufferSetFactory.Create(
    logicalDevice: device,
    renderPass: renderPass,
    swapchain: swapchain
);

// 6. Shaders, graphics pipeline, and per-frame command/sync objects.
VulkanShaderModule vertexShader = shaderModuleFactory.Create(
    stageInfo: vertexStage,
    logicalDevice: device
);
VulkanShaderModule fragmentShader = shaderModuleFactory.Create(
    stageInfo: fragmentStage,
    logicalDevice: device
);
IGpuPipeline pipeline = gpuPipelineFactory.Create(
    renderPass: gpuRenderPass,
    vertexShaderModule: vertexShader,
    fragmentShaderModule: fragmentShader,
    description: pipelineDescription,
    name: new GpuObjectName(owner: "display-encode", part: "pipeline")
);
VulkanCommandResources commands = commandResourcesFactory.Create(
    logicalDevice: device,
    commandBufferCount: imageCount
);
VulkanFrameSynchronization sync = frameSyncFactory.Create(
    logicalDevice: device,
    renderFinishedSemaphoreCount: (int)imageCount
);
```

Always dispose handles in **reverse creation order**:

```text
sync & commands -> pipeline & shaders -> framebuffers -> render pass
  -> swapchain -> logical device -> surface -> instance
```

If any factory fails halfway through (for example, `VulkanLogicalDeviceFactory` creates the `VkDevice` but fails while retrieving a queue or opening the pipeline cache), it destroys everything it already created before propagating the exception. `VulkanRenderer` applies the same rollback guarantee across steps 1–4 (`CreateDeviceChain` / `DisposeDeviceChain`), so a failed startup never leaks handles and leaves the renderer clean to retry.

---

## The native loader

`VulkanNativeLibrary` resolves and lazily loads the operating system's Vulkan loader once per process using a `SafeHandle` (`VulkanNativeLibraryHandle`):

| Platform | Default loader library |
|---|---|
| Windows | `vulkan-1` |
| Linux / FreeBSD | `libvulkan.so.1` |
| macOS / iOS / MacCatalyst | `libvulkan.1.dylib` |
| Android | `libvulkan.so` |

If you are targeting a custom environment (such as a console SDK or a local loader build), override the library path **before the first Vulkan call**—setting it after the loader has loaded throws `InvalidOperationException`:

```csharp
using Puck.Vulkan.Interop;

VulkanNativeLibrary.LibraryPathOverride = "/path/to/libvulkan.so.1";
```

---

## Command tables

In Vulkan, calling exported loader functions directly on every draw or dispatch routes through the loader's dispatch trampoline—and extension functions are not exported statically at all. Instead, applications look up function pointers dynamically through `vkGetInstanceProcAddr` and `vkGetDeviceProcAddr`.

Puck resolves every procedure **once** into two flat tables of C# unmanaged function pointers:

- **`VulkanInstanceCommands`** holds instance-level procedures (physical-device queries, surface creation, debug-utils messenger), resolved through `vkGetInstanceProcAddr` inside `VulkanNativeInstanceApi.CreateInstance` and owned by `VulkanInstance.Commands`.
- **`VulkanDeviceCommands`** holds device-level procedures, resolved through `vkGetDeviceProcAddr` inside `VulkanNativeLogicalDeviceApi.CreateLogicalDevice` and owned by `VulkanLogicalDevice.Commands`. Because device-level pointers bypass the loader's trampoline, every hot-path call is just one field load and one indirect call straight into the GPU driver.

Both tables resolve through an injected `VulkanProcResolver`:

- In production, the host registers one `VulkanProcResolver` backed by `VulkanNativeLibrary` (which doesn't touch the native library until the first lookup). Every resolution attempt—found or not—increments `vulkan.procedures.instance-resolved` or `vulkan.procedures.device-resolved` under the `procedures.vulkan` counter source.
- In unit tests, laws construct a `VulkanProcResolver` backed by synthetic C# delegates, allowing command tables to be built and exercised identically to real ones with zero native driver loaded.
- **Required vs. optional entry points**: Missing a core entry point fails table creation immediately (destroying the unresolved instance or device). Extension entry points remain `null` when their extension is inactive, and callers check them—for instance, swapchain creation validates the entire `VK_KHR_swapchain` group once so acquire and present can invoke straight through.

### One destroy guard for every handle

Every Vulkan object in `Puck.Vulkan` is destroyed through `VulkanDeviceCommands.Destroy` (or `VulkanInstanceCommands.Destroy` for surfaces and debug messengers). That single seam handles three tricky responsibilities in one place:

1. **Zero-handle and post-destroy skip**: Calling `Destroy` with handle `0`—or after `VulkanDeviceCommands.MarkDestroyed()` during device teardown—is a silent no-op. Owners and failure-cleanup paths pass handles straight through without duplicating null-checks everywhere.
2. **Arena-aware memory release**: The `(destroy, handle, memoryHandle)` overload checks whether `VulkanMemoryArena` owns `memoryHandle`. If so, it returns the sub-allocated range to the arena *before* destroying the Vulkan handle (eliminating handle-reuse races across threads) and leaves the shared memory block intact.
3. **Device memory accounting**: When the destroy function pointer matches `vkFreeMemory`, `Destroy` automatically notifies `GpuDeviceMemoryWork.CountReleased`, keeping `memory.vulkan` leak detection airtight.

### Unmanaged marshalling and `VkResult` handling

Because `Puck.Vulkan` avoids GC allocations and hidden runtime marshalling when calling native functions:

- **Arrays and strings**: `VulkanMarshalHelpers.AllocateArray<T>` and `Utf8StringArray` allocate unmanaged scratch blocks from the injected `IAllocator`, turning a `null` allocation into `OutOfMemoryException`. If allocating the *N*th string in `Utf8StringArray` fails, all previously allocated strings and the pointer array are freed before rethrowing.
- **Single structs and entry points**: Single create-info structs live on the stack (Vulkan reads them synchronously during `vkCreate*`). Every shader stage reuses `VulkanMarshalHelpers.MainEntryPoint`, a single static `"main"u8` pointer that is never freed.
- **Error mapping**: `VulkanResultExtensions.IsSuccess` treats `result >= VkResult.Success` as success, and `VulkanResultExtensions.ThrowIfFailed` converts `VK_ERROR_DEVICE_LOST` (reading and logging `VK_EXT_device_fault` first) and `VK_ERROR_SURFACE_LOST_KHR` into the backend-neutral `DeviceLostException`, while all other negative codes throw `VulkanException`. Bring-up paths use `ThrowIfUnavailable` to wrap driver refusals as `GpuDeviceUnavailableException(backend: "vulkan")`.

---

## Physical-device selection

A workstation or gaming laptop can expose several GPUs—an integrated Intel/AMD GPU, a discrete NVIDIA/AMD GPU, or a software rasterizer like Lavapipe. `VulkanPhysicalDeviceSelector.Select` filters the enumerated devices to those exposing **both** a graphics queue family (`VK_QUEUE_GRAPHICS_BIT`) and a queue family capable of presenting to the target `VulkanSurface`, then scores each candidate:

| Criterion | Points |
|---|---|
| Discrete GPU (`VK_PHYSICAL_DEVICE_TYPE_DISCRETE_GPU`) | `+400` |
| Integrated GPU (`VK_PHYSICAL_DEVICE_TYPE_INTEGRATED_GPU`) | `+300` |
| Virtual GPU (`VK_PHYSICAL_DEVICE_TYPE_VIRTUAL_GPU`) | `+200` |
| CPU software device (`VK_PHYSICAL_DEVICE_TYPE_CPU`) | `+100` |
| Single queue family supports both graphics and present | `+25` |

Once the highest-scoring physical device wins, the selector enforces Puck's **Vulkan 1.3 API version floor** (required for SPIR-V 1.6, core timeline semaphores, and pipeline creation feedback). If the winning GPU reports an API version below 1.3—or if no device supports graphics and present—selection throws `GpuDeviceUnavailableException` naming the device and its reported version.

For compute-only or offline runs with no window, `VulkanHeadlessDevice` (`Puck.Vulkan.Presentation`) boots an instance with `NativeDisplayKind.Headless` (no surface extensions) and picks the first graphics-capable physical device, preferring discrete GPUs.

---

## Required and optional GPU features

Unlike Direct3D 12's coarse feature tiers, Vulkan splits capabilities across dozens of fine-grained feature flags and extensions. `VulkanLogicalDeviceFactory` probes the physical device before calling `vkCreateDevice`, refusing devices upfront with a clear message rather than letting the first shader dispatch crash mysteriously.

### Mandatory requirements

Every Vulkan device running Puck must meet all of the following:

- **Grouped binding limits**: `maxBoundDescriptorSets >= 4` and `maxPushConstantsSize >= 4` (`RequireGroupedBinding`).
- **7 core `VkPhysicalDeviceFeatures`**:
  - `geometryShader` — lets mesh and glass fragment shaders read their triangle's `PrimitiveId`.
  - `fragmentStoresAndAtomics` — lets the mesh visibility pass count written texels.
  - `shaderStorageImageExtendedFormats` — allows `r8` and `rg8` storage images in authored shaders.
  - `shaderStorageImageWriteWithoutFormat` — allows probe kernels to write storage images without a format qualifier.
  - `shaderSampledImageArrayDynamicIndexing` — lets SDF screen shading dynamically index its source textures and samplers.
  - `shaderClipDistance` — clips meshes and shadows against portal glass planes.
  - `shaderInt64` — backs the glass rasterizer's 64-bit layer lists.
- **4 chained core/promoted features**:
  - `shaderDemoteToHelperInvocation` — maps HLSL `discard` in view-local character fades cleanly to `OpDemoteToHelperInvocation`.
  - `shaderDrawParameters` — supplies `DrawIndex` for indirect mesh draws.
  - `shaderBufferInt64Atomics` — atomic 64-bit updates to glass layer lists.
  - `timelineSemaphore` — drives the device's monotonic retirement timeline and cross-device waits.
- **Subgroup operations (`VkPhysicalDeviceSubgroupProperties`)**: Basic, arithmetic, and ballot operations in both **compute and fragment** stages, plus vote operations in **compute** stages. (Vulkan's baseline spec guarantees only basic compute subgroups, but modern desktop GPUs such as RADV and NVIDIA Turing/Ada support all four.)

### Optional features and extensions

When supported (and not disabled via `--withhold-gpu`), `VulkanLogicalDeviceFactory` enables these enhancements automatically:

| Area | Extensions / Features | What it unlocks |
|---|---|---|
| **Presentation & pacing** | `VK_KHR_swapchain`, `VK_KHR_present_id` + `VK_KHR_present_wait` | Presenting to OS windows and closed-loop display-confirmed frame pacing (omitted on headless devices). |
| **Sparse virtual buffers** | `sparseBinding` + `sparseResidencyBuffer` + sparse queue family | On-demand 1 MiB virtual mapped buffers (`GpuOptionalCapabilities.MappedBuffers`). |
| **Indirect draws** | `VK_KHR_draw_indirect_count`, `multiDrawIndirect`, `drawIndirectFirstInstance` | GPU-driven draw counts without CPU readback. |
| **Hardware ray queries** | `VK_KHR_deferred_host_operations`, `VK_KHR_acceleration_structure`, `VK_KHR_ray_query` + `bufferDeviceAddress` | BLAS/TLAS builds and inline ray queries (`GpuOptionalCapabilities.RayQuery`). |
| **Shader capability floor** | `shaderFloat16`, `storageBuffer16BitAccess`, `subgroupSizeControl`, `shaderStorageImageReadWithoutFormat`, `shaderStorageImageArrayDynamicIndexing` | Available for kernels opting into 16-bit math or subgroup size control. |
| **Memory control** | `VK_EXT_memory_budget`, `VK_EXT_memory_priority` | Live per-heap VRAM budget readings and high-priority arena blocks (`1.0f`). |
| **Diagnostics & profiling** | `VK_KHR_pipeline_executable_properties`, `VK_EXT_device_fault`, `VK_NV_device_diagnostic_checkpoints`, `VK_AMD_buffer_marker`, `VK_EXT_device_address_binding_report` | Driver register/shared-memory statistics, crash fault addresses, checkpoints, live queue breadcrumbs, and VA-to-object lookup. |
| **Windows D3D12 interop** | `VK_KHR_external_memory_win32`, `VK_KHR_external_semaphore_win32` | Zero-copy sharing of Direct3D 12 textures and shared fences on Windows. |

### SPIR-V shader capability gating (`VulkanShaderCapabilities`)

Before `VulkanShaderModuleFactory` hands a SPIR-V binary to `vkCreateShaderModule`, `VulkanShaderCapabilities.Require` parses the binary's header (`0x07230203`) and every `OpCapability` instruction. Any module declaring a capability outside Puck's 14 always-enabled capabilities (or `RayQueryKHR` when `RayQuery` is active) is immediately refused with a `NotSupportedException` naming both the shader and the offending capability ID.

This means a kernel edit that accidentally introduces an unapproved Vulkan requirement fails loudly at startup—and `VulkanShaderCapabilitiesLawTests` scans every `.spv` file in `Puck.World`'s build output at test time to catch regressions before they ever reach a player.

---

## Device lifecycle, thread safety, and teardown

The renderer and headless host attach their teardown owner to the logical device's command table before publishing it. If a queue fails to drain by `GpuTeardown.Deadline`, the host keeps the device for the process lifetime. A late release leaves buffer mappings, image views and backing memory intact. A second teardown cannot arm the pending drain fence again. The isolated `VulkanTeardownDeadlineLawTests` holds the queue behind a timeline wait until after the deadline and checks the native handles and validation output.

`VulkanRenderer` (and `VulkanHeadlessDevice` for headless runs) implements `IGpuDeviceContext`. Backend-neutral services (`VulkanGpu*`) hold no raw `VkDevice` handle—they reach the current logical device through `IVulkanDeviceContext` on every call.

Because pipeline builds, buffer allocations, and sparse mappings run on worker threads while the window pump thread drives device recovery (`VulkanRenderer.RecreateDevice`) and shutdown, `VulkanLogicalDevice` guards native lifetime with a lock-free `ReleaseGate`:

- Every creating or descriptor-writing member of `IGpuDeviceContext.Services` passes through `GpuCreationDoor`, which acquires a hold via `IVulkanDeviceContext.HoldDevice()` (retrying if a recreated device swapped in, or throwing `DeviceLostException` if the current device is closing).
- Paths outside `Services`—such as `VulkanGpuMappedBuffer.Map`, `VulkanSurfaceImport.Import`, submission fences, drain fences, queue timelines, compaction query pools, breadcrumbs, and the background memory provisioning thread—take a hold directly.
- During `VulkanLogicalDevice.Dispose()`, `ReleaseGate.Close()` immediately rejects new holds and waits for every in-flight hold to finish before closing sparse bindings, flushing the pipeline cache, freeing the memory arena, destroying `VkDevice`, marking `Commands.MarkDestroyed()`, and validating `GpuDeviceMemoryWork.EndDevice` for leaks.
- **No raw `vkDeviceWaitIdle`**: Draining a device (`WaitIdle` / `TryWaitIdle`) splits any open submission batch and submits an empty fence wait on the graphics (and distinct present) queue via `VulkanFenceWait`—looping in wait slices indefinitely for slow devices (printing periodic stall diagnostics) so a slow GPU is never falsely declared lost.
- **Clean backend switches vs. real recovery**: Switching presentation backends (`ReleasePresentation`) tears down the swap chain and `VulkanSurface` while keeping `VulkanInstance` and `VulkanLogicalDevice` alive so scene resources stay intact. Real device-loss recovery (`RecreateDevice`) tears down everything—**including `VulkanInstance`**—because some GPU drivers crash inside `vkCreateDevice` if reused on a stale `VkInstance` after hardware adapter removal.

---

## Memory profile

Every GPU exposes a set of **memory heaps** (physical regions of VRAM or system RAM) and **memory types** (combinations of flags like `DEVICE_LOCAL`, `HOST_VISIBLE`, `HOST_COHERENT`, and `HOST_CACHED` that specify *how* the CPU and GPU can access each heap).

When `VulkanLogicalDeviceFactory` creates a device, `GpuMemoryProfile.FromVulkan` summarizes `vkGetPhysicalDeviceMemoryProperties` into the same backend-neutral `GpuMemoryProfile` that Direct3D 12 produces ([Direct3D 12 memory profile](directx.md#memory-profile)):

- **`DeviceLocalBytes`** and **`LargestDeviceLocalHeapBytes`**: Sum and maximum of heaps carrying `VK_MEMORY_HEAP_DEVICE_LOCAL_BIT`.
- **`HostVisibleDeviceLocalBytes`**: Largest device-local heap reachable through a `DEVICE_LOCAL | HOST_VISIBLE | HOST_COHERENT` memory type. On a discrete GPU without Resizable BAR, this is typically the 256 MiB PCIe aperture (or `0` if none exists).
- **`UnifiedMemory` / `CoherentUnifiedMemory`**: Set on `IntegratedGpu` and `Cpu` devices (coherent when `HostVisibleDeviceLocalBytes > 0`).

Two backend-neutral decisions branch on this profile (and never on GPU vendor strings):

1. **Memory budget pool (`GpuMemorySegments`)**: Places every heap into `PhysicalMemory.Host` on unified memory, and splits device-local heaps (`Device`) from host heaps (`Host`) on discrete GPUs ([Memory budget](../reference/shaders.md#memory-budget)).
2. **Per-frame upload policy (`GpuResidency.Select`)**: Any host-written region fitting within `1/16` (`HostVisibleShare = 16`) of `HostVisibleDeviceLocalBytes` is written **in place** on coherent unified memory when no GPU reader is in flight, or through a **per-frame ring** otherwise (living in the discrete GPU's host-visible device-local aperture via `CreateHostVisibleDeviceLocal` on discrete cards, or ordinary host-coherent memory on unified memory). Larger regions—or any region on a device with no host-visible VRAM—fall back to a **staged compute copy** ([The region copy](../reference/shaders.md#the-region-copy)). You can inspect the chosen profile and policy live with `pipeline.inspect`.

### Memory types and buffer mapping

`VulkanMemoryTypes.FindIndex` chooses the first memory type allowed by `memoryTypeBits` matching all preferred property bits, optionally falling back to a relaxed property mask when `requireProperties` is false:

| Buffer kind | Vulkan usage flags | `VulkanBufferMemory` | Property bits |
|---|---|---|---|
| **Storage (host-written)** | `Storage \| TransferSrc \| TransferDst` | `HostCoherent` | Requires `HOST_VISIBLE \| HOST_COHERENT` |
| **Storage (discrete ring)** | `Storage \| TransferSrc \| TransferDst` | `HostCoherentDeviceLocal` | Requires `DEVICE_LOCAL \| HOST_VISIBLE \| HOST_COHERENT` |
| **Storage (device-written)** | `Storage \| TransferSrc \| TransferDst` | `DeviceLocal` | Requires `DEVICE_LOCAL` |
| **Uniform / Constant** | `Uniform` (+ transfer as declared) | `HostCoherent` or `DeviceLocal` | Matches buffer host/device creation method |
| **Indirect arguments** | `Storage \| IndirectBuffer` | `HostCoherent` or `DeviceLocal` | Matches CPU-written vs. GPU-written |
| **Geometry (vertex / index)** | `VertexBuffer`, `IndexBuffer`, or both | `HostCoherent` or `DeviceLocal` | Matches creation method |
| **Acceleration structure input** | `AccelerationStructureBuildInput \| ShaderDeviceAddress` | `HostCoherent` or `DeviceLocal` | Addressable by ray-tracing builds |
| **Readback & breadcrumbs** | `TransferDestination` | `HostCachedCoherent` | Prefers `HOST_VISIBLE \| HOST_COHERENT \| HOST_CACHED`; falls back to `HOST_VISIBLE \| HOST_COHERENT` |

> [!TIP]
> Using `HostCachedCoherent` for readback buffers is a major win on CPU read speeds: reading pixels or timestamps back from uncached write-combined memory can be 10× slower than reading from cached system RAM.

### Pooled memory arenas (`VulkanMemoryArena`)

Vulkan implementations impose a strict hardware limit (`maxMemoryAllocationCount`, often as low as `4,096` allocations) on how many `vkAllocateMemory` calls a process can keep alive at once—and calling `vkAllocateMemory` directly on the frame thread can stutter.

`VulkanMemoryArena` (owned lazily by `VulkanDeviceCommands.Arena`) solves both problems by sub-allocating resources inside pooled `VkDeviceMemory` blocks via `GpuMemoryPool`:

- **Resource pool** blocks serve bound buffers and offscreen images, keyed by `(MemoryTypeIndex, MemoryRole, IsImage, ResidencyPriority)`. Separating buffers from images respects `bufferImageGranularity`. New blocks follow the same budget as [Direct3D 12](directx.md), with up to 64 MiB of shared growth for device storage and 4 MiB for mapped staging. When two copies cannot fit at the required alignment, the pool allocates the requested size. Resources over 32 MiB get dedicated blocks. The pool fills live shared blocks before reopening empty ones and picks the smallest eligible empty block for either kind.
- **Sparse page pool (`4 MiB` blocks)**: Serves sparse mapped buffers separately so shrinking sparse buffers can empty and return blocks without being pinned by long-lived textures or static buffers.
- **Persistent mapping**: Host-visible arena blocks are `vkMapMemory`'d once when created; `TryMapped` simply returns `block.Mapped + offset`.
- **Automatic `pNext` chaining**: Whenever ray queries are enabled on the device, every arena block automatically chains `VK_MEMORY_ALLOCATE_DEVICE_ADDRESS_BIT`. High-priority device-local blocks chain `VkMemoryPriorityAllocateInfoEXT` (`1.0f`) when `VK_EXT_memory_priority` is enabled.
- **Off-frame-thread provisioning (`GpuMemoryProvisioning.Defer()`)**: Frame-thread callers that can wait a frame enter `GpuMemoryProvisioning.Defer()`. When no held block has room, the arena admits the budget grant, queues native allocation onto the single `"puck-gpu-memory"` background thread (which holds `ReleaseGate`), and throws `GpuMemoryRefusedException.Deferred`. Emptied blocks stay cached for 10 seconds before release (or free immediately on `Trim()`).
- **Live budget readings**: `VulkanRenderer.RefreshMemoryReading()` polls `VK_EXT_memory_budget` (or heap totals if unavailable) on a bounded refresh cadence or after any memory refusal.

### Sparse virtual buffers (`VulkanGpuMappedBuffer`)

When the GPU supports `sparseBinding`, `sparseResidencyBuffer`, and a sparse queue family (and `mapped-buffers` is not withheld), `VulkanGpuMappedBuffer` creates a real Vulkan sparse buffer (`VK_BUFFER_CREATE_SPARSE_BINDING_BIT | VK_BUFFER_CREATE_SPARSE_RESIDENCY_BIT`):

- Reserves a contiguous virtual address range (counted against the device's `SparseAddressSpaceBytes` budget and rounded to `1 MiB` mapping chunks, provided the device's sparse alignment divides `1 MiB`).
- `Map(offset, bytes)` holds the device, places backing ranges from the arena's `4 MiB` page pool, and queues `VkSparseMemoryBind` operations into `VulkanLogicalDevice.SparseBindings`.
- Before submitting subsequent graphics work, `VulkanQueueTimeline.BindSparse` executes `vkQueueBindSparse` in strict timeline order.
- The normal device prefers graphics for sparse binding. The [device law](sdf/mesh-baking-and-residency.md#sparse-memory-checks) requests a separate sparse-capable queue family where available, reports both family indices and checks page alignment against the buffer's own memory requirements.
- The graphics queue joins the last bind at the first stage accessing each new mapping. Staged writes, including a new region's host prefix, use compute. Restoring a [packed page](sdf/mesh-baking-and-residency.md) uses transfer. A group containing both waits at both stages. An unbind alone joins at transfer.

> [!NOTE]
> **Why `BindSparse` joins with a binary semaphore:** After chaining sparse binds on the sparse queue via the timeline semaphore, `VulkanQueueTimeline.BindSparse` signals a dedicated binary `m_joined` semaphore on the final bind and submits an empty graphics-queue wait on it. Khronos's `SyncValidator` currently lacks a `QueueBindSparse` hook and would otherwise stall its validation state machine on a timeline wait-before-signal; the binary join keeps both real drivers and validation happy.

### Images and views (`VulkanGpuImage`)

`VulkanGpuFormats.ToVkImageUsage` assigns `TransferSource | TransferDestination` to **every** image—both color and depth (depth images need transfer bits for shadow-cascade copies)—plus `DepthStencilAttachment` (and optional `Sampled`) for depth formats, or the declared color usages (`Sampled`, `Storage`, `ColorAttachment`). Before allocating, `VulkanNativeOffscreenImageApi.RequireSupported` checks dimensions against `maxImageDimension2D` and verifies `VK_FORMAT_FEATURE_SAMPLED_IMAGE_BIT` for sampled images. If `vkCreateImageView` fails after image allocation, `VulkanGpuImage` immediately destroys both the image and its memory before propagating the error.

---

## Descriptors, render passes, and pipelines

### Grouped layouts and descriptor sets

Vulkan organizes shader bindings into **descriptor sets** (set 0–3, matching Puck's four semantic binding groups):

- **`VulkanGroupLayouts.Plan` & `VulkanPipelineLayouts.Create`**: For every grouped pipeline (`GpuPipelineLayoutDescription`, which includes all graphics pipelines and grouped compute pipelines), Puck builds one `VkDescriptorSetLayout` per set number (inserting empty layouts across any gaps), maps `ConstantBuffer` → `UniformBuffer`, `ReadOnlyBuffer`/`ReadWriteBuffer` → `StorageBuffer`, `SampledImage`, `StorageImage`, `Sampler`, and `AccelerationStructure`, and adds a 4-byte push-constant range when `PushesIndex` is set. Legacy flat compute pipelines create a single set layout and optional push-constant range; on any partial failure, every created set layout is destroyed cleanly.
- **Set-group verification (`VulkanDescriptorSetGroups`)**: Because a raw `VkDescriptorSet` handle does not encode which set index it was allocated for, `VulkanLogicalDevice.SetGroups` tracks each set's group ordinal and owning pool. `BindDescriptorSet` binds the set at `firstSet = group` on either bind point and refuses by name if a caller tries to bind a set into the wrong group slot.
- **2 GiB storage-view ceiling**: `VulkanLogicalDevice.MaxStorageBufferBytes` clamps the reported `maxStorageBufferRange` to `int.MaxValue` (`2^31 - 1`) because NVIDIA drivers advertise `2^32 - 1` yet return `0` for `OpArrayLength` / `GetDimensions` on storage views past 2 GiB.
- **Independent pools**: Unlike Direct3D 12's single device-wide heap pair, each Vulkan descriptor pool is its own `VkDescriptorPool`, so `IGpuBindings.CanAdmit` always answers `true` and `HeapReleaseRevision` remains `0`.

### Render passes and the partial-area clear twin

In Vulkan, a `VkRenderPass` declares what happens to each attachment when a pass starts (`loadOp`) and ends (`storeOp`), along with its initial and final image layouts.

There is a subtle trap when clearing only a *sub-rectangle* of a texture (for example, redrawing one shadow tile inside a shared shadow atlas): if a clearing attachment begins with `initialLayout = VK_IMAGE_LAYOUT_UNDEFINED`, Vulkan is allowed to discard the **entire** image outside `renderArea`, wiping out neighboring tiles.

`VulkanGpuRenderPass` solves this transparently: whenever any attachment uses `Load == Clear`, it builds a **compatible twin `VkRenderPass`** (`m_partial`) whose clearing attachments start in their attachment layout rather than `UNDEFINED`. When `VulkanGpuRecorder.BeginRenderPass` sees a draw area smaller than the framebuffer, it automatically begins the twin pass—clearing *only* the requested rectangle and preserving the rest of the image, matching Direct3D 12's rectangle `ClearDepthStencilView`.

### Graphics pipelines, coordinate flip, and compute statistics

- **Graphics pipelines (`VulkanGpuPipelineFactory`)**: Always consume a handed grouped `VulkanPipelineLayouts` layout, support depth-only passes (`fragmentShaderModule == null`, 1 shader stage), configure opaque blending per color attachment, enable depth test and write whenever `description.DepthCompare` is specified (`ToVkCompareOp`), use counter-clockwise front faces with configurable cull mode, and keep `Viewport` and `Scissor` dynamic.
- **Aligning clip-space Y with Direct3D 12**: Vulkan's default clip space puts `+Y` pointing *down*, whereas Direct3D 12 and Puck's shaders expect `+Y` pointing *up*. Both `VulkanGpuRecorder.BeginRenderPass` and `VulkanCommandBufferRecorder` set a **negative-height viewport** (`y = area.Y + area.Height`, `height = -area.Height`), flipping Y cleanly in hardware with zero shader changes.
- **Driver shader statistics (`VulkanPipelineStatistics`)**: Whenever the device enables `VK_KHR_pipeline_executable_properties`, `VulkanNativeComputePipelineApi` sets `VK_PIPELINE_CREATE_CAPTURE_STATISTICS_BIT_KHR` and reads back executable 0's metrics into `IGpuComputePipeline.Statistics`, normalizing vendor-specific names across drivers:
  - **RADV (AMD on Linux)**: `"VGPRs"` → `Registers`, `"Subgroups per SIMD"` → `WavesPerSimd`, `"Spilled VGPRs"` → `SpilledRegisters`, `"Scratch size" / SubgroupSize` → `PrivateBytes`, `"LDS size"` → `SharedBytes`.
  - **NVIDIA**: `"Register Count"` → `Registers`, `"Local Memory Size" & 0xFFFF_FFFF` (masking off NVIDIA's high metadata bit 36) → `PrivateBytes`, `"Shared Memory Size"` → `SharedBytes`.
  - Under `--debug-layers` or `--capture-tool`, Puck logs `[pipeline-statistics] <name> (compute, subgroup <N>): ...`, and `world.shaders.status` or `puck shaders statistics` prints them live.

---

## Pipeline cache

Every `VulkanLogicalDevice` owns a **`VulkanPipelineCache`**, created alongside the device, seeded from disk, and passed into every `vkCreateComputePipelines` and `vkCreateGraphicsPipelines` call.

### Disk layout, header validation, and LRU retention

Both Vulkan and Direct3D 12 share `GpuPipelineCacheFile` (`Puck.Abstractions`), storing cache blobs under the device cache root (`WorldCacheRoots.Pipelines`, beside baked meshes and never inside world state):

```text
pipelines/vulkan/<vendor4>-<device4>-<driver16>/<kernelSet>.bin
```

- **Key components**: `<vendor4>` and `<device4>` are 4-digit hex PCI IDs, `<driver16>` is the raw 16-digit hex driver version, and `<kernelSet>` is the content hash of Puck's shipped SDF kernels (`SdfKernelSet.ContentKey`). Updating a GPU driver or changing a kernel starts a fresh file instead of loading a stale one.
- **Strict header validation**: Before passing bytes to `vkCreatePipelineCache`, Puck checks that the file is at least 32 bytes, has `headerVersion == 1`, and matches the device's `vendorID`, `deviceID`, and 16-byte `pipelineCacheUUID`. Any mismatched or corrupt file is logged as `[pipeline-cache] discarded <path>: <reason>` and ignored; if `vkCreatePipelineCache` refuses even an empty cache, `Handle` stays `0` and pipelines compile uncached.
- **Vulkan 1.3 creation feedback**: Every compute and graphics pipeline creation chains `VkPipelineCreationFeedbackCreateInfo` so the driver reports accurately whether the application cache answered the request. Counts flow into `pipeline-cache.vulkan` (`gpu.created.pipelines`, `gpu.pipeline-cache.hits`, `gpu.pipeline-cache.misses`, `gpu.pipeline-cache.pruned`), surviving device loss.
- **Non-blocking background persistence**: Pipeline creations enter a `ReaderWriterLockSlim` read lock so multiple threads can compile pipelines in parallel. Background disk flushes run via `QuietTrigger` (`WriteQuiet = 2 s`, `WriteLatest = 10 s`) using **`TryEnterWriteLock(0)`**—if any creation is in flight, the background writer skips cleanly and retries at the next quiet window instead of stalling cold-boot compilation (and avoiding NVIDIA driver crashes during concurrent `vkGetPipelineCacheData`). Only `Dispose` enters a blocking write lock so nothing owed is lost on exit. Writes go through atomic temp-file rename (`AtomicFile.WriteAllBytes`), making it safe for multiple Worlds to share one cache root.
- **8-file LRU pruning**: Each backend keeps its **8 most recently used `.bin` files** across all device directories (`RetainedFiles = 8`), deleting older files and empty directories on open (files locked by another Windows process log `[pipeline-cache] not pruned <path>: <reason>` and stay untouched).

---

## Command recording, barriers, queues, and ray tracing

### Recording and barrier batching (`VulkanGpuRecorder`)

- **Coalesced barrier batches**: Wrapping transitions in `BeginBarriers` / `EndBarriers` collects global memory barriers, `VulkanBufferBarrier`s, and `VulkanImageBarrier`s in a per-thread `[ThreadStatic]` pooled batch (zero heap allocation once warmed) and emits a single `vkCmdPipelineBarrier` at the outer `EndBarriers`—stack-allocating up to 64 buffer + 64 image barriers before touching `ArrayPool`. If the same `VkImage` is transitioned twice inside one batch, the batch flushes early to preserve ordering.
- **Depth aspects**: Both `TransitionImageLayout` and `CopyImage` automatically choose `VK_IMAGE_ASPECT_DEPTH_BIT` whenever the layout is `DepthAttachment` or `VulkanGpuImage.IsDepth(handle)` is true (handling transitions of sampled depth textures seamlessly).
- **Buffer clears and copies**: `ClearStorageBuffer` records `vkCmdFillBuffer` (4-byte aligned) followed by an explicit `TransferWrite` → `ComputeShader` memory barrier. `ClearStorageImage` clears to `(0, 0, 0, 0)` in `GENERAL`. Buffer-to-image copies need no row padding (`CopyRowAlignment = 1`).
- **3-tier `DrawIndirectCount`**: Adapts cleanly to whatever the driver supports:
  1. **`VK_KHR_draw_indirect_count`**: pushes one base word offset and records a single `vkCmdDrawIndexedIndirectCountKHR`.
  2. **`multiDrawIndirect` (without count extension)**: pushes one base offset and records one `vkCmdDrawIndexedIndirect(maxDrawCount)` over argument records whose inactive entries have zero index/instance counts.
  3. **Fallback**: loops `0..maxDrawCount`, pushing each record's base word offset at offset 0 and issuing `vkCmdDrawIndexedIndirect(1)`.

### Submission batching and queue doors (`VulkanSubmissionBatch`)

`VulkanGpuQueueSubmitter` coalesces deferred submissions inside `BeginBatch()` / `FlushBatch()` into a single `vkQueueSubmit` carrying multiple `VkSubmitInfo` structures (each with its own chained `VkTimelineSemaphoreSubmitInfo` external waits):

- Earlier submission fences in the batch alias the final submission's fence so waiting on them creates no redundant submissions.
- Background work (`Bake`, `Probe`, `Upload` — `GpuQueueWork.OwnsSignal`) gets its own `vkQueueSubmit` and signal ahead of frame-graph passes.
- Reading `VulkanLogicalDevice.GraphicsQueue` or `PresentQueue`, calling `WaitIdle`, or calling `SubmitAndWait` automatically splits and flushes any open batch (`QueueDoor`), ensuring presents and drains strictly follow deferred commands.
- Every execute, list, signal, present, batch, and external wait is counted under `gpu.queue`.

### Hardware ray tracing (`VulkanGpuAccelerationStructures` & `VulkanRayCommands`)

When `GpuOptionalCapabilities.RayQuery` is enabled, `VulkanRayCommands` resolves the 8 KHR ray-tracing / device-address procedures and `VulkanGpuAccelerationStructures` drives BLAS and TLAS builds:

- **BLAS** holds opaque triangles (`R16G16B16A16Snorm` vertices, `UInt32` indices, matching Direct3D 12) built with `PREFER_FAST_TRACE | ALLOW_COMPACTION`; **TLAS** holds opaque instance arrays built with `PREFER_FAST_TRACE` and binds via `VkWriteDescriptorSetAccelerationStructureKHR`.
- **Sizing & scratch**: `Size()` queries `vkGetAccelerationStructureBuildSizesKHR` with `256`-byte scratch alignment slack; `Create()` allocates device-local `AccelerationStructureStorage | ShaderDeviceAddress` buffers and caches each structure's GPU device address.
- **Compaction**: `WriteCompactedSize` lazily creates a 1-slot `VK_QUERY_TYPE_ACCELERATION_STRUCTURE_COMPACTED_SIZE_KHR` query pool owned by the structure, runs `vkCmdWriteAccelerationStructuresPropertiesKHR`, and copies the 64-bit compacted size to a destination buffer; `CompactAccelerationStructure` then runs `vkCmdCopyAccelerationStructureKHR` (`COMPACT`) followed by a post-build barrier.

### GPU pass timestamps (`VulkanGpuTimestampFactory`)

Timestamp pools are created only when the graphics queue family reports nonzero `TimestampValidBits`, reading `timestampPeriod` from `VkPhysicalDeviceLimits`. `Write` emits `vkCmdWriteTimestamp` at `BOTTOM_OF_PIPE`. Unlike Direct3D 12, **`Resolve` is intentionally a no-op**: avoiding `vkCmdCopyQueryPoolResults` with `VK_QUERY_RESULT_WAIT_BIT` prevents stalling the queue front-end. Instead, once the submission fence retires, `TryRead` calls `vkGetQueryPoolResults` directly from the host with `VK_QUERY_RESULT_64_BIT` alone.

---

## The frame loop

Presenting a frame in Vulkan is a delicate choreography between CPU command recording, GPU execution, and the operating system's display compositor. `VulkanFramePresenter.Present` encapsulates the entire **wait → acquire → record → submit → present** cycle and translates swapchain status codes into a clean outcome enum instead of throwing exceptions:

```mermaid
flowchart TD
    Wait["1. Wait in-flight fence"]
    Acquire["2. vkAcquireNextImageKHR"]
    Record["3. recordAcquiredImage(imageIndex)"]
    Submit["4. vkQueueSubmit (signal renderFinished)"]
    Present["5. vkQueuePresentKHR"]
    Recreate["Outcome: RecreatePresentationResources"]
    Reset["Outcome: ResetVulkanResources"]
    Skip["Outcome: Skipped"]

    Wait --> Acquire
    Acquire -->|"Success or suboptimal"| Record
    Record --> Submit
    Submit --> Present
    Acquire -->|"OutOfDate"| Recreate
    Present -->|"OutOfDate or suboptimal"| Recreate
    Acquire -->|"DeviceLost or SurfaceLost"| Reset
    Present -->|"DeviceLost or SurfaceLost"| Reset
    Wait -->|"NotReady or timeout"| Skip
    Acquire -->|"NotReady or timeout"| Skip
```

```csharp
using Puck.Vulkan;

VulkanFramePresentationOutcome outcome = presenter.Present(
    commandResources: commands,
    frameSynchronization: sync,
    logicalDevice: device,
    recordAcquiredImage: imageIndex =>
    {
        // Runs after the fence wait: every prior submission for this ring
        // slot has retired, so recording cannot race the GPU.
    },
    swapchain: swapchain
);

switch (outcome.Result)
{
    case VulkanFramePresentationResult.Presented:
        // outcome.ImageIndex is valid.
        break;
    case VulkanFramePresentationResult.Skipped:
        // Not ready; try next tick.
        break;
    case VulkanFramePresentationResult.RecreatePresentationResources:
        // Rebuild swapchain and framebuffers.
        break;
    case VulkanFramePresentationResult.ResetVulkanResources:
        // Device or surface lost; recover.
        break;
}
```

Four subtle engineering details make this loop rock-solid under validation layers and real window managers:

1. **2-slot presentation ring (`PresentFrameRingSize = 2`)**: `VulkanRenderer` keeps two sets of `VulkanCommandResources` and `VulkanFrameSynchronization`, and `SurfaceCompositor` keeps a matching 2-set descriptor ring (`DescriptorSetRingSize = 2`), cycling descriptor sets whenever the source image view changes so neither command buffers nor descriptor sets are overwritten while the other slot is still in flight. `VulkanSurfacePresenter.BeginFrame` waits only on the active slot (`WaitForFrameSlot`), never stalling the entire GPU with `WaitIdle`.
2. **Safe `SuboptimalKhr` handling**: When `vkAcquireNextImageKHR` returns `VK_SUBOPTIMAL_KHR`, that is still a *success* code with a pending signal on the `ImageAvailableSemaphore`. Abandoning the frame immediately would leave a semaphore signal orphaned (`VUID-vkDestroySemaphore-semaphore-01137`). The presenter therefore finishes rendering and presenting the frame, letting `vkQueuePresentKHR` report suboptimal and trigger swapchain recreation safely afterward.
3. **Closed-loop present pacing (`VK_KHR_present_id` + `VK_KHR_present_wait`)**: When supported, each present chains a monotonic `VkPresentIdKhr`. `RecordPresentTiming` polls the *N−2* present non-blockingly (`0 ns`) to feed real display-confirmed timestamps to the host pacer, and under `Fifo` (VSync), `TryWaitForPresentQueue` waits up to `50 ms` on *N−2* so the CPU stays tightly phase-locked to the monitor. If `4` consecutive waits time out (for example, an occluded window, remote desktop, or capture layer), it automatically degrades to `0 ns` polling until a present displays again.
4. **SDR and HDR swapchain selection (`VulkanSwapchainFactory.SelectOutput`)**: Enables `VK_EXT_swapchain_colorspace` when offered so HDR displays advertise `HDR10_ST2084_EXT` and `EXTENDED_SRGB_LINEAR_EXT`. If `PresentationOptions.ColorSpace` asks for HDR and the surface offers that pair, it selects it; otherwise it chooses an `SRGB_NONLINEAR_KHR` SDR pair preferring the caller's format or `DisplayOutput.SdrFormats` order regardless of the surface's reported order, throwing `NotSupportedException` naming the offered `VkFormat`s if none match. The swapchain's render pass (`PresentRequestOf`, ending in `PRESENT_SRC_KHR`) is layout-compatible with the `SurfaceEncoder` pipeline leased for `PresentDescription(format)`.

### Offscreen submission and host readback

For headless work or single-shot GPU tasks, `VulkanQueueSubmitter.SubmitAndWait` batches command buffers into one submit and waits through `VulkanFenceWait`. Reading an image back to the CPU uses the backend-neutral `GpuSurfaceReadback` and `GpuReadbackCopy.RecordImage`: after copying the image into a `HostCachedCoherent` readback buffer, it records an explicit `CopyWrite/Transfer` → `HostRead/Host` buffer barrier (`MakeHostVisible`), because a retired fence alone does not guarantee device writes are visible to the CPU cache in Vulkan's memory model.

---

## Waiting on another device

On Windows, Direct3D 11 media pipelines (cameras and desktop capture) run on a separate Direct3D 11 device. A Vulkan host allocates the shared textures and shared fence on a headless Direct3D 12 device pinned to the same render adapter LUID (`DirectXGpuSurfaceExportProvider.OpenExportDevice`) and imports both into Vulkan—achieving zero-copy, zero-CPU-wait synchronization:

- **Direct3D 11 producer → Vulkan consumer**: `VulkanGpuSurfaceTransferFactory.TryImportFence` imports the D3D12 shared fence's NT handle into a timeline `VkSemaphore` (`VulkanSharedFence`, using `VK_KHR_external_semaphore_win32` and `VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_D3D12_FENCE_BIT`). `VulkanSurfaceImport` imports the D3D12 shared texture via `VK_KHR_external_memory_win32` (`VK_EXTERNAL_MEMORY_HANDLE_TYPE_D3D12_RESOURCE_BIT` + `VkMemoryDedicatedAllocateInfo`). When a render node samples the leased image, `IGpuQueueSubmitter.AddExternalWait` skips already-reached values and attaches outstanding `(semaphore, value)` waits at `VK_PIPELINE_STAGE_ALL_COMMANDS_BIT` to the next submission's `VkTimelineSemaphoreSubmitInfo`.
- **Vulkan producer → Direct3D 11 consumer**: `TryImportWritable` creates a `VulkanImportedWritableImage` wrapping a D3D12 simultaneous-access texture and shared fence. Between writes, the external reader owns the image; two pre-recorded `SIMULTANEOUS_USE` command buffers transfer queue-family ownership between `GraphicsQueueFamilyIndex` and `VK_QUEUE_FAMILY_EXTERNAL` while keeping the image in `VK_IMAGE_LAYOUT_GENERAL`:
  - `CompleteWrite()` submits the release barrier together with the timeline semaphore's next value in one `VulkanQueueSubmitter.Signal` batch.
  - `BeginWrite()` submits the acquire barrier ahead of the next writing submission.
- **Same-device probes (Windows and Linux)**: Camera views and probe outputs consumed on the render device itself require no external-memory or external-semaphore extensions at all. Publishing a slot only after its writing submission has entered the queue means the reader's pipeline barriers automatically order its reads after all earlier submissions in the queue's submission order ([Vulkan synchronization specification](https://docs.vulkan.org/spec/latest/chapters/synchronization.html)).

---

## Validation

Pass `--debug-layers [basic|full]` (`GpuValidation`) to attach `VK_LAYER_KHRONOS_validation` and a debug-utils messenger during instance creation (`VulkanInstanceCreateChain`):

| Level | CLI flag | What it enables | Output & practical use |
|---|---|---|---|
| `Basic` | `--debug-layers` or `--debug-layers basic` | `VK_LAYER_KHRONOS_validation` + **`VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT`** (`VK_EXT_validation_features`). | Flags missing or under-scoped barriers as `[vulkan-debug] validation` lines naming `SYNC-HAZARD-*`. Used by every verification verb and gate. |
| `Full` | `--debug-layers full` | `Basic` + **`GPU_ASSISTED`** (instruments shaders for out-of-bounds accesses and shared-memory races) + **`BEST_PRACTICES`** + `VkLayerSettingsCreateInfoEXT` enabling `validate_best_practices_nvidia`. | Hunting level only (very slow). Best-practices advice routes to `[vulkan-debug] best-practices` (`IsBestPractice`) for triage rather than failing runs, while GPU-assisted errors print as `validation ERROR`. |

At startup, Puck logs `[vulkan] validation layer live: ... (basic: synchronization)` or `(full: ...)`—or `[vulkan] validation layer requested but not live: ...` if the SDK layer isn't installed—so a silent run can always be distinguished from an unmonitored one. Both the create-chain messenger and the standalone messenger write through a thread-safe `VulkanDebugOutput` handle that intentionally outlives `vkDestroyInstance` so teardown validation warnings never crash.

### Crash forensics: device faults, address bindings, checkpoints, and breadcrumbs

When a GPU hangs or page-faults (`VK_ERROR_DEVICE_LOST`), Vulkan provides several optional extensions that Puck layers together automatically to pinpoint the exact shader, pass, and resource:

1. **Fault report (`VK_EXT_device_fault`, `VulkanDeviceFault`)**: Enabled automatically whenever supported (binary crash dumps stay off). On `VK_ERROR_DEVICE_LOST`, Puck queries the driver once, retaining and printing the fault description, typed GPU fault addresses (`read invalid`, `write invalid`, `execute invalid`, instruction-pointer faults) with precision, and vendor fault codes/data into both stderr and `DeviceLostException`. (Because Vulkan has no API to hardware-remove a healthy device, `gpu.faults remove` synthesizes a device loss just like `gpu.faults lose`.)
2. **Virtual-address lookup (`VK_EXT_device_address_binding_report`, `VulkanDeviceAddressBindings`)**: Created on `VulkanInstance` whenever `VK_EXT_debug_utils` is available (**even with validation off**), and enabled on any logical device supporting the extension. It continuously tracks live GPU virtual address ranges, keeps a **16,384-entry circular history** of recently unbound ranges, and cross-references every faulting address from `VK_EXT_device_fault` to report:
   - Any currently bound object covering that address (with its debug name).
   - Recently unbound objects at that address (`unbound N reports ago`).
   - The two nearest bound neighbors below and above an unmapped address.
   - **Negative 32-bit wrapped-offset suspects** (checking `low - 4 GiB` within `1 MiB`, a common sign of an unsigned underflow indexing a buffer).
3. **NVIDIA diagnostic checkpoints (`VK_NV_device_diagnostic_checkpoints`, `VulkanDeviceCheckpoints`)**: The Vulkan peer to Direct3D 12's DRED breadcrumbs. Every `BeginDebugGroup` marks the command buffer with `vkCmdSetCheckpointNV`; after `VK_ERROR_DEVICE_LOST`, Puck reads the graphics queue's checkpoints to report the last pass started (`TOP_OF_PIPE`) and the last pass whose predecessors finished (`BOTTOM_OF_PIPE`).
4. **Live queue breadcrumbs (`VK_AMD_buffer_marker`, `VulkanBufferMarkers`)**: When `GpuDeviceOptions.Breadcrumbs` is enabled on supporting drivers, Puck writes live `(label, sequence)` markers into a 16-byte `HostCachedCoherent` buffer at `TOP_OF_PIPE` and `BOTTOM_OF_PIPE` on every debug group and recorded step (`Dispatch`, `Clear*`, `Copy*`). If a fence wait stalls while the device is *still alive*, `GpuFenceWait` prints the active GPU pass immediately without waiting for a driver TDR.

---

## GPU captures

Capture support uses RenderDoc via `RenderDocCaptureTool` (`Puck.Launcher`):

- Launch with **`--capture-tool renderdoc`**, which loads `renderdoc.dll` (Windows) or `librenderdoc.so` (Linux) and binds `RENDERDOC_API_1_6_0` *before* `vkCreateInstance` so RenderDoc's implicit Vulkan layer intercepts the instance and device cleanly (with its overlay disabled). PIX captures Direct3D 12 only, so `--capture-tool pix` refuses Vulkan boots.
- Run **`gpu.capture <path> [<frames>]`** (`GpuFrameCapture`, up to 16 frames) in the console. RenderDoc writes one `.rdc` file per frame (`<path>_capture.rdc`, `<path>_capture_2.rdc`, …), bracketing every submission in the frame (for example, five submissions in a steady debug-world frame from spawn, or nine with portal windows in view).
- Every render-graph pass, upload, copy, and display encode carries `VK_EXT_debug_utils` labels (`world/sdf.world$views`, `display-encode`) so events are easy to navigate in `qrenderdoc`.
- For automated inspection without opening the GUI, export the full API call log (every barrier, stage, access, copy, and object debug name) to XML, or export CPU timings to Chrome trace format:

```powershell
renderdoccmd convert -f <file>.rdc -o <file>.zip.xml -c zip.xml
renderdoccmd convert -f <file>.rdc -o <file>.chrome.json -c chrome.json
```

> [!TIP]
> A single debug-world `.rdc` capture can be tens to hundreds of megabytes. Delete capture files once you finish inspecting them.

---

## Debug names

Objects receive deterministic names (`GpuObjectName`, such as `sdf.world/program[1]` or `overlay/pass`) defined by [GPU object names](../reference/abstractions.md#gpu-object-names).

`VulkanGpuObjectNaming` applies names through `vkSetDebugUtilsObjectNameEXT` (using stack-allocated UTF-8 buffers for names under 256 bytes) and registers them in `VulkanDeviceAddressBindings` whenever **any** of these is true:

- `--debug-layers` is enabled,
- `--capture-tool` is enabled, or
- `VK_EXT_device_address_binding_report` is active on the logical device (so crash address-binding reports name faulting objects even in normal runs).

When none of those is active, naming returns before formatting any string. Naming covers 10 object kinds: `Buffer`, `CommandBuffer`, `CommandPool`, `DescriptorPool`, `DescriptorSet`, `Image`, `ImageView`, `Pipeline`, `RenderPass`, and `TimestampPool`. Under validation, leak reports display the name in brackets right after the handle—for example, `VkBuffer 0x30000000003[law/leaked]`.

---

## Constraints and invariants

Follow these rules whenever you extend or modify `Puck.Vulkan` or `Puck.Vulkan.Presentation`:

- **Never call raw `vk*` entry points outside an `IVulkan*Api` / command table.** Add missing procedures to `VulkanInstanceCommands` or `VulkanDeviceCommands` and expose them through the appropriate API interface.
- **Every handle has one owner and one destroy guard.** Each `Vulkan*` interop wrapper disposes its handle once through `Commands.Destroy`; respect reverse-creation teardown order and never double-wrap a handle.
- **Keep `Vk*` structs spec-faithful.** Bindings in `Bindings/` are byte-identical ABI mirrors of `vulkan_core.h` (the 8 unions/fixed-array flattenings that deviate are explicitly marked `EXCEPTION` in their `<remarks>`).
- **Treat swapchain status codes as outcomes, not exceptions.** Use `.ThrowIfFailed(op, device)` for real failures, but let `VulkanFramePresenter` route `SuboptimalKhr`, `ErrorOutOfDateKhr`, and `NotReady` cleanly.
- **Every off-pump creation holds the device.** Any creation or descriptor write that can run outside the pump thread must go through `GpuCreationDoor` or `IVulkanDeviceContext.HoldDevice()` so `VulkanLogicalDevice.Dispose` waits for it before destroying `VkDevice`.
- **Keep `GraphicsQueue` and `PresentQueue` as queue doors.** Accessing them flushes open `VulkanSubmissionBatch` entries and issues pending sparse binds so operations execute in strict submission order.
- **Never block the frame thread on `vkAllocateMemory`.** Frame-thread allocation paths that can retry enter `GpuMemoryProvisioning.Defer()` and handle `GpuMemoryRefusedException.Deferred`.

---

## Verification

`tests/Puck.Vulkan.Tests` contains **26 test classes** (plus shared `NativeTraps` and `SignaledFences` helpers) organized across device-free driver simulations and live GPU validation:

| Tier | Count | What it verifies |
|---|---|---|
| **Core, memory & layout laws** | 11 classes | Unmanaged marshalling cleanup (`VulkanMarshalLawTests`), zero-handle destroy guards and memory accounting (`VulkanDestroyGuardLawTests`), boot-chain rollback at every link (`VulkanDeviceChainCleanupLawTests`), device ownership across recreation, buffer/image/arena pooling (`VulkanBufferLawTests`, `VulkanImageLawTests`, `VulkanMemoryArenaLawTests`), grouped layouts and binding floors (`VulkanGroupedBindingFloorLawTests`, `VulkanGroupedBindingLawTests`, `VulkanGroupedPipelineLayoutLawTests`), and validating every compiled `.spv` shader in `Puck.World` (`VulkanShaderCapabilitiesLawTests`). |
| **Recording, presentation & fault laws** | 14 classes | Partial-area clear render passes (`VulkanAttachmentLawTests`), barrier batching (`VulkanBarrierRunLawTests`), 3-tier `DrawIndirectCount` (`VulkanIndirectCountLawTests`), submission batching and sparse timeline joins (`VulkanSubmissionBatchLawTests`), swapchain format selection and 4-miss present-wait fallback (`VulkanSwapchainFormatLawTests`, `VulkanPresentWaitLawTests`), presenter composition, readback barriers and cross-device handoff (`VulkanSurfaceReadbackLawTests`, `VulkanSurfaceTransferLawTests`, `VulkanImportedWritableImageLawTests`), and validation chains, debug output lifetime, device faults, and checkpoints (`VulkanInstanceCreateChainLawTests`, `VulkanDebugOutputLifetimeLawTests`, `VulkanDeviceFaultLawTests`, `VulkanDeviceCheckpointsLawTests`). |
| **Live GPU validation** | 1 class (`[Trait("Category", "Gpu")]`) | `VulkanValidationLivenessTests` creates a real `VulkanInstance` and `VulkanLogicalDevice` on Windows (skipping off Windows or when the loader/validation layer is absent) to prove a deliberate invalid API call reaches `[vulkan-debug] validation ERROR` and a leaked named `VkBuffer` reports `[law/leaked]` at teardown. |

Run the test suite with:

```powershell
dotnet test tests/Puck.Vulkan.Tests/Puck.Vulkan.Tests.csproj -c Release
```

Live frame behavior is verified by booting `Puck.World` on Vulkan (`backend: vulkan`) with `--debug-layers`, inspecting `world.counters` (`gpu.queue`, `memory.vulkan`, `pipeline-cache.vulkan`, `procedures.vulkan`) and `world.shaders.status`, and comparing RenderDoc captures beside Direct3D 12.

---

## Packaging

`ByteTerrace.Puck.Vulkan` (`src/Puck.Vulkan/Puck.Vulkan.csproj`) is a packable NuGet library depending only on `Puck.Abstractions` and `Puck.Shaders`—with no dependency on `Puck.Platform`, no concrete allocator, no windowing library, and no shader compiler. `Puck.Launcher.Windows`, `Puck.Launcher.Linux`, and `Puck.Cli.Worlds` reference `Puck.Vulkan.Presentation`, which pulls in `Puck.Vulkan` and wires presentation and host services.

---

## Related documentation

- [Rendering overview](README.md) — how Puck's renderer turns world documents into frames.
- [Direct3D 12 backend](directx.md) — the Windows Direct3D 12 peer to this backend.
- [Seam abstractions](../reference/abstractions.md) — the backend-neutral GPU, presentation, and object-naming contracts.
- [Shader manifests, pipelines, and compilation](../reference/shaders.md) — pass interfaces, region copies, memory budgets, and the display encode.
- [Hosting and render lifecycle](../reference/hosting.md#render-lifecycle-and-publication) — how hosts recover from device loss.
- [Engine overview](../overview.md) and [Project map](../project-map.md) — where the GPU backends sit in the full solution.
- [API reference](../api/index.md) — generated member documentation.
