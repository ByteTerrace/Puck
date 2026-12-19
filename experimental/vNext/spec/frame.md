# Frame

The GPU shader subset, std430 push layouts, the `PUCKFRM` frame program, the Vulkan 1.3 executor and present pacing
(`bootstrap/Formats/FrameProgram.cs`). v1 defines one executor (Vulkan 1.3) and one GPU code target (`1`, SPIR-V 1.6);
a world plan names one frame program per code target (`spec/plan.md` §2). Open: additional GPU executors and targets,
and `VK_KHR_wayland_surface`.

## 1. The Vulkan executor

- **Core and extensions:** Vulkan 1.3 with `dynamicRendering` and `synchronization2` enabled, using no render passes or
  framebuffers; instance extensions `VK_KHR_surface` with `VK_KHR_win32_surface` or `VK_KHR_xcb_surface`, and device
  extension `VK_KHR_swapchain`. Optional extensions used when reported: `VK_KHR_present_id2` and `VK_KHR_present_wait2`
  (with no v1 fallback, and never waiting on a retired swapchain), `VK_EXT_present_timing` (where the surface reports
  `IMAGE_FIRST_PIXEL_OUT`) with `VK_KHR_calibrated_timestamps`, `VK_EXT_swapchain_maintenance1` (with
  `VK_EXT_surface_maintenance1` and `VK_KHR_get_surface_capabilities2`) for present fences, and
  `VK_KHR_pipeline_executable_properties` (§2). All entry points load via `vkGetInstanceProcAddr` and
  `vkGetDeviceProcAddr` through generated `src/gpu/vulkan.puck` (`bootstrap/Vulkan`).
- **Swapchain and semaphores:** `FIFO`, `SRGB_NONLINEAR`, usage `COLOR_ATTACHMENT`, format `B8G8R8A8_SRGB`, else
  `R8G8B8A8_SRGB`, else `B8G8R8A8_UNORM`, requesting `minImageCount + 1` images capped at nonzero `maxImageCount`. Each
  swapchain image owns one present-wait semaphore, reused only after that image's present fence signals or after that
  same image is re-acquired and waited on.
- **Swapchain replacement:** always runs on a worker thread, never on the frame thread, and never calls
  `vkDeviceWaitIdle`. A platform size event rebuilds only when the surface's current extent differs from the
  swapchain's; `VK_SUBOPTIMAL_KHR` rebuilds once for that swapchain; `VK_ERROR_OUT_OF_DATE_KHR` always rebuilds. The
  frame thread hands `oldSwapchain` over at the end of the frame and skips further acquisitions after a timeout until
  the worker answers. A failed `vkCreateSwapchainKHR` retires `oldSwapchain`, so retries pass none; surface loss asks
  `Os` for a new surface while keeping the old surface until its last swapchain is destroyed. A swapchain that never
  presented retires on handover; otherwise it retires after all its present fences signal plus two later presents (or
  after the fallback timeline). Destruction holds a frame-boundary gate word (100 ms max wait on the frame thread) so
  layers never see `vkDestroySwapchainKHR` concurrently with acquire or present. Each Vulkan queue is used from one
  thread at a time.
- Open: `observe` in `src/gpu/timing.puck` can wait on a replaced swapchain before `begin_frame` switches; `submit` in
  `src/gpu/gpu.puck` signals the fallback timeline at `COLOR_ATTACHMENT_OUTPUT` before `ALL_COMMANDS`; `device.puck`
  does not filter `driverID` and probes `VK_EXT_present_timing` only when `present_id2` and `present_wait2` are present.

## 2. The GPU subset

`GpuRules.cs` enforces these rules on every SPIR-V module (`FRM01`):
- Target 1 emits SPIR-V 1.6 with `Shader`, `Logical` addressing, `GLSL450`, and one entry point `main` whose interface
  lists every referenced global variable, push constants included.
- Every helper call is inlined (`OpFunctionCall` is forbidden), `OpSRem` and `OpSMod` are forbidden, and every index
  into a `Function`-storage array (including nested access chains) is an in-range constant.
- Divisors are proved non-zero (and not `MIN / -1` for `OpSDiv`), and shift counts are proved in `[0, 31]` (a constant,
  or a value masked by one).
- Graphics stages write no storage, compute writes are proved disjoint across invocations, and v1 uses no atomics or
  subgroup operations.

Every blob must also pass `spirv-val --target-env vulkan1.3` (`FRM08`). At prepare, the `gpu` module checks
`VK_KHR_pipeline_executable_properties` where available and refuses any pipeline reporting non-zero spill or scratch
(`FRM02`: RADV `Spilled SGPRs`, `Spilled VGPRs`, `Scratch size`; NVIDIA `Stack Size`, ignoring NVIDIA's sentinel
`Local Memory Size` of `68719476736`), destroying the pipeline on refusal. Open: publication does not invoke `spirv-val`
yet; `SpirV/Lower.cs` currently requires constant integer divisors and shift counts (`spec/pir.md` §6), and `Checker`
does not yet rewrite non-negative signed `%` or refuse `.sat` before lowering.

## 3. Push and uniform layouts

In `lang.md` §1, `draw 3` draws one unculled triangle-list instance (`firstVertex = 0`, `firstInstance = 0`, full
positive-height viewport, linear RGBA tuples), with `corner(0..2)` giving `(-0.5, -0.5)`, `(0, 0.5)` and `(0.5, -0.5)`.
Push blocks use `spec/layout.md` §2's `gpu` (std430) descriptor in one `PushConstant` range at offset 0 (size rounded up
to 4, at most 128 bytes, `FRM03`, stages `VERTEX | FRAGMENT` or `COMPUTE`).

## 4. The frame program

```
off  size    field
0    8       magic 50 55 43 4B 46 52 4D 01 ("PUCKFRM", version 1; FRM05)
8    4       GPU code target: 1 (SPIR-V 1.6 for Vulkan 1.3)
12   4       resource count R
16   4       pass count N
20   4       constant bytes length C
24   R × 32  resources {u32 kind (1 image, 2 buffer), u32 format, u32 max width, u32 max height,
                        u64 bytes, u32 usage, u32 alias group}
     N passes, each:
       u32 kind (1 graphics, 2 compute)
       u32 target (0xFFFFFFFF screen, else resource index)
       u32 load (0 clear, 1 load, 2 don't care)
       f32 clear[4] (linear RGBA)
       D vertex, D fragment, D compute (zero when absent)
       D push layout (zero when absent), u32 push size
       u32 vertices, u32 instances
       u32 groups[3]
       u32 n, push sources[n] {u32 kind, u32 to, u32 count, u32 from, u32 interpolate}, sorted by 'to' (FRM07)
       u32 b, barriers[b]     {u32 resource, u32 access before, u32 access after}
     C constant bytes
```

### 4.1 Our terms

| Formats | `1 rgba8_unorm`, `2 rgba8_srgb`, `3 bgra8_srgb`, `4 rgba16_float`, `5 r32_float`, `6 depth32_float` |
|---|---|
| Usage bits | `1 color target`, `2 sampled`, `4 storage`, `8 copy source`, `16 copy target`, `32 depth target` |
| Accesses | `0 none`, `1 color write`, `2 sampled read`, `3 storage read`, `4 storage write`, `5 copy read`, `6 copy write`, `7 depth write`, `8 present` |

The composer emits a barrier before a pass for every overlapping access pair (read→write, write→read, write→write,
including equal consecutive writes) and maps each access to a `synchronization2` stage, mask and layout (`color write`
to `COLOR_ATTACHMENT_OUTPUT` / `COLOR_ATTACHMENT_WRITE` / `COLOR_ATTACHMENT_OPTIMAL`, `sampled read` to
`FRAGMENT_SHADER` / `SHADER_SAMPLED_READ` / `SHADER_READ_ONLY_OPTIMAL`, `present` to `NONE` / `0` / `PRESENT_SRC_KHR`).
The executor supplies per-frame first-use `UNDEFINED →` transitions and screen transitions (`UNDEFINED →
COLOR_ATTACHMENT_OPTIMAL` waited at `COLOR_ATTACHMENT_OUTPUT`, then `COLOR_ATTACHMENT_OPTIMAL → PRESENT_SRC_KHR` with
the present semaphore signalled at `ALL_COMMANDS`).

**Push sources:** kind `1` copies `count × 4` constant bytes from `from`; kinds `2` and `3` convert `count` `fixed` or
`fixed32` values from the present block at `from` to `f32` (interpolating `previous + (current - previous) × alpha` when
`interpolate = 1` and the slot's previous half is valid); kind `4` copies `count × 4` raw present bytes. Open:
`src/gpu/drawing.puck` executes graphics passes and image resources only, and `prepare` does not check `FRM03`, `FRM07`
or `FRM99`.

## 5. The frame thread

Per frame, the frame thread waits for its due start (§6), reads the newest matching present slot (`spec/layout.md` §10),
acquires a swapchain image (100 ms timeout; skipping if timed out or if all present or slot fences are busy, and keeping
an acquired image across a failed submission), writes push bytes, records and submits passes, presents, waits via
`present_wait2` for `n - 2` (when phase-locked) or `n - 1` (when unlocked or cycle unknown) on the current swapchain
(100 ms timeout), hands over the swapchain on resize, and polls timeline semaphores without ever blocking on background
work, allocating memory, doing I/O or building pipelines.

`Record` in `src/gpu/pacer.puck` keeps the last 64 presents at `n mod 64` (128 bytes each, `now_ns` timestamps):

```
off  field                                    off  field
0    u64 present id                           8    u64 begun
16   7 × u32 ns (fence, acquire, record, submit, present, wait, handover)
44   i32 wait VkResult                        48   u64 drawn (GPU end)
56   u64 first pixel                          64   u64 due to start
72   u32 starts skipped                       76   u32 lead, ns
80   u32 gate ns (§1)                         84   u32 poll ns
88   u64 world time shown ((tick × 2^16) + alpha)
96   u64 ns outside gpu since last present    104  u64 ns in no-image tries
112  u32 no-image try count                   116  u32 clock (0 none, 1 first pixel, 2 present_wait2)
```

Every 300 presents, `src/node/frames.puck` logs one `frames:` summary (`world uneven by` measures
`|Δk_world - Δk_start|`). Open: `frames.puck` prints `n - 2` even when `queue_depth` waits for `n - 1`.

## 6. Present timing and pacing

- **Present IDs and timing queue:** present IDs increase strictly from 1 across swapchains. Where the surface reports
  `IMAGE_FIRST_PIXEL_OUT`, the swapchain enables `PRESENT_TIMING` with a 16-slot queue polled non-blocking via
  `vkGetPastPresentationTimingEXT`, preferring a host clock where offered (`src/os/win/README.md`).
- **Display properties** (`VkSwapchainTimingPropertiesEXT`): `refreshInterval == refreshDuration` means fixed refresh at
  `refreshDuration`; `2^64 − 1` means variable refresh (VRR) with shortest cycle `refreshDuration`; `0` or no extension
  means unknown. Stage clocks calibrate to `now_ns` via `VkSwapchainCalibratedTimestampInfoEXT`. Open: `display_mode` in
  `pacer.puck` treats any finite nonzero `refreshInterval` as fixed; `QUERY_PERFORMANCE_COUNTER` is unscaled;
  `Os.display_variable` and active driver or DRM VRR detection and engagement are unbuilt.
- **Clock selection and check:** per swapchain, the pacer uses the best clock passing validation: (1) calibrated
  `IMAGE_FIRST_PIXEL_OUT`, (2) `present_wait2` completions that waited ≥ 0.1 ms (polled until 2 ms before due start,
  plus post-present waits), or (3) none (free-phase host clock). Each timestamp must exceed its frame start, increase
  with present ID, and (when the cycle is known) fall within `min(0.5 ms + 0.001 × Δt, cycle / 4)` of `k ≥ 1` whole
  cycles after the previous accepted timestamp; a failure disables that clock on the swapchain (`scanout/turing-dwm.txt`).
- **Cycle and anchor:** the cycle comes from `refreshDuration`, else the median of the last 16 consecutive
  `present_wait2` intervals (requiring at least 8), else `Os.display_refresh`, and counts as unknown outside
  `[1 ms, 100 ms]`. Both cycle and anchor persist across swapchain replacements.
- **Pacing (`next_start`):** on a **fixed** display, starts target `anchor_refresh - lead` (or `last_start + cycle`
  without a clock), where `lead` is the median of the last 64 `(drawn - due_start)` durations plus 4 ms (+1 ms per late
  frame, decaying by half over ~45 s at 60 Hz, moving by at most 50 µs per frame, and capped at one cycle). After a
  swapchain's first 8 frames, if scan-out lands one or more refreshes past `lead`, the pacer skips that many starts once
  (backing off by 120, 240, … frames if held by the compositor). On a **variable** display, starts target
  `shortest_cycle + 0.3 ms` (Open: platform and player frame-rate limits). With **no known cycle**, frames start at once
  (retrying every 16 ms when minimized with no image). Waits cap at two targets and skipped starts at eight.
- **World time shown:** each frame renders `due_start - 1 tick - 3 ms` in `ticks × 2^16`; scan-out motion unevenness is
  `|Δfirst_pixel - Δdue_start|`.

## Refusals

| Code | Text |
|---|---|
| `FRM03` | `push block of {size} bytes is over 128; move data to a uniform or storage buffer` |
| `FRM05` | `magic is not PUCKFRM version 1; this is not a frame program, or it is from a newer composer` |
| `FRM07` | `pass {i}'s push source {k} reads {from}..{end} of a {size}-byte {place} or writes past the push block; recompose the plan` |

Other frame refusal codes (`FrameProgram.cs`, `GpuRules.cs`): `FRM01`, `FRM02`, `FRM04`, `FRM06`, `FRM08`, `FRM09`,
`FRM99`.

## Vectors

[`calls/`](vectors/README.md#calls) pins recorded Vulkan driver calls, [`frame/`](vectors/README.md#frame) pins frame
programs and refusals, and [`scanout/`](vectors/README.md#scanout) pins present-timing validation traces.
