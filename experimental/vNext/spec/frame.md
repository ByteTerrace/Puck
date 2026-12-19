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
  bounded by its present fences alone (open: `pace` in `src/gpu/gpu.puck` has `observe` in `src/gpu/timing.puck` wait without checking `pending != none` before `begin_frame` switches swapchains, so it can still wait on the replaced one); `VK_EXT_present_timing` where the surface reports `IMAGE_FIRST_PIXEL_OUT`, with
  `VK_KHR_calibrated_timestamps` (§6);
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
  (`design/probes-p2/wsi`): the handover takes 2.6 ms median, 3.2 ms at most; a frame boundary never misses a
  refresh across four resizes (call-to-call 21.5 ms at most, against 31.9 ms when the frame thread rebuilt behind a
  device wait); old swapchains retire 14 to 50 ms after the switch. Mesa's xcb WSI reports `SUBOPTIMAL` twice per
  resize, the second time on the swapchain built for the new size, so a resize costs two builds.
- **Minimize** under KWin's XWayland unmaps the window but keeps its surface extent, and FIFO presents keep completing
  at the refresh rate (17.3 ms median): nothing blocks and the 100 ms timeout does not fire; minimize and restore each
  report `SUBOPTIMAL` once. Under gamescope (nested, `design/probes-p2/wsi` "Gaming Mode") there is no window manager:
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
  `design/shokado/report.md`). NVIDIA answering them wrongly for negative operands is how we found it. An unsigned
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
compute 8, 108 SGPRs allocated, no spill or scratch, `bootstrap/Laws/GpuLaws.cs` and `design/shokado`; the 4070:
16 registers, stack 0, `design/shokado/results/4070.txt`), so occupancy stays the driver's and a limit comes only with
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
- present, and where the surface has present_wait2, wait for frame `n - 2`'s presentation when phase-locked to a known cycle or `n - 1` while the cycle is unknown or the phase is unlocked, if it went to the current swapchain
  (a bound on the queue, never the pacer, §6; the same timeout);
- hand the swapchain to the worker that replaces it, and take the new one at the next frame boundary (§1);
- **poll** (never wait on) timeline semaphores, to learn which background work and which retired objects are done.

When all present fences are in flight the frame skips before acquiring. A timed-out slot fence also skips the frame.
On a failed recording or [submission](https://docs.vulkan.org/refpages/latest/refpages/source/vkQueueSubmit2.html), the next attempt
keeps the acquired image and its signalled semaphore. Only a successful submission arms the fence and lets the node count a frame
towards releasing a program slot. A resize waits for that submission.

It never waits on background work except that bounded handover, never creates or destroys swapchains or pipelines, allocates memory, compiles, reads files, or touches
the network. It uses the newest plan whose pipelines are ready and whose present slot has a matching schema; a plan's GPU
objects are destroyed after the timeline passes the last frame that used them.

**The frame's record** (`Record` in `src/gpu/pacer.puck`). The pacer keeps what M7 needs of each of the last 64 presents, present `n` at `n mod 64`, 128 bytes; times are
`now_ns`'s, and the rest is zero:

```
0   u64 present id            8   u64 begun                 16  7 × u32 ns: waiting for the frame slot's fence, in acquire,
44  i32 the wait's VkResult                                     recording, submitting, in vkQueuePresentKHR, in the wait for
48  u64 drawn (the GPU's end) 56  u64 first pixel               present n - 2 (or n - 1), in the swapchain's handover
64  u64 due to start          72  u32 starts skipped        76  u32 the lead, ns
80  u32 ns at the gate (§1)   84  u32 ns polling reports    88  u64 the world's time shown, (tick × 2^16) + alpha
96  u64 ns outside gpu since the last present: the wait for its start, and the caller's own
104 u64 ns in tries since then that had no image to draw    112 u32 how many
116 u32 the clock that gave its first pixel: 1 IMAGE_FIRST_PIXEL_OUT, 2 present_wait2's return (§6)
```

`drawn` and `first pixel` are 0 until the surface reports them, a frame or more later, or for good where it reports none;
`first pixel` is only ever the time of the clock the pacer reads (§6), and 0 while it has none.
`Frames` counts every present from its record, and each 300 it writes one `frames:` line to the node's log: the interval
between starts (mean, longest and how many are late), the display, the target and the clock (and, with none, what bounds the
queue), the newest first pixel's latency, how many
frames were too late, how unevenly the world moved (`world uneven by` is world-time step error `|Δk_world - Δk_start|`, distinct from §6's scan-out motion error), and the longest interval's parts, which add up to it: a wait nobody
times shows as `elsewhere` (`src/node/frames.puck`, `report`; `os-win/minimized`). Open: `src/node/frames.puck` still prints `n - 2` when the wait is for `n - 1` (`queue_depth` in `src/gpu/pacer.puck`).

## 6. Present timing and pacing

**Present ids** count from 1 and never start again: one counter serves every swapchain of a surface, which the extension allows
([VkPresentId2KHR](https://docs.vulkan.org/refpages/latest/refpages/source/VkPresentId2KHR.html): each greater than the
last of its swapchain). The wait for `n - 2` (or `n - 1` while the cycle is unknown or the phase is unlocked) after each present bounds the queue and never paces. It returns when that present
took effect in the presentation engine, or at once when it already had: only a wait that waited (0.1 ms or more) says when.

**The display.** Per swapchain, from
[VkSwapchainTimingPropertiesEXT](https://docs.vulkan.org/refpages/latest/refpages/source/VkSwapchainTimingPropertiesEXT.html), read
when it is made and again whenever `timingPropertiesCounter` moves:

| `refreshInterval` | The display is | `refreshDuration` |
|---|---|---|
| equal to `refreshDuration` | fixed | its cycle |
| 2⁶⁴ − 1 | variable (VRR) | its shortest cycle |
| 0, or no present timing | not known | not known |

Open: `display_mode` in `src/gpu/pacer.puck` treats any finite nonzero `refreshInterval` as fixed without comparing it to `refreshDuration`.

**Times.** A surface may stamp presents by a clock of its own. `VkSwapchainCalibratedTimestampInfoEXT`, read between two
`now_ns`, gives each stage's clock against `now_ns` once per swapchain (the RTX 4070's `PRESENT_STAGE_LOCAL_EXT` clock stands
within 0.2 µs of it), so `QUEUE_OPERATIONS_END` and `IMAGE_FIRST_PIXEL_OUT` are host times and latency is measured. A
`QUERY_PERFORMANCE_COUNTER` domain counts in the counter's ticks and must be scaled by its frequency first (open: `gpu`
takes it unscaled today; NVIDIA offers only the stage-local domain).

**The clock.** The pacer places the refreshes by the best of three clocks that passes its check, per swapchain:

1. **First pixels**, `IMAGE_FIRST_PIXEL_OUT`, where the surface reports them in a clock calibrated to `now_ns`.
2. **present_wait2's returns**, where the surface has present_wait2: while a frame waits for its start, the frame thread waits for
   its swapchain's oldest present not known to have taken effect, until 2 ms before the start, and a wait that waited returned
   when that present took effect (a wait for `n - 2` or `n - 1` that waited counts too). Under KWin's XWayland, which reports no present
   timing, these are its refreshes. Under DWM on the RTX 2060 they came 1 to 10 ms after their frames' starts, as each was
   handed over, and fail the check.
3. **None**: no surface clock passes, or there is none (Intel's Windows driver has neither present timing nor present_wait2).
   Frames start a cycle apart by the processor's clock, the phase free; the wait for `n - 1`, where there is present_wait2,
   or else acquire's back-pressure under FIFO alone bounds the queue, and the `frames:` line says which.

**The check**, for each time against the newest of the same clock that passed: it is later than its frame's start; later than
an earlier present's time and earlier than a later one's; and where the display refreshes by a known cycle, within a tolerance
of a whole number k ≥ 1 of cycles from it. The tolerance is 0.5 ms plus 0.1 % of the interval, at most a quarter cycle. 0.5 ms
covers the spread of clocks that are right, with room: the RTX 4070's first pixels move within 0.3 ms of their starts' steps,
gamescope's are 16.67 to 16.69 ms apart, and a wait's wake-up adds tenths of a millisecond. 0.1 % of the interval covers a
refresh duration that is off the panel's own by as much as 60 Hz is off 59.94 Hz, an error that grows with k. A quarter cycle
off is never a refresh at any rate. The RTX 2060's first pixels under DWM fail it on every swapchain within six presents: they
repeat for 2 to 11 presents, then jump 3.6 to 187 ms, 2 to 4 ms off the grid ([`scanout/`](vectors/README.md#scanout), `turing-dwm.txt`). A clock
of a swapchain that fails is not read again until the swapchain is rebuilt, and gpu says so once, with the reason. Nothing
reads a time that has not passed: the record's first pixel, the anchor and the judging below take only the clock in use, and
the record names it.

**The cycle** is the display's (above); where the display says none, present_wait2's returns of consecutive presents measure it
(the median of the last 16 intervals, from 8 of them); else the display mode's, which Os says of the window's display
(`display_refresh`, `src/os/os.puck`) and the platform thread passes on (`Pacer.mode_cycle`). Open: nothing calls Os's `display_variable` yet, which on Linux reads gamescope's `STEAM_GAMESCOPE_VRR_ENABLED`. The cycle and the **anchor**, the
newest time of the clock in use, are the pacer's and not a swapchain's, so they carry over a replacement until the new swapchain's own times come: frames after a resize start on time.

**Pacing.** Each frame has a start (`next_start` in `src/gpu/pacer.puck`, which is given times and gives times, and knows no Vulkan), and waits for it (`Gpu.pace`). Starts are a **target** apart:

- **Fixed**, or a display that says nothing but whose cycle is known: the target is the cycle. With a clock the start is
  phase-locked to the refreshes, which the anchor places: a refresh less the **lead**; with none it is a cycle after the last. The lead is the median of the last 64 frames' cost, from the due start to the
  GPU's end, plus a margin of 4 ms: 1 ms for a late wake-up (`spec/abi.md` §5, `wait`), 0.3 ms for the flip itself, the rest for a
  dearer frame. A frame that came too late for its refresh adds 1 ms more, and half of what was added is gone after about
  45 s at 60 Hz. The lead moves by 50 µs a frame at most, so that it does not show as motion, and is never over a cycle.
- **Variable:** the target is the shortest cycle plus 0.3 ms, so a frame never queues behind the panel and variable refresh stays
  engaged; the panel refreshes when the frame comes. 0.3 ms is what frame limiters made for G-SYNC are measured to keep
  (138 at 144 Hz, 224 at 240, 351 at 390: each within 0.02 ms of it; community measurements, no vendor text found). It is 4 % at
  144 Hz, 2.7 % at 90. **Gap:** a platform's or a player's limit would raise the target (the Deck's frame limiter in Gaming Mode, a
  setting); where each is read is not decided.
- **No cycle known:** there is no target, and frames start at once, bounded as in clock 3 above (using `n - 1`). They bunch then: 1 to 2.5 ms apart at p5 on Intel's Windows driver, before Os gave a cycle.
- **Bounds:** a frame waits for its start two targets at most, and the starts it skips (eight at most), whatever a report or a clock
  said. A cycle under 1 ms or over 100 ms, from any source, is no display's and counts as not known (`gpu/pace-bounds`).
- **No image:** a driver may give a minimized window no image (NVIDIA on Windows) or go on giving them (Intel). Without one the
  frame thread tries again at its next start or, where there is no target, every 16 ms after the first (`os-win/minimized-silent`).
- A start that has passed is not made up: the frame takes the next one. The tick rate plays no part: frames show the world
  between ticks.
- **The queue.** A frame paced to refreshes that its clock sees a refresh or more after its lead waited behind others, from before the
  swapchain was paced or because one came too late, and a queue does not empty while a frame comes every refresh. The pacer
  then skips that many starts, once. Where that changed nothing twice, the compositor holds frames that long itself, and it asks
  again after 120 frames, then 240 and so on. A new swapchain's first 8 frames are not judged: Windows composes them, then
  gives the window to the display.

**What a frame shows.** A frame is drawn for the moment it was due to start. Tick `t` is due at `origin + t / rate`, which the tick thread keeps in one word, and the frame shows the world at
that moment less one tick and 3 ms, by when the slot of every tick due is published unless the machine is too busy to wake
the tick thread. `execute` takes that time in ticks × 2¹⁶, reads
the slot it falls in, the newest or the one before (`spec/layout.md` §10), and forms alpha from that slot's tick. **Motion is uneven** by `|Δfirst_pixel - Δdue_start|`, distinct from §5's world-time step error.

Measured on the RTX 4070 (driver 621.47, 4K at a fixed 59.99 Hz, DWM, sessions of 300 frames with two resizes to 960 × 540;
`gpu-win/present`):

| | Paced by the wait for `n - 2`, 4 sessions | Paced by starts, 11 sessions |
|---|---|---|
| Starts over 1.5 targets apart | 5 in each, up to 82 ms | 3 or 4 in each, up to 83 ms: while the window opens, and one after each resize |
| Due start to first pixel, median | 49 ms | 4.0 to 5.1 ms |
| Motion uneven, worst | 65 ms | 17 to 67 ms, in those same frames |
| The same two, from 24 frames after the start and each resize | not measured | none, and under 0.3 ms, in 9 sessions; other programs disturbed 2 |

Measured on the RTX 2060 (driver 621.47, 2560 × 1440 at a fixed 60 Hz, DWM, the same sessions; `gpu-win/present`, 2026-12-18): on
each swapchain the first pixels fail the check within six presents and present_wait2's returns within three, so the pacer
has no clock and the motion on the screen is not measured.

| | Phase-locked to the RTX 2060's first pixels, 2 sessions | No clock, 5 sessions |
|---|---|---|
| Starts apart, median | 16.75 to 16.77 ms | 16.61 to 16.64 ms |
| p5 and p95 | 15.1 to 15.5, 22.5 to 23.1 ms | 15.5 to 15.8, 17.6 to 17.9 ms |
| Longest | 50 to 60 ms | 26 to 34 ms, and 84 ms once while the window opened |
| Starts over 1.5 targets apart | 5 to 10 while settling, 0 or 2 after | 1 or 2 while settling, none after |

On an xcb surface the observation is present_wait's completion as XWayland reports it, not scan-out: under KWin's
XWayland on RADV, `VK_EXT_present_timing` is advertised by the device but the xcb surface reports
`presentTimingSupported = false`, and the wait returns about three refreshes after the present call with four images
(49.8 ms median at 60 Hz, `design/probes-p2/wsi`). The slice stays on xcb. **Door, after the slice:**
`VK_KHR_wayland_surface` with `VK_EXT_present_timing`'s `IMAGE_FIRST_PIXEL_OUT` stage, which the same GPU's Wayland
surface reports, gives Linux scan-out timestamps. **Under gamescope** (the compositor of SteamOS's Gaming Mode, where the
Deck and the Steam Machine are played), `VK_LAYER_FROG_gamescope_wsi` wraps the xcb surface into a gamescope Wayland
surface, which reports `presentTimingSupported = true` with `QUEUE_OPERATIONS_END | IMAGE_FIRST_PIXEL_OUT`, and
present_id2 and present_wait2: there the slice's xcb path gets scan-out timestamps (nested gamescope 3.16.30.2 on RADV,
`design/probes-p2/wsi` "Gaming Mode"; gamescope as the session compositor is still to measure). The executor uses
them where the surface reports `IMAGE_FIRST_PIXEL_OUT`: `VK_EXT_present_timing` enabled, the swapchain created with
`PRESENT_TIMING` and a timing queue of 16. On gamescope the swapchain offers `CLOCK_MONOTONIC`
(the clock `now_ns` reads). The frame thread polls
[`vkGetPastPresentationTimingEXT`](https://docs.vulkan.org/refpages/latest/refpages/source/vkGetPastPresentationTimingEXT.html)
with partial and out-of-order results after each present, never waiting on it. Only a complete report releases a
queue slot. While all 16 are occupied, presentation continues without requesting a timestamp. Nested in gamescope on
RADV NAVI33 at 60 Hz, consecutive scan-outs are 16.67 to 16.69 ms apart (`gpu-linux/gamescope`).

On [Win32 under DWM](../src/os/win/README.md) the RTX 4070's surface offers only
[`PRESENT_STAGE_LOCAL_EXT`](https://docs.vulkan.org/refpages/latest/refpages/source/VkTimeDomainKHR.html), by an
[id the swapchain advertises](https://docs.vulkan.org/refpages/latest/refpages/source/VkPresentTimingInfoEXT.html). A host
clock is preferred where one is offered.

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
