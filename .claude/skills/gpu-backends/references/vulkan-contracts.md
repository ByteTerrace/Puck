# Vulkan contracts

Distilled invariants for `Puck.Vulkan` and `Puck.Vulkan.Presentation`. Full guide: [Vulkan backend](../../../../docs/rendering/vulkan.md).

## Bindings, command tables, and teardown

- **No raw `vk*` calls outside APIs:** Expose every entry point via `VulkanInstanceCommands` / `VulkanDeviceCommands` resolved once through `VulkanProcResolver` and wrapped behind `IVulkan*Api` seams. Keep `Bindings/` structs ABI-faithful to `vulkan_core.h`.
- **Single destroy guard & unmanaged allocation:** Dispose every native handle once through `Commands.Destroy` (returns `VulkanMemoryArena` slices before destroying handles and decrements `memory.vulkan`); create/destroy in strict reverse creation order. Allocate unmanaged temporary arrays via the injected `IAllocator` (`VulkanMarshalHelpers`).
- **Device loss tears down `VkInstance` too:** `ReleasePresentation` preserves device resources across backend switches, whereas `RecreateDevice` tears down everything including `VulkanInstance` to avoid driver crashes reusing stale instances after removal.
- **No raw `vkDeviceWaitIdle`:** Drain via slice-looped empty fence waits on graphics and present queues (`VulkanFenceWait`).

## Physical selection, SPIR-V gates, memory, and sparse buffers

- **Vulkan 1.3 floor & capability gate:** `VulkanPhysicalDeviceSelector.Select` requires Vulkan 1.3+, graphics + present support, and mandatory core/promoted/subgroup features (`VulkanLogicalDeviceFactory`). `VulkanShaderCapabilities.Require` rejects unapproved SPIR-V `OpCapability` opcodes up front (`VulkanShaderCapabilitiesLawTests`).
- **Arena & sparse bindings (`VulkanMemoryArena`, `VulkanGpuMappedBuffer`):** Segregate buffers vs. images in `64 MiB` blocks (`bufferImageGranularity`) and keep a `4 MiB` sparse page pool; auto-chain `DEVICE_ADDRESS` when `RayQuery` is enabled. `VulkanQueueTimeline.BindSparse` must signal the binary `m_joined` semaphore into an empty graphics-queue wait so Khronos `SyncValidator` stays synchronized.
- Join sparse bindings at the union of their first accessing stages. A staged upload uses compute and a page copy-back uses transfer. Keep external semaphore waits at all commands.
- **2 GiB view cap & readback visibility:** `VulkanLogicalDevice.MaxStorageBufferBytes` clamps storage buffer views to `int.MaxValue` for NVIDIA compatibility. `GpuReadbackCopy.RecordImage` uses `HostCachedCoherent` memory plus an explicit `TransferWrite` → `HostRead` barrier (`MakeHostVisible`).
- **Set validation:** Keep per-set tracking (`VulkanDescriptorSetGroups`) accurate; storage/descriptor pools are independent `VkDescriptorPool`s so `CanAdmit` is always `true`.

## Render passes, caches, presentation, and forensics

- **Partial-clear twin pass & Y-flip:** `VulkanGpuRenderPass` builds a compatible twin pass when `Load == Clear` so sub-rectangle clears preserve surrounding atlas tiles instead of discarding via `UNDEFINED`. Maintain negative-height viewports in `BeginRenderPass` so `+Y` clip space matches D3D12.
- **Non-blocking pipeline cache:** `VulkanPipelineCache` uses `TryEnterWriteLock(0)` on background flushes (preventing NVIDIA concurrent `vkGetPipelineCacheData` crashes) and validates the 32-byte UUID/vendor/device header before seeding.
- **Safe presentation & pacing (`VulkanFramePresenter`):** Route `ErrorOutOfDateKhr`, `SuboptimalKhr`, `NotReady`, and `DeviceLost`/`SurfaceLost` as `VulkanFramePresentationResult` outcomes—finish presenting on `vkAcquireNextImageKHR` `SuboptimalKhr` so `ImageAvailableSemaphore` is never orphaned (`VUID-vkDestroySemaphore-semaphore-01137`). Respect the 4-timeout fallback on `VK_KHR_present_wait` and 2-slot frame/descriptor rings (`PresentFrameRingSize`, `DescriptorSetRingSize`).
- **Validation & forensics:** `--debug-layers basic` attaches `SyncValidator` (`SYNC-HAZARD-*`); `full` adds GPU-assisted and best-practices checks. Crash reports combine `VK_EXT_device_fault`, `VK_EXT_device_address_binding_report` (active whenever `VK_EXT_debug_utils` is present), `VK_NV_device_diagnostic_checkpoints`, and `VK_AMD_buffer_marker`. Use `--capture-tool renderdoc` (PIX is D3D12-only).
