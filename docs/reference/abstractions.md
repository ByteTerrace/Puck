# Seam abstractions

Puck.Abstractions is the engine's neutral contract layer: the backend- and
platform-agnostic interfaces and small value types that everything else in the
engine is written against. A render node asks for a *surface presenter*, not for
Vulkan or Direct3D 12; a host drives an *`IMachineRuntime`*, not a specific
emulator; a component allocates through an *`IAllocator`*, not through a
particular platform heap. The concrete implementations live in the backend,
platform, and content projects; this project is only the shape they agree on.

It sits at the bottom of the dependency graph beside Puck.Maths, the one engine
project it references, so every other project can reference it without pulling
in a backend or a host. That is the whole point: the seam is what lets a Vulkan and a
Direct3D 12 backend, a Windows and a Linux window, or a real machine and a
headless stand-in be swapped without touching the code that drives them.

## Key features

- *One seam per capability:* presentation, windowing, machine runtimes, GPU
  compute, capture, recording, lamp arrays, allocation, pacing, and work
  counting each get a small, explicit contract instead of a concrete
  dependency.
- *Backend- and platform-neutral:* no GPU API types, no OS handles in the public
  surface—those stay inside the backend and platform projects that implement
  these interfaces.
- *One extension contract:* `IPuckExtension`, `PuckExtensionSet`, and the
  `[PuckExtension]` attribute let any host compose installed capabilities the same
  way; [Extensions](extensions.md) explains the model.
- *Bottom of the dependency graph:* references only Puck.Maths, another leaf,
  so it can be shared everywhere without creating a cycle or dragging in a
  backend.
- *Value types carry no behavior:* the records and enums here (surface formats,
  present modes, lamp colors, pad state) are plain data the contracts exchange.
- *Determinism-friendly by construction:* the machine and pacing seams
  are shaped around whole-tick, host-owned advancement rather than wall-clock
  callbacks.

## The contract seam

Shared code depends *down* onto a contract; a backend, platform, or host
implements it *up*. Nothing in this project reaches sideways to another engine
project.

```mermaid
graph TD
    subgraph Consumers ["Consumers — depend on the contract"]
        Host["🎛️ Hosts &amp; render nodes"]
        World["🌍 World &amp; content"]
    end
    subgraph Abstractions ["Puck.Abstractions — the neutral contracts"]
        Present["🖼️ ISurfacePresenter · Surface"]
        Window["🪟 INativeWindow · IClipboardService"]
        Machine["🕹️ IMachineRuntime · IMachineLink"]
        Compute["⚙️ IGpuDeviceContext · GpuDeviceServices"]
        Mem["🧵 IAllocator · pacing"]
    end
    subgraph Implementors ["Implementors — satisfy the contract"]
        Vk["Vulkan / Direct3D 12 backends"]
        Plat["Windows / Linux platforms"]
        Brick["GamingBrick machines"]
    end
    Consumers --> Abstractions
    Implementors --> Abstractions
```

## What each group contracts

| Group | Primary contracts | Implemented by |
|---|---|---|
| **Presentation** | `ISurfacePresenter`, `Surface` (whose format is a `GpuPixelFormat`: `R8G8B8A8Unorm` or `B8G8R8A8Unorm`, and for CPU pixels or a same-device image also `R16G16B16A16Float` or `R32G32B32A32Float`), `DisplayOutput`, `DisplayColorSpace`, `PresentMode`, `PresentationOptions`, present-timing and device-lost feedback, `PresentationWork` (a presenter's counter source: `presentation.skipped` for presents it skipped, `presentation.cleared` for cleared frames it presented in place of a surface it could not draw, which `Surface.ReplacesShown` asks of it) | the GPU backends and their presentation projects |
| **Windowing** | `INativeWindow`, `INativeWindowFactory`, `IClipboardService`, per-platform `NativeSurfaceBinding` (Win32, Wayland, Xcb, Vi) | `Puck.Platform` |
| **Machines** | `IMachineRuntime`, `IMachineEngine`; optional `IMachineVideoOutputs`, `IMachineAudioOutputs`, `IMachineInputPorts`, `IMachineContentSlot`, `IMachineLink`, `ITimeTravelMachine`, `IReconfigurableMachine`, and descriptor-validated `IMachineOperationProvider` | the GamingBrick emulators and other hosted machines |
| **Gpu** | `IGpuDeviceContext`, whose `Services` (`GpuDeviceServices`: the recorder, bindings, queue submitter and every factory, each bound to the context and taking no device argument) the backend creates with the context and every consumer reaches the device through, whose `Identity` (`GpuDeviceIdentity`: backend, adapter, PCI ids, driver and API versions) the backend records when it creates the device, for readouts only, whose `Capabilities` (`GpuDeviceCapabilities`: descriptor sets or root-signature words, push-constant bytes, constant-buffer view bytes, per-stage descriptor limits, and Direct3D 12's binding tier, root signature version, shader model and heap sizes) it records beside the identity, and whose `MemoryProfile` (`GpuMemoryProfile`: coherent unified memory, device-local bytes, the largest device-local heap, host-visible device-local bytes, unified memory) it fills at the same time for residency; `GpuResidency.Select`, the pure choice of a `GpuResidencyPolicy` (in place, ring or staged) from a profile and a region's size; `GpuRegion`, a region the host writes and GPU work reads under any policy, with `GpuUploadRuns` tracking the ranges each buffer owes; `GpuCreationFaults`, the creation faults each backend passes its services through, which fail the nth creation of a `GpuCreationKind` with `GpuCreationFaultException` when the operator's `gpu.faults` verb arms them; `GpuCreationScope`, the objects an owner creates while it is built, released newest first when the build throws before it completes | the GPU backends; `GpuResidency`, `GpuRegion`, `GpuCreationFaults` and `GpuCreationScope` are backend-neutral |
| **Counting** | `WorkKind` (each kind declares its `WorkClass`: deterministic, per-backend-deterministic or pacing), `WorkCount`, `IWorkCounterSource` (each source has a stable dotted `Name`), `WorkCounterSet` (a named source over a fixed list of kinds that any thread counts into), `ShardedWorkCounterSet` (the same for a per-query hot path: each counting thread writes a single-writer shard with plain stores, a read sums the live shards through a `ForwardingWorkCounterSource`, and an exited thread's shard is retired with its totals carried), `WorkCounterSources` (the shared `TryReadSingle` a source that counts exactly one kind answers `TryRead` with), `ForwardingWorkCounterSource` (one stable source over the instances its owner replaces or runs side by side, summing the live ones and carrying each retired instance's totals), `AllocationWindow`, `WorkCounterWindow` (a work window over any set of sources: `Open` records every kind and clears the peaks, `Moved` lists each count that recorded work since, a total by its difference and a peak by its value), and `WorkCounterReport`, the text and JSON form every counter readout prints; for GPU work, `GpuWorkLedger`, `GpuWorkSample`, the pass-through wrappers of `GpuWorkCounting`, `GpuWorkReport`, and `IGpuWorkRegistry`, the host's list of render nodes | any engine service that counts deterministic work; render nodes for GPU work; `world.counters` reads both |
| **Sources** | `ImageSourceDescriptor` (producer, transport, extent, `ImagePixelFormat`, `ImageColorEncoding`, `ImageSourceCadence`, `ImageSourceStamp`, `ImageContentClass`, capture fill), `IImageSourceProducer` and `ImageSourceProducerRegistry<TProducer>` (producers by id), `ImageSourceUploadLayout` (an uploaded source's region), `ImageSourceConversion` (the CPU reference of the shipped conversion kernels), `IImageSourceReference` and `ImageSourceVerdict` (the exact verdict of a deterministic source) | the World's image producers; the conversion kernels in `Puck.Shaders` |
| **Capture / Recording** | `IFrameCaptureSource`, `ICaptureSink`, `IVideoEncoder`, `IAudioCaptureSource`, `RecordedPacket` | `Puck.Platform` and `Puck.Recording` |
| **Lighting** | `ILampArrayDevice`, `LampColor`, `LampInfo`, `LampPurposes` | `Puck.Platform` |
| **Memory / Pacing** | `IAllocator`, `IPrecisionWaiter`, `IDisplayTimingInfo` | `Puck.Platform` |

## Writing and locking files

Three file-system primitives sit at the bottom of the graph so every project
reaches them; a second implementation of any of them is a defect.

`Puck.Confinement.AtomicFile` replaces one file so that a reader, or a process that crashes
mid-write, never finds half of it behind the real name. `WriteAllBytes` and
`WriteAllText` take the whole content; `Write` hands a stream to a writer that
produces it incrementally. Each writes a uniquely named temporary file beside the
destination, flushes it to disk, and renames it over the destination:

```csharp
AtomicFile.WriteAllText(
    contents: manifest.Version,
    path: Path.Combine(cacheRoot, "current"));
```

A missing parent directory is created. A write that fails at any step, including
a writer that throws, leaves the old file in place and deletes its temporary
file. A reader that holds the old file memory-mapped keeps seeing the old bytes
and does not block the replacement: when Windows refuses the rename over a
mapped file, `AtomicFile` falls back to `File.Replace`, which moves the old file
aside. On Unix the replacement keeps the destination's file mode, or takes the
`unixCreateMode` the caller names, such as owner-only for a private key;
`CopyIfChanged` copies a file over such a destination with the source's mode,
so an installed executable laid elsewhere stays executable. A
destination spelled in another case than the entry a case-insensitive file
system already holds keeps that entry's name.

`FileLock` is the one exclusive lock file: an open handle the operating system
releases however its holder ends. `TryAcquire` takes it once and returns `null`
when another process holds it; `Acquire` and `AcquireAsync` poll with an optional
deadline and a cancellation token; `TryAcquireShared` takes a shared hold that
only an exclusive holder refuses. Only a sharing violation (Windows) or
`EWOULDBLOCK` (Unix) counts as another holder. A path that cannot be created, a
full disk or a refused permission throws at once, naming the cause, rather than
waiting out a deadline as if another process held the lock.

`Retry` is the one attempt loop: `Run` blocks between attempts for the
file-system operations a scanner or reader refuses for a moment, and `RetryAsync`
serves the CLI verbs that talk to a remote. The last attempt's exception is the
caller's.

## Depending on a contract

Machine content admission is also a host-selected contract:
`IMachineContentAdmissionPolicy` evaluates pinned bytes and provider-verified
source formats. `MachineContentAdmissionPolicy` supplies open, format-based,
and exact executable-hash modes. See the [GamingBrick preset and host
obligations](../emulation/shared/machine-hosting.md#host-selected-content-admission).

Consumers take the interface and stay ignorant of the implementation. A render
node that needs to present a frame asks for an `ISurfacePresenter`; whichever
backend the host composed in satisfies it.

```csharp
using Puck.Abstractions.Presentation;

// The render node holds the neutral seam, never a backend type.
public sealed class RenderNode(ISurfacePresenter presenter)
{
    public void Present(Surface surface) =>
        presenter.Present(surface: surface);
}
```

The composition root—`Puck.Launcher` or `Puck.World`—is the one place that
chooses the concrete `ISurfacePresenter`, `INativeWindowFactory`, and machine
implementations and hands them to the code that only knows the contracts.

## GPU object names

Every object a GPU backend creates carries a debug name taken from its creator,
a `GpuObjectName` passed to the creating member of `GpuDeviceServices`. The
name joins the owner (an SDF engine, a graph instance, a package), the part of
it the object is (a table, a pipeline, a pass), an optional detail within that
part, and an index for one of several alike, usually a frame slot:
`sdf.world/program[1]`, `overlay/pass`, or `sdf.world/region-copies` for a
pool. A name holds no handle, counter or clock, so an object has the same name
on every run. How each backend applies names, and when, is on its page:
[Direct3D 12](../rendering/directx.md#debug-names) and
[Vulkan](../rendering/vulkan.md#debug-names).

## Where the implementations live

- **GPU backends**—`Puck.Vulkan`, `Puck.DirectX` and their `*.Presentation`
  projects implement `ISurfacePresenter`, `IGpuDeviceContext`, and the services
  in its `GpuDeviceServices`.
- **Platform**—`Puck.Platform` implements windowing, clipboard, capture, lamp
  arrays, allocation, and pacing against the current OS.
- **Machines**—`Puck.HumbleGamingBrick` and `Puck.AdvancedGamingBrick`
  implement runtime and optional hardware/presentation contracts; `Puck.Hosting` drives them.
