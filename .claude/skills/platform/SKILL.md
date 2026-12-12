---
name: platform
description: "Maps Puck native windows, Win32, Wayland and XCB, displays, precision waits, memory, clipboard, camera, desktop capture and native device registration."
---

# Platform

| Task | Start here |
|---|---|
| Define a native seam | `Puck.Platform` owns neutral interfaces. Implement and register backends in `Puck.Platform.Windows` or `Puck.Platform.Linux`. Put the OS guard at the composition root. |
| Pace a host | `HostWaits` and `IPrecisionWaiter`. Windows supplies `Win32HighResolutionWaitableTimer`. `PresentPacingPolicy` selects the swap wait or timer. `WindowHostPresentation` reads the current `HostFrameRecording` for throughput runs and always throttles a skipped present. [Host pacing](../../../docs/reference/hosting.md#host-pacing) |
| Capture camera or desktop | Follow the platform capture registration and native stream owner. Keep the shared texture slot through GPU retirement. Drop a frame when all slots are in use. |
| Run a probe kernel | `IProbeKernelHost` in `Puck.Platform/Probes`. A camera trigger runs on its camera graph's Direct3D 11 device (`Win32D3D11ProbeKernel`, `.dxbc`, Windows only). A view or probe trigger runs on the render device itself (`GpuDeviceProbeKernelHost`, `.dxil` on Direct3D 12 and `.spv` on Vulkan, under `ProbeKernelBindings`). [Probe kinds](../../../docs/reference/shaders.md#probe-kinds-puckprobemanifestv1) |
| Read mouse, display or window state | Keep relative motion separate from the OS cursor. Obtain refresh and output facts from the display probe. |

Register a declining service and a reason on unsupported hosts. Camera enumeration returns an empty list for a successful scan with no cameras. A failed scan raises an error. Keep native camera work on its owner thread and join it on disposal.

Inspect the host with `puck host load` and `host.log`. Name the backend and device in hardware verification. [Host reference](../../../docs/reference/hosting.md). The [`Puck.Platform`](../../../src/Puck.Platform/README.md), [`Puck.Platform.Windows`](../../../src/Puck.Platform.Windows/README.md) and [`Puck.Platform.Linux`](../../../src/Puck.Platform.Linux/README.md) READMEs hold each seam's contract.

## Route adjacent work

| Skill | For |
|---|---|
| [input](../input/SKILL.md) | Device routing, bindings and haptics. |
| [media](../media/SKILL.md) | Audio, recording and capture queues. |
| [rendering](../rendering/SKILL.md) | GPU image lifetime and presentation. |
