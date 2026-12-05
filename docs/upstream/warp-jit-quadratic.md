# WARP's shader JIT takes time quadratic in a kernel's loop-nested code

**What breaks.** Under `--software-gpu`, a World never finishes its first mesh bake. The background
job's queue breadcrumbs end at `began 'sdf-mesh-bake'` after `completed 'sdf-mesh-bake-mask'`, the
fence never signals, and one CPU core stays busy. No shader is running: WARP compiles a pipeline on
its first dispatch, on a worker task, and that compile is what never ends. The program being baked
does not matter. A lab holding only a floor (a three-instruction program) stalls the same way, and
the reproduction below dispatches the kernel once with every resource null. The gradient kernel
(`sdf-mesh-bake-gradient`) and the field view's kernel (`sdf-world-field`), which inline the same
field walk (`mapCore`), stall the same way.

The compile is slow, not stuck. Cuts of the value kernel finish, and their time grows much faster
than their size. Sampling the worker against the public symbols of `d3d10warp.pdb` shows where:

- The worker runs `Task_CompileShader`, `PixelJITProcessor::InitializeJIT`, `PixelJitOptimizer::Run`,
  `DescribeBase::Describe`, and then `CProgram::Build`, `Compile`, `Reduce` and `Optimize`.
- Nearly every sample is in one loop of `CProgram::Optimize` (`d3d10warp+0x6795e` to `+0x6796e`).
  To remove an operator, that loop finds its entry in a value's singly linked use list by walking the
  list. Two IR values have nearly every operator as a use: 25,954 uses each in a 1,421-instruction
  cut of the value kernel. Each removal walks that list, so the pass is quadratic in the size of
  WARP's IR.
- On the whole kernel, `FeCleanup::Pass1` also clears a bitset of 246 MiB (`0xf688870` bytes) at
  every label, again and again.

WARP's IR grows with loop nesting as well as with instruction count. Across the cuts below, the use
count is about 2 to 3.7 times the sum, over the kernel's DXIL instructions, of 2 raised to the
instruction's loop depth. Two loop nests side by side cost more than the sum of each alone. The
JIT times were taken on a busy machine, so they show order of magnitude only. The use count does
not depend on load.

| Cut of `sdf-mesh-bake` (no part programs, no rigid plan) | DXIL instructions | Σ 2^depth | Uses | JIT |
|---|---|---|---|---|
| No op cases, the instance cursor inlined at one site | 1,135 | 2,294 | 5,180 | under 4 s |
| No op cases, the cursor inlined at three sites | 1,674 | 4,493 | 16,572 | 6 s |
| The cell op, its nearest-feature search alone | 1,276 | 4,996 | 10,742 | 3 s |
| The cell op, its border search alone | 1,316 | 6,092 | 11,254 | 3 s |
| The cell op, both searches | 1,421 | 9,044 | 25,954 | 17 s |
| The whole kernel | 17,050 | 97,054 | not read | over 15 min, unfinished |
| The whole kernel, the cursor at one site | 16,332 | about 94,000 | not read | over 18 min, unfinished |
| The whole kernel from an older tree, before the field walk grew | 12,015 | not read | not read | over 20 min, unfinished |

The older kernel stalls as well, so this is not a recent regression. The kernel has been beyond
WARP's practical reach for as long as the field walk has had its present loop structure.

No single op or construct causes it. Each op case finishes alone, and any group of loop-bearing
cases combined with the instance cursor does not. `-O0` doesn't help: that build is 33,374
instructions and did not finish either. Small hand-written kernels with the same constructs
(interpreter switches, five-deep loop nests, divergent exits, 128 scalars of loop-carried state)
compile in under a second, because their IR stays too small for the quadratic term to matter.

**Where.** `d3d10warp.dll` 10.0.26100.9818, Windows 11 build 26300, x64. Shaders from DXC 1.9.2609
(`dxcompiler.dll` 1.9.0.5512, `01b62ad47`), `cs_6_6`, at the build's options:
`-Wno-ignored-attributes -enable-16bit-types -O3`. Microsoft publishes newer WARP builds as the
`Microsoft.Direct3D.WARP` NuGet package (1.0.23 is the newest release). None has been tried.

**Reproduction.** No World is needed.

1. Compile the kernel with a root signature embedded, so it can be dispatched with no engine:
   `dxc -T cs_6_6 -E CSMain -O3 -enable-16bit-types -Wno-ignored-attributes -rootsig-define RS -I src/Puck.Shaders/Assets/Shaders -Fo bake.dxil bake.hlsl`.
   Here `bake.hlsl` holds two lines: a `#define RS` and an
   `#include` of `src/Puck.SdfVm/Assets/Shaders/Sdf/passes/sdf-mesh-bake.comp.hlsl`. `RS` holds one
   descriptor table with `CBV(b0, numDescriptors=2)`, `SRV(t0, numDescriptors=32)` and
   `UAV(u0, numDescriptors=8)` for each of spaces 0 to 4, all `DESCRIPTORS_VOLATILE`, and a second
   table with `Sampler(s0, numDescriptors=8)` for each space.
2. On a WARP device (`IDXGIFactory4::EnumWarpAdapter`, feature level 12.0), create the root
   signature and the compute pipeline from `bake.dxil`. Fill one shader-visible heap with zeroed
   CBVs and null raw-buffer SRVs and UAVs in that order, and a sampler heap with point samplers.
   Bind both tables, `Dispatch(1, 1, 1)`, signal a fence, and wait on it.
3. The mask kernel (`sdf-mesh-bake-mask`) signals at once. The value kernel does not signal within
   15 minutes, while one core stays in `CProgram::Optimize`.

**What Puck does about it.** `mapCore` advances its instance cursor from one place, the top of the
merge walk, rather than inlining the cursor's three loops at three or four sites. This cuts the
value kernel from 17,050 to 16,332 DXIL instructions, and a cut's use count by two thirds. The whole
kernel still has about 94,000 of the depth-weighted size, so that change does not bring WARP's
compile to a practical time. Two structural changes would together halve or quarter it:

- one walk loop in place of the merge loop and the per-segment interpreter loop, which moves every
  op case one loop level up;
- one shape-evaluation site in the scalar walk, as the gradient walk already has, which removes two
  of the three inlined copies of `evaluateShape` (about 7,000 instructions at depth 2).

These are open in [open items](../plans/open-items.md).

**Report.** Not filed yet. The draft is this page's reproduction and profile.
