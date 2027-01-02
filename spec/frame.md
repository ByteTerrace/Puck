# Frame

The [code table](plan.md#the-code-table) of a world names one frame program per GPU code target, and its
[plan](plan.md#the-present-and-budget-sections) what all of them say.
The [node](../src/node/frames.puck) draws it through [`Cards`](../src/gpu/cards.puck), which Vulkan implements as this
page says, a page of the web by [WebGPU](web.md#6-the-picture), and
[SoftwareCard](../src/gpu/software/card.puck), which draws on the processors, by the stages as machine code (§4).

## 1. The Vulkan executor

Require Vulkan 1.3 with dynamic rendering, synchronization2, swapchain support
and one graphics, compute and presentation queue. Enable `VK_KHR_present_id2`
and `VK_KHR_present_wait2` together under FIFO only when both device and surface allow them (with `VK_KHR_get_surface_capabilities2`).

**Acquisition.** Use FIFO (or `IMMEDIATE` for a fixed frame count when supported, §7) and one present-wait semaphore per image. Reuse the
semaphore only after reacquiring and waiting for that image. Serialize each queue.
A chain has at most eight images. One for which the driver makes more is not used.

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

ShaderRules checks emitted modules (`FRM01`).

Target 1 uses SPIR-V 1.6, `Shader`, `Logical` addressing and `GLSL450`.
List all referenced globals, including push constants, on the single entry
`main`. A push block has at most 128 bytes (`FRM03`). Require `shaderInt64` for `Int64`. A program that is refused, also
for what follows, is logged (`FRM10`), and the one before it is drawn on.

Allowed instructions exclude calls that can lose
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
8    4       GPU code target: 1 (SPIR-V 1.6 for Vulkan 1.3), 2 (WGSL for a [page](../src/puckc/README.md#a-page-of-the-web))
             or 3 (machine code for a card that draws on the processors)
12   4       pass count N, 1 to 32
16   16      float32 clear[4] (linear RGBA)
     N passes, each:
       D vertex, D fragment
       u32 vertices, u32 instances
       u32 shown: where in the present block its fields begin, a multiple of 16, or 0xFFFFFFFF when it shows nothing
       u32 mode: 0 color, 1 depth, 2 compute
       u32 blend: 0 none, 1 over, 2 add
     target 3 only, behind the passes:
       u32 processor: 1 x86-64 or 2 arm64, that of the code table that names the program
       N times {u32 outputs, u32 flat}
       u32 n, {u32 k, {u32 isa, D image}[k], u32 0}[n]   the rows of a code table, one for each stage
```

**Machine code.** Shaders are the same for every processor, and machine code is not. So a program of target 3 says
which processor its stages are for, and the code table of a processor names it beside the program of shaders. The
compiler makes it where it is asked for the stages; a card by Vulkan or WebGPU takes no notice of it.

A card reads in a shader what a vertex hands to a fragment. A processor has no shader to read, so the program says it
for each pass: `outputs` counts the outputs of the vertex beside its position, at most 8, and `flat` has a bit for each
of them, from the lowest on, that is whole numbers. Both are zero for a kernel.

Each stage is an [image](image.md) of its own with the stage as export 0. It has the effect `present`, calls nothing
outside of itself and takes at most 512 KiB of stack with all that it calls; the compiler counts that in the machine
code and refuses a stage that takes more (`BUD07`). The program has a row for each stage in the order of the passes,
the vertex and then the fragment, or the kernel alone, in the bytes of a row of `codes` in a
[code table](plan.md#the-code-table): the image for ISA 1, then that for ISA 2 where its code differs. A row binds
nothing. The digests of a pass are the images for ISA 1 of its rows.
[`host.map`](image.md#5-the-two-phase-map-hostmap) takes the digest of such a program as it takes that of a code table,
and `host.export` the number of a row in the place of a block. It refuses (`PKM02`) bytes that are no whole program
with machine code and (`PKM21`) code for another processor, and the card then draws the program before it on (`FRM10`).
The rows are not in the plan of the world, which says of the picture only what the source says, so a world is the same
under every card.

| Stage | Signature | Arguments |
|---|---|---|
| vertex | `fn(ptr,u32,u32,ptr)->()` | the frame, the vertex, the instance, where the position and then the outputs go |
| fragment | `fn(ptr,ptr,ptr,u32)->()` | the frame, inputs, results, how many pixels of a line (1 to 64) |
| kernel | `fn(ptr,u32,u32,ptr)->()` | the frame, the first element, how many, where their words go |

The frame is the 24 pushed bytes of §3, then the address of the `shown` words at byte 24 and that of the words of the
kernels at byte 32. The position and each output of a vertex take 16 bytes. The inputs of a pixel are the coordinate
(x, y, depth, one over `w`) and then one slot of 16 bytes for each output of the vertex, so `16 × (1 + outputs)` bytes
lie between one pixel and the next. A result takes 32 bytes: the colour as `float32x4`, the depth, a `u32` that is 1
where the pixel is kept, and 8 zero bytes. Element `k` of a kernel begins at `k` times the bytes of its result, at least
4. A `shade` step is in radians, and a stage calls [Float32](../src/std/maths/float32.puck) for those that a processor
has no instruction for.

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

Vulkan normally takes one sample per pixel. With the `msaa` boot flag, require four samples
for both colour and depth when choosing a device. All graphics pipelines and attachments keep
that count for the life of the card. Each swapchain and still has a separate colour image for the
four samples. Finish the preceding colour writes and resolve before reusing it. Clear it at the
start of rendering and resolve by average into the single-sample present or readback image at
the end. Discard the four samples after the resolve.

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

At prepare, check the header (up to 32 passes) and that no pass is cut off, compute pass extents and the start of each shown range.
For signed releases, trust the composer’s remaining checks on the program
identified by its digest. See [program lifetimes](../src/gpu/README.md#program-slots).

## 5. The frame thread

Keep pipeline and swapchain creation off the frame thread. Allow 100 ms each
for a slot and acquisition. Skip on timeout and still service resizes.

When the [present schema](plan.md#3-the-plans-bytes) matches, draw the new
plan immediately with the current program. Otherwise draw the previous plan
from its own region until the new program is ready. If the card refuses that
program, the region is given back and the draws of the previous plan without
fields go on. Skip draws that need missing fields.

If recording or submission runs out of memory, retry with the acquired image
and signalled semaphore. Do not acquire, wait on that fence or hand over the
chain between retries. Only a successful submission arms the fence and advances
program retirement. Replace the chain after a failed present.

On [device loss](https://docs.vulkan.org/spec/latest/chapters/devsandqueues.html#devsandqueues-lost-device)
the node stops and checkpoints. A submit returning device loss counts as submitted for resource lifetime. Never
reset that command buffer or wait on its acquire again. This applies to the wait-only submission at close too.
Drain before destruction even then. Device loss from the idle wait itself counts as completion.

At the end the window waits for the frame thread and its helpers. If one has not ended within the longest that it can
wait for something, the window stays open and asks again (`NOD19`).

## 6. Present timing and pacing

Use `now_ns` for display times. Present IDs start at 1 and increase across
swapchains of one surface. Wait only on accepted presents on the current chain.
Without present waits, acquisition bounds the queue.

The [pacer](../src/gpu/vulkan/pacer.puck) needs the last refresh, cycle and variability
of the window's display. See [Windows](../src/os/win/win.puck).
On Linux use the matching CRTC or the sole active one. Treat an ambiguous or
inaccessible display as an unknown clock.

Treat cycles outside 1–100 ms as unknown. A wait of the processor can overrun by 1 ms,
so shorter cycles could keep a core busy even with the window minimized.
An inaccurate cycle inside that range can still cost latency or refreshes.

- On a fixed display, aim for the first reachable unclaimed refresh.
  Present waits may return on handoff. Measure slips against the recent
  minimum lag to allow for compositor delay and polling uncertainty.
- With variable refresh, space starts just beyond the shortest cycle.
  With no clock, start immediately. Present waits or acquisition set the pace
  then, and tries after the first that give no image wait 16 ms.
- Calibrate on an empty queue at each replacement. Then wait for `n − 2`
  or earlier as lag grows. Waiting for `n − 1` could delay the start of
  `n + 1`. With no clock use `n − 1`.

**Sample time.** Subtract the tick origin and 3 ms of publication time from
frame start. Clamp to zero. Convert to units of 1/65,536 tick at the world
rate capped at 1,000 Hz. [Slot](layout.md#10-present-blocks-and-snapshot-tags)
`t` holds ticks `t − 1` and `t` and serves times from `t` to `t + 1`.
That extra tick of delay lets the frame interpolate between published states.

## 7. The time of each pass

[PassTimes](../src/gpu/vulkan/passtimes.puck) brackets each drawn pass and the
whole frame with `ALL_COMMANDS` timestamps. The frame includes clears
and barriers. Read the results after the frame fence signals, when a later
frame takes the slot, so a fixed run leaves out its last two frames. If the
queue lacks timestamps, report that once and omit timings.

[Frame reports](../src/node/frames.puck) give the upper median, mean and longest
time in microseconds per pass and overall. `puckc run --frames` shows
pass names and the
[frame budget](budget.md#1-what-a-world-declares). The budget covers the
whole frame.

`puckc run <world> --frames n` requests a hidden window and unpaced
presentation, reports timings and exits. The surface can require FIFO.
A compositor can still show the window or pace the frames.

A card that draws on the processors has no clock of a device. The time of a pass is that of its kernel or its
vertices, plus what each band of lines took for it, added over the bands: the time of all processors together, which is
more than the frame took where several of them draw. The frame as a whole is the time from its beginning to its end on
the frame thread. With no window it keeps the last picture and stores it as a PPM file in the saves when it closes,
with its digest in a line of the log that begins with `picture:`.

Compare runs with the same pacing and instrumentation. Display waits
can lower the GPU clock, and timestamps can change scheduling. With
coarse timestamps the mean can resolve differences the median misses.
