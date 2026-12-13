# Media (audio & recording) and platform seams

## Audio and recording

- **Current owners:** `Puck.Audio`, `WorldAudioDirector`, `WorldVoicePatchFactory`, `MusicDirector`, `MusicClock`, `VoiceBabbler`, `TextSpeechSource`; recording uses `RecordingDocumentValidator`, `RecordingSession`, `FrameSlotQueue`, and `MatroskaMuxer` in `Puck.Recording`.
- **Invariants:**
  - Feed audio cues from the delivered view of authority so remote listeners hear the same events as local ones.
  - When an audio endpoint fails, let the pump park and retry rather than throwing down the host.
  - A full recording slot queue drops and counts incoming frames; keep AV1 framing through `Av1Obu.TryRead`.
- **Commands:** `audio.render` (offline speech), `audio.mix.render` (world mix), `capture.start` / `capture.status` / `capture.stop` (windowed clip; wall clock default, simulation clock for deterministic silent clips), and `world.screenshot` for stills. See [console commands](../../../../docs/reference/commands.md), [audio](../../../../docs/reference/audio.md), and [recording](../../../../docs/reference/recording.md).

## Platform seams (OS windowing, pacing, capture, probes)

- **Current owners:** `Puck.Platform` defines backend-neutral contracts; `Puck.Platform.Windows` and `Puck.Platform.Linux` provide Win32/Wayland/XCB implementations with OS guards at the composition root.
- **Host pacing:** `HostWaits`, `IPrecisionWaiter`, `Win32HighResolutionWaitableTimer`, and `PresentPacingPolicy` select swap-wait vs. timer pacing; `WindowHostPresentation` always throttles skipped presents. See [host pacing](../../../../docs/reference/hosting.md#host-pacing).
- **Camera, desktop capture & probe kernels:**
  - Retain shared texture slots until GPU retirement; drop new frames when all slots are busy.
  - Camera probes run on the camera graph's D3D11 device (`Win32D3D11ProbeKernel`, `.dxbc`, Windows only); view/probe triggers run on the render device (`GpuDeviceProbeKernelHost`, `.dxil` on D3D12 / `.spv` on Vulkan via `ProbeKernelBindings`). See [probe kinds](../../../../docs/reference/shaders.md#probe-kinds-puckprobemanifestv1).
  - Return an empty list for a clean scan with zero cameras (raise on scan failure); keep native camera work on its owner thread and join on disposal; register a declining service with reason on unsupported hosts.
  - Keep relative mouse motion separate from OS cursor position; query display refresh/output facts through the display probe.
- **Docs:** [Hosting reference](../../../../docs/reference/hosting.md), [`Puck.Platform`](../../../../src/Puck.Platform/README.md), [`Puck.Platform.Windows`](../../../../src/Puck.Platform.Windows/README.md), [`Puck.Platform.Linux`](../../../../src/Puck.Platform.Linux/README.md).
