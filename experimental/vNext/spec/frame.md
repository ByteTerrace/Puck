# Frame

A frame program names resources and passes in engine terms. The executor turns them into Vulkan 1.3 calls.
A world plan names one program per GPU code target (`plan.md` §2). Target 1 uses SPIR-V 1.6.
Open: other executors, code targets and native Wayland surfaces.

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

**Retirement.** Follow [Khronos's swapchain recreation example](https://docs.vulkan.org/samples/latest/samples/api/swapchain_recreation/README.html).
A submission waits for the acquired image's semaphore. Its slot records that image's previous successful present id,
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

Open: before allowing compute writes, prove each invocation's writes disjoint from every other invocation's reads and writes.
Open: run `spirv-val --target-env vulkan1.3` at publication (`spirv/values` runs it on emitted shaders).

At prepare, where statistics are available, refuse and destroy a pipeline reporting nonzero `Spilled SGPRs`,
`Spilled VGPRs`, `Scratch size` or `Stack Size` (`FRM02`). ACO has miscompiled spills. Match names exactly because
NVIDIA's `Local Memory Size` can be 68719476736 on spill-free code.

## 3. What a shader reads

In `lang.md` §1, `draw 3` draws one unculled triangle-list instance, `draw 3, instances = 8` eight of them (`firstVertex = 0`, `firstInstance = 0`, full
positive-height viewport, linear RGBA tuples), with `corner(0..2)` giving `(-0.5, -0.5)`, `(0, 0.5)` and `(0.5, -0.5)`.
Bind `i` to the vertex index, `n` to the instance index, `position` to clip position and `color0` to location 0. What else a vertex gives has locations 0, 1, … in its order, and whole numbers are `Flat`.

State reaches both graphics stages as the bytes it has in memory, in one storage buffer of `u32` words at set 0,
binding 0. A prepared program owns the buffer, in memory of the machine's that the processor writes and that needs no
flush, with room for each frame in flight. Under the pin the frame thread copies a present slot's two halves into this
frame's room (`layout.md` §10), and the shaders take the words apart: a `u8`, `i8`, `u16` or `i16` from its word, a
`fixed64` from two as `(i32(high) × 65536 + low >> 16) + (low & 65535) / 65536`, whose first sum is exact below 2²⁴, and a `unit64` as
`(i32(high) + (low >> 31)) / 2³⁰ + i32(low) / 2⁶²`, so that a small negative one keeps its bits. Fixed numbers lie between the halves
and the others are the newest's, unless the shader asks for one half (`shown_now`, `shown_before`).

Every pipeline has one layout: that set, and 20 pushed bytes {u32 now, u32 before, float32 between, float32 width, float32 height}, the last two the picture's pixels. `now` and `before`
are the words where the pass's fields begin in the two halves, the same word where the previous half is not valid.
A fixed number is `before + (now − before) × between`. For a `unit64` the difference wraps, as an angle does that runs over the end
every four turns; where it is 2 either way it goes toward `now` itself. One place less another is taken from the words with a borrow, held to the ends of `fixed64`, and only then
made a float; that is done at `before` and at `now`.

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

The screen is cleared, then each pass drawn over it in order, all in one rendering, so nothing lies between passes to wait for. `puckc` takes the
passes in instance order, each module's in theirs, and the first clear that one has, or black. Invalid fields give `FRM06`,
truncation `FRM04` and trailing bytes `FRM99`. There is no target but the screen and no compute until a world needs one.

Where a pass has `depth`, the swapchain has one `D32_SFLOAT` image of its size, which all its images and frames in flight share: each frame waits for the depth of the one before,
clears it to 0 and keeps nothing of it. The worker makes it before the first program that wants one is drawn, and with each swapchain from then on. Such a pass is tested by `GREATER_OR_EQUAL`
and writes unless it blends. A fragment that gives a position writes `FragDepth`, its z over its w held between 0 and the triangle's
own, and says so with `DepthLess`, so that the test may come before it. `over` is `ONE, ONE_MINUS_SRC_ALPHA` and `add` is `ONE, ONE`, for colour and alpha.

Wait for acquire at `COLOR_ATTACHMENT_OUTPUT`, transition from `UNDEFINED` for color writes, then to `PRESENT_SRC_KHR` with stage `NONE` and access 0
(`Drawing.transition`). Signal at `ALL_COMMANDS` to include the final transition.

`FrameProgram.cs` checks these fields given the present size. At prepare the executor checks the header, that every pass
lies in the bytes and that what each shows begins inside the present block. It trusts the composer for the rest: the bytes come
by hash from a signed release. The program stays pinned as long as the slot uses it.

## 5. The frame thread

The platform thread owns the window. The frame thread waits for its start, then for a frame slot and acquisition
(100 ms each). Skip on timeout. Record passes using the prepared program and
the slot selected in §6. Without a matching slot, skip draws needing present fields (`FRM09` on schema mismatch).
On recording or submission allocation failure keep the acquired image and signalled semaphore for retry. Only a successful
submission arms the fence and advances program retirement. A failed present requires a replacement before acquiring
again. Never wait for a rejected present id. Present, bound the queue on this chain via `present_wait2`
(§6, 100 ms) and hand over on resize. Background work,
swapchain and pipeline creation stay off this thread.

On [device loss](https://docs.vulkan.org/spec/latest/chapters/devsandqueues.html#devsandqueues-lost-device)
the node stops and checkpoints. A submit returning device loss counts as submitted for resource lifetime. Never
reset that command buffer or wait on its acquire again. This applies to the wait-only submission at close too.
Drain before destruction even then. Device loss from the idle wait itself counts as completion.

**The frame's record** (`Record` in `src/gpu/pacer.puck`, which says what each word is) is kept for the last 64 presents, present `n` at `n mod 64`.
Every 300 presents `src/node/frames.puck` writes one `frames:` line to the node's log: the interval between starts, how many refreshes there
were by the system's word, the display, how unevenly the world moved, and the parts of the longest interval.

## 6. Present timing and pacing

**One clock: the system's.** Before every frame the frame thread asks Os when the display the window is on last refreshed, its cycle and whether
that varies (`last_refresh`, `src/os/os.puck`), in `now_ns`'s clock. On Linux the kernel says: the last vblank of the crtc that drives the
connector of the window's monitor, and that crtc's mode and `VRR_ENABLED`, all of which a program that is no DRM master may read. The engine need not ask
for variable refresh there: Mesa sets `_VARIABLE_REFRESH` on the window itself, and the compositor decides (KWin by its display settings). Nested gamescope
names no connector, so the only crtc in use is taken. Os does not know where no card may be opened (the seat's user has an ACL) or several
displays are in use and none has the monitor's name. On Windows the kernel says which line the display is at (`D3DKMTGetScanLine`), and the active
path's mode how many lines and how long a refresh is. Nothing that a surface says of refreshes or first pixels is read, nor DWM's timing: neither
kept to the display's refreshes where it was tried. Whether the refresh varies, NVIDIA's driver says there; on another it counts as fixed (`src/os/win/README.md`).

**One fact more: when a present took effect.** The clock cannot see that a frame missed its refresh, after which every later one waits behind it
for good. `vkWaitForPresent2KHR` can. Present ids count from 1 and never start again: one counter serves every swapchain of a surface
([VkPresentId2KHR](https://docs.vulkan.org/refpages/latest/refpages/source/VkPresentId2KHR.html)).

**Pacing** (`src/gpu/pacer.puck`, which is given times and gives times, and knows no Vulkan):

- **Fixed cycle:** a frame starts a **lead** before the first refresh it can still make that the present before it is not believed to hold. It
  is drawn for that start. A start that has passed is not made up. A frame waits for its start two cycles at most.
- **What a present holds** is the refresh it aimed at, until something says otherwise: that it was presented after it, or that its return came
  late. How long a return takes after its refresh is the system's own (10.7 ms of 16.7 under KWin), so a return is
  judged by the least lag of the last 64 to 128 presents, those left out that were believed elsewhere than they aimed: two thirds of a
  cycle or more beyond it seems a refresh later, one and two thirds two. One such return may be the compositor's own; three in a
  row are believed, since what waits behind a late frame is late too. The presents behind move with it. Nobody waits for `n - 1` to start `n + 1`.
- **The lead** is half a cycle, 1 ms longer after each frame that came late, and a cycle at most. What was added halves in 4,096 x ln 2 frames, 47 s at
  60 Hz. Open: frames that need more than half a cycle of the GPU's time miss one now and then while it shrinks; their own time, by two
  timestamps in the command buffer, belongs there as the least lead.
- **Variable cycle:** frames start the shortest cycle plus 0.3 ms apart, so none queues behind the panel and variable refresh stays engaged;
  the panel refreshes when the frame comes. Open: a platform's or a player's limit, which would raise it.
- **Nothing known:** frames start at once, and the wait for `n - 1` paces them, one a refresh; without present_wait2, acquire does. They then move
  as unevenly as those returns come, some 3 ms under KWin.
- **The queue's bound.** After each present the frame thread waits (100 ms at most) for `n - 2`, and for one earlier still for each whole
  cycle that returns lag. A swapchain's first four presents are waited for themselves, so that a lag is seen with no queue in it. Where a
  return comes more than half a cycle after its refresh each of the four costs one, at the start and after a resize; with the last swapchain's lag
  kept instead, one whose own lag differs could queue a frame until the next resize.
- **No image:** a driver may give a minimized window no image (NVIDIA on Windows) or go on giving them (Intel). At zero
  extent the first swapchain can wait until restore. A timed-out acquire also serves a pending resize. Without an image
  the frame thread tries again at its next start or, where nothing is known of the display, every 16 ms after the first.

**What it cannot see.** A return that comes before its refresh says that a present was handed over and not that it was seen, so nothing follows from
it: DWM's were all so on an RTX 2060, and KWin's XWayland's are for some frames on end after a swapchain is replaced. While that lasts a queue stands until a late frame
empties it.

**What a frame shows.** Tick `t` is due at `origin + t / rate`, which the tick thread keeps in one word, and the frame shows the world at its
start less one tick and 3 ms, by when the slot of every tick due is published unless the machine is too busy to wake the tick thread.
`execute` takes that time in ticks × 2¹⁶, reads the slot it falls in, the newest or the one before (`spec/layout.md` §10), and forms alpha from
that slot's tick.

**The figure** is the refreshes the system counted less the frames presented. Each extra refresh showed an image
again. `played/run` uses the kernel's count or, on Windows, its vertical blank event, independently of the pacer.

## Refusals

| Code | Text |
|---|---|
| `FRM03` | `push block of {size} bytes is over 128; move data to a uniform or storage buffer`, for PIR that is not `puckc`'s |
| `FRM05` | `magic is not PUCKFRM version 4; this is not a frame program, or it is from another composer` |
| `FRM10` | `this frame program is not drawn: {why}; the one before it is drawn on`, in the log |

## Example of a draw pass

The slice clears the swapchain to `(0.05, 0.05, 0.08, 1)` and draws three vertices. Its present block is the 16 bytes of `pos`, so
`shown` is 0 and a frame's room is 64 bytes: the half before, then the newest. In the second frame in flight `before` is word 16
and `now` is word 20. The vertex stage takes `pos` from words 0 to 3 past each. Size and color are constants of the shaders.
