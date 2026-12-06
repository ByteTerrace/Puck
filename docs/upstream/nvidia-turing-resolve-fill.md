# NVIDIA's Turing compiler miscompiles a tile fill behind a short-circuit branch

**What breaks.** A resolve kernel shaped as the resolve leap was (`sdf-resolve.comp.hlsl` loading a
12×12 tile of samples into group memory, then closing it with a group barrier) rejected every
pixel's history on every frame when the dispatch-wide flags the fill depends on were computed with
`&&`. Every edge then showed raw jitter: about 16,600 pixels of a 1920×1080 frame changed in luma by
more than 40 over 16 presented frames, against 500 to 1,400 in a correct frame. Lowering the
resolution didn't help: 1280×900 crawled the same way.

**Where.**

- **Seen on:** an RTX 2060 (Turing, TU106) under Direct3D 12, NVIDIA driver 621.47.
- **Not seen on:** an RTX 4070 (Ada, AD104) on the same driver, 621.47, given the same DXIL.
- **Compiler:** the DXIL came from DXC (Vulkan SDK 1.4.363.1) at `cs_6_6 -O3`. At `-O0` it was
  correct.
- **The resolve as it stands keeps the leap's loads in the base's shape:** the fill loads only the
  rectangle the group reads and the rate survey's words, but runs a fixed 144-entry loop that writes
  every entry of every array; the glass window's claim waits at no barrier under a branch on group
  memory; and every dispatch-wide flag combines with `and()` and `or()`. On the 2060 under
  Direct3D 12 at 1920×1080, 16 presented frames at the gallery spawn changed 1,291 pixels in luma by
  more than 40 (842 with the leap's variable-count fill and branched claim, also clean under
  `and()`), and 2,889 in the light lab's stained-glass room against 3,012 before the leap. A simpler
  fill had read clean with the `&&` form too (about 100 pixels on the far-disclosure lab); the rule
  below is kept because the trigger is a shape, not a statement.

**Why the architecture decides.**

- **Same driver, different result.** The 4070 ran the identical DXIL on the same driver, cleanly, so
  the Turing back end, not the driver release, makes the difference.
- **The DXIL is equivalent.** The crawling and clean forms have the same operations and the same
  counts. They differ only in where a constant-buffer load and a few integer operations sit relative
  to the fill's branch.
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

**Reproduction.** The smallest known form: a compute kernel of 8×8 groups that fills a 12×12
groupshared tile in five strided stores and closes it with `GroupMemoryBarrierWithGroupSync()`,
with two dispatch-wide booleans computed ahead of the fill as `t = a && b` and `g = t && c` from
constant-buffer words, the fill guarded by `t`, compiled at `cs_6_6 -O3`. Run it under Direct3D 12
on a Turing device and compare each group's tile against the values stored; with `and()` in place
of `&&` the tile is correct. In Puck, measure a kernel suspected of it with a 16-frame presented
capture (`puck_capture_frame` with `mode presented` reports the luma range) on the far-disclosure
lab. A standalone reduction has not been built.

**What Puck does about it.** Every kernel combines the dispatch-wide flags it computes before a
groupshared fill or barrier with `and()` and `or()`, never `&&` or `||`: the rendering skill states
it among the driver hazards, and the resolve's comment beside its flags in `CSMain` points here.
Dropping the rule needs a driver that compiles the `&&` form correctly on Turing, checked with the
capture above.

**Report.** Not filed yet. A report to NVIDIA needs the standalone reduction first.
