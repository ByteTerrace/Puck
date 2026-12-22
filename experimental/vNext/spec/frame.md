# Frame

A [world plan](plan.md#the-present-and-budget-sections) names one frame program per GPU code target.

## 1. The Vulkan executor

Require Vulkan 1.3 with dynamic rendering, synchronization2, swapchain support
and one graphics, compute and presentation queue. Enable `VK_KHR_present_id2`
and `VK_KHR_present_wait2` together under FIFO only when both device and surface allow them (with `VK_KHR_get_surface_capabilities2`).

**Acquisition.** Use FIFO (or `IMMEDIATE` under `--frames` when supported, §7) and one present-wait semaphore per image. Reuse the
semaphore only after reacquiring and waiting for that image. Serialize each queue.

**Replacement.** Recheck extent on resize. Rebuild on a changed extent,
a suboptimal chain or an out-of-date result. Acquire, present and the pacing
wait can each report a stale chain or lost surface. Hand over only after
submission or with no image held. A [handoff](../src/gpu/README.md#swapchain-handoff)
timeout does not return ownership. Retry a zero extent or failed query.

[Creation retires the predecessor even on failure](https://docs.vulkan.org/refpages/latest/refpages/source/VkSwapchainCreateInfoKHR.html).
Retry without it. Recheck queue, format and present support on a replacement
surface. Keep the old surface alive through destruction of its last chain.

**Retirement.** A submission waits on acquisition. Its slot records that
image's previous successful present ID, or zero on first use. Once the fence
signals, that present has released its semaphore.
[Queue order](https://docs.vulkan.org/refpages/latest/refpages/source/vkQueuePresentKHR.html)
covers earlier chains too. Publish that coverage even if the next acquire fails.
Release an unused chain at handover.

Record the last present attempt even on failure. Out-of-date and surface-loss
errors still enqueue a wait. Allocation failure can leave the image acquired.
Block acquisition and present waits on that chain. Destroy released resources
during handover or under the frame gate to keep layers from freeing state
inside acquire or present.

**Drains.** With four occupied places and no further presentation possible, the worker waits for device idle to
free the oldest retired chain. If the native window is still in use, it waits for queue idle during handover and
the frame releases all chains. On shutdown consume any outstanding acquire and wait for device idle. If a drain
fails, keep the resources and retry, except on device loss (§5).
With no later acquire, assume the driver holds its own image references
and has finished using wait semaphores by queue or device idle.
[Vulkan does not guarantee this](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html).

## 2. The GPU subset

[ShaderRules](../src/compiler/shader_rules.puck) checks emitted modules (`FRM01`).

Target 1 uses SPIR-V 1.6, `Shader`, `Logical` addressing and `GLSL450`.
List all referenced globals, including push constants, on the single entry
`main`. Require `shaderInt64` for `Int64`. On refusal keep the running program.

[Allowed instructions](../src/compiler/spirv.puck) exclude calls that can lose
a device, function arrays that can spill and signed remainder instructions
with unreliable negative operands. See [lowering](pir.md#6-lowering-to-spir-v).

Per lane, use a nonzero constant divisor (exclude signed −1), a signed maximum
with a positive constant, a signed minimum with a constant below −1, or an unsigned maximum with a nonzero constant. Use a
constant shift count below the lane width or mask with such a constant.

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

Both counts must be positive. In compute mode the vertex digest names the kernel.
The fragment digest and blend are zero. The counts give elements (at most 65,535
groups of 64) and 32-bit words per element (1, 2, 3, 4, 6 or 8).
Pack results in pass order, components consecutive and low word first.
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

At prepare, check the header (up to 16 passes), compute pass extents and the start of each shown range.
For signed releases, trust the composer’s remaining checks on the program
identified by its digest. See [program lifetimes](../src/gpu/README.md#program-slots).

## 5. The frame thread

Keep pipeline and swapchain creation off the frame thread. Allow 100 ms each
for a slot and acquisition. Skip on timeout and still service resizes.

When the [present schema](plan.md#2-the-plans-bytes) matches, draw the new
plan immediately with the current program. Otherwise draw the previous plan
from its own region until the new program is ready. Skip draws that need
missing fields.

If recording or submission runs out of memory, retry with the acquired image
and signalled semaphore. Do not acquire, wait on that fence or hand over the
chain between retries. Only a successful submission arms the fence and advances
program retirement. Replace the chain after a failed present.

On [device loss](https://docs.vulkan.org/spec/latest/chapters/devsandqueues.html#devsandqueues-lost-device)
the node stops and checkpoints. A submit returning device loss counts as submitted for resource lifetime. Never
reset that command buffer or wait on its acquire again. This applies to the wait-only submission at close too.
Drain before destruction even then. Device loss from the idle wait itself counts as completion.

## 6. Present timing and pacing

Use `now_ns` for display times. Present IDs start at 1 and increase across
swapchains of one surface. Wait only on accepted presents on the current chain.
Without present waits, acquisition bounds the queue.

The [pacer](../src/gpu/pacer.puck) needs the last refresh, cycle and variability
of the window's display. See [Windows](../src/os/win/README.md#the-display).
On Linux use the matching CRTC or the sole active one. Treat an ambiguous or
inaccessible display as an unknown clock.

What a platform or driver says can be wrong. Take a cycle below 1 ms or above
100 ms as an unknown clock too. A host wait can end 1 ms late, so between starts
closer than that the frame thread would never sleep, and a minimized window,
which gives no image to wait for, would keep a processor busy. A cycle that is
wrong but possible costs delay or refreshes, not processor time: starts stay
about that cycle apart, and present waits still bound the queue.

- On a fixed display, aim for the first reachable unclaimed refresh.
  Present waits may return on handoff. Measure slips against the recent
  minimum lag to allow for compositor delay and polling uncertainty.
- With variable refresh, space starts just beyond the shortest cycle.
  With no clock, start immediately. Present waits or acquisition set the pace
  then, and tries that give no image wait 16 ms.
- Calibrate on an empty queue at each replacement. Then wait for `n − 2`
  or earlier as lag grows. Waiting for `n − 1` could delay the start of
  `n + 1`. With no clock use `n − 1`.

**Sample time.** Subtract the tick origin and 3 ms of publication time from
frame start. Clamp to zero. Convert to units of 1/65,536 tick at the world
rate capped at 1,000 Hz. [Slot](layout.md#10-present-blocks-and-snapshot-tags)
`t` holds ticks `t − 1` and `t` and serves times from `t` to `t + 1`.
That extra tick of delay lets the frame interpolate between published states.

## 7. The time of each pass

Every build measures, for it waits for nothing and allocates nothing: [PassTimes](../src/gpu/passtimes.puck) has the card write
two timestamps around the commands of each pass, and two around the whole frame with its clears and barriers. All are
written at `ALL_COMMANDS`, so the time of a pass runs from the end of all work before it to the end of its own, and
passes that overlap are not counted twice. The timestamps of a frame are read when its fence has signalled, two frames
later, and a pass that was not drawn has none. A queue without timestamps is told of once and has no times.

With each report about 300 frames the node logs `passes:`, the first eight digits of the present schema, and for each
pass by its number, then for `all`, the middle, the mean and the longest time in microseconds. `puckc run --frames`
gives the passes their names and puts the world's [frame budget](budget.md#1-what-a-world-declares) beside them. No pass has a budget of its own.

`puckc run <world> --frames n` draws n frames in a hidden window, without a wait for the display (present mode
`IMMEDIATE`), prints a table and ends. Under gamescope the window is shown, and its frames wait for the display. In a play the display sets the pace, the card lowers
its clock (an RTX 4070 to 210 of 2,940 MHz), and the same pass takes four to six times as long.

- An RTX 4070 writes the timestamps of draws in steps of 1.024 µs. The mean of many frames is finer than that, and
  the middle is not.
- Timestamps between draws change how that card draws. With them a frame takes less time (nightshift 14.1 µs for 16.0,
  pinball 13.8 for 17.1). Compare times of passes only with times taken the same way.
