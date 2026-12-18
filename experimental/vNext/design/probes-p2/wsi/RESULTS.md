# WSI probe: an xcb window and a FIFO swapchain on RADV

Slice step 2's risk on Linux, before `os.linux` and `gpu` exist: a window through libxcb alone (dlopen and function
pointers, as `os.linux` will), `VK_KHR_xcb_surface`, a FIFO swapchain cleared with dynamic rendering and
synchronization2, presented with `VK_KHR_present_id` and paced with `VK_KHR_present_wait` on frame n − 2
(spec/frame.md §1, §5, §6). A platform thread owns the window and its events; the frame thread only acquires,
records, submits, presents and waits. 600 frames in four phases: as opened (640×360), after a resize to 960×540
(frame 200), minimized by ICCCM `WM_CHANGE_STATE` IconicState (frame 400), restored by `xcb_map_window` (frame 500).

Measured on the Steam Machine on 2026-12-18 (RADV NAVI33, Mesa 26.2.0-devel, loader 1.4.350; SteamOS, KDE Plasma
on Wayland, the probe through **XWayland**: `XDG_SESSION_TYPE=wayland DISPLAY=:0 WAYLAND_DISPLAY=wayland-0`, kwin_wayland;
a 2560×1440 display at 60 Hz).

```sh
puck lease build --holder vnext-p2-steam -- dotnet build experimental/vNext/design/probes-p2/wsi -c Release -o /tmp/vnext-wsi
puck lease gpu --holder vnext-p2-steam -- dotnet /tmp/vnext-wsi/wsi.dll
puck lease gpu --holder vnext-p2-steam -- env VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation dotnet /tmp/vnext-wsi/wsi.dll
```

## Numbers (first run; the validation-layer run agrees within 0.03 ms on every median and reports nothing)

| Phase | present_wait completion → completion (ms) median / p99 / max | present call → its present_wait returns (ms) median / p99 / max | frame thread CPU per frame (ms) median / p99 / max |
|---|---|---|---|
| opened, frames 0–199 | 16.682 / 18.728 / 19.191 | 49.786 / 51.527 / 51.779 | 0.269 / 1.627 / 3.373 |
| resized, 200–399 | 16.690 / 18.091 / 19.346 | 49.801 / 53.032 / 66.385 | 0.276 / 0.390 / 1.980 |
| minimized, 400–499 | 17.346 / 35.335 / 35.335 | 51.808 / 69.917 / 69.917 | 0.268 / 1.555 / 1.555 |
| restored, 500–599 | 16.669 / 33.083 / 33.083 | 49.826 / 66.589 / 66.589 | 0.268 / 1.509 / 1.509 |

600 frames in 9.99 s. Per frame, the frame thread was blocked in acquire 0.07 ms (median), recorded and submitted in
0.11 ms, spent 0.03 ms in `vkQueuePresentKHR` and 16.4 ms blocked in `vkWaitForPresentKHR` (the pacing wait). Every
acquire and present returned `VK_SUCCESS` except three of each `VK_SUBOPTIMAL_KHR`; every present wait returned
`VK_SUCCESS`; no 100 ms timeout fired. "present call → present_wait" is the CPU time from `vkQueuePresentKHR` for id n
to `vkWaitForPresentKHR(n)` returning: about three refresh periods with four images in FIFO. It is when XWayland reports
the image presented, not a scan-out timestamp (see present timing below).

## Findings

1. **Resize:** two frames after the ConfigureNotify, acquire and present returned `VK_SUBOPTIMAL_KHR`, never
   `VK_ERROR_OUT_OF_DATE_KHR`. Rebuilding the swapchain (with `oldSwapchain`) took 17.6 ms, mostly the probe's
   `vkDeviceWaitIdle` before destroying the old one's views and semaphores, and cost one refresh: the call-to-call
   maximum in that phase is 31.9 ms. **frame.md §5 does not say who recreates the swapchain**: the frame thread "never
   creates ... or allocates memory", and recreation does both. Either the spec names recreation as the frame thread's
   one exception, or a worker builds the new swapchain while the frame thread keeps presenting the old one, and the old
   one's resources are retired by present fences (`VK_EXT_swapchain_maintenance1`, present here) rather than a device wait.
2. **Minimize, under KWin and XWayland:** the window unmaps (UnmapNotify), but its surface keeps its 960×540 extent and
   FIFO keeps completing presents at about 60 Hz (17.3 ms median). Nothing blocks or times out. Minimizing and restoring
   each returned `VK_SUBOPTIMAL_KHR` once, which rebuilt the swapchain at the same size. So the spec's 100 ms
   acquire timeout is the path for compositors that stop presenting a hidden window; it was not exercised here.
   gamescope (Game Mode) and native Wayland may differ.
3. **Present timing:** `VK_EXT_present_timing` is advertised by the device, but on this **xcb surface**
   `VkPresentTimingSurfaceCapabilitiesEXT.presentTimingSupported = false` (vulkaninfo 1.4.350). On the same GPU's
   **Wayland** surface it is `true`, with the stages `QUEUE_OPERATIONS_END` and `IMAGE_FIRST_PIXEL_OUT`. Under XWayland
   the probe has `present_id`/`present_wait` only, as frame.md §6 plans: `present_ns` is when the wait returns.
   Scan-out timestamps on Linux would need `VK_KHR_wayland_surface` (a door frame.md §1 does not open today:
   it names xcb).
4. **Formats:** the xcb surface offers `B8G8R8A8_SRGB` and `B8G8R8A8_UNORM` only (no `R8G8B8A8_SRGB`), so frame.md's
   first choice is taken. Present modes: IMMEDIATE, MAILBOX, FIFO, FIFO_RELAXED. `minImageCount` 3 and `maxImageCount`
   0 (no limit), so `minImageCount + 1` = 4 images; composite alpha OPAQUE | INHERIT; current transform identity.
5. **Two threads:** xcb served the platform thread (events and window requests) and the frame thread (the surface,
   through Mesa) together with no locking of ours. libxcb is thread-safe.

## What it needed (M6)

- **Ours:** `libxcb.so.1`, `libvulkan.so.1` (and libc's `clock_gettime` and `free`, for timing and xcb replies).
  xcb functions: `xcb_connect`, `xcb_connection_has_error`, `xcb_get_setup`, `xcb_setup_roots_iterator`,
  `xcb_generate_id`, `xcb_create_window`, `xcb_change_property`, `xcb_intern_atom`/`_reply` (`WM_PROTOCOLS`,
  `WM_DELETE_WINDOW`, `WM_CHANGE_STATE`), `xcb_map_window`, `xcb_configure_window`, `xcb_send_event`,
  `xcb_poll_for_event`, `xcb_flush`, `xcb_destroy_window`, `xcb_disconnect`.
- **Vulkan:** instance `VK_KHR_surface` and `VK_KHR_xcb_surface`; device `VK_KHR_swapchain`, `VK_KHR_present_id` and
  `VK_KHR_present_wait`, with the features `synchronization2`, `dynamicRendering` (1.3 core), `presentId` and
  `presentWait`.
- **What the loader and RADV mapped into the process** besides .NET's own: `libvulkan.so.1.4.350`,
  `libVkLayer_MESA_device_select`, `libvulkan_radeon`, `libdrm`, `libdrm_amdgpu`, `libxcb` and, for the WSI,
  `libX11-xcb`, `libxcb-dri3`, `libxcb-present`, `libxcb-sync`, `libxcb-xfixes`, `libxcb-randr`, `libxcb-shm`,
  `libxcb-keysyms`, `libxshmfence`, `libXau`, `libXdmcp`. Also `libwayland-client` (RADV links it even for an xcb
  surface), `libudev`, `libexpat`, `libelf`, `libSPIRV-Tools`, `libstdc++`, `libffi`, `libz` and `libzstd`. No
  `libX11.so.6` (Xlib) was loaded.

## Not tested

A user clicking close (the `WM_DELETE_WINDOW` path is wired but was not triggered); gamescope / Game Mode; the Deck;
a native Wayland surface; other monitors, VRR or HDR; `VK_EXT_swapchain_maintenance1` present fences; device loss.
