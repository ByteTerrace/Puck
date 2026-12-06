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
not depend on load. `puck shaders loop-weight <kernel.dxil>` prints that sum, the instruction count
and the deepest loop for any kernel, from the DXIL alone; it counts a `switch` once, so its counts
run a few instructions above the hand counts in the table.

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
`Microsoft.Direct3D.WARP` NuGet package (1.0.23 is the newest release). The operating system's D3D12
runtime refuses a redistributed WARP; Puck loads one only under the Agility SDK runtime it opts into
(`DirectXRuntime`), and the profile above is the system's WARP.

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

**What Puck does about it.** The field walk's shape is the cure, and every backend runs the same
one. `mapCore` is one loop: each step merges the next segment, opens a scope, composes a rigid or
part leaf, or interprets one instruction, so no op case sits inside a second loop. Every shape the
walk reaches, generic, rigid or part, is evaluated at one site after the step, so the scalar walk
inlines `evaluateShape` once rather than three times. The instance cursor moves at one place, the
top of a merge step, and the cell searches visit their cells in one loop rather than three nested
ones. As `puck shaders loop-weight` counts them:

| Kernel | Before: instructions, deepest loop, Σ 2^depth | After |
|---|---|---|
| `sdf-mesh-bake` (value) | 16,349, 5, 93,975 | 9,278, 3, 24,563 |
| `sdf-mesh-bake-gradient` | 17,492, 6, 220,702 | 17,425, 4, 107,182 |
| `sdf-mesh-bake-surface` | 18,904, 6, 225,783 | 18,837, 4, 110,887 |
| `sdf-world-field` | 16,350, 7, 355,586 | 9,859, 5, 92,106 |

The value kernel's loop-weighted size is now about a quarter of what it was (93,975 to 24,563), and its
instruction count about 57 % (16,349 to 9,278). The other three call `mapCore` inside loops of their own: the
gradient kernel's stencil taps (the surface kernel's root search around those), and the field
view's loop over a tile's entries inside its loop over a pixel's queries, so their walk sits one or two levels down and they stay four times the value kernel
or more. Folding those sample loops into the walk, as phases that restart it at the next point,
would lift them the same way; it is open in [open items](../plans/open-items.md).

**What the one-walk kernels do on WARP.** They compile, and then WARP crashes. On the system's WARP
(`d3d10warp.dll` 10.0.26100.9818) the far disclosure lab runs its first views frame and crashes
inside `ID3D12CommandQueue::ExecuteCommandLists`, right after the `sdf-world-views-shade` pipeline
is created, as heap corruption (`0xC0000374`) or an access violation; full GPU-based validation
reports no messages. WARP 1.0.23, loaded under the Agility runtime, loses its device instead. The crash kills the process through a
native fail-fast, so no managed handler runs and no breadcrumb is written out; the queue's
breadcrumbs name the dispatch that was recording (each dispatch, copy and clear is a step) only
while a thread waits on a stalled fence. WARP is parked: it is no longer a dependency for any
verification ([open items](../plans/open-items.md)).

**Report.** Not filed yet. The draft is this page's reproduction and profile.
