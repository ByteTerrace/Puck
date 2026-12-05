# NVIDIA's Turing compiler miscompiles the resolve's tile fill behind a short-circuit branch

**What breaks.** The resolve kernel (`sdf-resolve.comp.hlsl`) loads a 12×12 tile of samples into
group memory, then closes it with a group barrier. When the dispatch-wide flags the fill depends on
are computed with `&&`, every pixel's history is rejected on every frame. Every edge then shows raw
jitter: about 16,600 pixels of a 1920×1080 frame change in luma by more than 40 over 16 presented
frames, against 500 to 1,400 in a correct frame. Lowering the resolution doesn't help: 1280×900
crawls in the same way.

**Where.**

- **Seen on:** an RTX 2060 (Turing, TU106) under Direct3D 12, NVIDIA driver 621.47.
- **Not seen on:** an RTX 4070 (Ada) on driver 617.42, given the same DXIL.
- The architecture and the driver both differ between those two machines, so it is not known which one matters. Separating them needs a driver change on one machine.
- **Compiler:** the DXIL comes from DXC (Vulkan SDK 1.4.363.1) at `cs_6_6 -O3`. At `-O0` it is correct.

**Why it is the driver.**

- **The DXIL is equivalent.** The crawling and clean forms have the same operations and the same counts. They differ only in where a constant-buffer load and a few integer operations sit relative to the fill's branch.
- **It is not a race:**
  - Every group barrier is reached under a dispatch-wide condition.
  - The kernel has no early return.
  - Each invocation writes device memory only at its own pixel.
  - Adding `GroupMemoryBarrier()` after each of the fill's five tile stores changes nothing.
  - Neither does `-Gis` (strict IEEE).
- **It is not one statement:** the bug flips with how unrelated code ahead of the fill is spelled:

| Ahead of the fill (`-O3`) | 2060 |
| --- | --- |
| `temporal = keeps && preserves`, then `glassWindowed = temporal && glassOutput` and other glass setup | crawls |
| The same setup moved after the fill | clean |
| Only `glassWindowed = temporal && glassOutput` ahead of the fill | crawls |
| `temporal` and `glassWindowed` computed with `and()` instead of `&&` | clean |

In HLSL 2021, `&&` on scalars short-circuits. DXC lowers `keeps && preserves` to a branch whose
result reaches the fill as a `phi`. With `and()` the same value is a select and no block sits
between the setup and the fill's branch.

**Reproduction.** Variants of the kernel with their DXIL listings sit on the scratch branch
`p2060/resolve-crawl-isa`. Load one as bytecode with `world.shaders.reload` on the far-disclosure
lab under Direct3D 12, and measure with a 16-frame presented capture: `puck_capture_frame` with
`mode presented` reports the luma range. A standalone reduction has not been made yet.

**What Puck does about it.** The resolve kernel computes its dispatch-wide flags with `and()`. The
comment beside them in `CSMain` points here. Dropping that workaround needs a driver that compiles
the `&&` form correctly on Turing, checked with the capture above.

**Report.** Not filed yet. A report to NVIDIA needs a standalone reduction first.
