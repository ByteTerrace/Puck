# Direct3D 12 backend

Direct3D 12 is Puck's Windows-native GPU backend. It sits beneath the backend-neutral contracts in `Puck.Abstractions` so that worlds, the SDF renderer, and authored shader pipelines can record work, allocate GPU memory, and present frames without knowing whether Direct3D 12 or Vulkan is driving the hardware.

Unlike higher-level graphics APIs such as OpenGL or Direct3D 11, Direct3D 12 is an *explicit* API. The driver no longer guesses when to flush caches, migrate memory, or synchronize command queues for you—the engine makes every one of those decisions directly. This guide walks through how `Puck.DirectX` and `Puck.DirectX.Presentation` tame that complexity in C# using source-generated COM interop, Enhanced Barriers, pooled memory arenas, and predictable device-loss recovery.

> [!NOTE]
> Direct3D 12 is a Windows-only API. Types in `Puck.DirectX` carry `[SupportedOSPlatform("windows8.1")]` on the DXGI and device-creation surface and `[SupportedOSPlatform("windows10.0.10240")]` on the Direct3D 12 runtime and presentation layers. Newer features such as first-class render passes, ray tracing, and synthetic device removal guard themselves at runtime with `OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)` (Windows 10 version 1809).

## Architecture at a glance

Puck splits its Direct3D 12 implementation into two projects, mirroring the split between `Puck.Vulkan` and `Puck.Vulkan.Presentation`:

- **`Puck.DirectX`** (`ByteTerrace.Puck.DirectX`) is the low-level GPU substrate. It owns the source-generated DXGI and D3D12 COM bindings, runtime selection, adapter enumeration, device lifecycle, pooled memory arenas, descriptor heaps, Enhanced Barriers, command recording, ray-tracing acceleration structures, timestamps, and cross-device sharing. It depends only on `Puck.Abstractions` and `Puck.Maths`.
- **`Puck.DirectX.Presentation`** connects that substrate to a Windows host. It owns the DXGI swap chain, frame pacing, HDR output selection, display-encode composition, and dependency-injection registration (`AddDirectXPresenter`). It consumes precompiled DXIL display-encode shaders from `Puck.Shaders` and leaves Win32 window creation to `Puck.Platform` and `Puck.Hosting`.

```mermaid
flowchart TD
    Host["Puck.World / Puck.Launcher.Windows"]
    Abstractions["Puck.Abstractions (neutral GPU contracts)"]
    Shaders["Puck.Shaders (precompiled DXIL shaders)"]
    Pres["Puck.DirectX.Presentation (swap chain, pacing)"]
    Substrate["Puck.DirectX (device, arenas, barriers, PSOs)"]
    CsWin32["Microsoft.Windows.CsWin32 (COM bindings)"]
    Native["DXGI + D3D12Core.dll (OS, Agility, or WARP)"]

    Host --> Abstractions
    Host --> Pres
    Pres --> Abstractions
    Pres --> Shaders
    Pres --> Substrate
    Substrate --> Abstractions
    Substrate -.->|"Build-time generation"| CsWin32
    Substrate --> Native
```

| Property | `Puck.DirectX` | `Puck.DirectX.Presentation` |
|---|---|---|
| **Target framework** | `net11.0` (`x64`, `AllowUnsafeBlocks`, `IsAotCompatible`) | `net11.0` (`x64`, `AllowUnsafeBlocks`, `IsAotCompatible`) |
| **Namespaces** | `Puck.DirectX`, `.Apis`, `.Interfaces`, `.Interop`, `.Messages` | `Puck.DirectX.Presentation` |
| **Project references** | `Puck.Abstractions`, `Puck.Maths` | `Puck.DirectX`, `Puck.Hosting`, `Puck.Shaders` |
| **Build-only tooling** | `Microsoft.Windows.CsWin32` (`PrivateAssets="all"`) | None |

### Why CsWin32 instead of hand-written COM wrappers?

Where `Puck.Vulkan` binds a flat C loader by hand, DirectX is built on COM (Component Object Model) interfaces with long inheritance chains and virtual method tables (vtables). Maintaining hundreds of COM vtables manually is tedious and error-prone.

Instead, `Puck.DirectX` uses [Microsoft.Windows.CsWin32](https://github.com/microsoft/CsWin32) as a build-time source generator:

- **`NativeMethods.txt`** lists the exact DXGI, Direct3D 12, DRED, debug-layer, and Win32 event APIs that Puck uses.
- **`NativeMethods.json`** sets `"allowMarshaling": false` and `"public": true`. Turning marshaling off tells CsWin32 to emit COM interfaces as `unsafe` structs with raw function-pointer vtables—no runtime COM callable wrappers (RCWs), no hidden marshaling overhead, and full Native AOT compatibility. Setting `"public": true` exposes those generated `Windows.Win32.*` structs and interfaces so `Puck.DirectX.Presentation` and tests can share the same native types cleanly.
- Because CsWin32 has `PrivateAssets="all"`, it adds **zero** runtime package dependency to consumers.

### How `Puck.DirectX` is organized

Inside `Puck.DirectX`, files follow the same layered structure as `Puck.Vulkan` so you can switch between the two backends without relearning the layout:

| Folder | Naming prefix | Responsibility |
|---|---|---|
| `Messages/` | `DirectX*` | Immutable `readonly record struct` projections of native data, such as `DirectXAdapterDescription`. |
| `Interfaces/` | `IDirectX*` | Testable seams (`IDirectXAdapterApi`, `IDirectXDeviceApi`, `IDirectXDeviceContext`) for dependency injection and mocking. |
| `Apis/` | `DirectX*Api`, `DirectXCommandCalls`, `DirectXFeatureSupport` | Thin implementations that talk directly to DXGI and D3D12 entry points and vtable slots. |
| `Interop/` | `DirectX*`, `Dxgi*` | `IDisposable` native handle owners (`DirectXDevice`, `DirectXDeviceContext`, `DirectXPipelineLibrary`, `DirectXRuntime`) and low-level error helpers (`HResultExtensions`). |
| Project root | `DirectXGpu*`, `DirectX*` | Backend-neutral contract implementations (`IGpuRecorder`, `IGpuBindings`, `IGpuBufferFactory`, `IGpuPipelineFactory`, `IGpuQueueSubmitter`, `IGpuAccelerationStructures`, `IGpuTimestampFactory`) plus shared builders (`DirectXBarriers`, `DirectXBuffers`, `DirectXTextures`, `DirectXDescriptorHeaps`). |

---

## Quick start

Most engine code never touches `Puck.DirectX` directly; it asks `IGpuDeviceContext.Services` for neutral GPU services. When you are writing tests, tools, or low-level host code, you can enumerate adapters and open a Direct3D 12 device directly through `DirectXNativeAdapterApi` and `DirectXNativeDeviceApi`:

```csharp
using Puck.DirectX;
using Puck.DirectX.Apis;

var adapterApi = new DirectXNativeAdapterApi();
var deviceApi = new DirectXNativeDeviceApi();

// 1. Inspect every graphics adapter DXGI exposes, in Windows preference order.
foreach (var adapter in adapterApi.EnumerateAdapters())
{
    var vramMiB = adapter.DedicatedVideoMemory / (1024 * 1024);
    Console.WriteLine(
        $"{adapter.Description} " +
        $"(LUID=0x{adapter.AdapterLuid:X16}, " +
        $"VRAM={vramMiB} MiB, Software={adapter.IsSoftware})"
    );
}

// 2. Open a WARP software device (available for headless or CI runs).
using var device = deviceApi.CreateWarpDevice(
    minimumFeatureLevel: DirectXFeatureLevel.Level110
);
```

`DirectXDevice` owns the underlying `ID3D12Device*` and releases it atomically once when disposed.

---

## The runtime

Every Direct3D 12 device in a Puck process comes from a single runtime chosen lazily the first time a device is created (`DirectXRuntime.Current`). That choice is logged once to diagnostics so you always know which `D3D12Core.dll` is executing your code:

- **Agility SDK (`[d3d12] runtime agility 1.<version> from <folder>`)**: When a build opts in with `-p:PuckDirect3DAgility=true`, MSBuild places Microsoft's redistributed `D3D12Core.dll` and `d3d12SDKLayers.dll` in a `D3D12/` folder beside the executable. Puck reads the core DLL's minor file version (`1.<sdkVersion>`) and boots an `ID3D12DeviceFactory` through `D3D12GetInterface(CLSID_D3D12SDKConfiguration)` and `ID3D12SDKConfiguration1::CreateDeviceFactory`. Using a device factory avoids the traditional `D3D12SDKVersion` and `D3D12SDKPath` native executable exports (which a managed .NET apphost cannot easily carry) and does not require Windows Developer Mode.
- **Operating system runtime (`[d3d12] runtime os <version> (<reason>)`)**: This is the default build path because the Agility SDK is an opt-in vendor package. Puck also falls back here automatically if `D3D12/D3D12Core.dll` is absent, if Windows lacks `ID3D12SDKConfiguration1`, or if the factory rejects the core DLL. The logged reason tells you which condition triggered the fallback.

Once a runtime is selected, Puck keeps *every* Direct3D 12 configuration object on that same runtime:

- Debug layer (`CLSID_D3D12Debug`) and DRED settings (`CLSID_D3D12DeviceRemovedExtendedData`) are queried from `ID3D12DeviceFactory::GetConfigurationInterface` under the Agility SDK, or `D3D12GetInterface` under the OS runtime.
- Root signatures serialize through `ID3D12DeviceConfiguration::SerializeVersionedRootSignature` (falling back to `D3D12SerializeRootSignature` on older runtimes), ensuring an Agility-enabled process never accidentally loads the system's `D3D12Core.dll`.

### Software rendering with WARP

Windows ships with **WARP** (Windows Advanced Rasterization Platform), Microsoft's CPU implementation of Direct3D 12. Puck never falls back to WARP silently on a hardware request; you ask for it explicitly through `IDirectXDeviceApi.CreateWarpDevice` or by booting `Puck.World` with `--software-gpu` (which wires `DirectXWarpDeviceApi` in place of `DirectXNativeDeviceApi`).

In Windows development and CI builds, MSBuild places a newer redistributed `d3d10warp.dll` inside a `WARP/` subfolder beside the executable. Before creating the first WARP device, `DirectXRuntime.PrepareWarp` preloads `WARP/d3d10warp.dll` by its full path; Direct3D 12 then reuses the module already loaded in the process, under either the OS runtime or the Agility SDK. On the first WARP device creation, Puck logs `[d3d12] warp <version> from <path>`.

> [!WARNING]
> Keep the redistributed `d3d10warp.dll` inside the `WARP/` subdirectory, never directly beside the executable. When placed in the executable root, the redistributed WARP fails its own initialization and device creation aborts with `DXGI_ERROR_UNSUPPORTED` (`0x887A0004`).

### Adapter selection and feature probing

When creating a hardware device, `IDirectXDeviceApi.CreateDevice(adapterLuid, minimumFeatureLevel)` matches adapters through `DirectXAdapterDescription.IsSelectedBy`:

- A **nonzero LUID** selects that exact adapter, throwing `ArgumentException` (listing every visible adapter) if it is absent.
- A **zero LUID** selects the first *hardware* adapter in DXGI's order and **never** selects a software adapter. This safeguard matters: after repeated GPU hangs, Windows can revoke a process's hardware GPU access so DXGI enumerates only the Microsoft Basic Render Driver. Refusing to fall back silently prevents every shader from mysteriously running on the CPU.

Immediately after device creation, `DirectXDeviceContext` probes the adapter's capabilities through `DirectXFeatureReads` (invoking `ID3D12Device::CheckFeatureSupport` directly at vtable slot 13 so unsupported queries return `E_INVALIDARG` cleanly instead of throwing):

| Requirement / Probe | Native query | Behavior in Puck |
|---|---|---|
| **Enhanced Barriers** (mandatory) | `D3D12_FEATURE_D3D12_OPTIONS12` | Bring-up refuses any device where `EnhancedBarriersSupported` is false. |
| **Shader Model floor** (mandatory) | `D3D12_FEATURE_SHADER_MODEL` | Requires at least **Shader Model 6.6**; probes downward from `6.15` to `6.0` to record the highest supported model. |
| **Binding & tiled tiers** (mandatory) | `D3D12_FEATURE_D3D12_OPTIONS` | Reads `ResourceBindingTier` (1–3) and `TiledResourcesTier` (0–4). Tier 2+ enables `GpuOptionalCapabilities.MappedBuffers`. |
| **Descriptor heap limits** | `D3D12_FEATURE_D3D12_OPTIONS19` | Reads max view, sampler, and static-sampler heap sizes; falls back to tier guarantees (`1,000,000` views, `2,048` samplers) on `E_INVALIDARG`. |
| **Root signature & VA bits** | `D3D12_FEATURE_ROOT_SIGNATURE`, `GPU_VIRTUAL_ADDRESS_SUPPORT` | Probes root signature `1.2` → `1.1` → `1.0` and max virtual address bits per resource. |
| **Hardware ray tracing** (optional) | `D3D12_FEATURE_D3D12_OPTIONS5` + `ID3D12Device5` | Enables `GpuOptionalCapabilities.RayQuery` when `RaytracingTier >= 1.1` and `ID3D12Device5` is available. |
| **ExecuteIndirect & residency** | `OPTIONS21`, `ID3D12Device1`, `ID3D12Device3` | Records `ExecuteIndirectTier`, `MemoryPriority` (`SetResidencyPriority`), and `EnqueueMakeResident` support. |

You can withhold optional capabilities at launch with `--withhold-gpu` (`ray-query`, `mapped-buffers`) to test fallback code paths on high-end hardware; bring-up logs the active and withheld flags as `[gpu-optional]`.

---

## Device lifecycle, thread safety, and error handling

`DirectXDeviceContext` is the heart of the backend. It implements `IGpuDeviceContext` and manages lazy device creation, cross-thread safety during device loss, and clean teardown.

### Lazy creation and clean retry

Constructing a `DirectXDeviceContext` does not touch the GPU—reading diagnostic properties such as `Identity`, `Capabilities`, `MemoryProfile`, or `MemoryReading` never triggers device creation either. The native device is brought up on the first real GPU operation (or eagerly via `Open()`, allowing the host to overlap device startup on a background thread).

If any step of bring-up fails—say, an older driver lacks Enhanced Barriers or Shader Model 6.6—`BringUpOnce()` immediately tears down every object created so far, resets cached metadata, and translates the error into `GpuDeviceUnavailableException(backend: "directx")`. The context stays clean and retryable.

### Keeping background threads safe with `ReleaseGate`

A modern renderer creates pipelines, uploads buffers, and maps memory on background worker threads while the window pump thread handles presentation and **device-loss recovery**. Without coordination, the pump thread could destroy the `ID3D12Device` in the middle of a worker thread's `CreateCommittedResource` or `CreateComputePipelineState` call, causing an instant native access violation.

Puck solves this with a lock-free gate (`ReleaseGate`, exposed via `DirectXDeviceContext.HoldDevice()`):

```mermaid
flowchart TD
    Worker["Worker thread (pipeline, buffer, tile map)"]
    Pump["Pump thread (Recreate or Dispose)"]
    Gate["ReleaseGate (atomic ref-count + closed bit)"]
    NativeCall["Safe native D3D12 call"]
    Destroy["Destroy ID3D12Device, arena, and library"]

    Worker -->|"HoldDevice()"| Gate
    Gate -->|"Open: returns DirectXDeviceHold"| NativeCall
    NativeCall -->|"Dispose hold"| Gate
    Pump -->|"Close() and wait for count == 0"| Gate
    Gate -->|"All holds drained"| Destroy
```

- Every service call in `IGpuDeviceContext.Services` that creates or writes device objects passes through `GpuCreationDoor`, which acquires a hold around the call automatically.
- Backend internals that create objects outside `Services` (mapped-buffer tiles, replaced command lists, submission fences, timeline fences, indirect command signatures, clear descriptors, imported surfaces, and the background memory provisioning thread) take a `DirectXDeviceHold` of their own.
- `DirectXHeapArena` and `DirectXPipelineLibrary` are reachable **only** through a `DirectXDeviceHold`, making it structurally impossible to touch them without holding the device.
- When `Recreate` or `Dispose` runs, `ReleaseGate.Close()` immediately rejects new holds (throwing `DeviceLostException` during recovery or `ObjectDisposedException` after disposal) and waits for every in-flight hold to finish, logging a stall warning every 30 seconds if a worker hangs.

### `HRESULT` handling, device removal, and fence waits

Every native Direct3D 12 call returns an `HRESULT`. `HResultExtensions.ThrowIfFailed` converts failures into a single predictable model:

- **Ordinary failures** become `DirectXException`, carrying both the operation name and the hex `HRESULT`.
- **Device removal codes** (`DXGI_ERROR_DEVICE_REMOVED`, `DXGI_ERROR_DEVICE_RESET`, `DXGI_ERROR_DEVICE_HUNG`) become the backend-neutral `DeviceLostException`, enriched with the true root cause from `ID3D12Device::GetDeviceRemovedReason` (for example, `DXGI_ERROR_DRIVER_INTERNAL_ERROR` after a GPU page fault).

Because CsWin32's generated wrappers throw `COMException` on failure—which host recovery cannot distinguish cleanly—every hot-path call that can observe a mid-flight removal (mapping resources, resetting or closing command lists, signaling queues, arming fence events, creating heaps and queries) invokes its COM vtable slot directly through `DirectXCommandCalls`.

Waiting on the GPU follows two clear rules:

1. **No arbitrary wall-clock timeouts.** A slow device—such as WARP or a GPU running under GPU-based validation—can legitimately take seconds to finish a dispatch. `DirectXCommandCalls.Wait` loops on Win32 event slices via `GpuFenceWait.Until` until the fence signals or the device is removed; it never declares a timeout just because time elapsed.
2. **A removed device counts as drained during cleanup.** Frame-rendering paths call `SignalAndWait`, which throws `DeviceLostException` on removal so the host enters recovery ([Render lifecycle and publication](../reference/hosting.md#render-lifecycle-and-publication)). Resource-disposal paths call `Drain`, which catches `DeviceLostException` and returns `false`, because a removed GPU executes no further work and its fences are effectively complete. That way, releasing objects inside `IRenderRoot.OnDeviceLost` never throws a secondary exception.

---

## Memory profile

Not all GPUs organize memory the same way. A discrete desktop graphics card has fast private VRAM across the PCIe bus (sometimes with a CPU-writable window via Resizable BAR / GPU upload heaps), while an integrated laptop GPU or console APU shares one unified memory pool with the CPU.

When `DirectXDeviceContext` brings a device up, `DirectXFeatureReads.MemoryProfile` queries three native sources to build a neutral `GpuMemoryProfile`:

| Native source | What Puck reads | How it shapes the profile |
|---|---|---|
| `D3D12_FEATURE_DATA_ARCHITECTURE` | `UMA`, `CacheCoherentUMA` | `UMA` marks `UnifiedMemory = true`; `UMA && CacheCoherentUMA` marks `CoherentUnifiedMemory = true`. |
| `DXGI_ADAPTER_DESC1` | `DedicatedVideoMemory`, `SharedSystemMemory` | On unified memory, both sum into one host-writable pool. On discrete cards, `DedicatedVideoMemory` is the device-local pool. |
| `D3D12_FEATURE_DATA_D3D12_OPTIONS16` | `GPUUploadHeapSupported` | On discrete cards, sets `HostVisibleDeviceLocalBytes = DedicatedVideoMemory` if true, or `0` if false. |

Higher-level code never branches on GPU vendor or model strings; it branches purely on `GpuMemoryProfile` through `GpuResidency.Select` (see [the Vulkan memory profile](vulkan.md#memory-profile) for the shared selection math):

- **Discrete GPU with GPU upload heaps**: per-frame upload rings are placed on `D3D12_HEAP_TYPE_GPU_UPLOAD` (`IGpuBufferFactory.CreateHostVisibleDeviceLocal`), letting the CPU write straight into VRAM without an extra GPU copy.
- **Unified memory (`UMA`)**: per-frame rings live on standard `D3D12_HEAP_TYPE_UPLOAD` heaps in the shared pool.
- **Staged regions** (large uploads, or devices without GPU upload heaps / architecture info): the host writes a staging buffer and a compute dispatch copies it into a device-local UAV, ordered by a buffer barrier.

### Pooled memory arenas and background provisioning

In Direct3D 12, creating a committed resource (`CreateCommittedResource`) asks the kernel and driver to allocate a brand-new GPU heap every time. Doing that frequently fragments VRAM, hurts residency tracking, and can stall the frame thread for tens of milliseconds.

Instead, `DirectXHeapArena` sub-allocates almost all buffers and private 2D textures as **placed resources** (`CreatePlacedResource`) inside pooled heaps managed by `GpuMemoryPool`:

- **Placed resource heaps** group resources by heap type, category, memory role and residency priority. Resource Heap Tier 1 separates buffers, render-target and depth-stencil textures, and other textures. The first placement that needs new storage requests up to 1/256 of the physical pool limit for a shared device heap (64 MiB maximum), or 1/1024 for upload and readback staging (4 MiB maximum). Growth rounds down to whole 64 KiB pages with a one-page minimum. When the shared growth allowance cannot hold two copies at the required alignment, the pool allocates the requested size. Resources over 32 MiB use dedicated heaps. The pool places shared resources in live heaps before reopening empty ones and chooses the smallest eligible empty heap for either kind. This keeps idle heaps available for reclamation. Existing placements keep their offsets when a budget changes.
- **Tile pool (`4 MiB` heaps)**: Reserved exclusively for virtual tiled buffers (see below), so long-lived placed resources never pin a shrinking tile heap.
- **Private-data tokens**: Each placed resource is stamped with a GUID tag (`TokenKey`) via `ID3D12Object::SetPrivateData` rather than tracked by its raw COM pointer address—eliminating subtle bugs when Windows recycles a freed COM pointer address for a new resource.
- **Off-frame-thread provisioning**: The frame thread must never stall inside `CreateHeap`. Any frame-thread caller that can retry next frame enters `GpuMemoryProvisioning.Defer()`. If the arena has no free range, it admits the memory budget grant, schedules `CreateHeap` on the background `"puck-gpu-memory"` thread, and throws `GpuMemoryRefusedException.Deferred`. Emptied heaps linger for 10 seconds before being freed back to the OS (or release immediately when `Trim()` is requested).
- **Residency priority**: When `ID3D12Device1` is present, owners marked high-priority via `PrioritizeMemory` get their own device-local heaps stamped with `ID3D12Device1::SetResidencyPriority(HIGH)`.

Only two kinds of resources bypass the arena and remain **committed** (`CreateCommittedResource`): cross-device exportable textures (`D3D12_HEAP_FLAG_SHARED` cannot be placed in an unflagged heap) and the tiny 16-byte queue breadcrumb readback buffer.

> [!TIP]
> Placed render-target and depth-stencil textures start with uninitialized internal compression metadata. `DirectXGpuRecorder.TransitionImageLayout` automatically sets `D3D12_TEXTURE_BARRIER_FLAG_DISCARD` on their first transition out of `Undefined` to initialize them safely.

### Virtual tiled buffers (`DirectXGpuMappedBuffer`)

On adapters supporting **Tiled Resources Tier 2 or higher** (where reading an unmapped tile deterministically returns zero), Puck exposes sparse virtual buffers through `DirectXGpuMappedBuffer`:

- `CreateReservedResource` reserves a contiguous GPU virtual address range with **zero** backing VRAM up front.
- Memory is mapped and unmapped on demand in **`1 MiB` chunks** (`16` tiles × `64 KiB` per tile) backed by the arena's `4 MiB` tile pool.
- `GetResourceTiling` checks the native tile count before the resource can enter the pool. An unsupported tiling or insufficient [page-table workspace](sdf/mesh-baking-and-residency.md#sparse-memory-checks) leaves the contiguous path available.
- Calling `Map` or `Unmap` does not touch the command queue directly; it queues tile-mapping updates into `GpuBufferMappings`. Before executing the next batch of GPU work, `DirectXGpuQueueSubmitter` flushes pending mappings via `ID3D12CommandQueue::UpdateTileMappings` in strict queue order.
- Unmapped tile ranges return to the arena only after the queue's `DirectXQueueTimeline` fence proves that every earlier submission referencing those pages has finished.
- During [physical page packing](sdf/mesh-baking-and-residency.md), the queue copies a page to preallocated scratch and updates the reserved resource's tile mapping between copies. Only the copy-back fence permits reuse of the old tiles. The reserved address and page lease remain stable.

### Buffers, textures, and video-memory budget

- **Buffers (`DirectXBuffers.Create`)** are format-less, row-major buffers (`DXGI_FORMAT_UNKNOWN`): `UPLOAD` starts in `GENERIC_READ`, `READBACK` in `COPY_DEST`, and `DEFAULT`/`GPU_UPLOAD` in `COMMON`.
- **Textures (`DirectXTextures.Create`)** are single-mip, single-sample 2D textures on `DEFAULT` heaps starting in `COMMON`. Dimensions are validated upfront against `D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION` (`16,384`), and sampled textures verify `D3D12_FEATURE_FORMAT_SUPPORT` before creation.
- **Depth attachments & sampled depth**: Depth textures are created through `IGpuImageFactory.CreateDepth` using the pass's `GpuDepthAttachment.ClearDepth` as their optimized clear value so fast clears match without debug-layer warnings. When a `D32_FLOAT` depth texture also declares `GpuImageUsage.Sampled`, `DirectXTextures.FormatsOf` automatically allocates it as `DXGI_FORMAT_R32_TYPELESS`, binds the DSV as `D32_FLOAT`, and creates the shader-readable SRV as `DXGI_FORMAT_R32_FLOAT`.
- **DXGI memory budget (`DirectXVideoMemory`)**: Holds an `IDXGIAdapter3` and subscribes to Windows's video-memory budget-change event. `Refresh` queries `QueryVideoMemoryInfo` without blocking (when the event fires, every 1 second, or after a memory refusal), and `Reserve` requests DXGI video-memory reservations rounded to `64 MiB` granules with hysteresis to avoid thrashing. Every resource, heap, and shader-visible descriptor heap is accounted under the `memory.directx` counter source.

---

## Descriptor heaps

To read a buffer, texture, or sampler in Direct3D 12, a shader looks up a tiny metadata record called a **descriptor** inside a GPU-visible array called a **descriptor heap**. Switching which shader-visible descriptor heap is bound mid-frame is expensive—on many GPUs it flushes the pipeline.

Puck avoids heap switches completely by creating **exactly one shader-visible pair per device** (`DirectXShaderVisibleHeaps`) at bring-up and keeping it bound for the device's entire life:

- **One CBV/SRV/UAV view heap** sized to `GpuDeviceCapabilities.ViewHeapSize` (typically `1,000,000` descriptors).
- **One sampler heap** sized to `min(SamplerHeapSize, StaticSamplerHeapSize)` (typically `2,048` descriptors—capped defensively within the static-sampler limit).

The pair never grows, counts as device-local memory under `memory.directx`, and is torn down cleanly on `Recreate` or `Dispose`. `DirectXDescriptorHeaps.Create` creates only CPU-only heaps (render-target views, depth-stencil views, and the clear mirror); `CreateShaderVisible` is reserved strictly for this single device pair (`DirectXGpuBindings.ShaderVisibleHeapsCreated == 2` per device).

### Pools, admission, and grouped root signatures

Think of the shader-visible heaps as two large contiguous arenas sliced into ranges:

- **A pool is a contiguous range.** `CreatePool` carves a view range (and, if needed, a sampler range) through `GpuDescriptorHeapBudget` (up to `1,024` live pools per heap). `AllocateSet` bump-allocates descriptor tables inside its pool, and `DestroyPool` returns the ranges and frees every child set's handle at once. If a pool does not fit, Puck throws `GpuDescriptorHeapRefusalException` (`GPU_DESCRIPTOR_HEAP`).
- **Admission happens before allocation.** Callers (such as render-graph pipeline candidates and `SdfWorldTables`) call `IGpuBindings.CanAdmit` with their full list of required pools *before* allocating anything. If the heap is full, the new candidate is refused cleanly while whatever is already installed keeps presenting. Whenever any pool is destroyed, `IGpuBindings.HeapReleaseRevision` increments so refused candidates know when to retry.
- **Bind once, switch tables cheaply.** `DirectXGpuRecorder.BeginCommandBuffer` binds both shader-visible heaps immediately after resetting the command list. Every `BindDescriptorSet` call after that only updates lightweight root descriptor table pointers.
- **Grouped root layouts (`DirectXRootLayout` + `DirectXRootSignatures`).** Pipelines described with a `GpuPipelineLayoutDescription` (all graphics pipelines and grouped compute pipelines) organize bindings into up to four semantic groups (ordinals `0`–`3` → HLSL register spaces `space0`–`space3`): one view table per group, a sampler table for any group holding samplers, an optional 32-bit push-index root constant at `b0` in `space4`, and **zero static samplers** (`NumStaticSamplers = 0`). Legacy flat compute pipelines pack their bindings into `space0` with optional root constants at `b0` and likewise declare zero static samplers.
- **Clear descriptor mirror heap.** Direct3D 12's `ClearUnorderedAccessView*` requires *both* a shader-visible GPU descriptor handle and a non-shader-visible CPU descriptor handle for the same UAV. `DirectXShaderVisibleHeaps` reserves `4,096` slots from the view heap paired 1:1 with a 4,096-slot CPU-only mirror heap. The first clear on a resource allocates a mirrored slot and tags the resource (`ClearKey`); subsequent clears reuse it lock-free, and destroying the resource automatically returns its slots (`ForgetClears`).
- **Generational image views (`DirectXImageViews`).** Image view handles pack a `(generation, slotIndex)` pair into a nonzero `nint` so destroying an image view never lets a recycled handle alias a stale slot. Each `DirectXDescriptorSet` caches the live view handle per slot; rewriting a slot with the same live view is a no-op, so steady frames create zero descriptors.

> [!IMPORTANT]
> Direct3D 12 command lists maintain separate **Compute** and **Graphics** root signatures. `BindPipeline`, `BindDescriptorSet`, and `PushConstants` all take an explicit `GpuBindPoint`. Supplying the wrong bind point writes into a root signature the bound pipeline did not set—which is undefined behavior on the GPU.

---

## Enhanced Barriers and synchronization

GPUs execute thousands of threads asynchronously and hold dirty data in private L1/L2 caches. **Barriers** tell the GPU two things: *when* later work must wait for earlier work (execution synchronization), and *which caches* must flush or invalidate (memory visibility)—plus, for textures, how pixels are tiled/compressed in memory (texture layout).

Legacy Direct3D 12 resource barriers coupled all three concepts into a single state bitmask and implicitly "promoted" or "decayed" texture states across command-list boundaries. Puck **never** records legacy resource barriers. Every single barrier in `Puck.DirectX` uses **Direct3D 12 Enhanced Barriers** (`ID3D12GraphicsCommandList7::Barrier`) as defined in [Microsoft's Enhanced Barriers specification](https://microsoft.github.io/DirectX-Specs/d3d/D3D12EnhancedBarriers.html):

- **Layouts persist across command lists.** Private textures begin in `COMMON`, and render-graph plans or standalone owners carry each texture's exact layout forward across reuse and reset—no implicit promotion or decay is ever assumed.
- **Spec-verified compatibility tables.** `DirectXBarriers` transcribes the specification's two legal-combination tables directly into code: `LayoutAccess` (which access bits each layout permits) and `SyncsServing` (which pipeline sync stages can legally serve each access bit).
- **Bidirectional safety (`DirectXBarriers.Paired`).** Direct3D 12 validates sync and access bits in *both* directions—every sync bit must match some access, and every access must be served by some sync—and fails `ID3D12GraphicsCommandList::Close` with `E_INVALIDARG` if either check misses. `Paired` intersects the caller's sync mask with the permitted syncs and widens to `SYNC_ALL` whenever the intersection becomes empty or leaves an access unserved.
- **Batched texture barriers.** Wrapping adjacent transitions in `BeginBarriers` / `EndBarriers` (nestable) accumulates whole-texture transitions into a single `D3D12_BARRIER_GROUP`. Any buffer barrier, global barrier, simultaneous-access transition, or ray-tracing copy flushes pending texture barriers first so recording order is strictly preserved.

| Resource category | How `DirectXBarriers` transitions it |
|---|---|
| **Standard 2D textures** | Whole-texture barrier (`DirectXBarriers.Texture`). Transitioning out of `Undefined` performs `NO_ACCESS` on the before-side and sets `DISCARD` for RT/DS resources. |
| **Simultaneous-access textures** | Remain in `COMMON` for life; transitions emit a **global barrier** (`DirectXBarriers.Fixed`) over the requested stages. |
| **Swap-chain back buffers** | Created in `COMMON` and transitioned `COMMON` ↔ `RENDER_TARGET` via `DirectXBarriers.Present`. |
| **Buffers (`DEFAULT` / `GPU_UPLOAD` / reserved)** | Buffers have no layout; `DirectXBarriers.Buffer` emits a buffer barrier with stage/access scopes. First use or host-written buffers (`syncBefore == NONE`) widen the before-side to `(SYNC_ALL, ACCESS_COMMON)` so prior command lists in the same execution are ordered. |
| **Fixed-state `UPLOAD` / `READBACK` buffers** | Redirected to a **global memory barrier** (`DirectXBarriers.Global`), which refuses layout-bound accesses (`RENDER_TARGET`, `DEPTH_STENCIL_*`, etc.). |

> [!NOTE]
> **Debug-layer quirk on depth writes:** Although the Enhanced Barriers specification table lists `DEPTH_STENCIL_READ` as compatible with `LAYOUT_DEPTH_STENCIL_WRITE`, the Direct3D 12 debug layer rejects `DEPTH_STENCIL_READ` there. `DirectXBarriers` intentionally specifies `ACCESS_DEPTH_STENCIL_WRITE` alone (which already covers depth-test reads during rasterization), and `DirectXBarrierCompatibilityLawTests` enforces this rule against an independent copy of the spec tables.

---

## Command recording, queues, and batching

### Command pools and automatic recovery

`DirectXGpuCommandPool` pairs one `DIRECT` `ID3D12CommandAllocator` with an `ID3D12GraphicsCommandList` / `ID3D12GraphicsCommandList7`. If a mid-recording error leaves a command list open or corrupt, `DirectXGpuRecorder.BeginCommandBuffer` (on `Reset` failure) and `EndCommandBuffer` (on `Close` failure) automatically call `DirectXGpuCommandPool.Replace` under `HoldDevice()` to swap in a fresh allocator and list while keeping the command buffer handle valid.

### Recording compute, graphics, clears, and indirect draws

`DirectXGpuRecorder` implements the neutral `IGpuRecorder` interface:

- **Render passes (`DirectXGpuRenderPass` & `DirectXGpuFramebuffer`)**: A D3D12 render pass is pure metadata—`DirectXGpuRenderPass` stores translated DXGI formats and `ALLOW_UAV_WRITES` (when `ShaderWrites` is set), while `DirectXGpuFramebuffer` owns CPU-only RTV and DSV heaps (supporting attachmentless passes via an explicit extent). Because Direct3D 12 forbids calling `Clear*View` *inside* a render pass, `BeginRenderPass` issues `ClearRenderTargetView` (opaque black) or `ClearDepthStencilView` (`ClearDepth`) bounded to the draw rectangle *before* starting `ID3D12GraphicsCommandList4::BeginRenderPass` (falling back to `OMSetRenderTargets` pre-1809), then sets the viewport and scissor. `EndRenderPass` transitions any color attachment whose `FinalLayout` is `ShaderReadOnly` into `LAYOUT_SHADER_RESOURCE`.
- **Clears**: `ClearStorageImage` uses `ClearUnorderedAccessViewFloat` via the mirrored clear heap. `ClearStorageBuffer` uses a **typed `DXGI_FORMAT_R32_UINT` UAV** with `ClearUnorderedAccessViewUint` (rather than a raw byte-address UAV, which requires 16-byte alignment and triggers `DXGI_ERROR_INVALID_CALL` on 4-byte-aligned ranges).
- **Indirect dispatch and `DrawIndirectCount`**: `DispatchIndirect` uses a lazily created 1-argument `DISPATCH` command signature on the device context. `DrawIndirectCount` lazily builds a per-pipeline-layout `ID3D12CommandSignature` (`DirectXPipelineLayout.DrawSignature`): if the layout uses a push-index root constant, the signature executes `[1× 32-bit root constant, DrawIndexed]` per 24-byte `GpuDrawIndirectCommand` record; otherwise it skips the first word and issues `DrawIndexed` alone via `ExecuteIndirect` with a GPU count buffer.
- **Buffer/image copies**: Row copies obey Direct3D 12's `256`-byte pitch alignment (`CopyRowAlignment = 256`).

### Queue submission batching and timelines

Submitting dozens of tiny `ExecuteCommandLists` calls per frame wastes CPU kernel transitions and prevents the GPU scheduler from seeing work together. `DirectXGpuQueueSubmitter` collects deferred submissions inside `BeginBatch()` / `FlushBatch()` into a **single `ExecuteCommandLists` and a single fence signal**:

- Earlier fences in the same batch alias the final submission's completion signal—so waiting on an earlier fence never creates extra GPU signals.
- **Background work separation**: Background bakes, probes, and uploads (`GpuQueueWork.OwnsSignal`) split out into their own submission with their own signal ahead of regular render-graph passes so background jobs never get held behind frame presentation.
- **The Queue Door invariant**: Any operation that touches the native command queue outside the submitter—such as presenting a swap chain, exporting a surface, draining the queue, or issuing sparse tile mappings—reads `DirectXDeviceContext.CommandQueueHandle`, which automatically flushes pending batched work first (`Split`).
- **Fence sentinel renewal (`DirectXGpuSubmissionFence`)**: In Direct3D 12, `ID3D12Fence::GetCompletedValue()` returns `ulong.MaxValue` (`0xFFFFFFFFFFFFFFFF`) to signal a removed device. To ensure a long-running world can never mistake a real counter value for device loss, `DirectXGpuSubmissionFence` proactively renews its `ID3D12Fence` back to `0` before its counter ever reaches `ulong.MaxValue`.
- **Queue counters**: Every native execute, command list, signal, present, batch, and external wait is counted under `gpu.queue` (`GpuQueueWork`), grouped by caller category and flush cause, so you can inspect submission behavior live with `world.counters`.

---

## Hardware ray tracing and timestamps

### Acceleration structures (`DirectXGpuAccelerationStructures`)

When the adapter supports **Raytracing Tier 1.1+** and `ID3D12Device5` (and `ray-query` is not withheld), Puck enables inline ray queries (`GpuOptionalCapabilities.RayQuery`) for probe tracing and geometry queries:

- **Prebuild sizing & allocation**: `Size(inputs)` calls `ID3D12Device5::GetRaytracingAccelerationStructurePrebuildInfo` and rounds both scratch and structure sizes to `256`-byte alignment. `Create` allocates a **placed** `DEFAULT`-heap buffer permanently in `D3D12_RESOURCE_STATE_RAYTRACING_ACCELERATION_STRUCTURE` (`ALLOW_UNORDERED_ACCESS`).
- **BLAS & TLAS**: Bottom-level structures (`BLAS`) hold opaque triangles (`R16G16B16A16_SNORM` vertices, `R32_UINT` indices, optional 3×4 transform) built with `PREFER_FAST_TRACE | ALLOW_COMPACTION`. Top-level structures (`TLAS`) hold instance arrays built with `PREFER_FAST_TRACE` and bind to shaders as `RAYTRACING_ACCELERATION_STRUCTURE` SRVs (`pResource = null`, `Location = gpuVA`).
- **Recording & compaction (`DirectXGpuRecorder.Rays.cs`)**: `BuildAccelerationStructure`, `WriteCompactedSize` (`EmitRaytracingAccelerationStructurePostbuildInfo`), and `CompactAccelerationStructure` (`CopyRaytracingAccelerationStructure` with `MODE_COMPACT`) automatically insert the required ray-tracing Enhanced Barriers around each command.

### GPU pass timestamps (`DirectXGpuTimestampFactory`)

Pass timing uses optional `D3D12_QUERY_HEAP_TYPE_TIMESTAMP` heaps paired with a `count × 8`-byte readback buffer (`COPY_DEST`). Creation reads `SubmissionQueueHandle` (so it never splits an open submission batch) and queries `GetTimestampFrequency` via `DirectXCommandCalls`; queues reporting frequency `0` return `null`. Each pool reports `64` valid bits and `NanosecondsPerTick = 1e9 / frequency`, writing timestamps via `EndQuery`, resolving ranges via `ResolveQueryData`, and copying resolved 64-bit ticks out of the mapped readback buffer after the submission fence retires.

---

## Pipeline library

Compiling HLSL bytecode (DXIL) into a GPU driver's native machine instructions (a Pipeline State Object, or PSO) is one of the most expensive operations at startup. Every `DirectXDeviceContext` therefore owns a **`DirectXPipelineLibrary`** (`ID3D12PipelineLibrary`), persisting compiled PSOs to disk so subsequent launches skip driver compilation.

### Graphics and compute PSOs

`DirectXGpuPipelineFactory` creates both compute and opaque graphics PSOs:

- **Graphics PSOs** validate against their `DirectXGpuRenderPass` before touching the device, require a grouped `GpuPipelineLayoutDescription`, map vertex attribute `n` to semantic `POSITIONn` (`R32G32`, `R32G32B32`, or `R32G32B32A32` float), use counter-clockwise front faces with the requested cull mode (`Back`, `Front`, `None`), and enable depth testing and writing (`GpuDepthCompare`) whenever `description.DepthCompare` is set.
- **Compute PSOs** accept either a grouped layout or a legacy flat binding list and attach the pipeline's debug label to its layout so recorder step scopes name the active kernel.
- **Cache identity**: Every PSO's library name (`<kind>-<16-hex-hash>`) hashes its shader bytecode(s), serialized root signature, and (for graphics) all fixed state—formats, depth compare, cull mode, front face, and vertex attributes. Any shader or state edit automatically generates a new key rather than risking a mismatched load.

### Why pipelines compile on 64 MiB stack threads (`StackLane`)

GPU drivers translate DXIL into native ISA synchronously on the thread calling `Create*PipelineState` or `Load*Pipeline`, using deep compiler recursion that scales with shader complexity. Even worse, WARP recompiles cached pipelines on load—and compiling large kernels like `sdf-glass` on WARP consumes roughly **1.9 MB of stack**, exceeding a standard .NET thread-pool thread's **1.5 MB** stack and killing the process with an uncatchable `StackOverflowException`.

To prevent stack overflows on both hardware and WARP, `DirectXGpuPipelineFactory` dispatches every pipeline creation onto a process-wide **`StackLane`** of long-lived worker threads whose stacks reserve **64 MiB** (`CompilerStackBytes`), while the calling thread waits for completion. The number of threads grows only up to peak concurrent compilations, which the job pool's workers bound: each creation is a `Bake` job whose worker waits on the lane.

### Disk layout, validation, and retention

The library file lives under the device cache root (`WorldCacheRoots.Pipelines`), sharing `GpuPipelineCacheFile` with Vulkan:

```text
pipelines/directx/<vendor4>-<device4>-<driver16>-<runtime>/<kernelSet>.bin
```

Notice that the directory key includes `<runtime>` (`os <version>` or `agility <version>`), so switching between the OS runtime and the Agility SDK keeps separate libraries instead of invalidating each other. Adapters whose `CheckInterfaceSupport` does not report a user-mode driver version use `0` and still cache cleanly.

- **Validation & fallback**: Direct3D 12 validates the seed blob during `ID3D12Device1::CreatePipelineLibrary`. A blob from another adapter, driver, or runtime—or a corrupt file—is discarded (`[pipeline-cache] discarded <path>: <reason>`) and the library starts empty. Devices without `ID3D12Device1` fall back to uncached PSO creation.
- **Background atomic writes**: Newly created PSOs are stored in memory immediately, and a background `QuietTrigger` serializes the library to disk once creations stay quiet for `2 s` (or at most `10 s` after the first unsaved PSO), plus a final flush on `Dispose`. Writes go through `AtomicFile.WriteAllBytes` (temp file + rename) so concurrent Worlds sharing a cache root never read a partial file.
- **LRU pruning**: Each backend keeps its **8 most recently used `.bin` files** across all adapter directories (`GpuPipelineCacheFile.RetainedFiles = 8`) and deletes older files and empty directories when opening a library.
- **Counters**: `GpuPipelineCacheWork` reports `gpu.created.pipelines`, `gpu.pipeline-cache.hits`, `gpu.pipeline-cache.misses`, and `gpu.pipeline-cache.pruned` (see [the Vulkan pipeline cache](vulkan.md#pipeline-cache) for the shared file-retention semantics).

---

## Presentation and display composition

`Puck.DirectX.Presentation` turns an authored or rendered `Surface` into pixels on a Windows monitor through three cooperating components:

1. **`DirectXSurfacePresenter`** implements `ISurfacePresenter`, `IPresentSurfaceReadback`, `IPresentTimingFeedback`, `ISwapChainPacing`, and `IDeviceLostRecoverable`. On device loss, `RecoverFromDeviceLoss` releases presentation objects on the old device and drives `DirectXDeviceContext.Recreate`, reinitializing the compositor once the new device is up.
2. **`DirectXSurfaceCompositor`** owns the DXGI swap chain and display encode:
   - **3-buffer flip-discard swap chain**: Creates a `DXGI_SWAP_EFFECT_FLIP_DISCARD` swap chain with **`FrameCount = 3`** back buffers, `MaximumFrameLatency = 2`, `DXGI_SWAP_CHAIN_FLAG_FRAME_LATENCY_WAITABLE_OBJECT` always enabled, and `MakeWindowAssociation(NO_WINDOW_CHANGES | NO_ALT_ENTER)` so DXGI never hijacks Alt+Enter.
   - **Tearing & pacing**: For `Immediate` and `Adaptive` present modes, probes `IDXGIFactory5::CheckFeatureSupport(PRESENT_ALLOW_TEARING)` and enables `ALLOW_TEARING`. Under `Vsync`, `TryWaitForFrame` waits on the DXGI waitable object through `HostWaits.PaceOn` (100 ms timeout) so the host pacer can phase-lock to display refreshes while still servicing pump work. `BeginFrame` waits on both the waitable handle (if unaccepted; a slice deadline wait through `HostWaits.Wait` that the pump's allowance clips, so an occluded window holds the pump no longer than its wait budget) and the current back-buffer slot's fence before resizing or recording.
   - **SDR and HDR output selection**: Starts SDR (`B8G8R8A8Unorm` / `R8G8R8A8Unorm`), inspects the containing monitor via `IDXGISwapChain3::GetContainingOutput` and `IDXGIOutput6::GetDesc1`, and offers `Hdr10` and `ScRgb` whenever Windows reports `DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020` (HDR enabled). If an HDR `PresentationOptions.ColorSpace` is requested and `CheckColorSpaceSupport` permits presenting it, the compositor resizes the swap chain into that format and calls `SetColorSpace1`; otherwise it stays SDR. `ISurfacePresenter.Output` exposes the active `DisplayOutput`.
   - **Display encode ring**: Leases the precompiled [display encode](../reference/shaders.md#the-display-encode) pipeline (`SurfaceEncoder`) asynchronously from `GpuPassPipelineCache`. It admits one `"display-encode"` descriptor pool holding **3 descriptor sets** (one per back-buffer slot) for `DisplayEncodeLayout` (group 3: `t0` source texture, `s1` linear clamp sampler, `b2` 16-byte encode block) and caches the last encoded `DirectXImageViews` handle per slot so unchanged surfaces rewrite zero descriptors. While the pipeline is still building, presents skip (`presentation.skipped`), or present a cleared black back buffer (`presentation.cleared`) if `Surface.ReplacesShown` is set.
   - **Input transports**: Accepts same-device GPU images directly, CPU pixel buffers via the neutral `GpuSurfaceUpload` (placed texture + staging buffer), and cross-device NT handles via `DirectXGpuSurfaceImport`.
3. **`DirectXCommandListRecorder`** records the final swap-chain draw: transitions the back buffer `COMMON` → `RENDER_TARGET`, clears to opaque black, sets viewport/scissor/triangle-list topology, executes the `DirectXDrawCommand`s, and transitions `RENDER_TARGET` → `COMMON`.

> [!WARNING]
> `DirectXCommandListRecorder` carries `[MethodImpl(MethodImplOptions.NoOptimization)]` deliberately. On .NET 11, an upstream RyuJIT GC-info bug can corrupt live managed `ref` locals across an inlined COM vtable P/Invoke call (`0x80131506`); see [the JIT GC-info upstream note](../upstream/dotnet-jit-inline-pinvoke-gc-info.md).

---

## Waiting on another device

Windows media capture APIs (such as Direct3D 11 camera and desktop capture graphs) run on a separate Direct3D 11 device. Rather than stalling the CPU or locking keyed mutexes, Puck synchronizes producers and consumers directly on the GPU using **NT-shared Direct3D 12 fences**:

- **Direct3D 11 producer → Direct3D 12 consumer**: `DirectXGpuSurfaceExportFactory` creates committed `ALLOW_SIMULTANEOUS_ACCESS | ALLOW_RENDER_TARGET` textures (`HEAP_FLAG_SHARED`) and a `D3D12_FENCE_FLAG_SHARED` fence (`DirectXExportableFence`) with an NT handle. The D3D11 producer opens the handle with `ID3D11Device5::OpenSharedFence` and signals the next value after writing each frame. That `(fence, value)` rides the texture's `GpuImageLease.Wait`; before the consumer's submission, `DirectXGpuQueueSubmitter.AddExternalWait` drops waits already reached (`IsReached`, counted in `gpu.queue.waits-reached`), splits any open batch for outstanding waits, and queues `ID3D12CommandQueue::Wait` immediately before `ExecuteCommandLists`.
- **Direct3D 12 producer → Direct3D 11 consumer**: Exported camera views (`CreateSharedComputeImage`) attach their own `D3D12_FENCE_FLAG_SHARED` fence (`SharedFenceHandle`). `CompleteWrite` signals the next fence value right behind the writing submission; the D3D11 reader opens the fence and queues `ID3D11DeviceContext4::Wait` before reading. Neither CPU blocks.
- **Supporting Vulkan hosts**: On Windows, `DirectXGpuSurfaceExportProvider.OpenExportDevice` can open a headless `DirectXDeviceContext` pinned to a Vulkan host's adapter LUID, allocate the shared targets and shared fence on Direct3D 12, and let the Vulkan backend import both (see [Waiting on another device in Vulkan](vulkan.md#waiting-on-another-device)).

---

## Validation

You can enable Direct3D 12's runtime validation layer by passing `--debug-layers [basic|full]` (`DirectXDeviceContext.Validation`). Because the Direct3D 12 debug layer is process-wide, it must be enabled before the first device is created and cannot be turned off once active.

| Level | CLI flag | What it enables | Practical cost & use |
|---|---|---|---|
| `Basic` | `--debug-layers` or `--debug-layers basic` | Standard D3D12 debug layer (`ID3D12Debug::EnableDebugLayer`), per-frame `ID3D12InfoQueue` draining to `[d3d12-debug]` lines, and live-object leak reporting at teardown (`ReportLiveDeviceObjects`). | Fast enough for interactive runs and automated verification gates. |
| `Full` | `--debug-layers full` | `Basic`, plus `ID3D12Debug1` **GPU-based validation** (with resource-state tracking on) and **synchronized command-queue validation**. | Hunting level only. Patches every shader with runtime bounds/state checks—frames run an order of magnitude slower, and first-time binding of large kernels (such as the sky kernel on an RTX 2060 under Agility 1.621) can take **over 15 minutes** inside `SetPipelineState`. That delay is validator instrumentation, not a hang. |

At device bring-up, Puck prints `[d3d12] debug layer live: ... (basic)` or `(full: ...)` (or notes that the layer did not load). The info-queue drain deliberately filters out three expected/noisy messages: `LOADPIPELINE_NAMENOTFOUND` (already counted as `gpu.pipeline-cache.misses`), `CREATEDEVICE_DEBUG_LAYER_STARTUP_OPTIONS` (already summarized by the startup line), and `LIVE_DEVICE` during teardown leak reports.

### Device removal record

When a GPU hangs or hits a page fault, the native call that notices the error is often several frames *after* the faulty shader ran. To pinpoint the real culprit automatically, every `DirectXDeviceContext` turns on **DRED** (Device Removed Extended Data) by default (`RecordRemoval = true`), forcing on auto-breadcrumbs, breadcrumb contexts, and page-fault allocation tracking before device creation—at zero measurable frame-time cost.

When a removed device is recreated or disposed, `DirectXRemovalReport` reads `ID3D12DeviceRemovedExtendedData1` once and prints `[d3d12-dred]` diagnostic lines containing:

- The removal reason (plus a hint when `DXGI_ERROR_INVALID_CALL` indicates an API misuse rather than a GPU fault) and total vs. unfinished command-list counts.
- For every unfinished command list, the open PIX event scope stack (`the GPU stopped in world > mesh`) and a window of operations around the stall (`12` prior completed + `4` from the first unfinished operation, marked `done` or `open`).
- Up to `8` recently finished command lists by name.
- For GPU page faults, the faulting virtual address alongside every live (`Existing`) and recently freed (`RecentlyFreed`) resource at that address—with their debug names.

Because DRED retains only command lists still in flight at the moment of removal, removing an idle device (such as via `gpu.faults remove`, which invokes `ID3D12Device5::RemoveDevice`) prints the removal reason with an empty trail and no page fault.

> [!TIP]
> **Live queue breadcrumbs (`DirectXBreadcrumbWriter`):** DRED only reports *after* Windows removes the device. When `GpuDeviceOptions.Breadcrumbs` is enabled (automatically on under validation and `--software-gpu`) and the device supports `WriteBufferImmediate` on direct queues (`D3D12_FEATURE_D3D12_OPTIONS3`), Puck also writes live `(label, sequence)` markers into a 16-byte readback buffer on every debug group and recorded step (`Dispatch`, `Clear*`, `Copy*`). If a fence wait stalls while the device is still alive, `GpuFenceWait` reads those markers immediately to tell you which pass is stuck.

---

## GPU captures

Capture tools live in `Puck.Launcher` and must be selected *before* device creation so they can intercept `ID3D12Device` bring-up:

- **`--capture-tool pix`** (`PixGpuCaptureTool`) loads the newest installed `WinPixGpuCapturer.dll` from `Program Files\Microsoft PIX\<version>` and writes multi-frame `.wpix` captures (`BeginProgrammaticGpuCapture` / `EndProgrammaticGpuCapture`, retrying `E_PENDING` on the next frame).
- **`--capture-tool renderdoc`** (`RenderDocCaptureTool`) loads `renderdoc.dll`, binds `RENDERDOC_API_1_6_0` with its overlay disabled, and writes one `.rdc` file per captured frame.

Once running, invoke `gpu.capture <path> [<frames>]` (`GpuFrameCapture`, up to 16 frames) in the console. The host starts capture after `BeginFrame` finishes waiting on the previous frame and stops it after `Present`, so captures contain only the requested frames. Each pass, upload, region copy, and display encode wraps its commands in labeled scopes (`IGpuRecorder.BeginDebugGroup`, written as PIX3 event blobs via `DirectXDebugLabel`), so timelines and event trees read cleanly (`world/sdf.world$views`, `display-encode`).

To inspect a RenderDoc capture in scripts without opening `qrenderdoc`, export every Direct3D 12 call—including Enhanced Barrier syncs, accesses, layouts, and object debug names—to XML:

```powershell
renderdoccmd convert -f <file>.rdc -o <file>.zip.xml -c zip.xml
```

> [!NOTE]
> **PIX vs. RenderDoc on Windows:** Opening a `.wpix` capture for analysis in `pixtool` (`save-event-list`, `collect-occupancy`, `save-high-frequency-counters`) requires **Windows Developer Mode**; without it, capture succeeds but analysis fails with `E_PIX_FEATURE_REQUIRES_DEVELOPER_MODE`. Live timing capture (`pixtool attach`) also requires an elevated PIX service (UAC prompt). RenderDoc requires neither Developer Mode nor elevation. A single frame capture of the debug world can be hundreds of megabytes, so delete captures once you finish reading them.

---

## Debug names

Every object created through `GpuDeviceServices` carries a deterministic `GpuObjectName` (such as `sdf.world/program[1]` or `overlay/pass`) defined by [GPU object names](../reference/abstractions.md#gpu-object-names).

`DirectXGpuObjectNaming` applies those names through `ID3D12Object::SetName` whenever **either** `NameObjects` (`--debug-layers` or `--capture-tool`) **or** `RecordRemoval` (DRED, **on by default**) is enabled—so GPU page-fault reports always identify leaking or faulting allocations by name. It names six native D3D12 object kinds:

- `Buffer`
- `CommandBuffer` (command lists)
- `CommandPool` (command allocators)
- `Image` (textures)
- `Pipeline` (PSOs)
- `TimestampPool` (query heaps)

Views, descriptor pools, descriptor sets, and render passes are not standalone Direct3D 12 COM objects and carry no native name. Under `--debug-layers`, leak reports include the name directly, for example `[d3d12-debug] live Live ID3D12Resource at 0x..., Name: law/leaked`.

Separately, per-pass PIX3 event labels inside `DirectXGpuRecorder.BeginDebugGroup` are recorded only when `NameObjects` is true (so normal runs skip per-pass event formatting, while the compositor's `"display-encode"` label always records).

---

## Constraints and invariants

Keep these rules in mind whenever you modify `Puck.DirectX` or `Puck.DirectX.Presentation`:

- **Never hand-write Win32/COM P/Invoke declarations.** Add the API symbol to `NativeMethods.txt`, let CsWin32 generate the vtable struct, and wrap it behind an `IDirectX*` interface or `DirectXCommandCalls`.
- **Every COM pointer has manual lifetime.** Every `IDXGI*` or `ID3D12*` pointer acquired must be `Release`d exactly once. Transient factories and adapters use `try`/`finally`; persistent objects live inside an `IDisposable` `Interop` wrapper.
- **No legacy resource barriers.** All transitions go through `DirectXBarriers` and `ID3D12GraphicsCommandList7::Barrier`.
- **Only two shader-visible descriptor heaps per device.** Never create additional shader-visible heaps; allocate pools from `DirectXShaderVisibleHeaps` and check `CanAdmit` before committing.
- **Every off-pump creation holds the device.** Any code path that touches `ID3D12Device`, `DirectXHeapArena`, or `DirectXPipelineLibrary` off the pump thread must go through `GpuCreationDoor` or `DirectXDeviceContext.HoldDevice()`.
- **Keep `DirectXDeviceContext.CommandQueueHandle` as the queue door.** Only the submitter and non-submitting queries (such as timestamp frequency) read `SubmissionQueueHandle`; everything else reads `CommandQueueHandle` so batched submissions flush first.
- **Never block the frame thread on `CreateHeap`.** Frame-thread allocation paths that can retry enter `GpuMemoryProvisioning.Defer()` and handle `GpuMemoryRefusedException.Deferred`.

---

## Verification

`tests/Puck.DirectX.Tests` contains **21 test classes** split into three tiers so most invariants run fast even without physical GPU hardware:

| Tier | Count | What it verifies |
|---|---|---|
| **Device-free laws** | 12 classes | Enhanced Barrier spec tables (`DirectXBarrierCompatibilityLawTests`), root layouts (`DirectXRootLayoutLawTests`), feature-query fallbacks (`DirectXFeatureReadsLawTests`), attachment & format rules, heap arena pooling/priority (`DirectXHeapArenaLawTests`), DRED report formatting (`DirectXRemovalReportLawTests`), device bring-up/recreation error classification, `DirectXCommandCalls` error/drain semantics, rect bounds, and generational compositor view tracking. |
| **WARP software-device laws** | 7 classes | Shader-visible heap pair & admission/teardown accounting (`DirectXShaderVisibleHeapsLawTests`), grouped binding & generational view handle safety (`DirectXGroupedBindingLawTests`), submission batching & fence sentinel renewal (`DirectXSubmissionBatchLawTests`, `DirectXSubmissionFenceLawTests`), zero-allocation steady surface upload (`DirectXSurfaceUploadLawTests`), device ownership across recreation, and `DirectXWarpDeviceApi` parity. Skip automatically off Windows or without WARP. |
| **Hardware GPU + debug-layer laws** | 2 classes (`[Trait("Category", "Gpu")]`) | `DirectXDebugLayerLivenessTests` (proves leaked resources report `[d3d12-debug] live` with their debug name and clean teardown produces zero lines) and `DirectXGroupedLayoutDebugLayerTests` (proves real grouped shaders submit with zero debug-layer warnings). |

Run the test suite with:

```powershell
dotnet test tests/Puck.DirectX.Tests/Puck.DirectX.Tests.csproj -c Release
```

Driver and frame-level behavior on real hardware is verified by running `Puck.World` on Direct3D 12 (the primary Windows backend) with `--debug-layers`, inspecting `world.counters` (`gpu.queue`, `memory.directx`, `pipeline-cache.directx`), and reviewing RenderDoc or PIX captures.

---

## Packaging

`ByteTerrace.Puck.DirectX` (`src/Puck.DirectX/Puck.DirectX.csproj`) is a packable NuGet library depending on `Puck.Abstractions` and `Puck.Maths`, with `Microsoft.Windows.CsWin32` as a build-only source generator (`PrivateAssets="all"`). `Puck.DirectX.Presentation`, `Puck.World`, and (transitively) `Puck.Launcher.Windows` consume it.

Because Microsoft's vendor licenses require distributors to pass along specific end-user terms, `Puck.DirectX.csproj` restores two vendor packages via exact-version `PackageDownload` (never committed to git and excluded from `packages.lock.json`) under strict conditions:

- **`WARP/d3d10warp.dll`** (`Microsoft.Direct3D.WARP` `1.0.23`): copied into every Windows development and CI build (`CopyToPublishDirectory="Never"`), never shipped in player releases.
- **`D3D12/D3D12Core.dll` and `D3D12/d3d12SDKLayers.dll`** (`Microsoft.Direct3D.D3D12` `1.621.0`): included in build and publish output **only** when `-p:PuckDirect3DAgility=true` (or `puck assemble player --direct3d-agility`) is passed.

---

## Related documentation

- [Rendering overview](README.md) — how Puck's renderer turns world documents into frames.
- [Vulkan backend](vulkan.md) — the cross-platform Vulkan peer to this backend.
- [Seam abstractions](../reference/abstractions.md) — the backend-neutral GPU, presentation, and object-naming contracts.
- [Shader manifests, pipelines, and compilation](../reference/shaders.md) — pass interfaces, region copies, and the display encode.
- [Hosting and render lifecycle](../reference/hosting.md#render-lifecycle-and-publication) — how hosts recover from device loss.
- [Engine overview](../overview.md) and [Project map](../project-map.md) — where the GPU backends sit in the full solution.
- [API reference](../api/index.md) — generated member documentation.
