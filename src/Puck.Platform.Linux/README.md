# Puck.Platform.Linux

The Linux concrete backends behind `Puck.Platform`'s contracts.

## Contents

- **Windowing**—`WaylandNativeWindow`/`XcbNativeWindow` (+ their
  `INativeWindowBackend` wrappers), over `Interop/Libc.cs`,
  `Interop/WaylandClient.cs`, `Interop/Xcb.cs`. `AddLinuxPlatformWindowing`
  also registers `Puck.Platform.NullClipboardService`—there is no Linux
  clipboard backend. Both windows read the keyboard and pointer, naming keys
  and buttons through one evdev table (`EvdevInput`). The Wayland window reads
  the first `wl_seat`'s keyboard through the compositor's xkb keymap
  (`Interop/Xkb.cs`, `libxkbcommon.so.0`) for layout letters, typed text,
  Compose sequences and key repeat, and its pointer with relative motion, wheel
  notches, pointer lock and cursor shapes (`WaylandNativeWindow.Keyboard` and
  `.Pointer`); the X11 window reads keys at their US-layout positions and types
  no text. Touch comes from the seat's `wl_touch` on Wayland and XInput 2.2
  touch events on X11 (`XcbNativeWindow.Touch`, through `libxcb-xinput`,
  which a system without it simply lacks), both into
  `WindowInputQueue.EnqueueContact`. Neither has met a touchscreen yet. Live
  placement (`*.Placement`): the X11 window sizes and moves through
  `ConfigureWindow` and centres on its root screen; the Wayland window takes a
  size and refuses `move` and `center`, since xdg-shell gives a client no
  position to set. The X11 window opens within its screen, and at its screen's
  size, asking for EWMH fullscreen, when it starts fullscreen or runs under
  Gamescope (`LinuxWindowExtent`), where a window of another size is scaled
  down between bars. A desktop X11 window reads the active mode of the output
  covering most of its client area through libxcb-randr when available.
  With no requested size the window manager maximizes the
  window. Wayland requests maximization or fullscreen before its first configure
  and uses the compositor's dimensions. X11 tracks map and unmap events and the window manager's
  `_NET_WM_STATE_HIDDEN` flag, including mapped previews. Wayland takes the
  suspended state from xdg-shell v6 where offered. Earlier versions have no
  such state. Losing focus alone leaves either window visible.
- **Gamepads**—`LinuxInputTransports` builds the gamepad manager over two
  sources: `LinuxHidDeviceSource` (`hidraw`, for the engine's own parsers) and
  `EvdevGamepadSource` (Xbox pads, Steam's virtual pads and any pad the kernel maps
  as a gamepad). `LinuxGamepadRule` gives each physical controller one path and
  says what may be written to it; `LinuxGamepadDirectory` keeps its plan current
  from inotify and Steam's files. The rule and the Deck's shared motion path are in
  [Device input](../../docs/reference/input.md#linux-one-path-for-each-controller).
- **Precise waiting**—`LinuxPrecisionWaiter`, a `clock_nanosleep` on
  `CLOCK_MONOTONIC` behind `Puck.Abstractions.Pacing.IPrecisionWaiter`
  (`AddLinuxPrecisionWaiter`), which the host loop's pacer sleeps on.
- **Audio render**—`PipeWireAudioRenderDeviceFactory` (`AddLinuxAudioRender`)
  behind `Puck.Platform.Audio.IAudioRenderDeviceFactory`: one playback
  `pw_stream` from libpipewire-0.3, loaded when the first stream opens, on a
  `pw_main_loop` the device's own thread runs. The stream offers interleaved
  stereo s16 at the caller's rate, asks for a quantum of the largest fill
  quantum (`node.latency`), and fills each buffer the graph requests directly
  in its mapping. The session manager links it to the default sink and relinks
  it when that changes; a missing library or server declines with a reason, and
  a stream error parks on `Fault`, so the world speaker service plays silent
  and retries.
- **Declining recording**—`AddLinuxRecordingPlatform` registers
  `Puck.Platform.Recording`'s `DecliningVideoEncoderFactory`/
  `DecliningAudioCaptureSourceFactory`: no Linux video-encoder or
  audio-capture backend exists yet, so the recording graph resolves an
  honest decline reason instead of a missing service.

## What is absent

No camera-capture or desktop-capture backend.
`AddLinuxCameraCapture` registers `Puck.Platform.NullCameraCaptureService` and
`NullNativeImageCaptureService` (a probe reading a view or another probe runs on
the Vulkan render device through `GpuDeviceProbeKernelHost`, and only a
camera-triggered probe has no host).

## Verification

Compiles and is exercised by `dotnet build src/Puck.Platform.Linux -c Release`
(no Windows dependency in its closure—enforced by the
`Puck.Platform.Linux` lane profile in `build/Architecture.props`) and by a
WSL2 build of the whole solution—see `src/Puck.Launcher.Linux/README.md`
for the exact commands and what a WSL2 build does and does not prove.
Windowed Wayland/Xcb behavior is verified only on real Linux hardware; the
windowed host has run on a Steam Machine. The
[Linux platform suite](../../tests/Puck.Platform.Linux.Tests/README.md) covers the
gamepad sources, on fakes everywhere and on the running kernel where it offers
`/dev/uinput` and `/dev/uhid`. No physical controller has been read through them.

## Documentation

📚 [Rendering](../../docs/rendering/README.md) · 🛠️ [Contributing to Puck](../../docs/contributing.md)
