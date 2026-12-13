# Direct3D 12 contracts

Distilled invariants for `Puck.DirectX` and `Puck.DirectX.Presentation`. Full guide: [Direct3D 12 backend](../../../../docs/rendering/directx.md).

## Interop, runtime, and adapters

- **CsWin32 only:** Never hand-write Win32/COM P/Invoke declarations—add symbols to `NativeMethods.txt` (generated with `"allowMarshaling": false, "public": true`) and wrap hot removal-sensitive COM calls cleanly via `DirectXCommandCalls`. Release every acquired COM pointer deterministically (`try`/`finally` or `Interop` wrapper).
- **Runtime selection (`DirectXRuntime.Current`):** Keeps OS runtime or opt-in Agility SDK (`-p:PuckDirect3DAgility=true`) consistent across device factories, debug/DRED config interfaces, and versioned root signatures.
- **WARP placement & no silent software fallback:** Zero LUID selects the first hardware adapter and refuses software adapters; request software explicitly (`IDirectXDeviceApi.CreateWarpDevice`, `--software-gpu`). Always keep redistributed `d3d10warp.dll` in `WARP/`, never in the executable root (`DXGI_ERROR_UNSUPPORTED`).
- **Mandatory hardware floors:** Device bring-up refuses adapters without Enhanced Barriers (`D3D12_FEATURE_D3D12_OPTIONS12`) or **Shader Model 6.6+**. Tiled Resources Tier 2+ enables `DirectXGpuMappedBuffer`.
- **Exception mapping:** On `BringUpOnce()` failure, tear down created state cleanly and throw `GpuDeviceUnavailableException`. Map device removal (`DXGI_ERROR_DEVICE_REMOVED`/`RESET`/`HUNG`) to `DeviceLostException` enriched with `GetDeviceRemovedReason`.

## Memory, heaps, and Enhanced Barriers

- **Pooled heaps (`DirectXHeapArena`):** Sub-allocate placed resources from `64 MiB` Resource Heap Tier 1 categories (buffers, RT/DS textures, non-RT/DS textures; >32 MiB gets dedicated heap) plus a separate `4 MiB` tile pool for sparse buffers. Stamp resources with GUID `SetPrivateData` tokens (never track raw COM pointer addresses).
- **Only two shader-visible descriptor heaps (`DirectXShaderVisibleHeaps`):** Create one CBV/SRV/UAV heap and one sampler heap at bring-up and keep them bound forever; admit pools up front via `IGpuBindings.CanAdmit`. Mirror `4,096` UAV clear slots onto a CPU-only heap, track image views via generational handles (`DirectXImageViews`), and always pass explicit `GpuBindPoint` (`Graphics` vs. `Compute`).
- **Enhanced Barriers only (`DirectXBarriers`):** Never emit legacy resource barriers. Use bidirectional `Paired` sync/access validation, keep `ACCESS_DEPTH_STENCIL_WRITE` without `DEPTH_STENCIL_READ` on depth writes (debug-layer rule), batch adjacent transitions via `BeginBarriers`/`EndBarriers`, and let `DirectXGpuRecorder.TransitionImageLayout` set `DISCARD` on first transition of placed RT/DS textures out of `Undefined`.

## Pipelines, queues, presentation, and forensics

- **64 MiB compiler stacks (`StackLane`):** Always compile/load PSOs on `StackLane` (`CompilerStackBytes = 64 MiB`); WARP can use ~1.9 MB of stack on complex shaders (`sdf-glass`), overflowing default 1.5 MB .NET thread-pool threads. Cache PSOs in `DirectXPipelineLibrary` under `(vendor, device, driver, runtime)` with LRU-8 retention.
- **NoOptimization & command-list reuse guards:** Keep `[MethodImpl(MethodImplOptions.NoOptimization)]` on `DirectXCommandListRecorder` ([.NET 11 JIT inline P/Invoke note](../../../../docs/upstream/dotnet-jit-inline-pinvoke-gc-info.md)) and never resubmit a closed command list on NVIDIA D3D12 ([NVIDIA D3D12 resubmitted list](../../../../docs/upstream/nvidia-d3d12-resubmitted-list.md)).
- **Queue safety & forensics:** `DirectXGpuSubmissionFence` proactively renews before reaching `ulong.MaxValue`. Enable DRED (`DirectXRemovalReport`) and `DirectXBreadcrumbWriter` (when `WriteBufferImmediate` is supported); `DirectXGpuObjectNaming` applies names whenever `NameObjects` or DRED is active. PIX captures require D3D12 + Windows Developer Mode for offline `pixtool` analysis.
