# Direct3D 12 backend substrate

The low-level Direct3D 12 (DXGI + D3D12) backend for the Puck engine. Where
`Puck.Vulkan` hand-binds a flat C loader, DirectX is COM-based, so this project leans on
**[Microsoft.Windows.CsWin32](https://github.com/microsoft/CsWin32)**—Microsoft's actively
maintained, AOT-friendly P/Invoke + COM source generator—to emit the raw bindings. That
fits Puck's existing spirit: the engine already uses source-generated interop
(`[LibraryImport]` in `Puck.Platform`), and CsWin32 generates `unsafe`, pointer-and-vtable,
zero-marshaling code in the same shape as the rest of the codebase.

```text
namespaces  Puck.DirectX (+ .Interfaces, .Apis, .Interop, .Messages)
target      net11.0  (Windows-only at runtime; surface annotated [SupportedOSPlatform("windows8.1")])
deps        Microsoft.Windows.CsWin32 (build-only, PrivateAssets=all — no runtime dependency)
```

The `DirectXGpu*` types implement the neutral GPU contracts from
`Puck.Abstractions`: compute pipelines, descriptor allocation, storage
buffers and images, shared-surface export, and queue submission. Swapchains and the frame loop live in
`Puck.DirectX.Presentation`, mirroring the split between `Puck.Vulkan` and
`Puck.Vulkan.Presentation`.

Every barrier is an enhanced barrier; the backend records no legacy resource
barrier. Device creation checks EnhancedBarriersSupported. Layouts persist
across command lists, so no promotion or decay is assumed.

Image transitions take their before layout from the caller. Private textures start
in COMMON; render-graph access plans and the owners of standalone images carry
their actual layouts across reuse and reset. A transition is a texture barrier
over every subresource (`DirectXBarriers.Texture`) that states the accesses the
two layouts permit, which the specification limits per layout, and takes its
synchronization from the caller's stage masks, widened to every stage when the
masks are empty or cannot perform a permitted access. A transition out of the
undefined layout discards the contents and makes no access before it. Adjacent
transitions of an open run (`BeginBarriers`) record as one barrier group.
Shader-readable images permit pixel and compute reads. Render-pass callers put
attachments in their declared attachment layouts; ending a pass applies its color
attachment's final layout. A swap chain's back buffer is created in the common
layout, which presentation also names (`DirectXBarriers.Present`). A
simultaneous-access texture is in the common layout for life, so its transition is a
global barrier over the same stages.

Buffers have no layout. Stage and access declarations supply the dependency
scopes. A buffer's host/first-use source uses ALL/COMMON: a prior command list in
the same execution may already have accessed it. Fixed-state upload and readback
heaps use global dependencies. Pending texture barriers flush before a buffer or
global dependency, preserving recording order.
[Microsoft's specification](https://microsoft.github.io/DirectX-Specs/d3d/D3D12EnhancedBarriers.html)
defines the layouts, their accesses and the lack of buffer layouts.

`DirectXBarriers` builds and records every barrier, and each side's layout,
accesses and syncs come from two tables in it, transcribed from the
specification: the accesses each layout permits (`LayoutAccess`) and the syncs
that serve each access (`SyncsServing`). `DirectXBarriers.Paired` keeps only the
sync bits some access permits and widens to SYNC_ALL when what remains does not
serve every access; the runtime checks both directions and fails the command
list's `Close` with E_INVALIDARG on either. The depth-write layout states the
write access alone: the debug layer refuses DEPTH_STENCIL_READ there although the
specification's table lists it. `DirectXBarrierCompatibilityLawTests` holds every
side the builders can produce to an independent copy of the tables, without a
device. A headless World records no barriers, so only a windowed boot with
`--debug-layers` shows the runtime's verdict.

The submitter collects a render-graph batch into one ExecuteCommandLists and one
completion signal, except that background jobs deferred ahead of the frame's
work reach the queue in one of their own, with their own signal. Each deferred
fence refers to its hand-over's completion until its own wait drains it. An external wait whose fence has already reached its value is
dropped; one still outstanding splits a pending batch before the waiting work.
Idle waits, exports, uploads, readbacks and presentation flush pending work first.
The `gpu.queue` source in `world.counters` counts every native execute, list,
signal and present on both backends, by who caused it and why it happened then
(`GpuQueueWork`).
## Key features

- *Source-generated bindings, not hand-written P/Invoke:* CsWin32 emits the
  raw COM surface from `NativeMethods.txt`, `unsafe` and pointer/vtable-shaped
  in the same style as the rest of the codebase's interop.
- *No runtime COM marshaling:* `NativeMethods.json` sets `allowMarshaling:
  false`, so COM interfaces come through as `unsafe` structs with
  function-pointer vtables—no marshaling ceremony, no GC pressure.
- *A WARP fallback for headless verification:* software rendering is always
  available through `IDirectXDeviceApi.CreateWarpDevice`, so CI and
  no-GPU machines can still exercise the device path.
- *One failure shape:* every native call funnels through
  `HResultExtensions.ThrowIfFailed`, so a failing `HRESULT` always becomes a
  `DirectXException` carrying the operation name and the code.

---

## Structure

The layering mirrors `Puck.Vulkan` so the two backends read the same way:

| Folder | Prefix | What lives here |
|--------|--------|-----------------|
| `Messages/` | `DirectX*` | `readonly record struct` projections of native data (`DirectXAdapterDescription`). |
| `Interop/` | `DirectX*`, `Dxgi*` | The `IDisposable` handle owner (`DirectXDevice`) and shared low-level helpers (`DxgiInterop`, `HResultExtensions`). |
| `Interfaces/` | `IDirectX*Api` | The contracts—the dependency-injection / mocking seam. |
| `Apis/` | `DirectXNative*Api` | Thin implementations that marshal to the generated DXGI / D3D12 entry points. |

The neutral-contract implementations (`DirectXGpu*`) sit at the project root.
So do the four builders every call site uses, in `Puck.DirectX` and its
presentation project alike: `DirectXBarriers.Texture` (a whole-texture transition
between two layouts), `DirectXDescriptorHeaps.Create` (node mask zero; type,
size and shader visibility vary), `DirectXBuffers.Create` (a
format-less row-major buffer with no heap flags; size, heap type, initial state
and resource flags vary), and `DirectXTextures.Create` (a single-mip,
single-sample 2D texture on a default heap; extent, format, heap flags, initial
state, resource flags and optimized clear value vary). `DirectXTextures.OfUsage`
gives an image its flags and optimized clear value; private images start in COMMON.
Every texture on an unflagged heap, render targets and depth stencils included,
is placed in the device's heaps (`DirectXHeapArena`), so a thread that defers
block creation (`GpuMemoryProvisioning.Defer`) never makes a heap for one; a
placed render target or depth stencil is initialized by its first transition,
which leaves the undefined layout with `D3D12_TEXTURE_BARRIER_FLAG_DISCARD`
(`DirectXGpuRecorder.TransitionImageLayout`).
`DirectXGpuExportableImage` states its own flags (simultaneous access, and a
render target or storage image by its access) and the surface upload its own copy-destination
state to `CreateCommitted`. A depth attachment's
texture is created from its attachment (`IGpuImageFactory.CreateDepth`) with
that attachment's `GpuDepthAttachment.ClearDepth` as its optimized clear value,
so a render pass clearing it takes the fast path and the debug layer reports no
mismatched clear; `Create` refuses a depth attachment.

A Direct3D 12 render pass is data: `DirectXGpuRenderPass` holds the
description's DXGI formats, which a pipeline state object is created for, and
`DirectXGpuFramebuffer` owns the render-target and depth-stencil views of the
images it binds. `DirectXGpuRecorder.BeginRenderPass` clears an attachment that clears with
`ClearRenderTargetView` or `ClearDepthStencilView` (a clear inside a render
pass is disallowed; a depth attachment clears to its
`GpuDepthAttachment.ClearDepth`), begins a first-class render pass whose
ending access stores or discards, and sets the viewport and scissor to the
area the pass draws; `EndRenderPass` leaves a color attachment declared
shader-readable in the shader-read layout and every other attachment where it
was. A geometry buffer is an upload-heap buffer bound by its GPU virtual address,
so it needs no view object of its own: `BindVertexBuffer` and `BindIndexBuffer`
build a vertex and an index view over ranges of it, and `DrawIndexed` records
`DrawIndexedInstanced`. `DirectXGpuPipelineFactory` creates an opaque PSO whose
attribute *n* is `POSITIONn`, with the render pass's formats and, exactly when
the pass has a depth attachment, a depth test that writes, and the description's
cull mode with counter-clockwise faces in front; the pipeline-library identity
covers the formats, the depth test, the cull mode and front face, and each
attribute's format, offset and semantic index. A framebuffer or pipeline that does not match its render
pass is refused before the device is touched.

A command list has separate compute and graphics root signatures, so
`BindPipeline`, `BindDescriptorSet` and `PushConstants` name their
`GpuBindPoint`: a compute pass binds and pushes at `Compute`, a draw at
`Graphics`. The recorder cannot tell a wrong bind point from the handle, and
one writes to a root signature the bound pipeline never set, which is
undefined behavior on the device.

Top-level helpers: `DirectXException` (carries the failing operation + `HRESULT`) and
`DirectXFeatureLevel` (a managed mirror of `D3D_FEATURE_LEVEL`).

### The CsWin32 surface

`NativeMethods.txt` lists exactly the APIs to generate; `NativeMethods.json` sets
`allowMarshaling: false` so COM interfaces come through as `unsafe` structs with
function-pointer vtables (no runtime COM marshaling, no GC ceremony). The generated
`Windows.Win32.*` types are `internal` to this assembly—only Puck types cross the public
boundary.

---

## Quick start

```csharp
using Puck.DirectX;
using Puck.DirectX.Apis;

var adapterApi = new DirectXNativeAdapterApi();
var deviceApi = new DirectXNativeDeviceApi();

foreach (var adapter in adapterApi.EnumerateAdapters()) {
    // adapter.AdapterLuid, adapter.Description, adapter.DedicatedVideoMemory, adapter.IsSoftware ...
}

// WARP is always available — handy for headless/CI verification with no GPU.
using var device = deviceApi.CreateWarpDevice(minimumFeatureLevel: DirectXFeatureLevel.Level110);
```

`DirectXDevice` owns its `ID3D12Device` and releases it exactly once on `Dispose`—dispose
it like any other Puck handle owner.

## Capabilities

| Concern | Interface | Native call(s) | Result |
|---------|-----------|----------------|--------|
| Adapter enumeration | `IDirectXAdapterApi` | `CreateDXGIFactory2`, `IDXGIFactory4::EnumAdapters1` | `IReadOnlyList<DirectXAdapterDescription>` |
| Device creation | `IDirectXDeviceApi` | `ID3D12DeviceFactory::CreateDevice` (Agility runtime) or `D3D12CreateDevice` | `DirectXDevice` (owns `ID3D12Device`) |
| Software fallback | `IDirectXDeviceApi` | `IDXGIFactory4::EnumWarpAdapter`, then device creation | `DirectXDevice` (WARP) |
| Memory profile | `IDirectXDeviceApi` | `ID3D12Device::CheckFeatureSupport` (architecture, options 16), `IDXGIAdapter1::GetDesc1` | `GpuMemoryProfile` |
| Binding capabilities | `IDirectXDeviceApi` | `ID3D12Device::CheckFeatureSupport` (options, root signature, shader model, options 19) | `GpuDeviceCapabilities` |

Device creation names its adapter by LUID. Zero selects the first hardware
adapter in DXGI's order and never a software renderer
(`DirectXAdapterDescription.IsSelectedBy`): once Windows stops letting a process
use the GPU after repeated device faults, the process enumerates only the
Microsoft Basic Render Driver, and a device there would run every kernel on the
CPU.
With no hardware adapter left, creation refuses and names the adapters the
process sees.

Every feature query goes through `DirectXFeatureReads` over an
`IDirectXFeatureSupport`, which returns the query's `HRESULT` rather than
throwing. A runtime that does not know a feature, root signature version or
shader model answers `E_INVALIDARG`, and each read falls back as its
documentation states: options 19 to the heap sizes every binding tier
guarantees, the version and model queries to the next one down, the
architecture query to the default memory profile, and the Shader Model floor to
below. A bring-up that fails after its device exists releases the device and
everything created with it, so the context's next use creates the device again.

### The runtime

A process creates every device from one Direct3D 12 runtime, chosen at its first
device (`DirectXRuntime`) and written once to stderr:

- `[d3d12] runtime agility 1.621 from <folder>`: the Agility SDK's
  `D3D12Core.dll` in the `D3D12` folder beside the executable. Puck reaches it
  through a device factory (`D3D12GetInterface(CLSID_D3D12SDKConfiguration)`,
  then `ID3D12SDKConfiguration1::CreateDeviceFactory`), which needs neither
  developer mode nor the `D3D12SDKVersion` and `D3D12SDKPath` executable
  exports a .NET apphost cannot carry. The SDK version passed is the core's
  own, read from its file version (`1.<version>`); the factory refuses any
  other.
- `[d3d12] runtime os <version> (<why>)`: the operating system's runtime. This
  is the default build's path, since the Agility SDK is an opt-in vendor
  package ([vendor binaries](../decisions/runtime-and-delivery.md#vendor-binaries)),
  and the fallback whenever the folder is missing, Windows has no device
  factory, or the factory refuses the core. The reason names which.

What a device is created under comes from the same runtime: the debug layer
and GPU-based validation (`CLSID_D3D12Debug`) and DRED's settings
(`CLSID_D3D12DeviceRemovedExtendedData`) are the factory's configuration
interfaces under the Agility runtime and `D3D12GetInterface`'s under the
operating system's. The Agility runtime loads `d3d12SDKLayers.dll` from its own
folder for `--debug-layers`. Root signatures are serialized by the device's own
runtime (`ID3D12DeviceConfiguration::SerializeVersionedRootSignature`, falling
back to `D3D12SerializeRootSignature` on a runtime whose devices lack it), so a
process on the Agility runtime never loads the system's `D3D12Core.dll`.
Feature queries go through `ID3D12Device::CheckFeatureSupport` on both
runtimes, and the shader model query asks from 6.15 down, so a newer runtime
reports its newest model (6.10 under the Agility runtime on WARP 1.0.23). The
Agility runtime's debug layer warns on every such query that
`ID3D12Device16::CheckFeatureSupport1` supersedes it; the answers are the
same, since only that newer call clamps them to an SDK version.

A software device runs on the redistributed WARP when a development build put
one in the `WARP` folder beside the executable. Neither runtime looks there by
itself: `DirectXRuntime.PrepareWarp` loads `WARP/d3d10warp.dll` by its full
path before the first software device, and the runtime then uses the module
already loaded under that name. It works under both runtimes. Placed beside the
executable instead, the redistributed WARP fails its own initialization and
the device creation that found it by name reports `DXGI_ERROR_UNSUPPORTED`
(`0x887A0004`). A software device's first creation writes `[d3d12] warp
<version> from <path>` for each WARP module the process has loaded. Hardware
adapters keep their drivers under either runtime.

---

## Memory profile

When `DirectXDeviceContext` creates its device it reads the device's memory
profile beside its identity (`IDirectXDeviceApi.GetMemoryProfile`) and reports
it as `IGpuDeviceContext.MemoryProfile`. `DirectXFeatureReads.MemoryProfile`
fills it from three native structures:

- `D3D12_FEATURE_DATA_ARCHITECTURE`: `UMA` with `CacheCoherentUMA` is coherent
  unified memory.
- `DXGI_ADAPTER_DESC1`: unified memory is one pool of the dedicated and shared
  memory together, all of it host-writable; a discrete adapter's pool is its
  dedicated video memory.
- `D3D12_FEATURE_DATA_D3D12_OPTIONS16`: a discrete adapter's dedicated memory is
  host-writable only when it supports GPU upload heaps.

A unified-memory profile reports `UnifiedMemory`. On a discrete adapter with
GPU upload heaps, a region's ring lives in them
(`IGpuBufferFactory.CreateHostVisibleDeviceLocal` creates a mapped buffer on a
`GPU_UPLOAD` heap, counted under `memory.directx`); on unified memory it is an
ordinary `UPLOAD`-heap buffer.

A device that will not answer the architecture query reports the default
profile, which selects the staged copy.

A staged region's copy writes its destination as a UAV; its buffer barrier orders the readers after those writes. See [the Vulkan memory profile](vulkan.md#memory-profile) for policy selection.

---

## Descriptor heaps

A device has two shader-visible descriptor heaps, `DirectXShaderVisibleHeaps`:
a CBV/SRV/UAV heap of the size the device reports
(`GpuDeviceCapabilities.ViewHeapSize`) and a sampler heap of the smaller of its
reported `SamplerHeapSize` and `StaticSamplerHeapSize` (options 19's
`MaxSamplerDescriptorHeapSizeWithStaticSamplers`). The sampler heap stays within
the static-sampler limit because every recording binds the one sampler heap and
every pipeline not created from a group plan has static samplers in its root
signature; past that limit the debug layer rejects each draw and dispatch that
uses one. `DirectXGpuBindings` creates them when the context brings a
device up and releases them when the context releases it, on `Recreate` and
`Dispose`, so a recreated device has a fresh pair. The heaps never grow.

- **A pool is a range.** `CreatePool` admits one range of the view heap through
  the device's `GpuDescriptorHeapBudget`, and a pool holding samplers one
  range of the sampler heap too, and `DestroyPool` returns them, so the next
  pool that fits receives them. `AllocateSet` places each set inside its
  pool's ranges, and its handle is the pool's: `DestroyPool` frees the handles
  of every set allocated from it. A pool no free range holds is refused with
  `GPU_DESCRIPTOR_HEAP` (`GpuDescriptorHeapRefusalException`), and so is a
  pool whose views fit and whose samplers do not.
- **Owners are admitted before they allocate.** `IGpuBindings.CanAdmit` checks
  a candidate's whole statement of pools and allocates nothing. The pipeline
  node checks a candidate at install and a preview when it is selected;
  an SDF residency's tables check through `SdfWorldTables.CheckAdmission`
  before they allocate, so the residency records the refusal like any other
  failed build of its tables and tries again only when the build's inputs
  change; a
  pipeline candidate's statement includes its graph's one region-copy pool,
  which reserves a copy set per frame slot for every package region and host
  buffer port that stages, so binding a port later takes no range. A candidate
  that
  does not fit is refused by name, and whatever is installed
  keeps presenting. Heap space is a build input for that refusal alone: the
  heap's `GpuDescriptorHeapBudget.ReleaseRevision`, read through
  `IGpuBindings.HeapReleaseRevision`, moves whenever a pool's ranges are
  returned, and a holder or a pipeline candidate refused by the heap tries once more
  when it has moved.
- **A group's samplers are descriptors.** A pipeline created from a
  `GpuPipelineLayoutDescription` binds through the root signature
  `DirectXRootSignatures.CreateLayout` creates from `DirectXRootLayout.Plan`: a
  view table per group, a sampler table for a group that holds samplers, the
  pushed index as one root constant at `b0` in space 4, and no static sampler.
  A set of such a group takes its view table from its pool's view range and
  its sampler table from its pool's sampler range. `WriteConstantBuffer` and
  `WriteSampledImage` create their views in the view table, and `WriteSampler`
  creates the sampler descriptor in the sampler table from the filter its
  handle names (clamp-to-edge, as the static samplers are); a write of a kind
  the group does not declare at that binding is refused. Every other pipeline
  still reads its samplers as static samplers in its root signature.
- **Every command list binds the pair once.** `DirectXGpuRecorder.BeginCommandBuffer`
  binds both heaps after the reset, so `BindDescriptorSet` sets only
  descriptor tables: a group's set sets the view table and then the sampler
  table the bound pipeline's plan gives its group, and any other set the one
  table. A set bound at a group other than its own, or at a group the pipeline
  does not have, is refused by name.
- **A clear takes a slot, not a heap.** A storage clear needs a GPU handle in
  the bound view heap and a CPU handle in a CPU-only heap. The device keeps
  `DirectXShaderVisibleHeaps.ClearDescriptors` of each: a range of the view heap
  admitted with the heaps, mirrored slot for slot by one CPU-only heap. A
  cleared resource holds a slot for each view a clear asks of it, written by
  its first clear (`DirectXShaderVisibleHeaps.ClearOf`) and found again through
  a tag the resource carries, never its address; its release returns them
  (`ForgetClears`, from `DirectXDeviceMemory.CountReleased`).
- **A set writes each image view once.** A set remembers the image view each
  slot holds (`DirectXDescriptorSet.Views`); a view handle names one view for
  its whole life, so a write of the live view a slot already holds creates
  nothing. A debug-world frame creates no view.
- **The heaps count as device memory.** Both shader-visible heaps count under
  `memory.directx` as device-local allocations of their descriptors at the
  device's increment, and their release ends those entries before the device's
  teardown ends the device.

- **No other shader-visible heap exists.** `DirectXDescriptorHeaps.Create`
  makes only CPU-only heaps (render targets, depth, the clear mirror);
  `CreateShaderVisible` is called for the device's pair alone and counts each
  heap it creates into `DirectXGpuBindings.ShaderVisibleHeapsCreated`, which
  reads two per device brought up (`DirectXShaderVisibleHeapsLawTests`).

The surface compositor in `Puck.DirectX.Presentation` records on command lists
of its own, but its descriptors live in the device's heaps. It writes the root's
surface into the back buffer through the
[display encode](../reference/shaders.md#the-display-encode), the device's pass
pipeline for `DisplayEncodeLayout` (the source at `t0`, its sampler at `s1` and
the encode block at `b2`, space 3), leased from `GpuPassPipelineCache` for a
render pass in the swap chain's format. The compositor admits one pool for that
group through `IGpuBindings.CanAdmit`, allocates its one set, writes the sampler
once with a linear filter (`WriteSampler`, clamp-addressed as
`DirectXGpuBindings.ClampSampler` states) and the encode block for the chosen
output at the host's paper-white level once, and writes the source image through
`WriteSampledImage` whenever the source resource changes. Its
`DirectXDrawCommand` names the group, the device's two heaps and the set's two
tables, which `DirectXCommandListRecorder` binds at the group's `ViewTableIndex`
and `SamplerTableIndex`. A CPU surface reaches the encode through the device's
`IGpuSurfaceUpload`, whose texture holds no descriptor of its own.
The upload refuses a width or height past the two-dimensional texture limit,
`D3D12_REQ_TEXTURE2D_U_OR_V_DIMENSION`, with an `ArgumentOutOfRangeException` before it
touches its texture, because the device creates a larger texture and refuses only
the copy recorded into it. A recording that fails leaves its command list open, so
the next upload replaces the allocator and the list before it records.
A rebuild for a new extent or format creates the replacement texture and staging
buffer before it retires the current ones and their image view, so a creation the
device refuses leaves the current texture and view in place.
Each upload first waits for the queue to finish the previous submission, even when its
wait failed, before it writes staging memory, reuses or replaces its command
allocator, or releases a replaced texture; the rebuild publishes its replacement
texture, buffer, view and extent together, and releases the replaced texture and
buffer only after the queue's fence passes the work submitted before it, because
another consumer's submission may still read them.

The compositor creates its swap chain as SDR in the preferred 8-bit unsigned
normalized format, then chooses its `DisplayOutput` through
`DisplayOutput.TrySelect` from what the display reports: SDR in either 8-bit
order always, and HDR10 and scRGB when the containing output's
`IDXGIOutput6::GetDesc1` color space is `G2084_NONE_P2020`, which is how Windows
reports HDR turned on. A requested HDR output (`PresentationOptions.ColorSpace`,
which every host leaves at `Srgb`) resizes the buffers into its format and sets
its color space when `CheckColorSpaceSupport` allows presenting it, and returns
to SDR otherwise. `DirectXSurfaceCompositor.Output` exposes the choice, which
`ISurfacePresenter.Output` reports for either backend.

---

## Result handling

Native calls return `HRESULT`. `HResultExtensions.ThrowIfFailed(operation)`
turns a failing code into a `DirectXException` carrying the operation name and the
`HRESULT`, matching `Puck.Vulkan`'s `VulkanException` pattern. (`EnumWarpAdapter` has no
non-throwing overload and surfaces the framework's COM exception directly—it effectively
never fails.)

A removed device is not an ordinary failure. `DXGI_ERROR_DEVICE_REMOVED`,
`DXGI_ERROR_DEVICE_RESET` and `DXGI_ERROR_DEVICE_HUNG` become the neutral
`DeviceLostException`, which the host's device-loss recovery catches. The calls a
removal reaches on a working device (mapping a resource, resetting and closing a
command list, signalling a queue and arming a fence event) go through
`DirectXCommandCalls` over an `IDirectXCommandCalls`, which calls each vtable slot
and returns its `HRESULT`, because the generated wrappers throw a `COMException`
that recovery never sees. The loss then carries the device's own
`ID3D12Device::GetDeviceRemovedReason`, such as `DXGI_ERROR_DRIVER_INTERNAL_ERROR`
for a page fault.

A drain before releasing objects follows one rule: a removed device counts as
drained. `DirectXCommandCalls.Drain` returns instead of throwing when the signal or
the event arm reports a removal, because a removed device runs no further work and
its fences read complete. Every release path drains that way (a surface upload's
and an exportable image's `Dispose`, the context's own `Dispose`), so a node
releasing its objects inside `IRenderRoot.OnDeviceLost` never throws. Every frame
path waits through `SignalAndWait`, which throws, so a loss mid-frame reaches
recovery. No fence wait gives up because time passed: a slow device, such as
WARP or one under GPU-based validation, is waited for, and only the device's
own removal ends a wait early ([device loss](../reference/hosting.md#render-lifecycle-and-publication)).

### Device removal record

Every device records device removed extended data (DRED,
`DirectXDeviceContext.RecordRemoval`, on by default): before it is created the
context forces on DRED's auto-breadcrumbs, their breadcrumb contexts (the PIX
event label each pass records) and page-fault reporting. Always on costs
nothing measurable on the debug world: the steady frame's GPU passes and the
CPU's frame production are the same with it and without it.

When a removed device is recreated (`Recreate`) or released (`Dispose`), the
context writes its record once, as `[d3d12-dred]` lines
(`DirectXRemovalReport`): the removal reason and how many command lists the
trail holds; for each list the GPU did not finish, the PIX event labels open at
its first unfinished operation (`the GPU stopped in world > mesh`) and the
operations around it, marked `done` or `open`; the finished lists by name; and
the page fault's GPU address with the allocations live at it and recently freed
there, named when the device names objects. DRED keeps only lists still in flight
at the removal, so a removal of an idle device, such as `gpu.faults remove`,
reports its reason with an empty trail and no page fault. Direct3D 12 hands every
context on one adapter in a process the same device, so a removal, deliberate or
not, removes it under all of them: a test that removed the WARP device failed the
suite's parallel WARP laws, so the record is shown by `gpu.faults remove` in a
World run, where one context holds the device. The fence check that
first sees a removal carries the device's removal reason into the
`DeviceLostException`, so the host's `[device-lost]` line names it too.

---

## Pipeline library

Every device a `DirectXDeviceContext` creates gets a `DirectXPipelineLibrary`,
an `ID3D12PipelineLibrary` seeded from the file kept for that adapter, driver
and runtime. The file is named from the device identity the context read when it
created the device, which carries the runtime the device was created from
([the runtime](#the-runtime): `os <version>` or `agility <version>`), so the
operating system's runtime and the Agility SDK each keep their own library
rather than discarding each other's. An adapter whose `CheckInterfaceSupport`
will not report the user-mode driver version still keeps its library on disk,
under a driver version of zero. Every compute and graphics pipeline creation asks the library first,
the presenter's display encode included, and stores what it had to create. A pipeline's
name in the library is a hash of everything that defines it: its bytecode, its
serialized root signature, and the fixed state the caller sets. A changed
kernel is therefore a new name rather than a mismatch. The context writes the
library back to disk in the background once creations go quiet, as on Vulkan,
and writes what is still owed before it releases the device. A load or store
waits only for the library's serialization in memory, never for the file
write.

The runtime validates a library blob when the library is created. A blob from
another adapter or driver, or a corrupt one, is refused, reported on standard
error as `[pipeline-cache] discarded <path>: <reason>`, and the library starts
empty. A device without `ID3D12Device1`, or a library the runtime cannot create
at all, creates its pipelines uncached. A hit is a successful library load.

The driver translates a pipeline's shaders on the thread that creates or loads
it, with recursion that grows with the shader, and WARP recompiles even a
pipeline its library holds. WARP's compiler takes about 1.9 MB of stack for
`sdf-glass`, more than a .NET thread-pool thread's 1.5 MB, and a stack
overflow ends the process. So `DirectXGpuPipelineFactory` creates every
pipeline, on hardware too, on the process's pipeline-creation threads, whose
stacks reserve 64 MB (`CompilerStackBytes`), and the calling thread waits for
it. The threads are a `StackLane`: long-lived, shared by every device and its
recoveries, and as many as creations have run at once, which the pass-pipeline
cache's build turns (`ShaderCompileTurns.Translations`) bound. An idle thread
waits on the lane's monitor, and the process ends without waiting for them.

Those creations run on other threads than the pump's device recovery, so each
holds the device for its whole length, naming included:
`DirectXDeviceContext.HoldDevice` hands it the device, its heap arena and its
pipeline library, and the arena and library are reachable no other way. Every
other device-object creation that can run off the pump holds the same way:
every call through the context's services passes `GpuCreationDoor`, which
holds the device around it, and what the backend creates off the services (a
mapped buffer's tiles, a replaced command list, a surface import, a submission
fence, the queue timeline, the command signatures and clear descriptors made on
first use) takes a hold of its own. Bring-up's objects (the queue, the idle
fence, the descriptor heaps, the breadcrumbs, the library) and the presenter's
swapchain need none: only the thread that releases the device makes them. A
recreation (`Recreate`) or disposal releases nothing until every hold has been
disposed: its release closes the holds' gate (a `ReleaseGate`), which refuses
later holds at once and waits for the standing ones, writing a stall line each
30 s. A creation refused that way throws `DeviceLostException`, or
`ObjectDisposedException` once the context is disposed; the pass-pipeline cache
carries either to the holder that polls the build. Holds open again once the
recreated device is up. Vulkan holds its logical device the same way
([Vulkan](vulkan.md#constraints-and-invariants)).

The file's location, the shared-root write, and the per-backend counts are the
same as on Vulkan, and so is retention: Direct3D 12 keeps its eight most
recently used library files across all its adapter directories and deletes the
rest when a device opens its file. See
[the Vulkan pipeline cache](vulkan.md#pipeline-cache).

## Waiting on another device

A Direct3D 11 producer (a camera, a desktop capture) writes into simultaneous-access textures
this device owns and orders its writes with a shared fence rather than a CPU wait or a keyed
mutex. `DirectXGpuSurfaceExportFactory.CreateExportableFence` creates a
`D3D12_FENCE_FLAG_SHARED` fence and its NT handle (`DirectXExportableFence`); the producer opens
the handle through `ID3D11Device5::OpenSharedFence` and signals the next value after each write.
The value rides the image's lease (`GpuImageLease.Wait`), and the node that samples the image adds
it to the queue submitter with `IGpuQueueSubmitter.AddExternalWait` immediately before the
submission that samples it (`LeaseRetireList.AddWaits`). A wait the fence has already reached is
dropped (`GpuExternalWait.IsReached`): the producer's write has completed. `DirectXGpuQueueSubmitter`
issues each outstanding wait as `ID3D12CommandQueue::Wait` immediately before its next submission's
`ExecuteCommandLists`, so that submission and every later one on the queue wait on the GPU. The wait goes through
`DirectXCommandCalls.QueueWait`, so a removal it meets is a `DeviceLostException`. A fence
another device created opens through `IGpuSurfaceTransferFactory.TryImportFence` as a
`DirectXSharedFence`. A Vulkan host allocates the targets and the fence on a headless Direct3D 12
device on the render adapter and imports both (see [Vulkan](vulkan.md#waiting-on-another-device)).

The other direction, an image this device writes and a Direct3D 11 device reads (a camera view
exported to a probe), is ordered by the image's own fence: a `DirectXGpuExportableImage` this
device writes creates its fence with `D3D12_FENCE_FLAG_SHARED` and an NT handle
(`SharedFenceHandle`), and `CompleteWrite` queues the fence's next value with
`ID3D12CommandQueue::Signal` behind the submission that wrote it and returns it. The reader opens
the fence through `ID3D11Device5::OpenSharedFence` and queues `ID3D11DeviceContext4::Wait` for that
value ahead of its reads, so neither device blocks.

## Constraints and invariants

- **Windows-only by construction.** Every type that touches Win32 is
  `[SupportedOSPlatform("windows8.1")]`; consumers on a platform-neutral target framework
  will (correctly) get `CA1416` until they guard or annotate.
- **Don't hand-write P/Invoke here.** To reach a new API, add its name to
  `NativeMethods.txt` and let CsWin32 generate it; then wrap it behind an `IDirectX*Api`.
- **COM lifetime is manual.** Every `IDXGIxxx`/`ID3D12xxx` pointer obtained must be
  `Release`d. The APIs use `try/finally` around transient factories and adapters; persistent
  objects are owned by an `IDisposable` `Interop` wrapper.

## Core types

| Type | Role |
|------|------|
| `IDirectXAdapterApi` / `DirectXNativeAdapterApi` | Adapter enumeration. |
| `IDirectXDeviceApi` / `DirectXNativeDeviceApi` | Feature-level probing, device creation, and the WARP software fallback. |
| `DirectXDevice` | The `IDisposable` handle owner for a created `ID3D12Device`. |
| `DirectXAdapterDescription` | A `readonly record struct` projection of one enumerated adapter's native data. |
| `DirectXFeatureLevel` | A managed mirror of `D3D_FEATURE_LEVEL`. |
| `DirectXException` / `HResultExtensions` | The failing-`HRESULT`-to-exception seam every native call funnels through. |
| `DirectXGpu*` (root and `Interop`) | The `Puck.Abstractions` GPU-contract implementations: compute pipelines, descriptor allocation, storage and geometry buffers, images, render passes and framebuffers, shared-surface export, queue submission. The image factories translate the neutral device context and pixel format once, through `DirectXGpuImageRequest.From`. |

## Validation

`DirectXDeviceContext.Validation` (`GpuValidation`, set from the World's
`--debug-layers [basic|full]`) chooses the debug layer before the device is
created; the layer is process-wide and cannot be turned off once on.

- `basic`, a bare `--debug-layers`: the debug layer. The context drains its
  info queue into `[d3d12-debug]` lines every frame and reports every object
  the device still holds at teardown. Every verb that boots a World under its
  layer uses this level.
- `full`: `basic`, plus `ID3D12Debug1` GPU-based validation, with its resource
  state tracking left on, and synchronized command-queue validation. The layer
  patches every pipeline with validation code, so the debug world's bake and
  every frame run an order of magnitude slower. The validator also compiles an
  instrumented copy of each pipeline when it is first bound, and the largest
  kernels (the sky kernel on an RTX 2060 under Agility 1.621) can take over 15
  minutes to bind, with the frame thread waiting inside `SetPipelineState`.
  That is the validator's cost, not a hang. It is a hunting level that no
  verb or gate uses.

A device asked for either level writes `[d3d12] debug layer live: … (basic)` or
`… (full: …)` once its info queue exists, or that the layer did not load. The
drain leaves out two messages the layer raises by design: a pipeline-library
miss, which `gpu.pipeline-cache.misses` counts, and the full level's
startup-options notice, which the live line already states.

## GPU captures

`--capture-tool pix` loads the newest installed `WinPixGpuCapturer.dll` (under
`Program Files/Microsoft PIX/<version>`, as pix3's
`PIXLoadLatestWinPixGpuCapturerLibrary` does) before the device is created, so
PIX sees the device from its creation (`PixGpuCaptureTool`). `--capture-tool
renderdoc` loads RenderDoc's `renderdoc.dll` and its in-application API
instead (`RenderDocCaptureTool`), with its overlay off. Either tool names the
device's objects, so a capture shows `sdf.world/program[1]` rather than a bare
resource. Each render-graph pass records inside a labeled scope named for its
instance and itself (`world/sdf.world$views`), as do the uploads, region copies
and display encode: `IGpuRecorder.BeginDebugGroup`, which Direct3D 12 writes as
a pix3 event blob (`DirectXDebugLabel`) and Vulkan as a debug-utils label.

`gpu.capture <path> [<frames>]` arms a capture of the next frames
(`GpuFrameCapture`): the host starts it after `BeginFrame` has waited for the
previous frame and ends it after the frame presents, so the capture holds
exactly the armed frames. PIX writes one `.wpix` through
`BeginProgrammaticGpuCapture` and `EndProgrammaticGpuCapture`, asking again on
the next frame while the end answers `E_PENDING`; RenderDoc writes one `.rdc` a
frame. A frame of the debug world is hundreds of MB; delete each capture once
read.

PIX analyses a capture (`pixtool open-capture <file>.wpix save-event-list`,
`collect-occupancy`, `save-high-frequency-counters`, or the application's
timeline, occupancy and warnings) only on a machine with Windows developer
mode on; without it every analysis refuses with
`E_PIX_FEATURE_REQUIRES_DEVELOPER_MODE`, while taking a capture works. A PIX
timing capture of a running World (`pixtool attach <pid>
take-new-timing-capture <file>.wpix --duration=<ms>`) starts PIX's elevated
service, so it waits on a UAC prompt and fails with `0x800704C7` when nobody
answers it. RenderDoc reads a Direct3D 12 capture with neither: open it in
`qrenderdoc`, or export it with `renderdoccmd convert -f <file>.rdc -o
<file>.zip.xml -c zip.xml`, whose XML lists every call of the frame
(`ExecuteCommandLists`, `Barrier` with each barrier's syncs, accesses and layouts,
`ResolveQueryData`, copies) with the objects' debug names, as
[Vulkan's captures](vulkan.md#gpu-captures) describe.

## Debug names

Objects carry the names [the GPU seam](../reference/abstractions.md#gpu-object-names)
defines. `DirectXGpuObjectNaming` applies names through `ID3D12Object::SetName`, and
only when the context names objects (`DirectXDeviceContext.NameObjects`, which
any `--debug-layers` level and any `--capture-tool` turn on). It names resources,
pipeline states, command allocators and command lists; views, descriptor pools
and sets, and render passes are not Direct3D 12 objects, so they carry no
name. Otherwise naming returns before it formats anything, so a normal run
builds no strings. The debug layer prints the name after the object, so a
teardown leak reads
`[d3d12-debug] live Live ID3D12Resource at 0x…, Name: law/leaked`;
`DirectXDebugLayerLivenessTests` holds that.

## Verification

`tests/Puck.DirectX.Tests` checks the backend's device-free decisions: which
how the lazily created device context
reports a device the host cannot create. Its device laws run on a software
(WARP) device without the debug layer, and skip on a host without one: the
teardown's memory entries and the shader-visible heaps
(`DirectXShaderVisibleHeapsLawTests`).
Driver behavior is verified by running the debug world on Direct3D 12, the
primary backend (`puck_world_start`, windowed under a granted GPU lease for a
GPU change), and reading its captures and counters. Full cross-backend parity
qualification waits for the owner's call:

```powershell
dotnet test tests/Puck.DirectX.Tests/Puck.DirectX.Tests.csproj -c Release
```

## Packaging

`ByteTerrace.Puck.DirectX` depends on `Puck.Abstractions` (the neutral GPU
contracts it implements) and, build-only, `Microsoft.Windows.CsWin32`
(`PrivateAssets="all"`—a source generator, never a runtime dependency of a
consumer). `Puck.DirectX.Presentation`, `Puck.World` and `Puck.Launcher.Windows`
depend on it for the Direct3D 12 backend; presentation, windowing, and shader
compilation live upstream in `Puck.DirectX.Presentation`.

The project also carries the Direct3D 12 vendor binaries into the outputs that
reference it, restored from nuget.org at build (`PackageDownload`, an exact
version) and never committed:

- `WARP/d3d10warp.dll` from `Microsoft.Direct3D.WARP`, in every Windows build
  and never in a publish, so development and CI get it and no player build does.
- `D3D12/D3D12Core.dll` and `D3D12/d3d12SDKLayers.dll` from
  `Microsoft.Direct3D.D3D12`, only with `-p:PuckDirect3DAgility=true`, in build
  and publish output alike. `puck world player --direct3d-agility` sets it for a
  release.

## Documentation

- [Rendering](README.md)
- [Engine overview](../overview.md)
- [Contributing to Puck](../development/contributing.md)
- [API reference](../api/index.md)
