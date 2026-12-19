# Frame

The GPU subset the compiler emits (choice 17), the push and uniform layouts that come from one descriptor, the frame
program's shape, what the frame thread may do, and present timing (choice 18). The frame program's reader and writer
are `bootstrap/Formats/FrameProgram.cs`. P2 builds the GPU back end and the `gpu` module to this file.

**The seam.** The frame program (§4) is in our own terms: resources, passes, the accesses they make and the barriers
between them. An **executor** turns it into one API's calls, and a **GPU code target** names the shader binaries it
runs. v1 has one of each: the Vulkan 1.3 executor (§1) and target 1, SPIR-V 1.6. **Doors:** UEFI keeps the Vulkan
executor through a hosted RADV (the old Puck's `experimental/Puck.BareMetal/docs/amd-vulkan-plan.md`: a UEFI image
hosting ring-3 musl RADV with its ICD entered directly, no loader and no WSI, scan-out by copying to the GOP
framebuffer); consoles later bring a D3D12 executor and others, each with its code target (DXIL, ...). A world plan
names one frame program per code target (`spec/plan.md` §2), so it stays one plan everywhere.

## 1. The Vulkan executor

- **Vulkan 1.3 core** with `dynamicRendering` and `synchronization2` enabled; no render passes or framebuffers.
- Instance extensions: `VK_KHR_surface` and `VK_KHR_win32_surface` or `VK_KHR_xcb_surface`. Device extension:
  `VK_KHR_swapchain`.
- Optional, used when present: `VK_KHR_present_id2` and `VK_KHR_present_wait2` where the surface reports them
  (`VkSurfaceCapabilitiesPresentId2KHR`, `VkSurfaceCapabilitiesPresentWait2KHR`; the swapchain is created with
  `PRESENT_ID_2 | PRESENT_WAIT_2`; §6); there is no fallback to `VK_KHR_present_id` and `VK_KHR_present_wait`, and without
  the two nothing waits for a present. Neither wait may name a retired swapchain
  ([vkWaitForPresent2KHR](https://docs.vulkan.org/refpages/latest/refpages/source/vkWaitForPresent2KHR.html): "the
  non-retired swapchain on which an image was queued for presentation"), so what is still queued on a replaced one is
  bounded by its present fences alone;
  `VK_EXT_swapchain_maintenance1` with the instance extensions it requires (`VK_EXT_surface_maintenance1`,
  `VK_KHR_get_surface_capabilities2`; the attack on X 7 measured the validation error without them), for present
  fences and `VK_KHR_pipeline_executable_properties` (register statistics, §2). `VK_GOOGLE_display_timing` is absent on NVIDIA Windows.
- Use one present wait semaphore per swapchain image. Reuse it only after the image's present fence signals or
  after acquiring **that same image** and waiting on the acquire semaphore or fence. The rendering submission
  can perform that wait. Acquiring images 1 and 2 after presenting image 0 gives no such evidence about image 0.
  Retain outstanding presentation resources through swapchain replacement until their presentation use completes.
  See the [Vulkan Guide on semaphore reuse](https://docs.vulkan.org/guide/latest/swapchain_semaphore_reuse.html).
- Swapchain: FIFO; format `B8G8R8A8_SRGB`, else `R8G8B8A8_SRGB`, else `B8G8R8A8_UNORM`; colour space `SRGB_NONLINEAR`;
  usage `COLOR_ATTACHMENT`. Request `minImageCount + 1` images capped at a nonzero `maxImageCount`
  ([VkSwapchainCreateInfoKHR](https://docs.vulkan.org/refpages/latest/refpages/source/VkSwapchainCreateInfoKHR.html)).
- **Swapchain replacement is never the frame thread's.** A replacement is asked when the surface's current extent
  differs from the swapchain's (the platform thread checks it on a `ConfigureNotify` on xcb, which alone proves nothing:
  under gamescope a fullscreen game's window is resized back to the output at once, so a game never gets a size of its
  choosing), or when the frame thread sees `VK_SUBOPTIMAL_KHR` or `VK_ERROR_OUT_OF_DATE_KHR` from acquire or present;
  either asks a worker. **Who asks decides whether it builds:** a size event from the platform thread rebuilds only when
  the surface's current extent is not the swapchain's; the driver's `VK_SUBOPTIMAL_KHR` rebuilds once for that
  swapchain whatever its extent, and never twice for the same swapchain; `VK_ERROR_OUT_OF_DATE_KHR` always rebuilds.
  Mesa's xcb WSI under KWin's XWayland keeps reporting `SUBOPTIMAL` of the swapchain built for the new size until it
  is replaced, so with only extent changes rebuilding, the frame thread handed over 206 times in 300 frames (RADV
  NAVI33, two resizes); with the rule, two builds a resize and 4 handovers. gamescope's WSI layer reports
  `OUT_OF_DATE` once per resize: one build each (`gpu-linux/present`, `gpu-linux/gamescope`). The worker builds the
  new swapchain with `oldSwapchain`, its views and its present wait semaphores. `vkCreateSwapchainKHR` needs `oldSwapchain` externally synchronized, so the frame thread hands the
  current swapchain over at the end of that frame and does not touch it until the build is done; it switches to
  the new swapchain at its next frame boundary. A timeout skips further acquisitions until the worker answers. Even a failed
  [creation](https://docs.vulkan.org/refpages/latest/refpages/source/VkSwapchainCreateInfoKHR.html) retires the old swapchain, so a retry passes
  no predecessor. On surface loss the worker requests a fresh surface from Os. The worker checks the new surface against the existing queue,
  format and presentation features. The old surface lives until its last swapchain is gone.
  A chain that never presented can retire on handover. Otherwise the old swapchain, its views and semaphores retire by
  `VK_EXT_swapchain_maintenance1`'s present fences where available (each present carries one; the worker destroys
  the old swapchain once every fence of its presents has signalled and two later presents have been submitted),
  else after the timeline passes their last frame (open: `submit` in `src/gpu/gpu.puck` signals that timeline at `COLOR_ATTACHMENT_OUTPUT`, before the present wait semaphore at `ALL_COMMANDS`, so without `VK_EXT_swapchain_maintenance1` it does not guarantee presentation or transition completion). The worker destroys only while the frame thread is between frames:
  the frame thread holds a gate word from `begin_frame` to the end of `present`, the worker takes it to destroy and the
  frame thread waits, bounded by 100 ms, for a destroy under way. Vulkan allows destroying a retired swapchain beside a
  present to another, but MangoHud's layer frees per-swapchain state in `vkDestroySwapchainKHR` that its acquire and
  present hooks still use: without the gate it crashed 3 of 8 runs of `gpu-linux/present` (`gpu-linux/mangohud-replace`).
  Never `vkDeviceWaitIdle`. Measured on RADV under KWin's XWayland
  (measured 2026-12-18): the handover takes 2.6 ms median, 3.2 ms at most; a frame boundary never misses a
  refresh across four resizes (call-to-call 21.5 ms at most, against 31.9 ms when the frame thread rebuilt behind a
  device wait); old swapchains retire 14 to 50 ms after the switch. Mesa's xcb WSI reports `SUBOPTIMAL` twice per
  resize, the second time on the swapchain built for the new size, so a resize costs two builds.
- **Minimize** under KWin's XWayland unmaps the window but keeps its surface extent, and FIFO presents keep completing
  at the refresh rate (17.3 ms median): nothing blocks and the 100 ms timeout does not fire; minimize and restore each
  report `SUBOPTIMAL` once. Under gamescope (nested) there is no window manager:
  minimize does nothing and presents continue; through `VK_LAYER_FROG_gamescope_wsi` each resize returns
  `OUT_OF_DATE` once (one build, 0.65 to 0.90 ms), the frame thread is paced at acquire, and no frame is shown twice.
  Gaming Mode itself (gamescope as the session's DRM master, Steam's overlay, refresh and frame-limit settings) and native
  Wayland are untested.
- On an xcb surface (XWayland, RADV) the formats are `B8G8R8A8_SRGB` and `B8G8R8A8_UNORM`; the first is taken.
- One graphics queue for the slice; background work (pipeline creation, uploads) on worker threads and other queues
  where they exist. A queue is used from one thread at a time.
- Every entry point comes from `vkGetInstanceProcAddr` / `vkGetDeviceProcAddr`. The structures, numbers, names and commands the executor uses come from
  Khronos's registry, by `bootstrap/Vulkan` into `src/gpu/vulkan.puck`, and no module of the engine writes one itself (`vulkan/written`,
  `vulkan/as-in-c`, `vulkan/no-others`). Open: `choose` in `src/gpu/device.puck` picks the first Vulkan 1.3 presenting device without filtering by `driverID`, and `find_features` there probes `VK_EXT_present_timing` only where `VK_KHR_present_id2` and `VK_KHR_present_wait2` are supported.

## 2. The GPU subset

The GPU subset checker refuses a violation with `FRM01`. It names the rule, explains the violation and gives
the fix. A module can pass SPIR-V validation and still break a GPU rule, for example by calling a function.
Every SPIR-V module the compiler emits is:

- for target 1, **SPIR-V 1.6**, `Shader` capability, `Logical` addressing, `GLSL450` memory model, one entry point per module named
  `main`, whose interface lists **every** global variable the entry point references, push constants included (the
  attack on X 14 and on A 9 measured `spirv-val` refusing the omission, and lavapipe failing it).
- **Call-free**: every function is inlined into `main` (a real `OpFunctionCall` lost the device on NVIDIA,
  `docs/upstream/nvidia-vulkan-spirv-defects.md`).
- Free of `OpSRem` and `OpSMod`: in Vulkan's SPIR-V environment their result is undefined for negative operands unless
  `VK_KHR_maintenance8` is enabled ([SPIR-V environment](https://docs.vulkan.org/spec/latest/appendices/spirvenv.html);
  Shokado's evaluation). NVIDIA answering them wrongly for negative operands is how we found it. An unsigned
  remainder is used where the operands are proved non-negative, and the language refuses the rest.
- Free of dynamically indexed `Function`-storage arrays (they spill to local memory). Each array index must be an
  in-range constant, including for an array inside a struct or reached through successive access chains.
- Free of undefined behaviour the compiler can see: division by a value not proved non-zero, `OpSDiv` of `MIN / -1`,
  shifts by a count not proved in `[0, 31]` (a constant, or a value a constant masks to it), an index not proved in range (the compiler emits a guard where it cannot
  prove one), reads of undefined values.
- **Race-free:** a compute invocation writes only locations no other invocation reads or writes (writes proved disjoint
  from every access of other invocations), or reads only immutable inputs and writes separate outputs. Graphics stages
  write no storage. No atomics or subgroup operations in v1.

Before publication, each blob must also pass `spirv-val --target-env vulkan1.3` until our own checker covers its
rules. A failure here carries the validator's message (`FRM08`). Open: publication does not run it yet; only the laws call
`spirv-val`.

At prepare, on each device, the `gpu` module creates each pipeline on a worker and, where
`VK_KHR_pipeline_executable_properties` exists, reads its statistics: a pipeline with a non-zero spill or scratch
statistic is refused on that device with the statistic's name and value (`FRM02`), destroyed and not kept, so it is refused each time it is asked for
(`gpu/spills-twice`). There is no register-count limit per
device profile: wave 0 measured the slice's shaders far below any limit (RADV NAVI33: vertex 16 VGPRs, fragment and
compute 8, 108 SGPRs allocated, no spill or scratch, `bootstrap/Laws/GpuLaws.cs`; the 4070:
16 registers, stack 0), so occupancy stays the driver's and a limit comes only with
a measured pass that needs one. The statistics are named per driver: RADV reports `Spilled SGPRs`, `Spilled VGPRs`
and `Scratch size`; NVIDIA reports `Stack Size` and a `Local Memory Size` of 68719476736 for these spill-free
shaders, which is not a spill and must not be read as one.

## 3. Push and uniform layouts

For the form-A triangle in lang.md §1, `draw 3` draws one triangle list instance, first vertex and first instance
zero, with culling disabled. Use the full target and a positive-height viewport. Bind `i` to `vertex_index`,
`position` to clip position and `color0` to location 0. `corner(i)` for 0, 1, 2 gives respectively
`(-0.5, -0.5)`, `(0, 0.5)`, `(0.5, -0.5)` as f32 pairs (`bootstrap/Compiler/Lower/Lowering.cs`); the slice scales them by its `size` (0.1 by
default, `worlds/slice/slice.puck`), so the vector fixture in pir.md §7 draws at `±0.05`. A source push block contains only the members the author wrote.
`shown` uses the interpolated fixed or fixed32 source below. Clear and colour tuples are linear RGBA.

A pass's push block is a struct laid out by the `gpu` rule (`spec/layout.md` §2), which is std430's rule for its types,
so its CPU bytes and its SPIR-V `Offset` decorations come from the one descriptor whose hash the frame program names.
The SPIR-V block is a struct decorated `Block`, each member `Offset`-decorated with the descriptor's offset, in a
`PushConstant` variable; the pipeline layout has one push range, offset 0, the block's size rounded up to 4, stages
`VERTEX | FRAGMENT` for graphics or `COMPUTE`. A push block is at most 128 bytes (Vulkan's guaranteed minimum,
`FRM03`). Uniform blocks follow the same rule when they come (v1 has none).

## 4. The frame program

The composer writes one frame program per plan (`spec/plan.md` §2, present section): passes in order, each with its
shaders, push block and push sources, and the barriers derived from every overlapping access (read→write, write→read,
write→write) of the resources it touches. Its bytes (magic `PUCKFRM` then `01`):

```
off  size  field
0    8     magic 50 55 43 4B 46 52 4D 01
8    4     GPU code target of its shaders: 1, SPIR-V 1.6 for Vulkan 1.3
12   4     resource count R
16   4     pass count N
20   4     constant bytes length C
24   R × 32  resources {u32 kind (1 image, 2 buffer), u32 format (§4.1; 0 for a buffer), u32 max width,
                       u32 max height, u64 bytes (a buffer's; 0 for an image), u32 usage (§4.1), u32 alias group}
     N passes, each:
       u32 kind (1 graphics, 2 compute)
       u32 target (0xFFFFFFFF: the screen, the platform's presentable image; else a resource index)
       u32 load (0 clear, 1 load, 2 don't care)
       f32 clear[4] (linear RGBA)
       D vertex, D fragment, D compute    shader products for the code target (zero when the stage is absent)
       D push layout                       its descriptor (zero: no push block)
       u32 push size
       u32 vertices, u32 instances         graphics: vkCmdDraw(vertices, instances, 0, 0)
       u32 groups[3]                       compute: vkCmdDispatch
       u32 n, push sources[n]              {u32 kind, u32 to, u32 count, u32 from, u32 interpolate}, sorted by 'to'
       u32 b, barriers[b]                  {u32 resource, u32 access before, u32 access after} (§4.1), before the pass
     C constant bytes
```

### 4.1 Our terms

| Formats | `1 rgba8_unorm`, `2 rgba8_srgb`, `3 bgra8_srgb`, `4 rgba16_float`, `5 r32_float`, `6 depth32_float` |
|---|---|
| Usage bits | `1 color target`, `2 sampled`, `4 storage`, `8 copy source`, `16 copy target`, `32 depth target` |
| Accesses | `0 none`, `1 color write`, `2 sampled read`, `3 storage read`, `4 storage write`, `5 copy read`, `6 copy write`, `7 depth write`, `8 present` |

The composer derives a barrier for every overlapping pair of accesses to one resource across passes (read→write,
write→read, write→write, choice 17), from each resource's last access to its next. Equal access numbers are valid
for consecutive writes (1, 4, 6 or 7), even if the image layout stays the same. For example two passes clearing
resource 0 as a colour target require `{0, 1, 1}` before the second (`frame/color-write-after-write`).
The Vulkan executor maps each
format to its `VK_FORMAT_*`, each usage to `VkImageUsageFlags`/`VkBufferUsageFlags`, and each access to a
synchronization2 stage, access mask and image layout (`color write` is `COLOR_ATTACHMENT_OUTPUT` /
`COLOR_ATTACHMENT_WRITE` / `COLOR_ATTACHMENT_OPTIMAL`; `sampled read` is `FRAGMENT_SHADER` / `SHADER_SAMPLED_READ` /
`SHADER_READ_ONLY_OPTIMAL`; `present` is `NONE` / `0` / `PRESENT_SRC_KHR`; one row per access in the executor).

**Push sources** fill the push block each frame: kind 1 copies `count × 4` bytes from the constant bytes at `from`; kind
2 reads `count` `fixed` values from the present block at `from` and converts each to `f32`; kind 3 the same from
`fixed32`; kind 4 copies `count × 4` raw bytes from the present block. With `interpolate = 1` (kinds 2 and 3), the value
is `previous + (current - previous) × alpha` in `f32`, from the slot's two halves (`spec/layout.md` §10), or the current
half alone when the slot's flags say the previous half is not valid. A constant `push` value such as a colour lives in
the constant bytes, so editing it changes the frame program and the plan but not `sim_plan`.

**The screen's barriers** are the executor's, not listed. Vulkan's: before the pass, `UNDEFINED → COLOR_ATTACHMENT_OPTIMAL` with
`src stage = COLOR_ATTACHMENT_OUTPUT`, `src access = 0`, `dst stage = COLOR_ATTACHMENT_OUTPUT`, `dst access =
COLOR_ATTACHMENT_WRITE` (the acquire semaphore is waited at `COLOR_ATTACHMENT_OUTPUT`; the attack on X 7); after the last
pass that writes it, `COLOR_ATTACHMENT_OPTIMAL → PRESENT_SRC_KHR` from `COLOR_ATTACHMENT_OUTPUT` /
`COLOR_ATTACHMENT_WRITE` to `NONE` / `0`, and the semaphore the present waits on is signalled at `ALL_COMMANDS`, so
the transition is inside its scope (signalled at `COLOR_ATTACHMENT_OUTPUT`, synchronization validation reports
`SYNC-HAZARD-PRESENT-AFTER-WRITE`). **A frame resource's first use** in a frame is the executor's too: a resource
holds nothing across frames, so before the first pass that touches it the image goes `UNDEFINED →` that access's
layout; the program's barriers cover every use after (`gpu-linux/resource-barriers`, `gpu-linux/validated`). Open: `src/gpu/drawing.puck` implements graphics passes and image resources only (compute passes are refused, buffer resources ignored), and `prepare` does not check `FRM03`, `FRM07` or `FRM99`.

## 5. The frame thread

A platform thread owns the window and input; the frame thread only presents (choice 18). Per frame it may:

- wait for its start (§6) and read the clock;
- read the newest present slot (`spec/layout.md` §10);
- acquire a swapchain image (it blocks there in FIFO, bounded by a 100 ms timeout: a timeout skips the frame);
- write the frame's push bytes;
- record the frame program's passes into a command buffer it owns and submit to the graphics queue;
- present, and where the surface has present_wait2, wait for an earlier present of the current swapchain, which bounds the queue (§6; the same timeout);
- hand the swapchain to the worker that replaces it, and take the new one at the next frame boundary (§1);
- **poll** (never wait on) timeline semaphores, to learn which background work and which retired objects are done.

When all present fences are in flight the frame skips before acquiring. A timed-out slot fence also skips the frame.
On a failed recording or [submission](https://docs.vulkan.org/refpages/latest/refpages/source/vkQueueSubmit2.html), the next attempt
keeps the acquired image and its signalled semaphore. Only a successful submission arms the fence and lets the node count a frame
towards releasing a program slot. A resize waits for that submission.

It never waits on background work except that bounded handover, never creates or destroys swapchains or pipelines, allocates memory, compiles, reads files, or touches
the network. It uses the newest plan whose pipelines are ready and whose present slot has a matching schema; a plan's GPU
objects are destroyed after the timeline passes the last frame that used them.

**The frame's record** (`Record` in `src/gpu/pacer.puck`, which says what each word is). The pacer keeps what M7 needs of each of the last 64
presents, present `n` at `n mod 64`, 128 bytes: where the frame thread's time went, when the frame was due, the refresh it is believed to be
seen at, and the world's time it showed. `Frames` counts every present from its record, and each 300 it writes one `frames:` line to the node's
log (`src/node/frames.puck`, `report`): the interval between starts, how many more refreshes than frames there were by the system's word, the
display, how unevenly the world moved, and the longest interval's parts, which add up to it: a wait nobody times shows as `elsewhere`.

## 6. Present timing and pacing

**One clock: the system's.** Before every frame the frame thread asks Os when the display the window is on last refreshed, its cycle and whether
that varies (`last_refresh`, `src/os/os.puck`), in `now_ns`'s clock. On Linux the kernel says: the last vblank of the crtc that drives the
connector of the window's monitor, and that crtc's mode and `VRR_ENABLED`, all of which a program that is no DRM master may read. Nested gamescope
names no connector, so the only crtc in use is taken. Os does not know where no card may be opened (the seat's user has an ACL) or several
displays are in use and none has the monitor's name. Open: Windows, which does not know yet. Nothing that a surface says of refreshes or first
pixels is read: an RTX 2060's first pixels under DWM were no refreshes, and KWin's XWayland gives none.

**One fact more: when a present took effect.** The clock cannot see that a frame missed its refresh, after which every later one waits behind it
for good. `vkWaitForPresent2KHR` can. Present ids count from 1 and never start again: one counter serves every swapchain of a surface
([VkPresentId2KHR](https://docs.vulkan.org/refpages/latest/refpages/source/VkPresentId2KHR.html)).

**Pacing** (`src/gpu/pacer.puck`, which is given times and gives times, and knows no Vulkan):

- **Fixed cycle:** a frame starts a **lead** before the first refresh it can still make that the present before it is not believed to hold. It
  is drawn for that start. A start that has passed is not made up. A frame waits for its start two cycles at most, and one more where it
  learns while it waits that the one before came late.
- **What a present holds** is the refresh it aimed at, until something says otherwise: that it was presented after it, or that its return came
  late. How long a return takes after its refresh is the system's own (10.7 ms of 16.7 under KWin), so a return is
  judged by the least lag of the last 64 to 128 presents: half a cycle or more beyond it is a refresh later, one and a half two. The presents behind
  move with it. Nobody waits for `n - 1` to start `n + 1`.
- **The lead** is half a cycle, 1 ms longer after each frame that came late, and a cycle at most. What was added halves in 4,096 x ln 2 frames, 47 s at
  60 Hz. Open: frames that need more than half a cycle of the GPU's time miss one now and then while it shrinks; their own time, by two
  timestamps in the command buffer, belongs there as the least lead.
- **Variable cycle:** frames start the shortest cycle plus 0.3 ms apart, so none queues behind the panel and variable refresh stays engaged;
  the panel refreshes when the frame comes. 0.3 ms is what frame limiters made for G-SYNC are measured to keep (community
  measurements, no vendor text found). **Gap:** a platform's or a player's limit would raise it.
- **Nothing known:** frames start at once, and the wait for `n - 1` paces them, one a refresh; without present_wait2, acquire does. They then move
  as unevenly as those returns come, some 3 ms under KWin.
- **The queue's bound.** After each present the frame thread waits (100 ms at most) for `n - 2`, and for one earlier still for each whole
  cycle that returns lag. A swapchain's first four presents are waited for themselves, so that a lag is seen with no queue in it.
- **No image:** a driver may give a minimized window no image (NVIDIA on Windows) or go on giving them (Intel). Without one the frame thread
  tries again at its next start or, where nothing is known of the display, every 16 ms after the first (`os-win/minimized-silent`).

**What it cannot see.** Returns that come more than half a cycle before their refresh, or vary by more than two fifths of one, hide a queue until the next
late frame empties it (law `gpu/pace` says how far it holds, on model displays of 24 to 360 Hz).

**What a frame shows.** Tick `t` is due at `origin + t / rate`, which the tick thread keeps in one word, and the frame shows the world at its
start less one tick and 3 ms, by when the slot of every tick due is published unless the machine is too busy to wake the tick thread.
`execute` takes that time in ticks × 2¹⁶, reads the slot it falls in, the newest or the one before (`spec/layout.md` §10), and forms alpha from
that slot's tick.

**The figure** is the refreshes the system counted less the frames presented: each is one that showed an image again. It rests on no cycle the pacer
keeps. `gpu-linux/present` counts them by the kernel's own number, and once settled there may be none. On the Steam Machine (2560 x 1440 at
59.95 Hz, 2026-12-19): 300 frames in 299 or 300 refreshes with two resizes, under KWin and in nested gamescope, starts 16.68 ms apart in the median.

## Refusals

| Code | Text |
|---|---|
| `FRM01` | `SPIR-V {hash} fails the GPU rule {name}: {reason}; {fix}` |
| `FRM02` | `pipeline {pass} on {device} reports {statistic} = {value}: it spills, which ACO has miscompiled; simplify the pass or split it` |
| `FRM03` | `push block of {size} bytes is over 128; move data to a uniform or storage buffer` |
| `FRM04` | `frame program ends inside {field}; the bytes are truncated: fetch it again by hash` |
| `FRM05` | `magic is not PUCKFRM version 1; this is not a frame program, or it is from a newer composer` |
| `FRM06` | `pass {i}: {field} is {value}, which is not allowed: {why}; recompose the plan` |
| `FRM07` | `pass {i}'s push source {k} reads {from}..{end} of a {size}-byte {place} or writes past the push block; recompose the plan` |
| `FRM08` | `SPIR-V {hash} fails spirv-val: {message}; the back end emitted an invalid module, so fix the emitter, not the shader` |
| `FRM09` | `the present slot's schema is not the frame program's plan's; this frame draws no present fields: publish with the plan's present schema, or switch to its plan` |
| `FRM99` | `frame program is not in canonical form at byte {offset}; recompose it` |

## Vectors

[`calls/`](vectors/README.md#calls): what the executor asks of Vulkan, call for call and byte for byte, in six sessions over a stand-in for the
driver (`gpu/calls`).
[`frame/`](vectors/README.md#frame): the slice's frame program, the same after the colour edit, and the refusals. The slice's two shaders as PIR text are in
`bootstrap/Pir/fixtures/shape.pir` (`spec/pir.md` §7); the vectors name their SPIR-V by stand-in digests on purpose: they pin the frame
program's format, whatever the SPIR-V back end gives. `FRM01` is checked with modules that each
break a named GPU rule, and `FRM08` with an invalid module sent to the validator.
