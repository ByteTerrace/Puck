# Frame

A **frame program** lists the work the GPU performs to draw a world once.
A [world plan](plan.md#the-present-and-budget-sections) identifies one
program per GPU code target. The [node](../src/node/frames.puck) submits
the program through [Cards](../src/gpu/cards.puck). This page describes
the Vulkan executor on Windows and Linux. The browser uses
[WebGPU](web.md#6-the-picture).

A simulation tick produces a snapshot. A frame samples two ticks and can
draw the same pair several times at different points between them. The
frame thread owns the current drawing operations. A worker prepares new
programs and replaces the collection of display images, or **swapchain**.

## 1. The Vulkan executor

Require Vulkan 1.3 with dynamic rendering, synchronization2, swapchain
support and a single queue that supports graphics, compute and presentation.
Serialize operations on each queue. Use first-in, first-out (FIFO)
presentation unless [a fixed frame count](#7-gpu-timing-by-pass)
requests `IMMEDIATE` and the surface supports it. Enable
`VK_KHR_present_id2` and `VK_KHR_present_wait2` together, only under FIFO
and only if both the device and surface allow them. The surface check
requires `VK_KHR_get_surface_capabilities2`.

### Acquire and present

Acquisition reserves an image for drawing. A submission waits for that
image to become available, executes recorded GPU work and signals a semaphore that
presentation waits on. Use one such semaphore per image. Reuse it only
after reacquiring and waiting for that same image.

### Replace a swapchain

Recheck the image dimensions (extent) on resize. Rebuild when the extent
changes, the chain is suboptimal or an operation reports an out-of-date
chain. Acquisition, presentation and the pacing wait can each detect a
stale chain or lost surface. Retry a zero extent or failed query.

Transfer ownership to the worker only after submission or while holding
no image. A [handoff](../src/gpu/README.md#swapchain-handoff) timeout
leaves ownership with the worker. The frame thread must wait for the
worker to return it before using the chain again.

[Creation retires the predecessor even on failure](https://docs.vulkan.org/refpages/latest/refpages/source/VkSwapchainCreateInfoKHR.html).
Retry without it. Recheck queue, format and present support on a replacement
surface. Keep the old surface alive through destruction of its last chain.

### Retire old images and semaphores

A fence tells the CPU when the GPU has finished a submission. In the
submission's slot, record the image's **previous** successful present ID,
or zero on first use. Once the fence signals, that previous presentation
has released its semaphore. By
[queue order](https://docs.vulkan.org/refpages/latest/refpages/source/vkQueuePresentKHR.html),
this also covers earlier chains. Publish the completed ID even if the
next acquisition fails. Release a chain that was never used at handover.

Record the last present attempt even on failure. Out-of-date and
surface-loss errors still enqueue a wait. An allocation failure can
leave the image acquired. Block further acquisition and present waits
on that chain. Destroy released resources during handover or while
holding the frame gate. The gate prevents a layer from freeing state
during acquisition or presentation.

### Drain pending work

- When all four swapchain slots are occupied and further presentation is
  impossible, the worker waits for the device to become idle before
  freeing the oldest retired chain.
- If the native window is still in use, the worker waits for the queue
  to become idle during handover. The frame thread releases all chains.
- On shutdown, consume any outstanding acquire signal and wait for the
  device to become idle. If a drain fails, keep the resources and retry,
  except on [device loss](#5-the-frame-thread).

With no later acquire, assume the driver holds its own image references
and has finished using wait semaphores by queue or device idle.
[Vulkan does not guarantee this](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html).

## 2. The GPU subset

A shader is a program that runs on the GPU. For target 1, emit SPIR-V
1.6 with the `Shader` capability, `Logical` addressing and `GLSL450`
memory model. The single entry point `main` must list all referenced
globals, including push constants. A push block holds at most 128 bytes
(`FRM03`). Shaders using the `Int64` capability require `shaderInt64`.

[ShaderRules](../src/compiler/shader_rules.puck) checks emitted modules
(`FRM01`). The [instruction set](../src/compiler/spirv.puck) excludes
function calls that can cause device loss, function-local arrays that
can spill to memory and signed remainder instructions with unreliable
results for negative operands. See [SPIR-V lowering](pir.md#6-lowering-to-spir-v).

The executor logs a refused program (`FRM10`) and continues drawing with
the previous program. The following restrictions also apply.

For each lane, a divisor must take one of these forms.

| Divisor | Constraint |
|---|---|
| Constant | Nonzero. A signed divisor also excludes −1. |
| Signed maximum | One operand is a positive constant. |
| Signed minimum | One operand is a constant below −1. |
| Unsigned maximum | One operand is a nonzero constant. |

A shift count must be a constant below the lane width or masked with
such a constant. For example, `count & 31` stays within a 32-bit lane.

At prepare, where statistics are available, refuse and destroy a pipeline reporting nonzero `Spilled SGPRs`,
`Spilled VGPRs`, `Scratch size` or `Stack Size` (`FRM02`). Match names exactly. `Local Memory Size` can be nonzero on spill-free code.

## 3. What a shader reads

Draw unculled triangle lists, one instance by default, with `firstVertex`
and `firstInstance` zero, full positive-height viewport and linear RGBA.
`corner(0..2)` gives `(-0.5, -0.5)`, `(0, 0.5)`, `(0.5, -0.5)`.
Bind `position` to clip position and `color0` to location 0. Extra vertex
outputs take locations from 0 in declaration order. Integers use `Flat`.

### Read snapshot fields

Compute, vertex and fragment shaders read
[`shown` words](pir.md#6-lowering-to-spir-v) from the same host-coherent
storage buffer. While the snapshot is
[pinned](layout.md#10-present-blocks-and-snapshot-tags), copy both halves
into the slice for this frame. Pinning prevents reuse while the copy is
in progress. Read owner inputs from their module instances' blocks in
the same arena so every field spans the same two ticks.

Extract small integers from the containing 32-bit word. For a 64-bit
value, `latest` joins both words with the low word first. For `shown`,
use the following conversions, where `low` and `high` are unsigned
32-bit words and `i32` interprets their bits as signed.

- `fixed64` gives `(i32(high) × 65536 + (low >> 16)) + (low & 65535) / 65536`.
  The first sum is exact below 2²⁴.
- `unit64` gives `(i32(high) + (low >> 31)) / 2³⁰ + i32(low) / 2⁶²`
  to preserve small negatives.

### Push constants

All pipelines push 24 bytes. Programs without kernels use only the
first 20. These offsets are in bytes.

| Offset | Type and name | Meaning |
|---|---|---|
| 0 | `u32 now` | First word of the pass's fields in the current half |
| 4 | `u32 before` | First word in the previous half, or `now` if that half is invalid |
| 8 | `float32 between` | Fraction of the interval from the previous tick to the current tick |
| 12 | `float32 width` | Image width in pixels |
| 16 | `float32 height` | Image height in pixels |
| 20 | `u32 work` | Start of the next result in words in the device-local buffer at set 0, binding 1 |

Unless [the source selects one tick](lang.md#passes), interpolate fixed-point
numbers as `before + (now − before) × between` and take other values
from the latest tick. Wrap `unit64` differences every four turns,
breaking a two-turn tie toward `now`. For relative coordinates subtract
the words with borrow and saturate to `fixed64` in each half before
floating-point conversion.

## 4. The frame program

[FramePrograms](../src/std/contracts/frameprograms.puck) defines a 32-byte
header followed by `N` pass records of 84 bytes each.
[Binary conventions](README.md#conventions) apply. The two counts in a
pass have different meanings for graphics and compute.

```
off  size    field
0    8       magic 50 55 43 4B 46 52 4D 04 ("PUCKFRM", version 4; FRM05)
8    4       GPU code target: 1 (SPIR-V 1.6 for Vulkan 1.3) or 2 (WGSL for a [page](../src/puckc/README.md#a-page-of-the-web))
12   4       pass count N, 1 to 16
16   16      float32 clear[4] (linear RGBA)
     N passes, each:
       D vertex, D fragment
       u32 vertices, u32 instances
       u32 shown: where in the present block its fields begin, a multiple of 16, or 0xFFFFFFFF when it shows nothing
       u32 mode: 0 color, 1 depth, 2 compute
       u32 blend: 0 none, 1 over, 2 add
```

Both counts must be positive. For graphics they specify vertices and
instances. For compute, the vertex digest identifies the kernel. Set
the fragment digest and blend to zero. The counts specify elements
(at most 65,535 groups of 64) and 32-bit words per element (1, 2, 3, 4,
6 or 8).

Pack results in pass order, components consecutive and low word first.
Use separate slices for the two frames in flight and a separate allocation
per program slot. Each descriptor range is at most 128 MiB.

### Dispatch compute passes

Before rendering, dispatch the kernels in pass order in groups of 64.
A partial group must skip out-of-range invocations before the first read.
After each dispatch, make compute storage writes visible to storage reads
in compute, vertex and fragment stages with `vkCmdPipelineBarrier2`.
If the program needs a snapshot and none matches, skip the compute chain
and its draws to avoid reading stale results.

For example, a kernel with 100 elements runs in two groups of 64.
Invocations 100 through 127 exit before reading. If each result uses
three words, the next kernel starts 300 words after this one.

### Render graphics passes

Clear once to the first declared clear color, or black by default.
Within one rendering operation, draw in module instance order and then
pass order within each instance.

Depth passes use reverse depth. Larger values represent nearer fragments.
On first use and each subsequent swapchain replacement, the worker creates
one shared `D32_SFLOAT` depth image with the swapchain's dimensions. Wait
for the previous frame's use to finish, clear depth to zero and discard
it after use.

- Test depth with `GREATER_OR_EQUAL`. Write depth unless blending.
- A fragment that supplies a position writes `z / w` to `FragDepth`,
  clamped between zero and the triangle's depth. Declare `DepthLess`
  to allow early depth tests.
- Use the same source and destination factors for color and alpha,
  `ONE, ONE_MINUS_SRC_ALPHA` for `over` and `ONE, ONE` for `add`.

Wait for acquire at `COLOR_ATTACHMENT_OUTPUT`, transition from `UNDEFINED` for color writes, then to `PRESENT_SRC_KHR` with stage `NONE` and access 0
(`Drawing.transition`). Signal at `ALL_COMMANDS` to include the final transition.

At prepare, check the header (up to 16 passes) and that no pass is cut off, compute pass extents and the start of each shown range.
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

At shutdown, keep the window open until the frame thread and its
helpers finish. If a thread exceeds its wait limit, report `NOD19`
and retry shutdown.

## 6. Present timing and pacing

Use `now_ns` for display times. Present IDs start at 1 and increase across
swapchains of one surface. Wait only on accepted presents on the current chain.
Without present waits, acquisition bounds the queue.

The [pacer](../src/gpu/vulkan/pacer.puck) schedules a frame using the
display's last refresh time, refresh interval (cycle) and variable
refresh status. [Windows](../src/os/win/win.puck) supplies the timing
for the window's display. On [Linux](../src/os/linux/linux.puck), use
the matching display controller (CRTC) or the sole active one. Treat
an ambiguous or inaccessible display as an unknown clock.

Treat cycles outside 1–100 ms as unknown. A host wait can overrun by 1 ms,
so shorter cycles could keep a core busy even with the window minimized.
An inaccurate cycle inside that range can still cost latency or refreshes.

- On a fixed display, aim for the first reachable unclaimed refresh.
  Present waits may return on handoff. Measure slips against the recent
  minimum lag to allow for compositor delay and polling uncertainty.
- With variable refresh, space starts just beyond the shortest cycle.
  With no clock, start immediately. Present waits or acquisition set the pace
  then, and tries that give no image wait 16 ms.
- Calibrate on an empty queue at each replacement. Then wait for `n − 2`
  or earlier as lag grows. Waiting for `n − 1` could delay the start of
  `n + 1`. With no clock use `n − 1`.

### Choose the simulation time to draw

Subtract the tick origin and 3 ms of publication time from frame start.
Clamp to zero. Convert to units of 1/65,536 tick at the world rate
capped at 1,000 Hz. [Slot](layout.md#10-present-blocks-and-snapshot-tags)
`t` holds ticks `t − 1` and `t` and serves times from `t` to `t + 1`.
That extra tick of delay lets the frame interpolate between published
states. For example, at sample time 60.25 ticks the frame uses slot 60
and interpolates one quarter of the way from tick 59 to tick 60.

## 7. GPU timing by pass

[PassTimes](../src/gpu/vulkan/passtimes.puck) brackets each drawn pass and the
whole frame with `ALL_COMMANDS` timestamps. The frame includes clears
and barriers. Read the results after the frame fence signals. If the
queue lacks timestamps, report that once and omit timings.

[Frame reports](../src/node/frames.puck) give the upper median, mean and longest
time in microseconds per pass and overall. `puckc run --frames` shows
pass names and the
[frame budget](budget.md#1-what-a-world-declares). The budget covers the
whole frame.

`puckc run <world> --frames n` requests a hidden window and unpaced
presentation, reports timings and exits. The surface can require FIFO.
A compositor can still show the window or pace the frames.

Compare runs with the same pacing and instrumentation. Display waits
can lower the GPU clock, and timestamps can change scheduling. With
coarse timestamps the mean can resolve differences the median misses.
