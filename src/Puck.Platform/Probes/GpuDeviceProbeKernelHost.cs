using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Maths;

namespace Puck.Platform.Probes;

/// <summary>
/// The kernel host on the render device itself, on Direct3D 12 (<c>.dxil</c>) and Vulkan (<c>.spv</c>) alike: a view
/// export and every rendered probe's output are images of the render device, so a kernel reads and writes them on the
/// render device's own queue with nothing shared between devices unless a socket reads a camera-triggered probe's shared
/// ring. <see cref="Signal"/> runs on the device's submission thread (the render thread): it collects each run whose
/// previous cycle has retired, publishing its reading, then records and submits a cycle for every kernel whose trigger
/// ring has published since it last ran. It never waits on the GPU.
/// <para>Ordering: a same-device ring's producer publishes a slot only after the submission that wrote it has reached
/// the queue, and a cycle is submitted to the same queue after it, so the barriers the cycle records order its reads
/// after those writes (a barrier's first synchronization scope holds every command earlier in the queue's submission
/// order); when a socket reads a shared ring written on a camera graph's device, the cycle queues a GPU wait on that
/// ring's shared fence (<see cref="ProbeKernelInput.Ring.SharedFence"/>). A cycle's output slot is published as it is
/// submitted, so every frame that samples it is submitted after it, behind the barrier that leaves the slot in
/// <see cref="GpuImageLayout.ShaderReadOnly"/>. A read slot stays acquired until the cycle has retired, so its producer
/// cannot write it again under the read.</para>
/// <para>Lifetime: a ring's owner may release its images while a run still holds the ring. Each image it carries is
/// destroyed only through the device's retirement (<see cref="GpuDeviceRetirement"/>) or after its held slot releases,
/// after the queue work already submitted against it, and a retired local image reads a zero handle from then on; a cycle
/// treats such a socket as unbound and such an output as gone, recording nothing against it.</para>
/// <para>Kernel ABI: the DXIL or SPIR-V the build compiles under <see cref="ProbeKernelBindings"/>, group 0: the kind's
/// config (<c>b0</c>) and the frame constants (<c>b1</c>, <c>{ float time; float deltaTime; uint frame; uint boundMask; }</c>)
/// as constant buffers, the accumulators (<c>u2</c>, cleared each cycle) and the channels then confidence (<c>u3</c>) as
/// storage buffers, the output (<c>u4</c>) as a storage image, and each socket register (<c>t8…</c>) as a sampled image.
/// An unbound socket reads a cleared one-texel image, so a kernel tells it apart only by <c>boundMask</c>.</para>
/// </summary>
public sealed class GpuDeviceProbeKernelHost : IRenderedProbeKernelHost {
    private readonly IGpuDeviceContext m_device;
    private readonly ConcurrentQueue<Run> m_pending = new();
    private readonly List<Run> m_runs = [];

    private volatile bool m_disposed;

    /// <summary>Initializes a new instance of the <see cref="GpuDeviceProbeKernelHost"/> class on a device.</summary>
    /// <param name="device">The render device, which the host records and submits on from its submission thread.</param>
    /// <param name="bytecodeExtension">The extension, with its dot, of the kernel bytecode the device runs:
    /// <c>.dxil</c> on a Direct3D 12 device or <c>.spv</c> on a Vulkan device.</param>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="bytecodeExtension"/> is empty.</exception>
    public GpuDeviceProbeKernelHost(IGpuDeviceContext device, string bytecodeExtension) {
        ArgumentNullException.ThrowIfNull(argument: device);
        ArgumentException.ThrowIfNullOrWhiteSpace(argument: bytecodeExtension);

        m_device = device;
        BytecodeExtension = bytecodeExtension;
    }

    /// <inheritdoc/>
    public string BytecodeExtension { get; }

    /// <inheritdoc/>
    /// <remarks>A kernel is refused when a socket reads a camera sensor, when its trigger socket reads no ring, or when a
    /// ring it reads or writes has no images on the render device.</remarks>
    /// <exception cref="ObjectDisposedException">The host is disposed.</exception>
    public bool TryAttachKernel(in ProbeKernelRequest request, PublishBuffer<ProbeReading> ring, [NotNullWhen(true)] out IProbeKernelRun? run, out string fault) {
        ArgumentNullException.ThrowIfNull(argument: ring);
        ObjectDisposedException.ThrowIf(condition: m_disposed, instance: this);

        if (Refuse(request: in request) is { } refusal) {
            run = null;
            fault = refusal;

            return false;
        }

        var attached = new Run(bytecodeExtension: BytecodeExtension, device: m_device, readings: ring, request: request);

        m_pending.Enqueue(item: attached);
        run = attached;
        fault = "";

        return true;
    }
    /// <inheritdoc/>
    public void Signal() {
        if (m_disposed) {
            return;
        }

        while (m_pending.TryDequeue(result: out var pending)) {
            m_runs.Add(item: pending);
        }

        for (var index = (m_runs.Count - 1); (index >= 0); index--) {
            var run = m_runs[index];

            if (!run.Collect()) {
                continue;
            }
            if (run.Detached) {
                run.Release();
                m_runs.RemoveAt(index: index);

                continue;
            }

            run.TryStart();
        }
    }
    /// <summary>Ends every run, waits for any cycle still on the queue, and releases what each holds. Called on the
    /// device's submission thread.</summary>
    public void Dispose() {
        if (m_disposed) {
            return;
        }

        m_disposed = true;

        while (m_pending.TryDequeue(result: out var pending)) {
            m_runs.Add(item: pending);
        }

        foreach (var run in m_runs) {
            run.End(fault: "the kernel host ended");
            run.Drain();
            run.Release();
        }

        m_runs.Clear();
    }

    private static string? Refuse(in ProbeKernelRequest request) {
        foreach (var input in request.Inputs) {
            switch (input) {
                case ProbeKernelInput.Sensor or ProbeKernelInput.StrobePair:
                    return "a kernel on the render device binds no camera socket";
                case ProbeKernelInput.Ring { Images: null }:
                    return "a ring the kernel reads is not on the render device";
            }
        }

        if (request.Inputs.Count > ProbeKernelInputLimits.MaxInputs) {
            return $"a probe kernel binds at most {ProbeKernelInputLimits.MaxInputs} sockets";
        }
        if (request.Output is { Images: null }) {
            return "the kernel's output ring is not on the render device";
        }

        return ((request.TriggerRing is null)
            ? $"the trigger socket {request.Trigger} reads no rendered source"
            : null);
    }

    // One attached kernel and the render-device objects it runs with, made at its first cycle. Everything but the
    // detach and constants handoff runs on the submission thread. At most one cycle is on the queue at a time: the
    // run collects it before recording the next, so every host-visible buffer and the descriptor set are rewritten only
    // while the GPU reads none of them.
    private sealed class Run(IGpuDeviceContext device, ProbeKernelRequest request, PublishBuffer<ProbeReading> readings, string bytecodeExtension) : IProbeKernelRun {
        private const uint GroupSide = 8;

        private readonly long m_periodTicks = Math.Max(val1: 1L, val2: (Stopwatch.Frequency / Math.Max(val1: request.RateHz, val2: 1U)));
        private readonly int m_registers = ProbeKernelInput.RegisterCount(inputs: request.Inputs);
        private readonly long m_startTimestamp = Stopwatch.GetTimestamp();
        private readonly List<(ISharedSlotRing Ring, int Slot)> m_held = [];
        private readonly List<GpuExternalWait> m_waits = [];

        private volatile bool m_detached;
        private volatile bool m_ended;
        private string? m_fault;
        private byte[]? m_pendingConstants;
        private long m_cycles;
        private long m_drops;
        private long m_lastRunTimestamp = (Stopwatch.GetTimestamp() - Math.Max(val1: 1L, val2: (Stopwatch.Frequency / Math.Max(val1: request.RateHz, val2: 1U))));
        private long m_sequence;
        private long m_triggerVersion;

        private Objects? m_objects;
        private IGpuSubmissionFence? m_fence;
        private bool m_inFlight;
        private long m_inFlightCapture;
        private int m_inFlightSlot = -1;

        public long Cycles => Interlocked.Read(location: ref m_cycles);
        public bool Detached => m_detached;
        public long Drops => Interlocked.Read(location: ref m_drops);
        public string? Fault => Volatile.Read(location: ref m_fault);
        public bool IsEnded => m_ended;
        public SharedFenceOrder Order => ((m_objects is null) ? SharedFenceOrder.Pending : SharedFenceOrder.Queue);

        public void Dispose() => m_detached = true;
        public void End(string fault) {
            _ = Interlocked.CompareExchange(comparand: null, location1: ref m_fault, value: fault);
            m_ended = true;
        }
        public void SetConstants(ReadOnlyMemory<byte> constants) {
            if (constants.Length != request.Constants.Length) {
                throw new ArgumentException(
                    message: $"the constants block is {constants.Length} bytes; the kernel was created with {request.Constants.Length}.",
                    paramName: nameof(constants)
                );
            }

            _ = Interlocked.Exchange(location1: ref m_pendingConstants, value: constants.ToArray());
        }

        // Collects the cycle on the queue once it has retired: its reading is published and its read slots released.
        // Returns whether no cycle remains on the queue. A device that is lost ends the run.
        public bool Collect() {
            if (!m_inFlight) {
                return true;
            }

            try {
                if (!m_fence!.IsSignaled) {
                    return false;
                }

                m_fence.Wait();
                Publish();
            } catch (Exception exception) when (exception is DeviceLostException or GpuSubmissionAbandonedException) {
                End(fault: exception.Message);
            } finally {
                if (!m_inFlight || m_ended) {
                    ReleaseHeld();
                    m_inFlight = false;
                }
            }

            return true;
        }
        // Waits for a cycle still on the queue, for a host that ends.
        public void Drain() {
            if (!m_inFlight) {
                return;
            }

            try {
                m_fence!.Wait();
            } catch (Exception exception) when (exception is DeviceLostException or GpuSubmissionAbandonedException) {
            }

            ReleaseHeld();
            m_inFlight = false;
        }
        // Releases every object the run made; no cycle of it is on the queue.
        public void Release() {
            m_objects?.Dispose();
            m_objects = null;
            m_fence?.Dispose();
            m_fence = null;
        }
        // Records and submits a cycle when the trigger ring has published since the last one, within the rate ceiling and
        // with an output slot to write.
        public void TryStart() {
            if (m_ended || (request.TriggerRing is not { } trigger)) {
                return;
            }

            var version = trigger.Slots.Version;

            if (version == m_triggerVersion) {
                return;
            }

            m_triggerVersion = version;

            var now = Stopwatch.GetTimestamp();

            if ((now - m_lastRunTimestamp) < m_periodTicks) {
                return;
            }

            try {
                var objects = (m_objects ??= new Objects(bytecodeExtension: bytecodeExtension, device: device, request: in request));
                Span<(nint Image, nint View, GpuImageLayout Layout)> registers = stackalloc (nint, nint, GpuImageLayout)[ProbeKernelInputLimits.MaxRegisters];
                var boundMask = Acquire(filler: objects.Filler, registers: registers);
                var slot = -1;

                // A cycle runs on its trigger's frame: a trigger whose slot is gone again runs nothing.
                if ((boundMask & (1u << request.Trigger)) == 0) {
                    ReleaseHeld();

                    return;
                }
                if (
                    (request.Output is { } output) &&
                    !output.Slots.TryReserveWriteSlot(slot: out slot)
                ) {
                    ReleaseHeld();
                    _ = Interlocked.Increment(location: ref m_drops);

                    return;
                }
                // An output ring its owner released is written no more; the run that writes its replacement starts anew.
                if ((slot >= 0) && (request.Output!.Value.Images![slot].ImageHandle == 0)) {
                    ReleaseHeld();

                    return;
                }

                m_fence ??= device.Services.QueueSubmitter.CreateSubmissionFence(new("probe kernel", "commands"));
                Record(boundMask: boundMask, now: now, objects: objects, registers: registers, slot: slot);
            } catch (Exception exception) {
                ReleaseHeld();
                End(fault: $"the render device could not run the kernel: {exception.Message}");
            }
        }

        // Acquires each ring socket's latest slot, held until the cycle retires, and returns the mask of the sockets
        // bound. A socket with no slot reads the cleared one-texel image.
        private uint Acquire(IGpuImage filler, Span<(nint Image, nint View, GpuImageLayout Layout)> registers) {
            var inputs = request.Inputs;
            var boundMask = 0u;

            for (var index = 0; (index < inputs.Count); index++) {
                registers[index] = (filler.ImageHandle, filler.ImageViewHandle, GpuImageLayout.ShaderReadOnly);

                if (
                    (inputs[index] is ProbeKernelInput.Ring { Images: { } images } ring) &&
                    ring.Slots.TryAcquireLatest(fenceValue: out var fenceValue, slot: out var acquired, version: out _)
                ) {
                    // A ring whose images its owner released reads as unbound.
                    if (images[acquired].ImageHandle == 0) {
                        ring.Slots.Release(slot: acquired);

                        continue;
                    }

                    m_held.Add(item: (ring.Slots, acquired));
                    if ((fenceValue != 0UL) && (ring.SharedFence is { } sharedFence)) {
                        m_waits.Add(item: new GpuExternalWait(Fence: sharedFence, Value: fenceValue));
                    }
                    registers[index] = (images[acquired].ImageHandle, images[acquired].ImageViewHandle, ring.ImageLayout);
                    boundMask |= (1u << index);
                }
            }

            return boundMask;
        }
        private void Record(Objects objects, ReadOnlySpan<(nint Image, nint View, GpuImageLayout Layout)> registers, uint boundMask, long now, int slot) {
            var services = device.Services;
            var bindings = services.Bindings;
            var recorder = services.Recorder;
            var command = objects.Commands.CommandBufferHandle;

            var deltaSeconds = ((float)((now - m_lastRunTimestamp) / ((double)Stopwatch.Frequency)));
            Span<uint> frame = [
                BitConverter.SingleToUInt32Bits(value: ((float)((now - m_startTimestamp) / ((double)Stopwatch.Frequency)))),
                BitConverter.SingleToUInt32Bits(value: deltaSeconds),
                unchecked((uint)m_cycles),
                boundMask,
            ];

            m_lastRunTimestamp = now;
            objects.Frame.Write<uint>(data: frame);
            if (Interlocked.Exchange(location1: ref m_pendingConstants, value: null) is { } pending) {
                objects.Constants.Write<byte>(data: pending);
            }

            for (var index = 0; (index < m_registers); index++) {
                bindings.WriteSampledImage(arrayElement: 0, binding: (ProbeKernelBindings.InputBase + ((uint)index)), descriptorSetHandle: objects.Set, imageViewHandle: registers[index].View);
            }

            recorder.BeginCommandBuffer(commandBufferHandle: command);
            objects.Prepare(command: command, recorder: recorder);

            // A view export rests in its producer's handoff layout; sampling reads it in the shader-read layout and hands
            // it back, ordered after the producer's copy and before its next one. Two sockets binding one export move it once.
            for (var index = 0; (index < m_registers); index++) {
                if ((registers[index].Layout != GpuImageLayout.ShaderReadOnly) && !SeenImage(before: index, image: registers[index].Image, registers: registers)) {
                    recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: registers[index].Image,
                        oldLayout: registers[index].Layout, newLayout: GpuImageLayout.ShaderReadOnly,
                        sourceAccessMask: GpuAccess.TransferWrite, destinationAccessMask: GpuAccess.ShaderRead,
                        sourceStageMask: GpuStage.Transfer, destinationStageMask: GpuStage.ComputeShader);
                }
            }

            recorder.ClearComputeBuffer(commandBufferHandle: command, bufferHandle: objects.Accumulate.BufferHandle, sizeBytes: Objects.AccumulateBytes);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: objects.AccumulatePipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: objects.Set, group: 0, pipelineLayoutHandle: objects.AccumulatePipeline.LayoutHandle);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: objects.Width.CeilingDivide(divisor: GroupSide), groupCountY: objects.Height.CeilingDivide(divisor: GroupSide), groupCountZ: 1);
            recorder.MemoryBarrier(commandBufferHandle: command,
                sourceAccessMask: GpuAccess.ShaderWrite, destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite),
                sourceStageMask: GpuStage.ComputeShader, destinationStageMask: GpuStage.ComputeShader);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: objects.FinalizePipeline.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: objects.Set, group: 0, pipelineLayoutHandle: objects.FinalizePipeline.LayoutHandle);
            recorder.Dispatch(commandBufferHandle: command, groupCountX: 1, groupCountY: 1, groupCountZ: 1);

            for (var index = 0; (index < m_registers); index++) {
                if ((registers[index].Layout != GpuImageLayout.ShaderReadOnly) && !SeenImage(before: index, image: registers[index].Image, registers: registers)) {
                    recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: registers[index].Image,
                        oldLayout: GpuImageLayout.ShaderReadOnly, newLayout: registers[index].Layout,
                        sourceAccessMask: GpuAccess.ShaderRead, destinationAccessMask: GpuAccess.None,
                        sourceStageMask: GpuStage.ComputeShader, destinationStageMask: GpuStage.Transfer);
                }
            }

            if (slot >= 0) {
                objects.RecordOutputCopy(command: command, recorder: recorder, target: request.Output!.Value.Images![slot]);
            }

            GpuReadbackCopy.Record(recorder: recorder, commandBuffer: command, source: objects.Channels, sourceAccess: GpuAccess.ShaderWrite,
                sourceStage: GpuStage.ComputeShader, destination: objects.Readback, sizeBytes: objects.Channels.SizeBytes);
            recorder.EndCommandBuffer(commandBufferHandle: command);
            foreach (var wait in m_waits) {
                services.QueueSubmitter.AddExternalWait(wait: wait);
            }
            m_waits.Clear();
            services.QueueSubmitter.Submit(commandBufferHandles: [command], fence: m_fence!);

            // Every frame that samples the slot is submitted after this cycle, on this queue.
            if (slot >= 0) {
                request.Output!.Value.Slots.Publish(fenceValue: 0UL, slot: slot);
            }

            m_inFlight = true;
            m_inFlightCapture = now;
            m_inFlightSlot = slot;
        }
        private void Publish() {
            var objects = m_objects!;
            var count = request.ChannelCount;
            Span<float> floats = stackalloc float[(ProbeReadingLimits.MaxChannels + 1)];
            var values = default(ProbeChannelValues);

            objects.Readback.Read(destination: MemoryMarshal.AsBytes(span: floats[..(count + 1)]));

            for (var channel = 0; (channel < count); channel++) {
                values[channel] = FixedQ4816.FromDouble(value: floats[channel]);
            }

            _ = Interlocked.Increment(location: ref m_cycles);
            readings.Publish(value: new ProbeReading(
                captureTimestamp: m_inFlightCapture,
                channelCount: count,
                channels: in values,
                completionTimestamp: Stopwatch.GetTimestamp(),
                confidence: FixedQ4816.FromDouble(value: floats[count]),
                outputSlot: m_inFlightSlot,
                sequence: m_sequence++
            ));
            m_inFlight = false;
        }
        private void ReleaseHeld() {
            foreach (var (ring, slot) in m_held) {
                ring.Release(slot: slot);
            }

            m_held.Clear();
            m_waits.Clear();
        }
        private static bool SeenImage(ReadOnlySpan<(nint Image, nint View, GpuImageLayout Layout)> registers, int before, nint image) {
            for (var index = 0; (index < before); index++) {
                if (registers[index].Image == image) {
                    return true;
                }
            }

            return false;
        }
    }

    // The render-device objects one kernel runs with: its two pipelines over one layout, the descriptor set every cycle
    // rewrites, the buffers and images the ABI binds, and the command buffer a cycle records into.
    private sealed class Objects : IDisposable {
        // The kernel ABI's accumulators: sixteen uints, cleared each cycle.
        public const uint AccumulateBytes = (16 * sizeof(uint));

        private readonly IGpuDeviceContext m_device;
        private readonly List<IDisposable> m_owned = [];
        private readonly nint m_pool;
        private bool m_prepared;

        public Objects(IGpuDeviceContext device, in ProbeKernelRequest request, string bytecodeExtension) {
            if (
                request.AccumulateBytecode.IsEmpty || request.FinalizeBytecode.IsEmpty ||
                (request.ChannelCount is <= 0 or > ProbeReadingLimits.MaxChannels) ||
                (request.TriggerRing is not { } trigger)
            ) {
                throw new ArgumentException(message: "a probe kernel request needs both entry points' bytecode, 1 to 8 channels and a trigger ring.", paramName: nameof(request));
            }

            m_device = device;

            var services = device.Services;
            var registers = ProbeKernelInput.RegisterCount(inputs: request.Inputs);
            var outputFormat = (request.Output?.TargetFormat ?? GpuPixelFormat.R8G8B8A8Unorm);

            (Width, Height) = ((request.Output is { } output)
                ? (checked((uint)output.Width), checked((uint)output.Height))
                : (checked((uint)trigger.Width), checked((uint)trigger.Height)));

            var groupBindings = new List<GpuGroupBinding> {
                new(binding: ProbeKernelBindings.ConstantBase, kind: GpuBindingKind.ConstantBuffer),
                new(binding: (ProbeKernelBindings.ConstantBase + 1), kind: GpuBindingKind.ConstantBuffer),
                new(binding: ProbeKernelBindings.WritableBase, kind: GpuBindingKind.ReadWriteBuffer),
                new(binding: (ProbeKernelBindings.WritableBase + 1), kind: GpuBindingKind.ReadWriteBuffer),
                new(binding: (ProbeKernelBindings.WritableBase + 2), kind: GpuBindingKind.StorageImage),
            };

            for (var index = 0u; (index < registers); index++) {
                groupBindings.Add(item: new(binding: (ProbeKernelBindings.InputBase + index), kind: GpuBindingKind.SampledImage));
            }

            var group = new GpuGroupLayoutDescription(bindings: groupBindings, ordinal: 0);
            var layout = new GpuPipelineLayoutDescription(groups: [group], pushesIndex: false, stages: GpuShaderStage.Compute);

            try {
                AccumulatePipeline = Pipeline(bytecode: request.AccumulateBytecode, entry: request.AccumulateEntry, layout: layout, module: ModuleName(entry: request.AccumulateEntry, extension: bytecodeExtension, request: in request));
                FinalizePipeline = Pipeline(bytecode: request.FinalizeBytecode, entry: request.FinalizeEntry, layout: layout, module: ModuleName(entry: request.FinalizeEntry, extension: bytecodeExtension, request: in request));
                Constants = Own(item: services.BufferFactory.CreateHostVisible(name: Name(part: "config"), sizeBytes: (ulong)IGpuBindings.ConstantBufferBytes(blockBytes: Math.Max(val1: (uint)request.Constants.Length, val2: 1U)), usage: GpuBufferUsage.Uniform));
                Frame = Own(item: services.BufferFactory.CreateHostVisible(name: Name(part: "frame"), sizeBytes: (ulong)IGpuBindings.ConstantBufferBytes(blockBytes: 16), usage: GpuBufferUsage.Uniform));
                Accumulate = Own(item: services.BufferFactory.CreateDeviceLocal(name: Name(part: "accumulate"), sizeBytes: AccumulateBytes, usage: GpuBufferUsage.Storage));
                Channels = Own(item: services.BufferFactory.CreateDeviceLocal(name: Name(part: "channels"), sizeBytes: (ulong)((request.ChannelCount + 1) * sizeof(float)), usage: GpuBufferUsage.Storage));
                Readback = Own(item: services.BufferFactory.CreateReadback(name: Name(part: "channels readback"), sizeBytes: Channels.SizeBytes));
                Output = Own(item: services.ImageFactory.Create(format: outputFormat, height: Height, name: Name(part: "output"), usage: (GpuImageUsage.Sampled | GpuImageUsage.Storage), width: Width));
                Filler = Own(item: services.ImageFactory.Create(format: GpuPixelFormat.R8G8B8A8Unorm, height: 1, name: Name(part: "unbound socket"), usage: (GpuImageUsage.Sampled | GpuImageUsage.Storage), width: 1));
                Commands = Own(item: services.CommandPoolFactory.Create(name: Name(part: "commands")));
                if (!request.Constants.IsEmpty) {
                    Constants.Write<byte>(data: request.Constants.Span);
                }
                Constants.Write<byte>(data: new byte[(int)(Constants.SizeBytes - (ulong)request.Constants.Length)], destinationOffsetBytes: (ulong)request.Constants.Length);
                m_pool = services.Bindings.CreatePool(name: Name(part: "descriptors"), sizes: GpuDescriptorPoolSizes.ForGroups(groups: [group]));
                Set = services.Bindings.AllocateSet(descriptorSetLayoutHandle: AccumulatePipeline.GroupLayoutHandles[0], name: Name(part: "set"), poolHandle: m_pool);

                var bindings = services.Bindings;

                bindings.WriteConstantBuffer(arrayElement: 0, binding: ProbeKernelBindings.ConstantBase, bufferHandle: Constants.BufferHandle, bufferSize: Constants.SizeBytes, descriptorSetHandle: Set);
                bindings.WriteConstantBuffer(arrayElement: 0, binding: (ProbeKernelBindings.ConstantBase + 1), bufferHandle: Frame.BufferHandle, bufferSize: Frame.SizeBytes, descriptorSetHandle: Set);
                bindings.WriteBuffer(binding: ProbeKernelBindings.WritableBase, bufferHandle: Accumulate.BufferHandle, bufferSize: Accumulate.SizeBytes, descriptorSetHandle: Set, elementStride: sizeof(uint), kind: GpuBindingKind.ReadWriteBuffer);
                bindings.WriteBuffer(binding: (ProbeKernelBindings.WritableBase + 1), bufferHandle: Channels.BufferHandle, bufferSize: Channels.SizeBytes, descriptorSetHandle: Set, elementStride: sizeof(float), kind: GpuBindingKind.ReadWriteBuffer);
                bindings.WriteStorageImage(arrayElement: 0, binding: (ProbeKernelBindings.WritableBase + 2), descriptorSetHandle: Set, imageViewHandle: Output.ImageViewHandle);
            } catch {
                Dispose();

                throw;
            }
        }

        public IGpuComputePipeline AccumulatePipeline { get; } = null!;
        public IGpuBuffer Accumulate { get; } = null!;
        public IGpuBuffer Channels { get; } = null!;
        public IGpuCommandPool Commands { get; } = null!;
        public IGpuStorageBuffer Constants { get; } = null!;
        public IGpuImage Filler { get; } = null!;
        public IGpuComputePipeline FinalizePipeline { get; } = null!;
        public IGpuStorageBuffer Frame { get; } = null!;
        public uint Height { get; }
        public IGpuImage Output { get; } = null!;
        public IGpuReadbackBuffer Readback { get; } = null!;
        public nint Set { get; }
        public uint Width { get; }

        public void Dispose() {
            if (m_pool != 0) {
                m_device.Services.Bindings.DestroyPool(poolHandle: m_pool);
            }

            for (var index = (m_owned.Count - 1); (index >= 0); index--) {
                m_owned[index].Dispose();
            }

            m_owned.Clear();
        }
        // Moves the images the run owns into the layouts every cycle expects them in, once, on its first cycle: the
        // output into the storage layout it is written in, and the unbound-socket image, cleared, into the shader-read
        // layout it is sampled in.
        public void Prepare(nint command, IGpuRecorder recorder) {
            if (m_prepared) {
                return;
            }

            m_prepared = true;
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: Output.ImageHandle,
                oldLayout: GpuImageLayout.Undefined, newLayout: GpuImageLayout.General,
                sourceAccessMask: GpuAccess.None, destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite),
                sourceStageMask: GpuStage.TopOfPipe, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: Filler.ImageHandle,
                oldLayout: GpuImageLayout.Undefined, newLayout: GpuImageLayout.General,
                sourceAccessMask: GpuAccess.None, destinationAccessMask: GpuAccess.TransferWrite,
                sourceStageMask: GpuStage.TopOfPipe, destinationStageMask: GpuStage.Transfer);
            recorder.ClearStorageImage(commandBufferHandle: command, format: Filler.Format, imageHandle: Filler.ImageHandle);
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: Filler.ImageHandle,
                oldLayout: GpuImageLayout.General, newLayout: GpuImageLayout.ShaderReadOnly,
                sourceAccessMask: GpuAccess.TransferWrite, destinationAccessMask: GpuAccess.ShaderRead,
                sourceStageMask: GpuStage.Transfer, destinationStageMask: GpuStage.ComputeShader);
        }
        // Copies the cycle's output into the ring slot it publishes, leaving the slot in the shader-read layout every
        // reader samples it in and the output back in its storage layout. Every earlier reader of the slot has retired
        // (the ring hands out only a slot no reader holds), so the slot's old contents are discarded.
        public void RecordOutputCopy(nint command, IGpuRecorder recorder, IGpuImage target) {
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: Output.ImageHandle,
                oldLayout: GpuImageLayout.General, newLayout: GpuImageLayout.TransferSource,
                sourceAccessMask: GpuAccess.ShaderWrite, destinationAccessMask: GpuAccess.TransferRead,
                sourceStageMask: GpuStage.ComputeShader, destinationStageMask: GpuStage.Transfer);
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: target.ImageHandle,
                oldLayout: GpuImageLayout.Undefined, newLayout: GpuImageLayout.TransferDestination,
                sourceAccessMask: GpuAccess.None, destinationAccessMask: GpuAccess.TransferWrite,
                sourceStageMask: (GpuStage.ComputeShader | GpuStage.FragmentShader), destinationStageMask: GpuStage.Transfer);
            recorder.CopyImage(command, Output.ImageHandle, target.ImageHandle, Width, Height);
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: target.ImageHandle,
                oldLayout: GpuImageLayout.TransferDestination, newLayout: GpuImageLayout.ShaderReadOnly,
                sourceAccessMask: GpuAccess.TransferWrite, destinationAccessMask: GpuAccess.ShaderRead,
                sourceStageMask: GpuStage.Transfer, destinationStageMask: (GpuStage.ComputeShader | GpuStage.FragmentShader));
            recorder.TransitionImageLayout(commandBufferHandle: command, imageHandle: Output.ImageHandle,
                oldLayout: GpuImageLayout.TransferSource, newLayout: GpuImageLayout.General,
                sourceAccessMask: GpuAccess.TransferRead, destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite),
                sourceStageMask: GpuStage.Transfer, destinationStageMask: GpuStage.ComputeShader);
        }

        private static GpuObjectName Name(string part) => new(owner: "probe kernel", part: part);

        private T Own<T>(T item) where T : IDisposable {
            m_owned.Add(item: item);

            return item;
        }
        // The entry point's bytecode file (<stem>.<entry><extension>), or the entry alone for a request that names no
        // source.
        private static string ModuleName(in ProbeKernelRequest request, string entry, string extension) =>
            ((request.SourceStem.Length == 0) ? entry : $"{request.SourceStem}.{entry}{extension}");
        private IGpuComputePipeline Pipeline(ReadOnlyMemory<byte> bytecode, string entry, GpuPipelineLayoutDescription layout, string module) {
            var services = m_device.Services;
            var shader = Own(item: services.ShaderModuleFactory.Create(bytecode: bytecode, name: module, stage: GpuShaderStage.Compute));

            return Own(item: services.PipelineFactory.Create(
                computeShaderModule: shader,
                description: new GpuComputePipelineDescription(Bindings: [], Layout: layout, Name: entry, PushConstantBinding: null),
                name: Name(part: entry)
            ));
        }
    }
}
