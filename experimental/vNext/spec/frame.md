# Frame

A world plan names one frame program per GPU code target ([plan §2](plan.md#2-the-plans-bytes)).

## 1. The Vulkan executor

- **Core and extensions:** Vulkan 1.3 with `dynamicRendering` and `synchronization2` enabled, using no render passes or
  framebuffers; instance extensions `VK_KHR_surface` with `VK_KHR_win32_surface` or `VK_KHR_xcb_surface`, and device
  extension `VK_KHR_swapchain`. Of the graphics devices that present and
  meet the version requirement use the first of the fastest kind: discrete, integrated, virtual, then any other.
  Enable `VK_KHR_present_id2` and `VK_KHR_present_wait2` together when device and surface support both
  (`VK_KHR_get_surface_capabilities2` asks the surface). A retired swapchain may not be waited on.
  Use `VK_KHR_pipeline_executable_properties` for statistics.
  Load calls via `vkGetInstanceProcAddr` and `vkGetDeviceProcAddr`. `bootstrap/Vulkan` generates `src/gpu/vulkan.puck`.
- **Swapchain and semaphores:** `FIFO`, `SRGB_NONLINEAR`, usage `COLOR_ATTACHMENT`, format `B8G8R8A8_SRGB`, else
  `R8G8B8A8_SRGB`, else `B8G8R8A8_UNORM`, requesting `minImageCount + 1` images capped at 8 and any nonzero `maxImageCount`. Each
  swapchain image owns one present-wait semaphore, reused only after that
  same image is re-acquired and waited on. Acquiring any other image says nothing about its completion.
- **Swapchain replacement:** the worker checks the current surface extent on a size event and rebuilds if it differs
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

**Progress.** Retry after a failed extent query, zero extent or four occupied places. A resize cannot downgrade
a forced rebuild. A fourth chain which never supplied an image can give back its own place. Otherwise keep presenting
while possible. Reaching the last size assumes a compatible surface with a stable nonzero extent and a driver that
eventually allows acquisition and submission or reports the chain unusable. A timeout alone says neither.

**Drains.** With four occupied places and no further presentation possible, the worker waits for device idle to
free the oldest retired chain. If the native window is still in use, it waits for queue idle during handover and
the frame releases all chains. On shutdown consume any outstanding acquire and wait for device idle. If a drain
fails, keep the resources and retry, except on device loss (§5).
In these three cases there may never be a later acquire. We trust the driver to have taken its own references
and finished using the wait semaphores by queue or device idle.
[Vulkan does not guarantee this](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html).
An image may still be on screen after the implementation takes its own reference to it.

## 2. The GPU subset

`bootstrap/SpirV/GpuRules.cs` checks emitted modules (`FRM01`). Validation alone allows calls and dynamic local indexing.
- Target 1 emits SPIR-V 1.6 with `Shader`, `Logical` addressing, `GLSL450`, and one entry point `main` whose interface
  lists every referenced global variable, push constants included.
- Inline all calls. `OpFunctionCall` has caused device loss. Require in-range constant indices for `Function` arrays,
  including nested access chains, to avoid spills. Negative operands make signed remainder unreliable, so forbid
  `OpSRem` and `OpSMod`.
- An integer divisor must be a nonzero constant in every lane, and no −1 when signed, or be kept from zero by one: the greater of a value and a
  positive constant, or the lesser of it and one below −1. A shift count must be a constant in `[0, 31]` or ANDed with such a constant. The lowering
  says in this way what was proved (`pir.md` §6).
- The emitter generates no storage writes, atomics or subgroup operations.

At prepare, where statistics are available, refuse and destroy a pipeline reporting nonzero `Spilled SGPRs`,
`Spilled VGPRs`, `Scratch size` or `Stack Size` (`FRM02`). Match names exactly. `Local Memory Size` can be nonzero on spill-free code.

## 3. What a shader reads

Draw unculled triangle lists, one instance by default, with `firstVertex`
and `firstInstance` zero, full positive-height viewport and linear RGBA.
`corner(0..2)` gives `(-0.5, -0.5)`, `(0, 0.5)`, `(0.5, -0.5)`.
Bind `position` to clip position and `color0` to location 0. Extra vertex
outputs take locations from 0 in declaration order. Integers use `Flat`.

Both stages read state as `u32` words in one host-coherent storage buffer
at set 0, binding 0. Under the [pin](layout.md#10-present-blocks-and-snapshot-tags),
copy both halves into the space for this frame in flight. What a pass
shows of an instance that an input asks comes from that instance's block
in the same arena, so it is of the same two ticks as the pass's own. Extract small
integers from their word and convert pairs of words as follows.

- `fixed64` gives `(i32(high) × 65536 + (low >> 16)) + (low & 65535) / 65536`.
  The first sum is exact below 2²⁴.
- `unit64` gives `(i32(high) + (low >> 31)) / 2³⁰ + i32(low) / 2⁶²`
  to preserve small negatives.

All pipelines push 20 bytes, `{u32 now, u32 before, float32 between, float32 width, float32 height}`.
Width and height are pixels. The first two words index the pass's fields
in each half. Use the current offset for both if the previous half is invalid.

Unless [the source selects one tick](lang.md#passes), interpolate fixed
numbers as `before + (now − before) × between` and take other values
from the latest tick. Wrap `unit64` differences every four turns,
breaking a two-turn tie toward `now`. For relative coordinates subtract
the words with borrow and saturate to `fixed64` in each half before
float conversion.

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
       u32 depth: 1 where it is tested against the frame's depth, else 0
       u32 blend: 0 none, 1 over, 2 add
```

Clear once, then draw in instance order and within each instance in pass
order, all in one rendering. Use the first declared clear colour or black.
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

`FrameProgram.cs` checks these fields given the present size. At prepare the executor checks the header, that every pass
lies in the bytes and that what each shows begins inside the present block. It trusts the composer for the rest: the bytes come
by hash from a signed release. The program stays pinned as long as the slot uses it.

## 5. The frame thread

The platform thread owns the window. The frame thread waits for its start, then for a frame slot and acquisition
(100 ms each). Skip on timeout. Record passes using the prepared program and
the slot selected in §6. Without a matching slot, skip draws needing present fields (`FRM09` on schema mismatch).
A plan with the schema of the one drawn is drawn at once by its program. For any other, draw the plan before from its own region
until the new program is prepared.
On recording or submission allocation failure keep the acquired image and signalled semaphore for retry. Only a successful
submission arms the fence and advances program retirement. A failed present requires a replacement before acquiring
again. Never wait for a rejected present id. Present, bound the queue on this chain via `present_wait2`
(§6, 100 ms) and hand over on resize. Background work,
swapchain and pipeline creation stay off this thread.

On [device loss](https://docs.vulkan.org/spec/latest/chapters/devsandqueues.html#devsandqueues-lost-device)
the node stops and checkpoints. A submit returning device loss counts as submitted for resource lifetime. Never
reset that command buffer or wait on its acquire again. This applies to the wait-only submission at close too.
Drain before destruction even then. Device loss from the idle wait itself counts as completion.

## 6. Present timing and pacing

Before each frame ask Os for the last refresh, cycle and variability on the window's
display in `now_ns` time. See [Windows](../src/os/win/README.md#the-display).
On Linux use the monitor's CRTC vblank, mode and `VRR_ENABLED`. With no connector
name use the sole active CRTC. If the card is inaccessible or the monitor cannot
be identified among several displays, use the unknown-clock rule below.

Count present ids from 1 across every swapchain of a surface.
Use `vkWaitForPresent2KHR` to detect a missed refresh.

- **Fixed cycle:** a frame starts a **lead** before the first refresh it can still make that the present before it is not believed to hold. It
  is drawn for that start. A start that has passed is not made up. A frame waits for its start two cycles at most.
- Assume a present holds its target refresh until presentation or return timing shows a miss.
  Estimate normal return lag as the minimum over the last 64 to 128 presents that met
  their targets. Excess lag of two thirds of a cycle counts as one missed refresh,
  each further cycle as one more. Require three consecutive late returns before moving
  the estimate for that present and those queued behind it. An early return may
  mean handoff alone. Never wait for `n - 1` to start `n + 1`.
- Lead starts at half a cycle and grows by 1 ms per late frame up to one cycle.
  The extra lead halves in 4,096 × ln 2 frames.
- For variable refresh start frames the shortest cycle plus 0.3 ms apart.
- With no clock start immediately. Pace by the wait for `n - 1` or by acquire
  without present_wait2.
- **The queue's bound.** After each present the frame thread waits (100 ms at most) for `n - 2`, and for one earlier still for each whole
  cycle that returns lag. Wait for each of a swapchain's first four presents individually
  to measure its return lag with an empty queue. Recalibrate after each resize.
- **No image.** At zero extent the first swapchain can wait until restore.
  Service pending resizes even on acquire timeout. Retry at the next
  frame start or, without a display clock, every 16 ms.

**What a frame shows.** Tick `t` is due at `origin + t / rate`, which the tick thread keeps in one word, and the frame shows the world at its
start less one tick and 3 ms, by when the slot of every tick due is published unless the machine is too busy to wake the tick thread.
`execute` takes that time in ticks × 2¹⁶, reads the slot it falls in, the newest or the one before (`spec/layout.md` §10), and forms alpha from
that slot's tick.
