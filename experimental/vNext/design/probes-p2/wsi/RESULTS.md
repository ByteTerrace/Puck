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

## Not tested

- A user clicking close: the `WM_DELETE_WINDOW` path is wired but was not triggered.
- `VK_ERROR_OUT_OF_DATE_KHR`, which never occurred.
- gamescope or Game Mode, the Deck, and a native Wayland surface.
- Other monitors, VRR and HDR.
- The no-`swapchain_maintenance1` fallback (retiring by the timeline).
- Device loss.
