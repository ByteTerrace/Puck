# Puck.Platform

The OS-neutral half of native windowing and platform capture: contracts only,
plus the pieces that need no OS-specific code at all.

## What lives here

- **Windowing contracts**—`INativeWindow`, `INativeWindowFactory`,
  `INativeWindowPlacement` (a running window's size, position, monitor and
  fullscreen mode, which `world.window` drives through `Puck.Launcher`'s
  `HostWindowPlacement`), `INativeWindowBackend` (the seam `Puck.Platform.Windows`/`.Linux` register
  their concrete window backends against), `IClipboardService`,
  `NativeDisplayEnvironment`/`NativeDisplayKindSelector` (pure environment-variable
  detection), `ConfiguredNativeWindow` (the headless stand-in),
  `NativeWindowOptionsValidator`.
- **Capture contracts**—`ICameraCaptureService`, `INativeImageCaptureService`,
  `IAudioRenderDeviceFactory`/`IAudioRenderDevice`. `ICameraCaptureService.EnumerateDevices`
  reports every attached physical camera as a `CameraDeviceInfo` (a platform-stable
  `Id`, a `Name`, and its `Sensors`) from a completed scan, empty only when the
  machine truly has none; the platform's scan mechanism itself failing throws
  `InvalidOperationException` instead, so a caller never reads a failed scan as
  every camera unplugged. `TryOpenPixels`/`TryOpenShared` open one
  named device's sensors, and the returned `ICameraGraph.DeviceId` echoes back
  which one opened. A successful pixel open has already published a usable host
  frame from every stream; a successful shared open has validated native GPU
  input before the consumer attaches its target textures.
- **Camera discovery polling**—`CameraDeviceScanner` runs at most one
  enumeration on a worker thread and hands completed snapshots back to its
  caller without waiting. The cadence starts after completion; a slow or stuck
  driver cannot queue more scans. Failures stay distinct from an empty device
  list. Disposal ignores a late result without blocking, so the platform service
  must outlive its outstanding scan. Polling and device-table reconciliation
  belong to one caller thread; the worker never mutates a roster or live feed.
- **`Puck.Memory`**—the unmanaged allocator (mimalloc-backed, with a
  tracking wrapper and a plain native fallback), registered via
  `AddPuckAllocator`.
- **Null fallbacks**—`NullClipboardService`, `NullCameraCaptureService`,
  `NullNativeImageCaptureService`, and the declining recording factories
  (`Puck.Platform.Recording.DecliningVideoEncoderFactory`/
  `DecliningAudioCaptureSourceFactory`, which resolve a platform-supplied
  decline reason instead of a missing service), used by
  `Puck.Platform.Linux`'s registration (and by anything that never calls a
  platform-specific registration method at all).
- **Probes contracts** (`Puck.Platform.Probes`)—`ProbeReading`, the
  neutral fixed-point currency between an probe and every binding that
  consumes it, published through the shared `PublishBuffer<ProbeReading>`
  latest-value handoff; `IProbeKernelHost`/`IProbeKernelRun`, the seam a kernel-class
  probe attaches to its host through: a camera graph, or a rendered host
  (`IRenderedProbeKernelHost`) for a kernel whose trigger reads a rendered
  source. On Windows the rendered host is a Direct3D 11 device of its own on the
  render adapter, opened by `IProbeKernelHostService`; elsewhere
  (`NullProbeKernelHostService`) it is `GpuDeviceProbeKernelHost`, which runs the
  kernel's SPIR-V on the render device itself, over rings that never leave it.
  `IProbeKernelHost.BytecodeExtension` names the bytecode each host runs.
  `ProbeKernelRequest.Inputs`
  is a socket list of `ProbeKernelInput` arms—`Sensor` (a camera sensor's
  converted frame), `StrobePair` (that sensor's lit frame and the unlit frame
  kept beside it), `Ring` (an `ISharedSlotRing` of rendered images, e.g. another
  probe's output or an offscreen view export: shared textures a host on another
  device opens read-only, with the shared fence its producer signals, or the
  render device's own images, which `Images` carries), or
  `Unbound` (an optional socket left empty)—flattened to consecutive kernel
  registers (`ProbeKernelInput.RegisterCount`; a `StrobePair` spans two,
  every other arm one), and `ProbeKernelRequest.Trigger` names the socket
  whose new frame starts a cycle. `ProbeTrackPlayer` is the hardware-free
  recorded-reading substitute for a live probe input.

## What does not live here

Every concrete platform backend. `PlatformWindowingServiceRegistration.AddPlatformWindowing`
registers only the neutral pieces above (display probe, platform support, the
window factory); it registers no `IClipboardService` and no window backend.
A composition root pairs it with exactly one of:

- `Puck.Platform.Windows.WindowsPlatformServiceRegistration.AddWindowsPlatformWindowing`
- `Puck.Platform.Linux.LinuxPlatformServiceRegistration.AddLinuxPlatformWindowing`

Camera capture, recording, and audio-render registration follow the same
shape: each platform package carries its own method
(`AddWindowsCameraCapture`/`AddLinuxCameraCapture`,
`AddWindowsRecordingPlatform`/`AddLinuxRecordingPlatform`, and so on), and
this project registers none of them.

`Puck.World`'s `WorldBootComposition`/`Program.cs` show the composition-root
side of this: one `OperatingSystem.IsWindows()` branch per seam, picking
which platform package's method to call.

## Documentation

📚 [Rendering](../../docs/rendering/README.md) · 🛠️ [Contributing to Puck](../../docs/development/contributing.md)
