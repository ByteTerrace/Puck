# Shader and driver hazards

Apply these non-negotiable checks whenever editing HLSL in `Puck.SdfVm` or `Puck.Shaders`, or regenerating `ShaderDeclarations`.

## Builds, includes, and reloads

- Always include shared headers as `Shared/<name>.hlsli`, never relative `../`.
- Generate and verify C#-owned HLSL declarations with `puck generate shaders --check` before building.
- A single-project build (`dotnet build src/Puck.SdfVm -c Release -nodeReuse:false`) builds DXIL only on Windows; pass `-p:PuckShaderSpirvEnabled=true` (or build the solution/tests) to emit SPIR-V for Vulkan.
- `world.shaders.reload <tree>` compiles a combined copy of `src/Puck.SdfVm/Assets/Shaders` and `src/Puck.Shaders/Assets/Shaders` (`git archive <commit> <both paths> | tar -x -C <root>`). Always check `world.shaders.status` does not read `unchanged`, and wait until `dxc` finishes before timing so views do not run on the interpreted shade fallback.
- Raster stages (`SdfMeshRasterPass`) are composition-owned and need a rebuilt host rather than shader reload.

## `mapCore`, Turing, and WARP JIT

- **One `mapCore` call site:** Keep a single call site inside each baking/evaluation kernel and loop via `[loop]` for additional samples. Never annotate it `[noinline]`—a real SPIR-V function call can cause device loss on NVIDIA Vulkan.
- **One walk loop:** Keep world segments and selected instance ranges in one merged walk loop. Maintaining a separate linear all-segment walk triggers NVIDIA Turing D3D12 miscompilation (evaluating the whole program per group, holing shapes, or stealing materials).
- **Bounded loop weight for WARP:** Extra shape sites or nested loops blow up software JIT compilation quadratically ([WARP's quadratic JIT](../../../../docs/upstream/warp-jit-quadratic.md)). Run `puck shaders loop-weight <kernel>.dxil` before and after editing `mapCore` or heavy compute kernels.

## NVIDIA Vulkan and ACO SPIR-V hazards

- **No negative signed `%`:** `OpSRem` misbehaves on NVIDIA Vulkan when the dividend can be negative. Offset to non-negative and wrap as `uint` (see `sdfMeshIrradianceSlot`).
- **Constant local-array indexing only:** Dynamic indexing of local arrays spills to slow local memory on NVIDIA Vulkan.
- **Guard fragment storage & hit reads:** Wrap fragment per-pixel storage accesses in `!IsHelperLane()`, check `sdfScreenSurfaceShades` before reading screen tables, and decode mesh hits through `sdfMeshResolveHit`. Out-of-range reads return zero on D3D12 and cause `VK_ERROR_DEVICE_LOST` on Vulkan ([NVIDIA Vulkan SPIR-V defects](../../../../docs/upstream/nvidia-vulkan-spirv-defects.md)).
- **Check VGPR pressure on RADV/ACO:** Active subgroups per SIMD track register usage (`puck shaders statistics`). Avoid register spills documented in [ACO gradient spill](../../../../docs/upstream/mesa-aco-gradient-spill.md).

## Waves, barriers, and look records

- **Use `and()` / `or()` for dispatch-wide predicates before barriers:** Never use short-circuiting `&&` or `||` on uniform flags computed before a `groupshared` fill or barrier (including shared predicates `worldFinalShadingMode`, `sdfDebugComposesFinal`, `sdfViewsRateDecides`)—NVIDIA Turing D3D12 miscompiles the fill ([NVIDIA Turing resolve fill](../../../../docs/upstream/nvidia-turing-resolve-fill.md)). Per-lane hit/coverage conditions may keep `&&`.
- **Keep inactive lanes in uniform barriers:** Every kernel calling `puckCountWork` must reach the group barrier on every lane—keep non-shading lanes inactive rather than returning early (`shadesPixel` in `sdfViewsStage`). Only an entire thread group may exit early (`sdf-pixel-entry.hlsli`).
- **Reload probe writers and readers together** when modifying slot layouts so `sdfViewsIntersectSlots` barrier skips remain safe.
- **Keep waterfall wave loops structured:** Visit distinct lane keys with every lane inside the loop until a wave-uniform exit, bounded by `WaveGetLaneCount()` (`puckCountDetail`, `sampleScreenSource`). Never exit only matching lanes via `WaveReadLaneFirst(x) == x` — DXC `-O3` deletes it ([DXC waterfall loop](../../../../docs/upstream/dxc-waterfall-loop.md)).
- **No first-lane keyed reads:** Do not cache `if (WaveIsFirstLane()) { x = read(key); }` followed by `WaveReadLaneFirst(x)` when control flow branches on `key`; DXC `-O3` threads branches and corrupts sibling lanes silently. Read per lane and inspect `dxc -dumpbin` `.dxil` if unsure.
- **Bound computed-exit loops:** Every loop terminating on float comparisons, wave ops, or `groupshared` counters must enforce a lane-local iteration cap, and every dispatch/copy/clear records under a named recorder step (`SdfGpuWorkRecording.Step`) for crash breadcrumbs.
- **Read draws through look entries:** Always read mesh words, flags, material base, band, and box via `sdfMeshLookWord`, `sdfMeshLookFlags`, `sdfSelectionBox`, and `sdfMeshShows` (never raw record fields), and key surface history on `sdfMeshSurfaceGeneration`.
