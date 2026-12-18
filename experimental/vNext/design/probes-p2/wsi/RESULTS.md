# WSI probe: an xcb window and a FIFO swapchain on RADV

Slice step 2's risk on Linux, before `os.linux` and `gpu` exist: a window through libxcb alone (dlopen and function
pointers, as `os.linux` will), `VK_KHR_xcb_surface`, a FIFO swapchain cleared with dynamic rendering and
synchronization2. Each present carries a present id and a present fence; the frame thread paces on frame n − 2
(spec/frame.md §1, §5, §6). Three threads:

- the **platform** thread owns the window and its events, and asks for a new swapchain when the window size changes;
- the **frame** thread only acquires, records, submits, presents, waits, and polls present fences; it never creates or
  destroys anything and never waits for the device;
- a **worker** builds every swapchain after the first with `oldSwapchain`, and destroys a retired one once all its
  present fences (`VK_EXT_swapchain_maintenance1`) have signalled and the frame thread has waited its last present.

`vkCreateSwapchainKHR` needs `oldSwapchain` externally synchronized, so the frame thread hands the current swapchain to
the worker right after that frame's pacing wait. It switches at the next frame boundary.

600 frames in four phases: as opened (640×360); four resizes, to 960×540, 800×450, 1280×720 and 960×540 at frames
200, 250, 300 and 350; minimized by ICCCM `WM_CHANGE_STATE` IconicState (frame 400); restored by `xcb_map_window`
(frame 500).

Measured on the Steam Machine on 2026-12-18:

- RADV NAVI33, Mesa 26.2.0-devel, loader 1.4.350.
- SteamOS with KDE Plasma on Wayland. The probe runs through **XWayland** (`XDG_SESSION_TYPE=wayland DISPLAY=:0
  WAYLAND_DISPLAY=wayland-0`, kwin_wayland), on a 2560×1440 display at 60 Hz.

```sh
puck lease build --holder vnext-p2-steam -- dotnet build experimental/vNext/design/probes-p2/wsi -c Release -o /tmp/vnext-wsi
puck lease gpu --holder vnext-p2-steam -- dotnet /tmp/vnext-wsi/wsi.dll
puck lease gpu --holder vnext-p2-steam -- env VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation dotnet /tmp/vnext-wsi/wsi.dll
```

The validation run (VK_LAYER_KHRONOS_validation 1.4.350.1) reports nothing.

## Numbers

| Phase | present_wait completion → completion (ms), median / p99 / max | vkQueuePresentKHR call → call (ms), median / p99 / max | present call → its wait returns (ms), median | frame thread CPU per frame (ms), median / p99 |
|---|---|---|---|---|
| opened, frames 0–199 | 16.681 / 17.929 / 18.372 | 16.683 / 18.083 / 18.400 | 49.8 | 0.276 / 1.277 |
| four resizes, 200–399 | 16.677 / 18.156 / 18.660 | 16.675 / 20.204 / **21.543** | 49.8 | 0.203 / 0.700 |
| minimized, 400–499 | 17.271 / 17.618 / 17.618 | 17.281 / 19.974 / 19.974 | 51.6 | 0.281 / 0.691 |
| restored, 500–599 | 16.680 / 33.487 / 33.487 | 16.675 / 33.556 / 33.556 | 49.8 | 0.222 / 0.408 |

- **The resize phase loses no refresh.** The call-to-call maximum across four resizes is 21.5 ms, under 1.5 refreshes.
  The 598 waited presents (of 600) show no two consecutive presents more than 1.5 refreshes apart during the resizes.
  The one such gap in the run is the restore from minimize (33.5 ms, ids 504→505), when the window reappears.
- **Swapchain builds:** 11 builds in all, the initial one and ten on the worker (two per resize, plus one each for
  minimize and restore). `vkCreateSwapchainKHR` takes 1.7–2.8 ms, with views and semaphores 1.9–2.8 ms. The frame thread's
  handover waits 2.6 ms median, 3.2 ms at most.
- **Retirement:** each old swapchain is destroyed by the worker 14–50 ms after the switch, once its present fences have
  signalled. None remained at exit, and the device was never waited idle while running.
- **Across a switch,** the last present on the old swapchain and the first on the new complete 0.1–0.3 ms apart after
  the first build of a resize. So the old swapchain's last frame is superseded at once, a one-frame content skip, never a
  frame shown twice. After the second build they complete exactly one refresh apart.

## Before: the frame thread rebuilding behind a device wait (the first version of this probe)

With present_id and present_wait (version 1), one resize at frame 200, and the frame thread rebuilding with
`vkDeviceWaitIdle`, each rebuild took 16.4–17.6 ms on the frame thread. It lost a refresh: call-to-call 31.9 ms at most
in the resize phase. An intermediate version moved the build to the worker but kept present_wait version 1. The handover
then took 2.2 ms, but the frame thread could not pace on the two frames still queued on the retired swapchain
(`VUID-vkWaitForPresentKHR-swapchain-04997`), ran ahead, and then blocked about 31 ms. Its call-to-call maximum stayed
at 31–32 ms, and three to four frames completed within one or two refreshes at each switch. **Pacing straight through a
replacement needs `VK_KHR_present_wait2`,** whose `vkWaitForPresent2KHR` allows a retired swapchain. The xcb surface
reports `presentId2Supported` and `presentWait2Supported`.

## Findings

1. **Resize:** acquire and present return `VK_SUBOPTIMAL_KHR`, never `VK_ERROR_OUT_OF_DATE_KHR`. Mesa's xcb WSI does so
   twice per resize, the second time on the swapchain already built for the new size (about three frames later), so
   each resize costs two builds. Rebuilding on `ConfigureNotify` or only on `SUBOPTIMAL` gives the same two builds.
2. **Minimize, under KWin and XWayland:** the window unmaps (UnmapNotify), but its surface keeps its extent and FIFO
   keeps completing presents at about 60 Hz (17.3 ms median). Nothing blocks and no 100 ms timeout fires. Minimizing
   and restoring each return `VK_SUBOPTIMAL_KHR` once, and each one rebuilds at the same size. gamescope (Game Mode) and
   native Wayland are untested.
3. **Present timing:** `VK_EXT_present_timing` is advertised by the device, but on this **xcb surface**
   `VkPresentTimingSurfaceCapabilitiesEXT.presentTimingSupported = false` (vulkaninfo 1.4.350). On the same GPU's
   **Wayland** surface it is `true`, with the stages `QUEUE_OPERATIONS_END` and `IMAGE_FIRST_PIXEL_OUT`. Under XWayland,
   `present_ns` is when the wait returns (XWayland's completion, about three refreshes after the present call with four
   images), not scan-out.
4. **Formats:** the xcb surface offers `B8G8R8A8_SRGB` and `B8G8R8A8_UNORM` only. Its present modes are IMMEDIATE,
   MAILBOX, FIFO and FIFO_RELAXED. `minImageCount` is 3 and `maxImageCount` 0 (no limit), so the swapchain has 4
   images. Composite alpha is OPAQUE | INHERIT.
5. **Threads:** xcb serves the platform thread and, through Mesa, the frame and worker threads together, with no locking
   of ours.

## What it needed (M6)

- **Ours:** `libxcb.so.1` and `libvulkan.so.1`, plus libc's `clock_gettime` and `free`.
  - xcb: `xcb_connect`, `xcb_connection_has_error`, `xcb_get_setup`, `xcb_setup_roots_iterator`, `xcb_generate_id`,
    `xcb_create_window`, `xcb_change_property`, `xcb_intern_atom` and `_reply` (`WM_PROTOCOLS`, `WM_DELETE_WINDOW`,
    `WM_CHANGE_STATE`), `xcb_map_window`, `xcb_configure_window`, `xcb_send_event`, `xcb_poll_for_event`,
    `xcb_flush`, `xcb_destroy_window` and `xcb_disconnect`.
- **Vulkan instance extensions:** `VK_KHR_surface`, `VK_KHR_xcb_surface`, `VK_KHR_get_surface_capabilities2` and
  `VK_EXT_surface_maintenance1`.
- **Vulkan device extensions:** `VK_KHR_swapchain`, `VK_KHR_present_id2`, `VK_KHR_present_wait2` and
  `VK_EXT_swapchain_maintenance1`.
- **Features:** `synchronization2` and `dynamicRendering` (1.3 core), `presentId2`, `presentWait2` and
  `swapchainMaintenance1`.
- **Mapped into the process by the loader and RADV,** besides .NET's own:
  - the loader and driver: `libvulkan.so.1.4.350`, `libVkLayer_MESA_device_select`, `libvulkan_radeon`, `libdrm` and
    `libdrm_amdgpu`;
  - the WSI: `libxcb`, `libX11-xcb`, `libxcb-dri3`, `libxcb-present`, `libxcb-sync`, `libxcb-xfixes`, `libxcb-randr`,
    `libxcb-shm`, `libxcb-keysyms`, `libxshmfence`, `libXau` and `libXdmcp`;
  - `libwayland-client`, which RADV links even for an xcb surface, then `libudev`, `libexpat`, `libelf`,
    `libSPIRV-Tools`, `libstdc++`, `libffi`, `libz` and `libzstd`.
  - No `libX11.so.6` (Xlib) was loaded.

## Under gamescope (the Deck's Game Mode compositor), nested

`gamescope -w 1280 -h 800 -W 1280 -H 800 -r 60 -- dotnet /tmp/vnext-wsi/wsi.dll` (gamescope 3.16.30.2, nested in the
KDE session through its Wayland backend; same probe, same build, under the GPU lease).

- **What the probe gets:** gamescope's own XWayland (`DISPLAY=:1`, `XDG_SESSION_TYPE=x11`, X.Org 11.0, a 1280×800
  screen) with `GAMESCOPE_WAYLAND_DISPLAY=gamescope-0` and `ENABLE_GAMESCOPE_WSI=1`. The probe still asks for an xcb
  surface. The implicit layer **`VK_LAYER_FROG_gamescope_wsi_x86_64` is loaded** (`libVkLayer_FROG_gamescope_wsi_x86_64.so`
  is mapped; the loader inserts it first). It turns the xcb window into a gamescope Wayland surface ("Made gamescope
  surface for xid: 0x400000 ... wayland surface res id: 6") and logs "Forcing on VK_EXT_swapchain_maintenance1".
- **Surface:**
  - formats B8G8R8A8_SRGB, B8G8R8A8_UNORM, R8G8B8A8_SRGB, R8G8B8A8_UNORM, R16G16B16A16_SFLOAT and four 10-bit packed
    formats (97, 91, 64, 58), each in SRGB_NONLINEAR and PASS_THROUGH, and the first is taken;
  - present modes MAILBOX and FIFO only;
  - `minImageCount` 3 and `maxImageCount` 0, so 4 images; composite alpha OPAQUE | PRE_MULTIPLIED;
  - `presentId2Supported` 1, `presentWait2Supported` 1, and **`presentTimingSupported` 1** with stage queries
    QUEUE_OPERATIONS_END | IMAGE_FIRST_PIXEL_OUT (0x5). The same probe query under KWin's XWayland gives
    `presentTimingSupported` 0. Under gamescope an xcb client can have scan-out timestamps.

| Phase (gamescope) | present_wait completion → completion (ms), median / p99 / max | vkQueuePresentKHR call → call (ms), median / p99 / max | present call → its wait returns (ms), median | blocked in acquire (ms), median | blocked in present_wait (ms), median |
|---|---|---|---|---|---|
| opened, frames 0–199 | 16.688 / 17.207 / 17.504 | 16.686 / 31.380 / 32.538 | 33.6 | 15.99 | 0.15 |
| four resizes, 200–399 | 16.678 / 17.105 / 17.122 | 16.667 / 32.719 / 32.997 | 33.6 | 15.98 | 0.21 |
| "minimized", 400–499 | 16.681 / 16.835 / 16.835 | 16.673 / 32.715 / 32.715 | 33.6 | 15.99 | 0.17 |
| "restored", 500–599 | 16.679 / 16.870 / 16.870 | 16.682 / 17.033 / 17.033 | 33.6 | 15.98 | 0.25 |

- **Pacing moves to acquire.** Under gamescope the frame thread blocks about 16 ms in `vkAcquireNextImageKHR`, and the
  present_wait on n − 2 returns at once. Under KWin it is the other way round. The present-to-wait time is two refreshes
  (33.6 ms), not three.
- **No frame is shown twice in any phase.** The completion-to-completion maximum is 17.5 ms over 598 waited presents.
  The occasional 31–33 ms call-to-call gap (about 1 % of frames, in every phase including the first) does not appear in
  the completions, so the frames stay queued: it is the layer's pacing at acquire, not a missed refresh. 600 frames ran
  in 9.70 s.
- **Resize:** gamescope applies the nested window's `xcb_configure_window` (a ConfigureNotify of the new size comes
  back). It scales the window to its output. Present then returns **`VK_ERROR_OUT_OF_DATE_KHR` once per resize**, never
  SUBOPTIMAL, so each resize costs one build. The initial `vkCreateSwapchainKHR` takes 12.1–12.8 ms; rebuilds take
  0.65–0.90 ms, with a 0.8–1.0 ms handover. Present fences retire the old swapchain 1.2–2.2 ms after the switch. Across
  each switch the last old and first new presents complete 0.7–0.8 refreshes apart, which is continuous.
- **gamescope logs `wlserver: create_swapchain: Surface already had a gamescope_swapchain! Warning!`** on every rebuild
  with `oldSwapchain`, while the old swapchain still exists, and then retires the old one. Nothing visible follows.
- **Minimize:** there is no window manager in gamescope, so the ICCCM `WM_CHANGE_STATE` request does nothing (no
  UnmapNotify). Restoring is a map of an already-mapped window. Both phases simply keep presenting.
- **Validation** (`VK_LAYER_KHRONOS_validation` 1.4.350.1, which the loader inserts **below** the gamescope layer)
  reports 20 × `VUID-VkSwapchainPresentModeInfoKHR-swapchainCount-arraylength` and 20 × `…-swapchainCount-07760` on
  `vkQueuePresentKHR`: a `VkSwapchainPresentModeInfoKHR` with `swapchainCount` 0. The probe never chains that
  structure, so it is the layer's injection (inferred from its "Forcing on VK_EXT_swapchain_maintenance1"). The probe's
  own calls validate clean under KWin.
- `vulkaninfo` itself crashes with SIGSEGV under this nested gamescope after "[Gamescope WSI] Failed to get Wayland
  objects", so the surface facts above come from the probe's own `vkGetPhysicalDeviceSurfaceCapabilities2KHR` query.

## Gaming Mode

The Steam Machine and the Deck are played in Gaming Mode, where gamescope is the session compositor. Desktop Mode is
only for the Claude CLI. So gamescope is the players' environment, and the nested runs above and below are the closest
stand-in this machine offers without changing its session. All three runs use `-w 1280 -h 800 -W 1280 -H 800 -r 60`.

**The surface goes through `VK_LAYER_FROG_gamescope_wsi` (the XWayland bypass).** In both windowed and fullscreen
runs, the implicit layer is loaded and turns the client's xcb window into a gamescope Wayland surface: "Made gamescope
surface for xid ... wayland surface res id". `ENABLE_GAMESCOPE_WSI=1` is set by gamescope for its children. What the
layer reports, compared with the same client with the layer turned off (`ENABLE_GAMESCOPE_WSI=0`, plain XWayland inside
gamescope):

| | through the layer, windowed | through the layer, fullscreen | without the layer |
|---|---|---|---|
| presentId2Supported / presentWait2Supported | 1 / 1 | 1 / 1 | 1 / 1 |
| presentTimingSupported (stage queries) | **1** (QUEUE_OPERATIONS_END, IMAGE_FIRST_PIXEL_OUT) | **1** (same) | 0 |
| formats | 9, in SRGB_NONLINEAR and PASS_THROUGH | same | B8G8R8A8_SRGB, B8G8R8A8_UNORM |
| present modes | MAILBOX, FIFO | MAILBOX, FIFO | IMMEDIATE, MAILBOX, FIFO, FIFO_RELAXED |
| where the frame thread blocks | acquire, 16.0 ms | acquire, 16.0 ms | present_wait, 16.25 ms |
| present call → its wait returns, median | 33.6 ms | 33.5 ms | 49.6 ms |
| present_wait completion → completion, max over 598 | 17.5 ms | 17.2 ms | 22.2 ms (one late frame at a resize) |
| frames shown twice | none | none | none |
| on a resize | OUT_OF_DATE once, one build | see below | SUBOPTIMAL twice, two builds (one `vkCreateSwapchainKHR` took 21.1 ms) |
| initial `vkCreateSwapchainKHR` | 12.1–12.8 ms | 6.8 ms | 8.2 ms |

**Fullscreen at the output size, as Gaming Mode runs games** (`--force-windows-fullscreen`):
- gamescope sizes the client's window to the nested display: 1280×800 from the first ConfigureNotify, and the
  surface's current extent is 1280×800.
- Each scripted `xcb_configure_window` brings back a ConfigureNotify of the requested size, then at once one of
  1280×800. The window never changes size.
- The probe rebuilds on each size change it sees, so it built 7 swapchains, all 1280×800 (handover 0.77 ms median),
  plus four OUT_OF_DATE results.
- A real `os.linux` should rebuild only when the surface's current extent differs from the swapchain's: in Gaming Mode
  a game never gets a size of its own choosing.
- Presentation is unaffected: no frame shown twice, completion-to-completion max 17.2 ms, 600 frames in 9.50 s.

**What a nested gamescope cannot show about a real Gaming Mode session:**
- **DRM master and the embedded backend.** Nested, gamescope presents into a window of KDE's compositor, through its
  Wayland backend ("xdg_backend: Changed refresh to: 59.951hz"). In Gaming Mode it owns the display through DRM/KMS:
  direct scan-out of a fullscreen client's buffers, hardware planes and its own vblank timing. Our present-to-wait
  times and IMAGE_FIRST_PIXEL_OUT stamps here include KDE's compositing; there they would not.
- **The Steam overlay and Steam integration.** No `-e`/`--steam`, no Steam client, no overlay planes, no app id: the
  layer reports "steam app id: 0" and "Atom of T was wrong type". Focus and app switching are not exercised.
- **Refresh changes.** The Steam refresh slider (the Deck's 40–60 Hz, or the Steam Machine's display modes), VRR
  (`--adaptive-sync`) and mode changes mid-session were not tried. Only a fixed 60 Hz nested refresh ran.
- **The frame limiter.** Steam's per-game frame limit (gamescope's `--framerate-limit`) and its interaction with FIFO and
  present_wait pacing were not tried.
- **HDR output** (`--hdr-enabled`, which the layer reports off), mangoapp, display rotation on the Deck, suspend and
  resume, and controller input routed by Steam.
- **The Deck's hardware** (Van Gogh, 1280×800 panel): everything here ran on the Steam Machine's NAVI33.

## Not tested

- A user clicking close: the `WM_DELETE_WINDOW` path is wired but was not triggered.
- `VK_ERROR_OUT_OF_DATE_KHR` under KWin's XWayland, where it never occurred (gamescope returns it once per resize, above).
- gamescope as the session compositor (Game Mode on the device, embedded DRM backend), the Deck, and a native Wayland
  surface; here gamescope ran nested in KDE.
- Other monitors, VRR and HDR.
- The no-`swapchain_maintenance1` fallback (retiring by the timeline).
- Device loss.
