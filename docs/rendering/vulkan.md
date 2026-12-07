# Vulkan backend substrate

Puck.Vulkan provides a self-contained Vulkan layer for the Puck engine. It
loads the native Vulkan loader, mirrors the structures it needs, and exposes
small interface-driven APIs so the renderer is built and tested against seams
rather than raw `vkXxx` calls.

It carries **no windowing and no shader compilation**: native window handles arrive as
`NativeSurfaceBinding`/`NativeDisplayKind` from `Puck.Abstractions`, and compiled SPIR-V arrives
as `ShaderStageInfo` from `Puck.Shaders`. This library consumes those and talks to the GPU.

Unmanaged marshaling memory comes through an injected `IAllocator` (`Puck.Abstractions`): the native
API classes take it via constructor, so this library has **no hard dependency on a concrete allocator
or on `Puck.Platform`**. The composition root binds the concrete (e.g. `services.AddPuckAllocator()`).

```text
namespaces  Puck.Vulkan (+ .Bindings, .Interop, .Interfaces, .Apis, .Factories, .Messages)
target      net11.0
deps        Puck.Abstractions (display / surface kinds, IAllocator), Puck.Shaders (shader stage info)
```

> **Everything in this library is public by design.** It is the engine's low-level GPU
> substrate; visibility is intentionally wide so higher layers and tests can reach the
> unsafe plumbing. Do not "tidy up" by reducing accessibility. Every public type and member
> is XML-documented and validated against the official Vulkan specification.

## Key features

- *No binding generator, no wrapper library:* the loader is resolved and every struct is
  mirrored by hand against the Vulkan spec, behind small, interface-driven APIs.
- *A resilient frame loop:* `VulkanFramePresenter.Present` turns swapchain lifecycle codes
  (`SuboptimalKhr`, `ErrorOutOfDateKhr`, not-ready) into an actionable outcome enum instead of
  exceptions, and only (re)records a frame's command buffer after its in-flight fence proves
  prior work retired.
- *Scored physical-device selection:* `VulkanPhysicalDeviceSelector` keeps only devices that
  expose both a graphics- and a present-capable queue family, then scores discrete over
  integrated over virtual over CPU.
- *Injected allocation, no hard `Puck.Platform` dependency:* unmanaged marshaling memory comes
  through an injected `IAllocator`, so this library has no dependency on a concrete allocator
  or platform implementation.

---

## Structure

The library is six cooperating layers, one per folder. Read them as a stack: **Bindings**
at the bottom (raw data), **Factories** plus the frame presenter at the top (the entry
points you call into).

| Folder | Prefix | What lives here |
|--------|--------|-----------------|
| `Bindings/` | `Vk*` | Blittable, P/Invoke-shaped mirrors of Vulkan structs & enums (`VkResult`, `VkImageCreateInfo`, `VkPhysicalDeviceType`, …). |
| `Messages/` | `Vulkan*Request` / `…Result` | `readonly record struct` parameter / return bundles for factory & API calls. |
| `Interfaces/` | `IVulkan*Api`, `IVulkan*Factory` | The contracts—the dependency-injection / mocking seam. |
| `Apis/` | `VulkanNative*Api` | Thin implementations that call the native `vkXxx` entry points through the instance or device command table, grouped by concern. |
| `Factories/` | `Vulkan*Factory` | Build `Interop` objects from request **Messages** by driving the **Apis**. |
| `Interop/` | `Vulkan*` | `IDisposable` wrappers that **own a native handle** (`VulkanInstance`, `VulkanLogicalDevice`, `VulkanSwapchain`, …), the command tables, and the loader. |

### The factory pattern

Every resource follows the same shape, so the whole graph is injectable and the native
calls are mockable in tests:

```text
IVulkan{Thing}Factory.Create(request) ─drives→ IVulkan{Thing}Api (vkXxx) ─returns→ Vulkan{Thing}  (IDisposable handle owner)
```

An API class is constructed once and shared; a factory holds the API(s) it needs and turns
a typed request into a live, owning wrapper.

Plus a handful of top-level helpers: `VulkanException`, `VulkanResultExtensions`,
`VulkanFramePresenter`, `VulkanPhysicalDeviceSelector`, `VulkanQueueSubmitter`,
`VulkanNativeLibrary`, `VulkanMarshalHelpers`, `Utf8StringArray`, `VulkanPipelineLayouts`, and small
value types (`VulkanQueueFamilySelection`, `VulkanPushConstantBinding`, `VulkanVertexBufferBinding`).

---

## Capabilities

| Concern | Factory | API(s) | Interop result |
|---------|---------|--------|----------------|
| Instance | `IVulkanInstanceFactory` | `IVulkanInstanceApi` | `VulkanInstance` |
| Surface | `IVulkanSurfaceFactory` | `IVulkanSurfaceApi` | `VulkanSurface` |
| Physical device |—(`VulkanPhysicalDeviceSelector`) | `IVulkanPhysicalDeviceApi` | `VkPhysicalDevice` |
| Logical device + queues | `IVulkanLogicalDeviceFactory` | `IVulkanLogicalDeviceApi` | `VulkanLogicalDevice` |
| Swapchain | `IVulkanSwapchainFactory` | `IVulkanSwapchainApi`, `IVulkanSwapchainSupportApi` | `VulkanSwapchain` |
| Render pass | `IVulkanRenderPassFactory` | `IVulkanRenderPassApi` | `VulkanRenderPass` |
| Framebuffers | `IVulkanFramebufferSetFactory` | `IVulkanFramebufferSetApi` | `VulkanFramebufferSet` |
| Shader module | `IVulkanShaderModuleFactory` | `IVulkanShaderModuleApi` | `VulkanShaderModule` |
| Graphics pipeline | `VulkanGpuPipelineFactory` (`IGpuPipelineFactory`) | `IVulkanGraphicsPipelineApi` | `VulkanGraphicsPipeline` |
| Command buffers | `IVulkanCommandResourcesFactory` | `IVulkanCommandResourcesApi`, `IVulkanCommandBufferRecordingApi` | `VulkanCommandResources` |
| Frame sync | `IVulkanFrameSynchronizationFactory` | `IVulkanFrameSynchronizationApi` | `VulkanFrameSynchronization` |
| Buffers (every usage) |—(`VulkanBuffer.Create`) | `IVulkanBufferApi` | `VulkanBuffer` |
| Descriptors / samplers |—| `IVulkanDescriptorApi` |—|
| Frame present |—(`VulkanFramePresenter`) | `IVulkanFramePresentationApi` |—|
| Offscreen image |—| `IVulkanOffscreenImageApi` |—|

---

## The native loader

`VulkanNativeLibrary` resolves and lazily loads the platform loader—`vulkan-1` on Windows,
`libvulkan.so.1` on Linux and FreeBSD, `libvulkan.1.dylib` on Apple platforms, and
`libvulkan.so` on Android. Override it **before the first Vulkan call** when you need a
specific loader (for example, a console SDK backend):

```csharp
using Puck.Vulkan.Interop;

VulkanNativeLibrary.LibraryPathOverride = "/path/to/libvulkan.so.1"; // throws if set too late
```

---

## Command tables

Every entry point is resolved once, when its instance or device is created, into one
table that every API reads:

- `VulkanInstanceCommands` holds the instance-level entry points, including the
  physical-device and surface queries, resolved through `vkGetInstanceProcAddr` inside
  `IVulkanInstanceApi.CreateInstance`. `VulkanInstance.Commands` owns it.
- `VulkanDeviceCommands` holds the device-level entry points, resolved through
  `vkGetDeviceProcAddr` inside `IVulkanLogicalDeviceApi.CreateLogicalDevice`, so each call
  goes straight to the driver rather than through the loader's dispatch trampoline.
  `VulkanLogicalDevice.Commands` owns it, and destroying the device disposes it.

Each table's constructor also takes the `VulkanProcResolver` it resolves through. The
host registers one resolver over the loader, whose `vkGetInstanceProcAddr` and
`vkGetDeviceProcAddr` load on its first resolution, and the native instance and device
APIs take it through their constructors; a law builds a resolver over lookups that stand
in for the driver, so its tables are built exactly as real ones are.

The APIs take the table itself, not a raw `VkDevice` or `VkInstance`, so a call is one
field load and one indirect call, with no lookup. Code that needs the raw handle reads
`Handle` from the table. Core entry points are required, and a missing one fails table
creation. An extension entry point is `null` when its extension is not enabled, and the
caller checks it. Swapchain creation, for example, checks the whole `VK_KHR_swapchain` set
once, so acquire and present call straight through.

The backend-neutral `IGpu*` services carry no device value. The renderer creates them
with itself as their device context (`IGpuDeviceContext.Services`), and each `VulkanGpu*`
adapter reads the table from that context's logical device when it makes a call.

Every buffer goes through one `IVulkanBufferApi`. A caller states the buffer's usage
(`VulkanBufferUsageFlags`), the memory it needs (`VulkanBufferMemory`), and its size;
`Create` makes the buffer, picks a memory type, allocates and binds the memory, and returns
`VulkanBufferHandles`, and `Destroy` releases them. The API also maps and unmaps the memory.
`VulkanBuffer` owns one buffer when a caller wants an owner: it maps a host-coherent buffer
once and keeps it mapped, and it implements the neutral buffer interfaces: a storage buffer,
or a geometry buffer created with the vertex and index usages its `GpuBufferUsage` declares.

Every image is a `VulkanGpuImage`, created with the Vulkan usage its declared
`GpuImageUsage` maps to (`VulkanGpuFormats.ToVkImageUsage`: a color image is also a
transfer source and destination, a depth image only a depth attachment) and viewed
through the aspect its format needs. An image whose view cannot be created is destroyed
with its memory before the failure propagates, and so is an imported writable image
(`VulkanImportedWritableImage`), whose imported semaphore is destroyed too. A `VulkanGpuRenderPass` is a `VkRenderPass` over the colors and the
optional depth attachment of a `GpuRenderPassDescription`: an attachment that loads
begins in its attachment layout, one that clears or discards begins undefined, and a
color attachment ends in its declared final layout. An attachment that begins undefined
loses its whole image, not only the render area, so a pass with a clearing attachment
keeps a compatible twin whose clearing attachments begin in their attachment layout, and
the recorder begins the twin whenever the area is less than the framebuffer
(`VulkanGpuRenderPass.Begun`): a clear then covers the area alone, as `ClearDepthStencilView`
with a rectangle does on Direct3D 12, and a shadow entry's rectangle redraw keeps the rest
of its layer. `VulkanGpuFramebuffer` binds one to
its images' views, and the recorder begins it with one clear value per attachment:
opaque black for a color, the declared `GpuDepthAttachment.ClearDepth` for the depth.
A transition into or out of the depth-attachment layout covers the image's depth aspect.

`VulkanGpuPipelineFactory` creates every graphics pipeline, the presenter's display encode included,
from its description's groups: opaque, with one blend state per color attachment, a
depth-stencil state that tests and writes exactly when the render pass has a depth
attachment, and a dynamic viewport and scissor. `VulkanGpuRecorder` begins a render pass by
setting a viewport of negative height over the area the pass draws, so clip-space +y is the
top of the attachment as on Direct3D 12, and a scissor over the same area. The presenter's
recorder (`VulkanCommandBufferRecorder`) sets the same viewport over the swapchain image, and
its compositor leases the display encode from the device's `GpuPassPipelineCache` for a render pass
in the swapchain's format (`VulkanGpuRenderPass.PresentDescription` over `VulkanSwapchain.Output`'s format);
the swapchain's own render pass is that description's request ending in `PRESENT_SRC_KHR`
(`VulkanGpuRenderPass.PresentRequestOf`), so the two are compatible: attachments and dependencies
match and only a final layout differs. A swapchain is only ever created in a `DisplayOutput`, a
`GpuPixelFormat` and a `DisplayColorSpace`: `VulkanSwapchainFactory.SelectOutput` reads the surface's
format and color-space pairs (the instance enables `VK_EXT_swapchain_colorspace` when the loader has it,
so a surface on an HDR display lists its HDR pairs) and chooses through `DisplayOutput.TrySelect`. A
requested HDR color space (`PresentationOptions.ColorSpace`, which every host leaves at `Srgb`) is taken
when the surface offers it in its format; otherwise the output is SDR, an `SRGB_NONLINEAR_KHR` pair in the
caller's preference when offered, else the first of `DisplayOutput.SdrFormats` (8-bit unsigned
normalized, 8-bit sRGB, 10-bit, half float) the surface offers, whatever the surface's own order. A
surface offering none of them refuses swapchain creation with a `NotSupportedException` naming the
`VkFormat` values it offers. `BindIndexBuffer`
and `DrawIndexed` record `vkCmdBindIndexBuffer` and `vkCmdDrawIndexed`.

| Kind | Usage | Memory |
|---|---|---|
| Storage (host-written) | `Storage` (storage, transfer source, transfer destination) | `HostCoherent` |
| Storage (device-written) | `Storage` | `DeviceLocal` |
| Indirect arguments | `Storage` with `IndirectBuffer` | `HostCoherent`, or `DeviceLocal` when the device writes them |
| Upload staging | `Storage` | `HostCoherent` |
| Geometry | `VertexBuffer`, `IndexBuffer`, or both, as declared | `HostCoherent` |
| Readback | `TransferDestination` | `HostCoherent` |

`HostCoherent` and `DeviceLocal` fail when no permitted memory type carries their
properties; `PreferDeviceLocal` falls back to the first permitted type.
`VulkanMemoryTypes.FindIndex` makes that choice for buffers and images alike.

Every child object is released through `VulkanDeviceCommands.Destroy`, which takes the
object type's `vkDestroy*` entry point from the table and skips a zero handle; its memory
overload also frees the memory bound to a buffer or image. The instance's children, the
surface and the debug messenger, are released the same way through
`VulkanInstanceCommands.Destroy`. Those two skips are the only zero-handle guards in the
backend: every owner, factory cleanup and failed-creation path passes its handles straight
through, zero or not, and a zero handle makes no native call. Surface creation refuses an
instance without `vkDestroySurfaceKHR`, so a surface that exists can always be destroyed.

The neutral `TransitionBuffer` records a `VkBufferMemoryBarrier` over the whole buffer with
the declared access and stage scopes; `MemoryBarrier` records a global `VkMemoryBarrier`.

Layouts are created and destroyed through `VulkanPipelineLayouts`. The compute pipeline API
creates its own for a pipeline described by bindings: an optional descriptor set layout
over the pipeline's bindings, and a pipeline layout over that set and an optional
push-constant range; a failed creation leaves neither alive. A pipeline described with a
`GpuPipelineLayoutDescription`, which every graphics pipeline is, takes the layout
`VulkanPipelineLayouts.Create` makes from `VulkanGroupLayouts.Plan` instead: one set layout
per planned set number, empty where no group sits, each binding with the pipeline's stage
flags, and a pipeline layout over every set layout in set order and the planned push range.
`VulkanGpuPipelineFactory` creates it before the pipeline and hands it to the pipeline API,
which neither creates nor destroys a layout it is handed, and the pipeline owns it. The
graphics pipeline API takes only a handed layout (`VulkanGraphicsPipelineCreateRequest`
requires `PipelineLayoutHandle`), and its viewport and scissor are always dynamic state the
drawing command buffer sets.

A `VkDescriptorSet` handle cannot say which group it belongs to, so the logical device's
`VulkanDescriptorSetGroups` (`VulkanLogicalDevice.SetGroups`) records it. A grouped pipeline
records its set layouts under their set numbers for as long as it lives, `AllocateSet`
records a set of one of them under that group and its pool, and `DestroyPool` forgets the
pool's sets. `BindDescriptorSet` binds a set at its group as `firstSet` on either bind point
and refuses, by name, a set bound at any other group; a set of any other layout belongs to
group 0. A group's constant buffer is a uniform buffer descriptor, its separate image a
sampled image in the shader-read-only layout, and its sampler a sampler descriptor.

---

## Marshalling

Arrays a native call reads come from `VulkanMarshalHelpers.AllocateArray<T>`, which copies
a list into one block from the injected `IAllocator`. Extension and layer names go through
`Utf8StringArray`, which owns the pointer array and every NUL-terminated string. Both turn
an allocator's `null` into an `OutOfMemoryException`. If one string of an array cannot be
allocated, the strings already allocated and the array itself are freed before the
exception propagates. Single structures a call reads are stack locals, because every
create call reads them synchronously. Every shader stage names its entry point through
`VulkanMarshalHelpers.MainEntryPoint`, one static `"main"u8` that is never freed.

---

## Result handling

Native calls return `VkResult`. Two extensions on it carry all error handling:

```csharp
using Puck.Vulkan;

result.IsSuccess();                                   // VkResult >= Success
result.ThrowIfFailed(operation: "vkCreateInstance");  // throws VulkanException on failure
```

`VulkanException` carries the failing `Operation` name and the `Result` code. Note that
swapchain status codes (`SuboptimalKhr`, `ErrorOutOfDateKhr`) and not-ready codes are **not**
treated as hard failures by the frame presenter—see below.

A blocking fence wait (`VulkanFenceWait.Wait`) never reports a loss because time passed: it waits
in slices until the fence signals or the driver answers `VK_ERROR_DEVICE_LOST`, so a slow device is
waited for ([device loss](../reference/hosting.md#render-lifecycle-and-publication)).

---

## Quick start—bootstrap order

Resources must be created in a strict order. Assuming the factories are already wired up
(each holding the API dependencies it needs):

```csharp
using Puck.Abstractions.Gpu;
using Puck.Vulkan;
using Puck.Vulkan.Factories;

// 1. Instance — picks the right surface extension for the display kind.
VulkanInstance instance = instanceFactory.Create(
    applicationName: "Puck.World",
    displayKind: NativeDisplayKind.Win32,   // from Puck.Abstractions
    validation: GpuValidation.Basic
);

// 2. Surface — from a native window binding (NativeSurfaceBinding, from Puck.Abstractions).
VulkanSurface surface = surfaceFactory.Create(instance: instance.Commands, binding: nativeSurfaceBinding);

// 3. Physical device — scored selection (see below).
VkPhysicalDevice physicalDevice = new VulkanPhysicalDeviceSelector(physicalDeviceApi: physicalDeviceApi)
    .Select(instance: instance, surface: surface);

// 4. Logical device + queues — enables optional features when supported.
VulkanLogicalDevice device = logicalDeviceFactory.Create(instance: instance, physicalDevice: physicalDevice);

// 5. Presentation chain.
VulkanSwapchain      swapchain    = swapchainFactory.Create(/* device, surface, supportDetails, w, h */);
VulkanRenderPass     renderPass   = renderPassFactory.Create(logicalDevice: device, swapchain: swapchain);
VulkanFramebufferSet framebuffers = framebufferSetFactory.Create(logicalDevice: device, renderPass: renderPass, swapchain: swapchain);

// 6. Pipeline + per-frame resources.
VulkanShaderModule         shader   = shaderModuleFactory.Create(stageInfo: stage, logicalDevice: device);
VulkanGraphicsPipeline     pipeline = pipelineFactory.Create(/* device, renderPass, swapchain, shaders, ... */);
VulkanCommandResources     commands = commandResourcesFactory.Create(logicalDevice: device, commandBufferCount: imageCount);
VulkanFrameSynchronization sync     = frameSyncFactory.Create(logicalDevice: device, renderFinishedSemaphoreCount: imageCount);
```

Every `Vulkan*` wrapper is `IDisposable` and owns its handle—**dispose in reverse creation
order** (per-frame resources → pipeline → framebuffers → render pass → swapchain → device →
surface → instance). A factory that fails partway destroys what it created before the
failure propagates: the instance factory its messenger and instance, and the logical-device
factory its pipeline cache and device when a queue or the cache file fails.
`VulkanRenderer` builds steps 1–4 as one chain and tears down every link it built when any
link fails, so a later attempt starts clean. The swapchain and pipeline factories take several more
parameters, elided as `/* ... */`; consult the factory interface in `Interfaces/` (or the
generated API reference) for the precise signature.

---

## Physical-device selection

`VulkanPhysicalDeviceSelector.Select` enumerates devices, keeps only those that expose
**both** a graphics-capable and a present-capable queue family for the surface, and scores
the rest:

- Base score by device type: discrete `400`, integrated `300`, virtual `200`, CPU `100`.
- `+25` when a single queue family can do both graphics and present (fewer queues).

The highest score wins; it throws if no device supports both graphics and present.

---

## Memory profile

When `VulkanLogicalDeviceFactory` creates a device it reads the physical
device's memory profile beside its identity and hangs it on
`VulkanLogicalDevice.MemoryProfile`; the renderer reports it as
`IGpuDeviceContext.MemoryProfile`. `GpuMemoryProfile.FromVulkan` fills it from
the device type and the memory types and heaps of
`vkGetPhysicalDeviceMemoryProperties`:

- The device-local bytes are the sum of the heaps flagged device-local, and the
  largest device-local heap is the biggest of them.
- The host-visible device-local bytes are the biggest device-local heap that a
  memory type reaches as device-local, host-visible and host-coherent. On a
  discrete adapter that is its aperture, often 256 MiB, and it is zero when
  there is none.
- An integrated or CPU device with such a type is coherent unified memory.

The identity is recorded and never branched on. The profile is branched on in
two places. `GpuMemorySegments.ExpectedPool` names the pool a reservation of
device memory is made in, the adapter's own or the host's on unified memory
(see [the memory budget](../reference/shaders.md#memory-budget)).
`GpuResidency.Select` chooses where a region the host writes every
frame lives from the profile and the region's size. A region within
one-sixteenth (`GpuResidency.HostVisibleShare`) of the host-visible
device-local heap is written in place on coherent unified memory when no
submission reading it is in flight while the host writes, and through a
per-frame ring otherwise, which is every per-frame owner's case. Any other region, and any region on a device that
reports no host-visible device-local memory, is staged and copied by a compute
dispatch. `GpuRegion` writes a region under whichever policy was chosen, over
the neutral buffer, descriptor and recorder interfaces, so both backends share
it. A shader pipeline instance owns every region its graph writes from the host,
a package's (the overlay's buffer) and a host buffer port's (an uploaded source's),
and records their staged copies in one command buffer ahead of its frame's passes,
behind a memory barrier ordering earlier reads before the copies and followed by a
buffer barrier per copied buffer (see
[the region copy](../reference/shaders.md#the-region-copy)). Direct3D 12 fills the same profile from its own queries; see
[its memory profile](directx.md#memory-profile). `pipeline.inspect` prints the
profile and the policy chosen for a pipeline instance's parameter bytes.

`GpuResidency.RingMemory` places a ring's buffers in the device-local aperture
on a discrete adapter that exposes one: `CreateHostVisibleDeviceLocal`
allocates a `DEVICE_LOCAL`, `HOST_VISIBLE` and `HOST_COHERENT` memory type
(Direct3D 12 uses a `GPU_UPLOAD` heap), counted under `memory.vulkan` because
it is the adapter's memory. On unified memory (`GpuMemoryProfile.UnifiedMemory`:
an integrated or CPU device, or Direct3D 12's `UMA`) a ring's buffers are
ordinary host-visible buffers in the device's one pool.

---

## The frame loop

`VulkanFramePresenter.Present` runs the full **acquire → record → submit → present** dance
and turns swapchain lifecycle codes into actionable outcomes instead of exceptions:

```csharp
using Puck.Vulkan;

VulkanFramePresentationOutcome outcome = presenter.Present(
    commandResources: commands,
    frameSynchronization: sync,
    logicalDevice: device,
    recordAcquiredImage: imageIndex => {
        // Called inside the post-fence-wait window — every prior submission has retired,
        // so (re)recording *this one* image's command buffer cannot race the GPU.
    },
    swapchain: swapchain
);

switch (outcome.Result) {
    case VulkanFramePresentationResult.Presented:                     break; // outcome.ImageIndex valid
    case VulkanFramePresentationResult.Skipped:                       break; // frame not ready; try next tick
    case VulkanFramePresentationResult.RecreatePresentationResources: break; // out-of-date/suboptimal: rebuild swapchain + framebuffers
    case VulkanFramePresentationResult.ResetVulkanResources:          break; // device/surface lost: tear down and rebuild
}
```

Two design points worth knowing:

- **Lazy per-image recording.** The command buffer for the acquired image is (re)recorded
  *after* the in-flight fence wait proves prior work retired—via the `recordAcquiredImage`
  callback—so recording never races in-flight GPU work.
- **Careful suboptimal handling.** `SUBOPTIMAL_KHR` is a success code with a *pending*
  semaphore signal, so the presenter renders and presents the frame anyway (the present call
  reports suboptimal again and recreation routes from there), rather than abandoning a
  semaphore mid-signal.

For the simpler "record, then read the results back" case (offscreen rendering, headless
work), `VulkanQueueSubmitter.SubmitAndWait` batches command buffers into a single submit plus
one fence waited through `VulkanFenceWait`. Reading an image back to the CPU is backend-neutral: `GpuSurfaceReadback`
copies it into a readback buffer through `GpuReadbackCopy.RecordImage`, which records a
barrier to the host (`GpuStage.Host`, `GpuAccess.HostRead`) behind the copy, since a
completed submission alone makes no device write visible to the host;
`VulkanSurfaceReadbackLawTests` holds it on Vulkan.

---

## Required GPU features and shader capabilities

The logical-device factory refuses a device, naming what it lacks, unless it reports each of these:

- `fragmentStoresAndAtomics`: the mesh pass's fragments count the texels they write.
- `shaderSampledImageArrayDynamicIndexing`: the SDF screen shading indexes its sources and samplers.
- `geometryShader`: the mesh and glass fragments read their triangle's primitive id.
- `shaderInt64` and `shaderBufferInt64Atomics`: the glass raster keeps its layer list in 64-bit words.
- `shaderClipDistance`: the mesh and shadow passes clip a body at a portal's glass.
- `shaderStorageImageExtendedFormats`: an author's shader interface may declare an `r8` or `rg8`
  storage image.
- `shaderStorageImageWriteWithoutFormat`: a probe kernel writes its output storage image with no
  format qualifier.
- `shaderDrawParameters`: indirect mesh identities are read through `DrawIndex`.
- `shaderDemoteToHelperInvocation`: the view-local character fade's `discard` compiles to
  `OpDemoteToHelperInvocation`.
- `timelineSemaphore`: the device's retirement timeline.
- Subgroup support (`VkPhysicalDeviceSubgroupProperties`): basic operations, arithmetic and
  ballots in compute and fragment stages, and votes in compute stages.

Vulkan guarantees less subgroup support than that: only the compute stage and basic operations
([`VkPhysicalDeviceSubgroupProperties`](https://docs.vulkan.org/refpages/latest/refpages/source/VkPhysicalDeviceSubgroupProperties.html)),
and each `GroupNonUniform*` capability is valid only in a stage where the device reports its
operation class
([`VkSubgroupFeatureFlagBits`](https://docs.vulkan.org/refpages/latest/refpages/source/VkSubgroupFeatureFlagBits.html)).
Real devices report more, but not all of them: most value groups of
[`subgroupSupportedOperations` on gpuinfo.org](https://vulkan.gpuinfo.org/displaycoreproperty.php?core=1.1&name=subgroupSupportedOperations&platform=all)
include basic, vote, arithmetic and ballot, while a few lack arithmetic (187, 699, 1595, 1723) or
report next to nothing (0, 1, 1537). The bar devices report all four: the Steam Machine's RADV
reports them in every graphics and compute stage (`vulkaninfo`), and the RTX 4070 and RTX 2060
are confirmed by a Windows Vulkan boot, which this check would refuse by name if anything were
missing. A device that lacks one cannot run the shipped kernels, so it is refused at creation
rather than failing at its first dispatch.

Before a shader module is created, `VulkanShaderCapabilities` reads the SPIR-V capabilities it
declares and refuses, naming the module and the capability, any capability outside
`VulkanShaderCapabilities.Enabled` (Vulkan core's `Shader` and `ImageQuery`, and the capabilities
the requirements above grant) or outside what the device's optional capabilities enable
(`VulkanShaderCapabilities.Optional`: `RayQueryKHR` for the ray-query probe kernels). A kernel
that needs a new capability therefore fails at startup until the factory requires what grants it
and the list names it. `VulkanShaderCapabilitiesLawTests` reads every SPIR-V module in the
World's own build output, whatever kind of shader output wrote it, and holds each to that list.
The check reads capabilities, not stages: a subgroup capability declared in a stage the factory
does not require it for (a vote in a fragment shader) passes it. Modules compiled while the World
runs (authored shading programs, `world.shaders.reload`) are checked only when they are created.

## Optional GPU features

The logical-device factory probes and enables these only when the device fully supports them;
callers still re-probe before relying on a path, and fall back otherwise:

- **Pipeline executable properties**—`VK_KHR_pipeline_executable_properties` for diagnostics
  (compiled register counts, etc.); nothing reads them back yet.
- **Storage-image reads without a format**—`shaderStorageImageReadWithoutFormat`; no shader
  declares the capability it grants yet.
- **Shader capability floor**—half-precision arithmetic, 16-bit storage and
  subgroup-size control, enabled on a device that reports them for kernels that adopt them.
- **External semaphores and timeline semaphores**—`VK_KHR_external_semaphore_win32` and the
  `timelineSemaphore` feature, which let the device wait on a Direct3D 12 shared fence.
  `IGpuSurfaceTransferFactory.TryImportFence` imports the fence's NT handle into a timeline
  semaphore (`VulkanSharedFence`, `VK_EXTERNAL_SEMAPHORE_HANDLE_TYPE_D3D12_FENCE_BIT`) whose value
  is the fence's, and refuses by name on a device created without the extension.

## Waiting on another device

A Direct3D 11 producer (a camera, a desktop capture) writes into shared targets and signals a
Direct3D 12 shared fence after each write; the consumer's submission waits for the value on the
GPU, with no keyed mutex and no CPU wait on either side. The wait rides the image's lease
(`GpuImageLease.Wait`), and the node that samples the image adds it with
`IGpuQueueSubmitter.AddExternalWait` immediately before the submission that samples it
(`LeaseRetireList.AddWaits`). `VulkanGpuQueueSubmitter` puts every wait added since its last
submission into the next one's wait list: the imported
semaphore, its value in a chained `VkTimelineSemaphoreSubmitInfo`, and
`VK_PIPELINE_STAGE_ALL_COMMANDS_BIT`, so no stage of the batch runs early. A submission with no
command buffers keeps the list. `VulkanQueueSubmitter`'s submits take the wait semaphores and
values directly. The order back, from consumer to producer, is the CPU slot lease the consumer
releases once its own fence has signalled.

The other direction, a Vulkan write a Direct3D 11 device reads (a camera view retained by a
camera-triggered probe on a Direct3D 11 camera graph),
imports what a Direct3D 12 device made: `IGpuSurfaceTransferFactory.TryImportWritable` imports a
Direct3D 12 simultaneous-access texture with the usages the writer declares and a Direct3D 12 shared
fence as a timeline semaphore (`VulkanImportedWritableImage`). Between writes the reader owns the
image: `CompleteWrite` submits, in one batch through `VulkanQueueSubmitter.Signal`, a barrier that
releases the image from the graphics queue family to `VK_QUEUE_FAMILY_EXTERNAL` and the semaphore's
next value, and `BeginWrite` submits the barrier that acquires it back ahead of the next submission
that writes it. Both barriers keep the image in `VK_IMAGE_LAYOUT_GENERAL` and are recorded once, into
command buffers begun for resubmission while pending. `VulkanImportedWritableImageLawTests` pins the
two barriers. The Direct3D 11 reader opens the texture and the fence by their handles and waits for
the value on its own device.

For view- and probe-triggered probes on Windows and Linux alike, a camera view exported to a probe and
a rendered probe's own output ring are images of the render device alone, read and written by a kernel
on that device (`GpuDeviceProbeKernelHost`) on the same queue. Nothing is imported or exported and no
external-memory or external-semaphore extension is involved: a slot is published only after the
submission that wrote it was handed to the submitter, the kernel's submission follows it, and the
kernel's pipeline barriers order its reads after those writes, since a barrier's first
synchronization scope holds every command earlier in the queue's submission order ([Vulkan
specification, "Synchronization and Cache Control": submission order and pipeline
barriers](https://docs.vulkan.org/spec/latest/chapters/synchronization.html); [Arntzen, "Yet another
blog explaining Vulkan synchronization"](https://themaister.net/blog/2019/08/14/yet-another-blog-explaining-vulkan-synchronization/),
which states the same: a barrier waits on every command submitted to the queue before it). The
reader holds the slot until its own fence has signalled, so the producer's next write is not
recorded under the read.

---

## Pipeline cache

Every logical device owns a `VulkanPipelineCache`. `VulkanLogicalDeviceFactory`
creates it with the device, seeded from the file kept for that device and
driver, and passes it to every `vkCreateComputePipelines` and
`vkCreateGraphicsPipelines` call. The cache file writes it back to disk in the
background once creations have been quiet for `GpuPipelineCacheFile.WriteQuiet`,
or once the oldest creation it owes has waited `GpuPipelineCacheFile.WriteLatest`
while they keep coming, and
the device writes what is still owed before it is destroyed. No pipeline
build writes the file itself, so a cold start writes it a handful of times
rather than once a pipeline. The cache is internally synchronized, so
pipelines may be created on several threads at once; reading its data for a
write waits for the creations in flight, which the quiet period makes rare.

A file is loaded only when its header matches the device: header version one,
the device's vendor and device IDs, and its `pipelineCacheUUID`, which the
device identity records as `pipeline-cache.uuid`. A file that
fails that check, or that `vkCreatePipelineCache` refuses, is reported on
standard error as `[pipeline-cache] discarded <path>: <reason>`, and the cache
starts empty. A hit is read from creation feedback (core in Vulkan 1.3): a
creation the driver marks as answered by the application's pipeline cache. A
driver that reports no valid feedback counts every creation as a miss.

The file lives under the device cache root (`WorldCacheRoots.Pipelines`,
beside the meshes and compiles, never the state root), at
`pipelines/<backend>/<vendor>-<device>-<driver>/<kernel-set>.bin`. The
device segment is the device identity's `CacheKey`, the same format on both
backends: the PCI vendor and device IDs in four hexadecimal digits and the raw
driver version in sixteen (`<vendor>-<device>-<driver-version>`). A driver version the
backend could not read is zero and still names a file. The host names the
kernel set with a hash of the SDF kernels it ships
(`SdfKernelSet.ContentKey`), so a driver update or a kernel change starts a
new file rather than loading one that could never hit.

Each backend keeps at most eight `.bin` files (`GpuPipelineCacheFile.RetainedFiles`),
counted across all its device directories, and evicts the least recently used.
Opening a device's file, and the background write after a creation the cache
answers, sets that file's last-write time to now. Opening then keeps the backend's eight most recently
written files, the opened file always among them even before its first write,
deletes the rest, and removes each device directory left empty. Equal times
fall to the ordinally lesser path. Several worktrees or sessions running
different commits against one state root therefore keep each other's files
instead of starting cold, while a directory named for an old driver or an old
key format ages out. Pruning never touches another backend's tree or a `.tmp`
file, and a directory holding a `.tmp` is not empty. A file another process
holds open cannot be deleted on Windows; it is reported on standard error as
`[pipeline-cache] not pruned <path>: <reason>` and left in place.

Several Worlds may share the root: a write goes to a temporary file and
replaces the cache in one rename, so a reader never sees a partial file. A
rename another process blocks leaves the old file whole, and the next write
retries. `GpuPipelineCacheFile` in `Puck.Abstractions` owns that layout, the
retention, the read and the write for both backends; `GpuPipelineCacheStore`
holds the directory and the kernel-set key.

Each backend counts its pipelines through a `GpuPipelineCacheWork`, an
`IWorkCounterSource`: `gpu.created.pipelines`, `gpu.pipeline-cache.hits`,
`gpu.pipeline-cache.misses`, and `gpu.pipeline-cache.pruned`, the `.bin` files
deleted beyond the eight (removed directories are not counted). Every pipeline
created is exactly one hit or one miss, and the counts survive device loss.
`VulkanProcResolver` counts every procedure it resolves under the
`procedures.vulkan` source: `vulkan.procedures.device-resolved` and
`vulkan.procedures.instance-resolved`, found or not. Each resolver counts into its
own `Work`, and the host's resolver is registered once, so its counts cover every
table the host builds and a device recreated after a loss adds its table again.

## Constraints and invariants

- **Don't reach for raw `vkXxx`.** Go through an `IVulkan*Api`; if a call is missing, add it
  to the relevant API interface + `VulkanNative*Api` implementation, not inline.
- **Handles are owned.** Each `Vulkan*` interop type disposes its handle exactly once. Respect
  creation / teardown order; don't double-wrap a handle.
- **`VkResult` is a value, not always an error.** Use `.ThrowIfFailed(op)` for genuine
  failures, but let the frame presenter's outcome enum drive swapchain recreation—don't throw
  on `ErrorOutOfDateKhr` / `SuboptimalKhr` / `NotReady`.
- **A creation off the pump holds the device.** The pump destroys the logical device on a
  recovery (`VulkanRenderer.RecreateDevice`) or at teardown, while creations run on other
  threads, so every device-object creation that can run off the pump holds the device for its
  call: `IVulkanDeviceContext.HoldDevice` enters `VulkanLogicalDevice.Hold`, whose
  `ReleaseGate` makes `VulkanLogicalDevice.Dispose` refuse later holds at once and wait for the
  standing ones before it destroys anything. Every call through the context's services passes
  `GpuCreationDoor`, which holds around it; what the backend creates off the services holds
  for itself (a mapped buffer's chunk allocations, a surface import, a submission fence or
  drain, the queue timeline and its join semaphore, a structure's compaction query pool, the
  drain fence, the queue breadcrumbs). The instance, surface, device, swapchain and the
  presentation chain are made only on the pump and need none. While the device is down for a
  recreation, `VulkanRenderer.Device` throws `DeviceLostException`; before the first
  initialization it throws `InvalidOperationException`.
- **Public is intentional.** Wide visibility is a deliberate design choice for this layer; a
  large public surface is not a smell here.
- **Bindings are spec-faithful mirrors.** A `Vk*` struct is a byte-identical ABI mirror of its
  `vulkan_core.h` counterpart (deviations are flagged `EXCEPTION` in the type's `<remarks>`);
  document and use fields by their Vulkan-spec meaning.
- See the [generated API reference](../api/index.md) for full member docs.

## Core types

Beyond the factory/API/interop triads in [Capabilities](#capabilities):
`VulkanException`, `VulkanResultExtensions` (`.IsSuccess()`/`.ThrowIfFailed(operation)`),
`VulkanFramePresenter`, `VulkanPhysicalDeviceSelector`, `VulkanQueueSubmitter`,
`VulkanNativeLibrary` (loader resolution and `LibraryPathOverride`),
`VulkanMarshalHelpers` and `Utf8StringArray` (see [Marshalling](#marshalling)),
`VulkanPipelineLayouts`, and the small value types `VulkanQueueFamilySelection`,
`VulkanPushConstantBinding` and `VulkanVertexBufferBinding`.

## Validation

Device creation enables `VK_EXT_device_fault` when the physical device reports
both the extension and its `deviceFault` feature. After `VK_ERROR_DEVICE_LOST`,
the backend queries the driver for a fault description, typed GPU addresses
with their precision, and vendor descriptions, codes and data. These details
appear in the `DeviceLostException` message and on standard error. Presentation
recovery and upload teardown also log the report when they handle a loss without
throwing. The first query is retained for that device; an unavailable extension
or failed query is reported without hiding the original loss. Vendor binary
crash dumps are not enabled. Vulkan has no call that removes a healthy device,
so `gpu.faults remove` loses a Vulkan device as `gpu.faults lose` does, and the
loss says so.

Device creation also enables `VK_NV_device_diagnostic_checkpoints` where the
physical device offers it, the peer of Direct3D 12's DRED breadcrumbs
(`VulkanDeviceCheckpoints`). Every debug label a command buffer opens, one per
render-graph pass, records a checkpoint whose marker names the label. After a
loss, the fault report goes on to the graphics queue's last checkpoints: the
pass its work had started at the top of the pipe, and the pass every earlier
pass had finished before. Boot logs whether both extensions are enabled as
`[device-fault]` lines. No synthetic loss proves the checkpoints, since only a
real hang reaches the queue's checkpoint data.

`--debug-layers [basic|full]` (`GpuValidation`) creates the instance with
`VK_LAYER_KHRONOS_validation`, and every level turns on the layer's
synchronization validation: the create-info chains a `VkValidationFeaturesEXT`
enabling `VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT`, declared
by the layer's `VK_EXT_validation_features`, ahead of the debug-utils messenger
(`VulkanNativeInstanceApi.LinkCreateChain`). A missing barrier, or one whose
stages or accesses do not cover a read-after-write, write-after-read or
write-after-write, then prints a `[vulkan-debug] validation` line naming the
`SYNC-HAZARD-*` it found. A bare flag is `basic`, the level every verb that
boots a World under its layer passes.

`full` adds `VK_VALIDATION_FEATURE_ENABLE_GPU_ASSISTED_EXT` and
`VK_VALIDATION_FEATURE_ENABLE_BEST_PRACTICES_EXT` to the same features, and
chains a `VkLayerSettingsCreateInfoEXT` (the layer's `VK_EXT_layer_settings`)
setting `validate_best_practices_nvidia`. GPU-assisted validation instruments
every shader for out-of-bounds access and shared-memory races and forces the
device features it needs (buffer device address, 64-bit integers, the memory
model); the layer prints those adjustments, and that core and GPU-assisted
validation together run slowly, as `validation WARNING` lines at device
creation. Best-practices advice prints as `[vulkan-debug] best-practices`
lines: the callback tells it from a finding by its `BestPractices` message
identifier (`VulkanNativeInstanceApi.IsBestPractice`), so advice is triaged
rather than failing a run, while a GPU-assisted finding prints as a
`validation ERROR` like any other. It is a hunting level that no verb or gate
uses.

An instance created with validation prints
`[vulkan] validation layer live: … (basic: synchronization)` or `… (full: …)`
once its debug messenger exists, or
`[vulkan] validation layer requested but not live` when it has none, so a run
with no message can be told from one the layer never watched. Both messengers
(the one chained into `vkCreateInstance` and the standalone one) carry the
instance's writer as their `pUserData` (`VulkanDebugOutput`): the
`debugOutput` the instance factory is given, or the process's standard error
when it is given none, as the Direct3D 12 context's `DebugOutput` does. `VulkanInstanceCreateChainLawTests` holds the chain
and the extension without a loader.

## GPU captures

`--capture-tool renderdoc` loads RenderDoc's `renderdoc.dll` (`librenderdoc.so`
off Windows) and binds its in-application API before the instance is created
(`RenderDocCaptureTool`): loading the library turns on RenderDoc's implicit
Vulkan layer for the process, so the instance and device it captures are the
ones the World creates. Its overlay is off, and the run names its objects
through `VK_EXT_debug_utils`, which also carries every pass's label. PIX
captures Direct3D 12 only, so `--capture-tool pix` refuses a Vulkan boot.
`gpu.capture <path> [<frames>]` captures the next frames, one `.rdc` a frame
(`<path>_capture.rdc`, then `<path>_capture_2.rdc` and on), each bracketed by
`StartFrameCapture` and `EndFrameCapture` around the frame's work and present
(`GpuFrameCapture`). A capture holds every submission of its frame: on the
debug world five in a steady frame from the spawn camera (the residency's
upload, its environment, the world view, the main graph and the display
encode) and nine in the chase layout with the portal windows in view.

Read a capture in `qrenderdoc` for its events, textures and per-event GPU
durations, or export it with `renderdoccmd convert -f <file>.rdc -o
<file>.zip.xml -c zip.xml`: the XML holds every API call of the frame with its
parameters and the objects' debug names, so a script counts submissions,
barriers by stage and access, copies and query copies without opening the UI
(`-c chrome.json` writes each call's CPU time instead). Delete the `.rdc` once
read: a frame of the debug world is tens to hundreds of MB.

## Debug names

Objects carry the names [the GPU seam](../reference/abstractions.md#gpu-object-names)
defines. `VulkanGpuObjectNaming` applies names through `vkSetDebugUtilsObjectNameEXT`,
and only when the renderer names objects (`VulkanRendererOptions.NameObjects`,
which any `--debug-layers` level and any `--capture-tool` turn on) and the instance has
`VK_EXT_debug_utils`. Otherwise naming returns before it formats anything, so a
normal run builds no strings. The validation layer prints the name in
brackets after the handle, so a leak report reads
`VkBuffer 0x30000000003[law/leaked]` inside the `[vulkan-debug] validation`
line; `VulkanValidationLivenessTests` holds that.

## Verification

`tests/Puck.Vulkan.Tests` checks the backend's device-free decisions: native
marshalling under an allocator that refuses one allocation, the usage and
memory every storage and geometry buffer is created with, the usage and view
aspect an image's declared usages map to, that an image
whose view cannot be created is destroyed with its memory, and that every handle
kind reaches the zero-handle guard through the API its owners call. That law
drives command tables built over a resolver whose destroy entry points record
rather than reach a driver. A chain law runs the renderer's boot chain through
the real factories and physical-device selector over a recording driver, fails
it at each link (instance, debug messenger, surface, physical device, device
identity, device, each queue, the pipeline-cache file), and checks that every
object created before the link is destroyed once in reverse order and that no
later link runs; a completed chain is destroyed the same way by `Dispose`. The readback, upload
staging and acceleration-structure buffers are created inside paths that also
record device commands, so only their usage constants are checked. It creates
no real instance or device. The backend itself is verified by a windowed Vulkan boot of the debug world
(`puck_world_start` with `windowed: true` and `backend: vulkan`, under a granted
GPU lease), reading its captures and counters beside the Direct3D 12 boot. Full
cross-backend parity qualification waits for the owner's call:

```powershell
dotnet test tests/Puck.Vulkan.Tests/Puck.Vulkan.Tests.csproj -c Release
```

## Packaging

`ByteTerrace.Puck.Vulkan` depends on `Puck.Abstractions` (display/surface
kinds, `IAllocator`) and `Puck.Shaders` (`ShaderStageInfo`, compiled SPIR-V).
`Puck.Vulkan.Presentation` and both launcher backends
(`Puck.Launcher.Windows`, `Puck.Launcher.Linux`) depend on it for the Vulkan
backend; it has no hard dependency on `Puck.Platform` or a concrete
allocator, and it carries no windowing or shader-compilation dependency of
its own.

## Documentation

- [Rendering](README.md)
- [Engine overview](../overview.md)
- [Contributing to Puck](../development/contributing.md)
- [API reference](../api/index.md)
