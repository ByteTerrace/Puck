# Frame

A [world plan](plan.md#the-present-and-budget-sections) names one frame program per GPU code target.

## 1. The Vulkan executor

- **Device.** Require Vulkan 1.3, `dynamicRendering`, `synchronization2`
  and `VK_KHR_swapchain`. Use no render passes or framebuffers.
  Enable `VK_KHR_surface` with `VK_KHR_win32_surface`
  or `VK_KHR_xcb_surface`. Require a queue that supports graphics, compute and presentation.
  Choose the first eligible device in priority order (discrete, integrated, virtual, other).
  Enable `VK_KHR_present_id2` and `VK_KHR_present_wait2` together when
  device and surface support both (query with `VK_KHR_get_surface_capabilities2`).
  Never wait on a retired chain. Use `VK_KHR_pipeline_executable_properties`
  for statistics. Load calls via `vkGetInstanceProcAddr` and `vkGetDeviceProcAddr`.
- **Swapchain.** Use `FIFO`, `SRGB_NONLINEAR`, `COLOR_ATTACHMENT` and the
  first supported format among `B8G8R8A8_SRGB`, `R8G8B8A8_SRGB` and
  `B8G8R8A8_UNORM`. Request `minImageCount + 1` images capped at 8 and
  any nonzero `maxImageCount`. Give each image one present-wait semaphore.
  Reuse it only after reacquiring and waiting on that image.
- **Replacement.** The worker checks the current surface extent on a size event and rebuilds if it differs
  from the swapchain's. Rebuild once per suboptimal chain even if the extent matches (xcb can keep reporting it), and always
  on `VK_ERROR_OUT_OF_DATE_KHR`. Act on these results and surface loss from acquire, present or
  [the pacing wait](https://docs.vulkan.org/refpages/latest/refpages/source/vkWaitForPresent2KHR.html).
  Hand over after a submitted frame or with no image held. Suspend acquisition until the worker answers,
  even if the ten 100 ms waits expire. [Creation retires the old chain even on failure](https://docs.vulkan.org/refpages/latest/refpages/source/VkSwapchainCreateInfoKHR.html),
  so retry without a predecessor.
  On surface loss check the new surface against queue, format and present features. Keep the old surface until its
  last chain is destroyed.

**Retirement.** A submission waits for the acquired image's semaphore. Its slot records that image's previous successful present id,
or zero on first use. Once the slot fence signals, that earlier present has finished using its semaphore.
[Present requests on the same queue run in order](https://docs.vulkan.org/refpages/latest/refpages/source/vkQueuePresentKHR.html),
so this also covers the last presents of earlier chains. A chain records its last attempt even on failure.
Out-of-date and surface-loss errors still enqueue the wait. Allocation failure can leave the image acquired.
In either case block further acquisition and present waits on that chain.

Release covered chains as soon as the slot fence wait succeeds, even when the next acquire fails. Release an
unused chain at handover. The worker destroys released chains, views and semaphores before building during handover.
Outside handover, destruction requires the frame gate, which the frame holds from `begin_frame` through present
(100 ms frame wait limit). Layers can otherwise free state inside an acquire or present. Serialize each queue.

**Progress.** Retry failed extent queries, zero extent and lack of space.
A resize cannot cancel a forced rebuild. A fourth chain that never supplied
an image can release its slot. Otherwise keep presenting while possible.
Convergence requires stable nonzero extent and a driver that eventually
allows submission or reports the chain unusable. A timeout alone says neither.

**Drains.** With four occupied places and no further presentation possible, the worker waits for device idle to
free the oldest retired chain. If the native window is still in use, it waits for queue idle during handover and
the frame releases all chains. On shutdown consume any outstanding acquire and wait for device idle. If a drain
fails, keep the resources and retry, except on device loss (§5).
With no later acquire, assume the driver holds its own image references
and has finished using wait semaphores by queue or device idle.
[Vulkan does not guarantee this](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html).

## 2. The GPU subset

[ShaderRules](../src/compiler/shader_rules.puck) checks emitted modules (`FRM01`).

- Target 1 emits SPIR-V 1.6 with `Shader`, `Logical` addressing, `GLSL450`, and one entry point `main` whose interface
  lists every referenced global variable, push constants included. `Int64` follows `Shader` when needed.
  Enable `shaderInt64` where supported. Refuse a program that needs it on a device without it (`FRM10`)
  and retain the running program.
- An instruction outside [the list](../src/compiler/spirv.puck) of those that the writer uses is refused. The list
  has no calls, which have lost devices, no `Function` arrays, which can spill, and no `OpSRem` or `OpSMod`,
  whose negative operands are unreliable.
- In each lane an integer divisor must be a nonzero constant (also
  excluding signed −1), a maximum with a positive constant or a minimum
  with a constant below −1. Use a constant shift count below the lane width or
  mask the count with such a constant. See [lowering](pir.md#6-lowering-to-spir-v).
- Only compute kernels store elements. Emit no atomics or subgroup operations.

At prepare, where statistics are available, refuse and destroy a pipeline reporting nonzero `Spilled SGPRs`,
`Spilled VGPRs`, `Scratch size` or `Stack Size` (`FRM02`). Match names exactly. `Local Memory Size` can be nonzero on spill-free code.

## 3. What a shader reads

Draw unculled triangle lists, one instance by default, with `firstVertex`
and `firstInstance` zero, full positive-height viewport and linear RGBA.
`corner(0..2)` gives `(-0.5, -0.5)`, `(0, 0.5)`, `(0.5, -0.5)`.
Bind `position` to clip position and `color0` to location 0. Extra vertex
outputs take locations from 0 in declaration order. Integers use `Flat`.

All three stages read [`shown` words](pir.md#6-lowering-to-spir-v) from one
host-coherent storage buffer. Under the [pin](layout.md#10-present-blocks-and-snapshot-tags),
copy both halves for this frame in flight. Read owner inputs from their
module instances’ blocks in the same arena so all values span the same
two ticks. Extract small integers from their word. `latest` joins both words with the low half first. For `shown`, convert pairs as follows.

- `fixed64` gives `(i32(high) × 65536 + (low >> 16)) + (low & 65535) / 65536`.
  The first sum is exact below 2²⁴.
- `unit64` gives `(i32(high) + (low >> 31)) / 2³⁰ + i32(low) / 2⁶²`
  to preserve small negatives.

All pipelines push 24 bytes, `{u32 now, u32 before, float32 between, float32 width, float32 height, u32 work}`.
The last word is the start of the next result in the device-local buffer at set 0, binding 1.
Programs without kernels use only the first 20 bytes.
Width and height are pixels. The first two words index the pass's fields
in each half. Use the current offset for both if the previous half is invalid.

Unless [the source selects one tick](lang.md#passes), interpolate fixed-point
numbers as `before + (now − before) × between` and take other values
from the latest tick. Wrap `unit64` differences every four turns,
breaking a two-turn tie toward `now`. For relative coordinates subtract
the words with borrow and saturate to `fixed64` in each half before
floating-point conversion.

## 4. The frame program

```
off  size    field
0    8       magic 50 55 43 4B 46 52 4D 04 ("PUCKFRM", version 4; FRM05)
8    4       GPU code target: 1 (SPIR-V 1.6 for Vulkan 1.3)
12   4       pass count N, 1 to 16
16   16      float32 clear[4] (linear RGBA)
     N passes, each:
       D vertex, D fragment
       u32 vertices, u32 instances
       u32 shown: where in the present block its fields begin, a multiple of 16, or 0xFFFFFFFF when it shows nothing
       u32 mode: 0 color, 1 depth, 2 compute
       u32 blend: 0 none, 1 over, 2 add
```

For compute, the vertex digest identifies the kernel and the fragment digest is zero.
The two counts give the number of elements and the number of 32-bit words per element.
Blend is zero. Pack results in pass order, components consecutive and low word first.
Use separate slices for the two frames in flight and a separate allocation per program slot.
Each descriptor range is at most 128 MiB.

Before rendering, dispatch the kernels in pass order in groups of 64.
A partial group must skip out-of-range invocations before the first read.
After each dispatch, make compute storage writes visible to storage reads
in compute, vertex and fragment stages with `vkCmdPipelineBarrier2`.
If the program needs a snapshot and none matches, skip the compute chain
and its draws to avoid reading stale results.

Clear once, then draw in module instance order and pass order within
each module instance, all in one rendering. Use the first declared clear colour or black.
Reject invalid fields (`FRM06`), truncation (`FRM04`) and trailing bytes (`FRM99`).

At first depth use and on each swapchain replacement thereafter, the
worker creates one shared swapchain-sized `D32_SFLOAT` image. Wait for
the previous frame's depth, clear to zero and discard after use.
Depth passes test `GREATER_OR_EQUAL` and write unless blending.
A fragment position gives `z / w` as `FragDepth` clamped from zero to
the triangle's depth. Declare `DepthLess` to allow early tests.
For colour and alpha use `ONE, ONE_MINUS_SRC_ALPHA` for `over`
and `ONE, ONE` for `add`.

Wait for acquire at `COLOR_ATTACHMENT_OUTPUT`, transition from `UNDEFINED` for color writes, then to `PRESENT_SRC_KHR` with stage `NONE` and access 0
(`Drawing.transition`). Signal at `ALL_COMMANDS` to include the final transition.

At prepare, check the header, pass extents and start of each shown range.
For signed releases the executor trusts the composer’s remaining checks
on the program identified by its content digest.
Keep program bytes pinned while the slot uses them.

## 5. The frame thread

The platform thread owns the window. The frame thread waits for its start,
then for a frame slot and acquisition (100 ms each). Skip on timeout.
When the [present schema](plan.md#2-the-plans-bytes) matches, draw the
new plan immediately with the current program. Otherwise keep drawing
the previous plan from its own region until the new program is ready.
Without a matching [snapshot](#6-present-timing-and-pacing), skip draws
that need present fields (`FRM09` on schema mismatch).

On recording or submission allocation failure keep the acquired image and signalled semaphore for retry. Only a successful
submission arms the fence and advances program retirement. A failed present requires a replacement before acquiring
again. After present, [bound the queue](#6-present-timing-and-pacing) and hand over on resize. Background work,
swapchain and pipeline creation stay off this thread.

On [device loss](https://docs.vulkan.org/spec/latest/chapters/devsandqueues.html#devsandqueues-lost-device)
the node stops and checkpoints. A submit returning device loss counts as submitted for resource lifetime. Never
reset that command buffer or wait on its acquire again. This applies to the wait-only submission at close too.
Drain before destruction even then. Device loss from the idle wait itself counts as completion.

## 6. Present timing and pacing

**Required.** Refresh times use the host’s `now_ns` clock. Present IDs
start at 1 and increase across swapchains of the same surface. Wait only
for accepted presents on the current chain. Service resizes even on
acquire timeout. At zero extent the first swapchain may wait for restore.

**Measured.** Before each frame, Os reports the last refresh, cycle
and variability for the window’s display. See [Windows](../src/os/win/README.md#the-display).
Linux reads CRTC vblank, mode and `VRR_ENABLED`. Without a connector name
it uses the sole active CRTC. An inaccessible card or ambiguous display
leaves the clock unknown.

On a fixed cycle the [pacer](../src/gpu/pacer.puck) measures lag from
target refresh to `vkWaitForPresent2KHR` completion. An early return can
mean handoff alone.

**Chosen.** The pacer sets starts and queue limits by display clock.

- **Fixed cycle.** Start one lead time before the earliest reachable
  unclaimed refresh. Skip missed starts and wait at most two cycles.
  Lead starts at half a cycle, grows by 1 ms on a miss up to one cycle
  and sheds 1/4096 of the excess per present.
- **Misses.** A late submission moves the target immediately. For returns,
  subtract polling uncertainty and the minimum lag on unadjusted targets
  in the current and previous groups of 64 presents. Two thirds of a
  cycle of excess counts as one miss, each further cycle as another.
  After three consecutive late returns apply the smallest miss count
  to that target and adjust its successors as needed.
- **Variable refresh.** Space starts by the shortest cycle plus 0.3 ms.
- **Queue.** With present waits (100 ms limit), wait individually for
  each chain’s first four presents to recalibrate lag on an empty queue.
  Then after present `n` wait for `n − 2`, one earlier per whole cycle
  of lag up to four earlier. Waiting for `n − 1` here could delay the
  start of `n + 1`. Without present waits, acquisition limits the queue.
- **Unknown clock.** Start immediately. After calibration wait for `n − 1`
  if present waits are available.
- **No image.** Retry at the next start. Without a clock retry once
  immediately, then every 16 ms.

**What a frame shows.** Tick `t` is due at `origin + t / rate`. The chosen
display time is frame start minus one tick and 3 ms for publication.
`execute` counts time in 2⁻¹⁶ of a tick. It selects the [newest slot or its predecessor](layout.md#10-present-blocks-and-snapshot-tags)
and computes alpha, how far that time lies past the selected tick.
