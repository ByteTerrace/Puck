# Upstream bugs

Defects Puck has found in third-party software it depends on: drivers, shader compilers, operating
systems, runtimes and tools. A defect in Puck's own code is fixed, never recorded here.

Each bug has its own page. A page holds:

- **What breaks:** the symptom, as Puck meets it.
- **Where:** the component, its version or commit, and the hardware it was seen on.
- **Reproduction:** the smallest input that shows the bug, and how it was reduced.
- **What Puck does about it:** how the engine stays correct meanwhile, and what removing that
  workaround needs.
- **Report:** whether the report is drafted or filed, and where. Filing a report is outward-facing,
  so it is the owner's call. A page records the draft until then.

A bug that the upstream project fixes keeps its page until Puck drops the workaround. The change
that drops the workaround deletes the page.

## Bugs

| Page | Component | Report |
|---|---|---|
| [ACO's scheduler miscompiles a spilling compute kernel](mesa-aco-gradient-spill.md) | Mesa RADV/ACO | Not filed, by the owner's choice |
| [DXC's optimizer deletes a waterfall loop's lane test](dxc-waterfall-loop.md) | DirectX Shader Compiler | Not filed yet |
| [WARP's shader JIT takes time quadratic in a kernel's loop-nested code](warp-jit-quadratic.md) | WARP (`d3d10warp.dll`) | Not filed yet |
| [Claude Code's git calls carry an incomplete GIT_CONFIG pair](claude-code-worktree-git-config.md) | Claude Code | Not filed yet |
| [The .NET 11 JIT reports a GC pointer live in a callee-saved register across an inline P/Invoke](dotnet-jit-inline-pinvoke-gc-info.md) | .NET 11 JIT | Not filed, by the owner's choice |
| [NVIDIA's Vulkan driver mishandles signed remainder, `[noinline]` calls and indexed local arrays](nvidia-vulkan-spirv-defects.md) | NVIDIA Vulkan driver | Not filed yet |
| [NVIDIA's Turing compiler miscompiles a tile fill behind a short-circuit branch](nvidia-turing-resolve-fill.md) | NVIDIA Direct3D 12 on Turing | Not filed yet |
| [NVIDIA's Direct3D 12 driver stops the queue when a closed command list is submitted again](nvidia-d3d12-resubmitted-list.md) | NVIDIA Direct3D 12 driver | Not filed yet |
| [Intel's Vulkan compiler gets integer code around shifts and quotients wrong](intel-vulkan-integer-code.md) | Intel Windows Vulkan driver | Not filed yet |
| [MangoHud's logger thread outlives its unloaded layer](mangohud-logger-thread-unload.md) | MangoHud Vulkan layer | Not filed yet |
| [GPU-assisted validation reports a race between two workgroups' shared memory](vvl-gpuav-shared-memory-false-race.md) | Khronos validation layer | Not filed yet |
