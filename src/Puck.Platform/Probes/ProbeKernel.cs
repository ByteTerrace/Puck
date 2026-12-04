using Puck.Abstractions;
using System.Diagnostics.CodeAnalysis;

namespace Puck.Platform.Probes;

/// <summary>One socket a kernel reads, occupying one or two consecutive <c>t</c> registers in declaration order (see
/// <see cref="RegisterCount"/>).</summary>
public abstract record ProbeKernelInput {
    private ProbeKernelInput() {
    }

    /// <summary>Sums the t-register span of a kernel's declared inputs — a <see cref="StrobePair"/> socket spans two
    /// consecutive registers; every other arm spans one.</summary>
    /// <param name="inputs">The kernel's declared inputs, in socket order.</param>
    public static int RegisterCount(IReadOnlyList<ProbeKernelInput> inputs) {
        var count = 0;

        for (var index = 0; (index < inputs.Count); index++) {
            count += ((inputs[index] is StrobePair)
                ? 2
                : 1
            );
        }

        return count;
    }

    /// <summary>The graph's converted current frame for one sensor — one register.</summary>
    /// <param name="Kind">The sensor whose converted frame is bound.</param>
    public sealed record Sensor(CameraSensor Kind) : ProbeKernelInput;
    /// <summary>A strobing sensor's lit frame and the unlit frame kept before it — two consecutive registers, the
    /// lit frame then the unlit frame.</summary>
    /// <param name="Kind">The strobing sensor.</param>
    public sealed record StrobePair(CameraSensor Kind) : ProbeKernelInput;
    /// <summary>A rendered ring the kernel reads — one register, bound to the ring's latest published slot each cycle,
    /// or no image on a cycle with no published slot yet. A host on a camera graph's device opens the ring's shared
    /// textures read-only; a slot published with a nonzero fence value is read only once the ring's shared fence reaches
    /// it, a wait the host queues ahead of the cycle's dispatch. The render device's own host reads
    /// <paramref name="Images"/> directly, ordered on its queue or behind <paramref name="SharedFence"/> when the ring's
    /// producer ran on another device.</summary>
    /// <param name="Width">The ring's width in pixels.</param>
    /// <param name="Height">The ring's height in pixels.</param>
    /// <param name="Format">The ring's pixel format.</param>
    /// <param name="SharedTargetHandles">The ring's shared textures (opaque NT handles on Windows): one for a view
    /// export, two or more for a probe output; zeros for a ring that stays on the render device.</param>
    /// <param name="Slots">The publication the host acquires the latest completed slot from.</param>
    /// <param name="SharedFenceHandle">The shared fence the ring's producer signals after each write, whose value each
    /// publication names, or zero when every write has finished before it is published, or is queued ahead on the
    /// reader's own queue.</param>
    /// <param name="Images">The ring's images on the render device in slot order, which the render device's host binds,
    /// or <see langword="null"/> for a ring not imported onto the render device.</param>
    /// <param name="ImageLayout">The layout <paramref name="Images"/> rest in between writes, which the render device's
    /// host moves a slot from to read it and back after: <see cref="GpuImageLayout.External"/> for a view export,
    /// <see cref="GpuImageLayout.ShaderReadOnly"/> for a probe output.</param>
    /// <param name="SharedFence">The render device's waitable shared fence for a ring written on another device (a
    /// camera-triggered probe's output), or <see langword="null"/> when writes land on the render device's own queue or
    /// finish before publication.</param>
    public sealed record Ring(int Width, int Height, GpuPixelFormat Format, IReadOnlyList<nint> SharedTargetHandles, ISharedSlotRing Slots, nint SharedFenceHandle, IReadOnlyList<IGpuImage>? Images = null, GpuImageLayout ImageLayout = GpuImageLayout.ShaderReadOnly, IGpuSharedFence? SharedFence = null) : ProbeKernelInput;
    /// <summary>An optional socket left unbound — one register, always a null SRV.</summary>
    public sealed record Unbound() : ProbeKernelInput;
}
/// <summary>The declared socket ceiling for one kernel request (<c>puck.probe.manifest.v1</c>: 1..8 sockets) and the derived
/// t-register ceiling once a <see cref="ProbeKernelInput.StrobePair"/> socket's two registers are counted.</summary>
public static class ProbeKernelInputLimits {
    /// <summary>The maximum number of declared sockets.</summary>
    public const int MaxInputs = 8;
    /// <summary>The maximum number of flattened t registers (every socket a <see cref="ProbeKernelInput.StrobePair"/>).</summary>
    public const int MaxRegisters = (MaxInputs * 2);
}
/// <summary>A kernel's texture output: a consumer-provisioned ring the kernel writes one slot of per cycle and publishes
/// through <paramref name="Slots"/>, on the render device's own queue when producer and reader share the render device,
/// or through shared textures and <paramref name="SharedFenceHandle"/> when a camera graph's Direct3D 11 device writes
/// it.</summary>
/// <param name="Width">The ring's width in pixels.</param>
/// <param name="Height">The ring's height in pixels.</param>
/// <param name="TargetFormat">The ring's pixel format.</param>
/// <param name="SharedTargetHandles">The ring's shared textures (opaque NT handles on Windows), two or more for a camera
/// kernel's shared ring; zeros when the ring stays on the render device.</param>
/// <param name="Slots">The publication the producer reserves and publishes slots through; configured for the ring's size.</param>
/// <param name="SharedFenceHandle">The consumer's shared fence a camera kernel signals after each write, or zero to keep
/// the CPU wait, or when the kernel writes on the render device's own queue.</param>
/// <param name="Images">The ring's images on the render device in slot order, which the render device's host writes (in
/// <see cref="GpuImageLayout.ShaderReadOnly"/>) or binds to read, or <see langword="null"/> when absent.</param>
/// <param name="SharedFence">The render device's waitable shared fence for a ring written on another device, or
/// <see langword="null"/> when the ring stays on the render device or keeps the CPU wait.</param>
/// <param name="ReaderSlots">The lifetime-counted slot reader over a shared ring, or <see langword="null"/> when readers
/// acquire directly from <paramref name="Slots"/>.</param>
public readonly record struct ProbeKernelOutput(int Width, int Height, GpuPixelFormat TargetFormat, IReadOnlyList<nint> SharedTargetHandles, LatestSlotPublication Slots, nint SharedFenceHandle, IReadOnlyList<IGpuImage>? Images = null, IGpuSharedFence? SharedFence = null, ISharedSlotRing? ReaderSlots = null);
/// <summary>One kernel-class probe's request: the kernel's precompiled entry points, the packed constant-buffer bytes
/// bound from the kind's config, its declared sockets, which socket's new frame triggers a cycle, and its optional
/// texture output. The kernel runs on its host's device, which creates it from the bytecode and compiles nothing.</summary>
/// <param name="AccumulateEntry">The name of the per-pixel entry point, dispatched over the output extent when an
/// output is declared, else over the trigger input's extent.</param>
/// <param name="AccumulateBytecode">The per-pixel entry point's bytecode, as the build compiles it for the host
/// (<see cref="IProbeKernelHost.BytecodeExtension"/>).</param>
/// <param name="FinalizeEntry">The name of the single-dispatch entry point that writes the reading's channels.</param>
/// <param name="FinalizeBytecode">The single-dispatch entry point's bytecode, as the build compiles it for the
/// host.</param>
/// <param name="Constants">The packed constant-buffer bytes, in the kind manifest's declared field order.</param>
/// <param name="ChannelCount">The number of channels the kind declares.</param>
/// <param name="RateHz">The cycle ceiling; trigger frames arriving faster are skipped.</param>
/// <param name="Inputs">The declared sockets, flattened to <c>t8, t9, …</c> in order (see
/// <see cref="ProbeKernelBindings.InputBase"/> and <see cref="ProbeKernelInput.RegisterCount"/>).</param>
/// <param name="Trigger">The index into <paramref name="Inputs"/> of the socket whose new frame starts a cycle: a camera
/// sensor's frame, which a camera graph hosts, or a ring's publication, which the render device's own host
/// (<see cref="GpuDeviceProbeKernelHost"/>) hosts.</param>
/// <param name="Output">The texture output, or <see langword="null"/> for a readings-only kernel.</param>
/// <param name="SourceStem">The file stem of the kernel source the bytecode was compiled from (<c>average</c> for
/// <c>average.hlsl</c>), by which a host names each entry point's module, and so a fault names its bytecode file; empty
/// for none.</param>
public readonly record struct ProbeKernelRequest(
    string AccumulateEntry,
    ReadOnlyMemory<byte> AccumulateBytecode,
    string FinalizeEntry,
    ReadOnlyMemory<byte> FinalizeBytecode,
    ReadOnlyMemory<byte> Constants,
    int ChannelCount,
    uint RateHz,
    IReadOnlyList<ProbeKernelInput> Inputs,
    int Trigger,
    ProbeKernelOutput? Output = null,
    string SourceStem = ""
) {
    /// <summary>Gets the camera sensor whose frame the trigger socket reads, or <see langword="null"/> when the trigger
    /// socket reads a ring, is unbound, or names no socket.</summary>
    public CameraSensor? TriggerSensor => (((Trigger >= 0) && (Trigger < Inputs.Count))
        ? Inputs[Trigger] switch {
            ProbeKernelInput.Sensor sensor => sensor.Kind,
            ProbeKernelInput.StrobePair strobe => strobe.Kind,
            _ => null,
        }
        : null);
    /// <summary>Gets the ring the trigger socket reads, or <see langword="null"/> when it reads a camera sensor, is
    /// unbound, or names no socket.</summary>
    public ProbeKernelInput.Ring? TriggerRing => (((Trigger >= 0) && (Trigger < Inputs.Count))
        ? (Inputs[Trigger] as ProbeKernelInput.Ring)
        : null);
}
/// <summary>A device that hosts kernel-class probes: a kernel is attached once, runs after each of its trigger socket's
/// new frames with every declared input bound, and publishes readings and its output slot. A camera graph hosts the
/// kernels its sensors trigger; a rendered host (<see cref="IRenderedProbeKernelHost"/>) hosts the kernels a rendered
/// source triggers.</summary>
public interface IProbeKernelHost {
    /// <summary>Gets the extension, with its dot, of the kernel bytecode the host's device runs, which names the file the
    /// build writes for each entry point: <c>.dxbc</c> (a camera graph's Direct3D 11 <c>cs_5_0</c>), <c>.dxil</c>
    /// (Direct3D 12 <c>cs_6_6</c>), or <c>.spv</c> (Vulkan SPIR-V), all laid out under
    /// <see cref="ProbeKernelBindings"/>.</summary>
    string BytecodeExtension { get; }


    /// <summary>Tries to attach a kernel. Its shaders are created on the worker; a refusal after attachment surfaces as
    /// the run's <see cref="IProbeKernelRun.Fault"/> with <see cref="IProbeKernelRun.IsEnded"/> set.</summary>
    /// <param name="request">The kernel request.</param>
    /// <param name="ring">The ring the kernel publishes readings into.</param>
    /// <param name="run">When this returns <see langword="true"/>, the attached run.</param>
    /// <param name="fault">A human-readable refusal reason when this returns <see langword="false"/>; otherwise empty.</param>
    /// <returns><see langword="true"/> if the request was accepted by this host.</returns>
    bool TryAttachKernel(in ProbeKernelRequest request, PublishBuffer<ProbeReading> ring, [NotNullWhen(true)] out IProbeKernelRun? run, out string fault);
}
/// <summary>The kernel host on the render device (<see cref="GpuDeviceProbeKernelHost"/>) for kernels whose trigger
/// socket reads a rendered source (a view export or another probe's output) and whose sockets bind no camera:
/// <see cref="Signal"/> runs on the render device's submission thread once a frame, recording and submitting a cycle for
/// every attached kernel whose trigger ring published since that kernel last ran. Disposing it ends every run and
/// releases what the runs hold.</summary>
public interface IRenderedProbeKernelHost : IProbeKernelHost, IDisposable {
    /// <summary>Collects retired cycles and records and submits a cycle for every kernel whose trigger ring has
    /// published since it last ran. The render thread calls it once a frame; it never waits on a cycle in flight.</summary>
    void Signal();
}
/// <summary>One attached kernel. Disposing detaches it; the worker releases its native objects.</summary>
public interface IProbeKernelRun : IDisposable {
    /// <summary>Gets a value indicating whether the run has permanently stopped — a compile or dispatch fault, or
    /// the graph ending.</summary>
    bool IsEnded { get; }
    /// <summary>Gets the fault that ended the run, or <see langword="null"/>.</summary>
    string? Fault { get; }
    /// <summary>Gets the number of completed cycles.</summary>
    long Cycles { get; }
    /// <summary>Gets the number of trigger frames skipped because no output slot was writable.</summary>
    long Drops { get; }
    /// <summary>Gets how the kernel's output writes are ordered before the consumer reads them: through the consumer's
    /// shared fence, or by the kernel's CPU wait and why; <see cref="SharedFenceOrder.Pending"/> until the kernel is
    /// created.</summary>
    SharedFenceOrder Order { get; }

    /// <summary>Replaces the kernel's constant-buffer bytes from the next cycle on (latest wins).</summary>
    /// <param name="constants">The packed bytes, the same length as the request's.</param>
    void SetConstants(ReadOnlyMemory<byte> constants);
}
