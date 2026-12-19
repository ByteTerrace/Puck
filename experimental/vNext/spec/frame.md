# Frame

A frame program names resources and passes in engine terms. The executor turns them into Vulkan 1.3 calls.
A world plan names one program per GPU code target (`plan.md` §2). Target 1 uses SPIR-V 1.6.
Open: other executors, code targets and native Wayland surfaces.

## 1. The Vulkan executor

- **Core and extensions:** Vulkan 1.3 with `dynamicRendering` and `synchronization2` enabled, using no render passes or
  framebuffers; instance extensions `VK_KHR_surface` with `VK_KHR_win32_surface` or `VK_KHR_xcb_surface`, and device
  extension `VK_KHR_swapchain`. Use the first presenting graphics device meeting the version requirement.
  Use `VK_EXT_surface_maintenance1` with `VK_KHR_get_surface_capabilities2` to query optional surface features.
  Enable `VK_KHR_present_id2` and `VK_KHR_present_wait2` together when device and surface support both. Only then
  probe `VK_EXT_present_timing` for `IMAGE_FIRST_PIXEL_OUT` and enable `VK_KHR_calibrated_timestamps` if available.
  Use `VK_EXT_swapchain_maintenance1` for fences and `VK_KHR_pipeline_executable_properties` for statistics.
  Load calls via `vkGetInstanceProcAddr` and `vkGetDeviceProcAddr`. `bootstrap/Vulkan` generates `src/gpu/vulkan.puck`.
- **Swapchain and semaphores:** `FIFO`, `SRGB_NONLINEAR`, usage `COLOR_ATTACHMENT`, format `B8G8R8A8_SRGB`, else
  `R8G8B8A8_SRGB`, else `B8G8R8A8_UNORM`, requesting `minImageCount + 1` images capped at 8 and any nonzero `maxImageCount`. Each
  swapchain image owns one present-wait semaphore, reused only after that image's present fence signals or after that
  same image is re-acquired and waited on. Acquiring any other image says nothing about its completion.
- **Swapchain replacement:** always runs on a worker thread, never on the frame thread, and never calls
  `vkDeviceWaitIdle`. A platform size event rebuilds only when the surface's current extent differs from the
  swapchain's. Rebuild once per suboptimal chain even if the extent matches (xcb can keep reporting it), and always
  on `VK_ERROR_OUT_OF_DATE_KHR`. Hand over `oldSwapchain` at frame end and suspend acquisition until the worker answers,
  even if the ten 100 ms waits expire. Creation retires the old chain even on failure, so retry without a predecessor.
  On surface loss check the new surface against queue, format and present features. Keep the old surface until its
  last chain is destroyed. A never-presented chain is released at handover. Otherwise release after two later presents.
  Destroy the released chain, views and semaphores once all present fences signal or, without fences, the timeline
  reaches its last frame. Hold the frame gate from `begin_frame` through present and exclusively for destruction
  (100 ms frame wait limit). Layers can otherwise free state inside an acquire or present. Serialize each queue.

Open: prevent `observe` waiting on a retired chain and ensure completion without fences. The fallback timeline signals at `COLOR_ATTACHMENT_OUTPUT`, before the final transition is guaranteed complete.

## 2. The GPU subset

`bootstrap/SpirV/GpuRules.cs` checks emitted modules (`FRM01`). Validation alone allows calls and dynamic local indexing.
- Target 1 emits SPIR-V 1.6 with `Shader`, `Logical` addressing, `GLSL450`, and one entry point `main` whose interface
  lists every referenced global variable, push constants included.
- Inline all calls. `OpFunctionCall` has caused device loss. Require in-range constant indices for `Function` arrays,
  including nested access chains, to avoid spills. Negative operands make signed remainder unreliable, so forbid
  `OpSRem` and `OpSMod`.
- Integer divisors must be nonzero constants in every lane and signed divisors must also exclude −1. A shift
  count must be a constant in `[0, 31]` or ANDed with such a constant. PIR lowering is stricter (`pir.md` §6).
- The emitter generates no storage writes, atomics or subgroup operations.

Open: before allowing compute writes, prove each invocation's writes disjoint from every other invocation's reads and writes.
Open: lower masked shifts, rewrite proved nonnegative signed `%` as unsigned and diagnose other signed `%` and saturating arithmetic in shader source.
Open: run `spirv-val --target-env vulkan1.3` at publication. The laws run it and report validator errors as `FRM08`.

At prepare, where statistics are available, refuse and destroy a pipeline reporting nonzero `Spilled SGPRs`,
`Spilled VGPRs`, `Scratch size` or `Stack Size` (`FRM02`). ACO has miscompiled spills. Match names exactly because
NVIDIA's `Local Memory Size` can be 68719476736 on spill-free code.

## 3. Push and uniform layouts

In `lang.md` §1, `draw 3` draws one unculled triangle-list instance (`firstVertex = 0`, `firstInstance = 0`, full
positive-height viewport, linear RGBA tuples), with `corner(0..2)` giving `(-0.5, -0.5)`, `(0, 0.5)` and `(0.5, -0.5)`.
Bind `i` to the vertex index, `position` to clip position and `color0` to location 0. Only authored members occupy
the push block. One std430 descriptor (`layout.md` §2) gives CPU offsets and shader `Offset` decorations. Use one
range at 0 for both graphics stages, size rounded up to 4 and at most 128 bytes (`FRM03`).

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
       u32 groups[3]                      dispatch counts x, y, z for compute
       u32 n, push sources[n] {u32 kind, u32 to, u32 count, u32 from, u32 interpolate}, sorted by 'to' (FRM07)
       u32 b, barriers[b]     {u32 resource, u32 access before, u32 access after}
     C constant bytes
```

### 4.1 Our terms

| Field | Values |
|---|---|
| Formats | `1 rgba8_unorm`, `2 rgba8_srgb`, `3 bgra8_srgb`, `4 rgba16_float`, `5 r32_float`, `6 depth32_float` |
| Usage bits | `1 color target`, `2 sampled`, `4 storage`, `8 copy source`, `16 copy target`, `32 depth target` |
| Accesses | `0 none`, `1 color write`, `2 sampled read`, `3 storage read`, `4 storage write`, `5 copy read`, `6 copy write`, `7 depth write`, `8 present` |

An image has a positive extent, a listed format and zero bytes in the bytes field. A buffer has positive bytes and
format zero. Usage is a nonempty subset of the bits above. Graphics requires a vertex shader, no compute shader
and positive vertex and instance counts. Compute has only a compute shader. Push size is zero exactly when its
layout digest is zero. Invalid fields or barriers give `FRM06`, truncation `FRM04` and trailing bytes `FRM99`.

`puckc` emits screen passes in instance order, clearing first and loading thereafter, with no resource barriers.
For resource programs, list barriers before the next overlapping access if either it or the last access writes.
Only consecutive writes may repeat the same access number, e.g. `{0, 1, 1}` on a second clear of resource 0.
Use `Drawing.scope_of` for each synchronization2 barrier. A color write uses `COLOR_ATTACHMENT_OUTPUT`,
`COLOR_ATTACHMENT_WRITE` and `COLOR_ATTACHMENT_OPTIMAL`. A sampled read uses `FRAGMENT_SHADER`,
`SHADER_SAMPLED_READ` and `SHADER_READ_ONLY_OPTIMAL`. Transition an image target from `UNDEFINED` on first use per frame.
Keep screen transitions out of the list. Wait for acquire at `COLOR_ATTACHMENT_OUTPUT`, transition for color writes,
then to `PRESENT_SRC_KHR` with stage `NONE` and access 0. Signal at `ALL_COMMANDS` to include the final transition.

Zero the push block each pass. `from` and `to` are byte offsets. Destinations strictly increase. Each source writes
`count > 0` four-byte words within the block. Kind 1 copies from constant bytes, kind 4 from current present bytes.
Kinds 2 and 3 convert present `fixed` and `fixed32` respectively to `f32`. Only these may set `interpolate` to 1.
With a valid previous half use `previous + (current − previous) × (alpha / 65536)`, otherwise use current.
`FrameProgram.cs` checks these fields and source bounds (`FRM07`) given the present size.
The executor (`drawing.puck`) draws graphics passes to the screen or images and refuses compute passes. It records
buffer barriers but allocates only images. Images in one alias group must have disjoint lifetimes. Bind each at
offset zero in one device-local allocation sized for the largest requirement, using a memory type common to all.
The limits are 32 groups, 64 resources, 16 passes, 64 sources and 64 barriers per pass, and 1024 present bytes.
Open: check `FRM03`, `FRM07` and `FRM99` at runtime prepare.

## 5. The frame thread

The platform thread owns the window. The frame thread waits for its start, then for a frame slot and acquisition
(100 ms each). Skip on timeout or when all present fences are busy. Record passes using the prepared program and
the slot selected in §6. Without a matching slot, skip draws needing present fields (`FRM09` on schema mismatch).
On recording or submission failure keep the acquired image and signalled semaphore for retry. Only a successful
submission arms the fence and advances program retirement. Present, bound the queue on this chain via `present_wait2`
(100 ms for `n − 2` when locked or `n − 1` otherwise), poll reports and hand over on resize. Background work,
swapchain and pipeline creation stay off this thread.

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
120  u64 zero
```

GPU end and first pixel stay zero until reported. Every 300 presents `frames.puck` logs a `frames:` summary.
`world uneven by` measures `|Δk_world − Δk_start|`. The log says `n − 2` even when queue depth is one.

## 6. Present timing and pacing

- **Present IDs and timing queue:** present IDs increase strictly from 1 across swapchains. Where the surface reports
  `IMAGE_FIRST_PIXEL_OUT`, the swapchain enables `PRESENT_TIMING` with a 16-slot queue polled non-blocking via
  `vkGetPastPresentationTimingEXT`, preferring a host clock where offered (`src/os/win/README.md`).
- `display_mode` reads `refreshInterval` as unknown at zero, variable at `2^64 − 1` and fixed otherwise.
  `refreshDuration` gives the cycle (shortest on VRR). Stage clocks calibrate to `now_ns`.
Open: scale `QUERY_PERFORMANCE_COUNTER` ticks and detect and engage VRR. Linux reads gamescope's VRR flag in `Os.display_variable`, but the node never asks and Windows returns unknown.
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
- Tick `t` is due at `origin + t / rate`. Compute `at = floor(max(0, due_start − origin − 3 ms) × rate × 65536)`
  with times in seconds. If the newest slot is ahead of `at`, try the preceding publication. For slot `t`, take
  `alpha = clamp(at − t × 65536, 0, 65536)`. It shows ticks `t − 1` to `t`, one tick behind. Scan-out motion error
  is `|Δfirst_pixel − Δdue_start|`.

## Refusals

| Code | Text |
|---|---|
| `FRM03` | `push block of {size} bytes is over 128; move data to a uniform or storage buffer` |
| `FRM05` | `magic is not PUCKFRM version 1; this is not a frame program, or it is from a newer composer` |
| `FRM07` | `pass {i}'s push source {k} reads {from}..{end} of a {size}-byte {place} or writes past the push block; recompose the plan` |

## Vectors

[`calls/`](vectors/README.md#calls) pins recorded Vulkan driver calls, [`frame/`](vectors/README.md#frame) pins frame
programs and refusals, and [`scanout/`](vectors/README.md#scanout) pins present-timing validation traces.
