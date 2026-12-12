using Puck.Abstractions.Gpu;

namespace Puck.Shaders.Tests;

/// <summary>
/// A GPU with no device behind it, for driving <see cref="ShaderPipelineRenderNode"/> through its real factory seams
/// (the device context's <see cref="IGpuDeviceContext.Services"/>, every one of them this fake). Every object a factory creates is a
/// <see cref="Created"/> entry with a unique nonzero handle and a disposal count, descriptor pools and samplers included,
/// so ownership is checked by counting. <see cref="FailAtCreation"/> makes the Nth creation throw, which is how a
/// candidate's allocation is made to fail partway. Creations, fence waits, device drains and disposals can be recorded in
/// order in <see cref="Events"/>, and barriers in <see cref="Barriers"/>, when <see cref="Recording"/> is on. Recording commands, submitting and waiting allocate nothing,
/// so a steady-state frame's managed allocation belongs to the node alone. The node builds a candidate's modules and
/// pipelines on a pool thread, so creation is serialized and each object records its creating thread;
/// <see cref="PipelineGate"/> holds that compiler work and <see cref="QueueHeld"/> holds the queue unfinished.
/// </summary>
internal sealed class FakePipelineGpu : IGpuDeviceContext,
    IGpuCommandPoolFactory, IGpuPipelineFactory, IGpuRecorder, IGpuBindings, IGpuQueueSubmitter, IGpuShaderModuleFactory,
    IGpuBufferFactory, IGpuImageFactory, IGpuSurfaceTransferFactory, IGpuRenderPassFactory {
    // Where descriptor set handles start, far above every object handle the fake hands out.
    private const long SetHandleBase = 0x4000_0000;
    public GpuQueueTimeline Timeline => (m_timeline ??= new QueueTimeline(this));

    private QueueTimeline? m_timeline;

    private readonly Dictionary<nint, Created> m_byHandle = [];
    private readonly Dictionary<nint, GpuDescriptorAdmission> m_poolRanges = [];
    private readonly Lock m_gate = new();
    private readonly Dictionary<(nint Set, uint Binding), nint> m_constantBuffers = [];
    private readonly Dictionary<(nint Set, uint Binding), nint> m_storageBuffers = [];
    private readonly Dictionary<nint, FakeHostBuffer> m_hostBuffers = [];

    private long m_sets;
    private int m_gateThread;

    private long m_nextHandle = 0x1000;

    private long m_submitted;

    private readonly Dictionary<nint, HashSet<nint>> m_commandReads = [];
    // Each descriptor set's image per binding and array element: a write replaces what the binding named, as a device's does.
    private readonly Dictionary<nint, Dictionary<(uint Binding, uint Element), nint>> m_setReads = [];
    private readonly Dictionary<nint, long> m_lastRead = [];

    /// <summary>Gets every recorded command that named an object the fake had already released (an image barrier, a
    /// clear, a copy, a descriptor write of an image view, a readback or a framebuffer attachment), each as its use and
    /// the object.</summary>
    public List<string> UsesAfterRelease { get; } = [];
    /// <summary>Gets or sets the last submission, in queue order, the fake queue has finished: every later one is pending
    /// until a fence wait or a device drain finishes it, in order. The default finishes every submission as it is
    /// made.</summary>
    public long CompletedThrough { get; set; } = long.MaxValue;

    /// <summary>Gets how many submissions the fake queue has numbered.</summary>
    public long SubmissionsMade => m_submitted;
    /// <summary>Gets or sets whether the fake tracks which images each submission reads (through its command buffers'
    /// barriers, attachments, clears, copies and bound descriptor sets) and records in <see cref="UsesAfterRelease"/>
    /// every image disposed while a submission that reads it is pending. Tracking allocates.</summary>
    public bool TracksPendingReads { get; set; }

    /// <summary>Gets every object created so far, in creation order.</summary>
    public List<Created> CreatedObjects { get; } = [];
    /// <summary>Gets each direct dispatch's group counts, in recording order, while <see cref="Recording"/> is on.</summary>
    public List<(uint X, uint Y, uint Z)> Dispatches { get; } = [];
    /// <summary>Gets every descriptor pool created so far, in creation order, as its creation sized it.</summary>
    public List<GpuDescriptorPoolSizes> DescriptorPools { get; } = [];

    /// <summary>Gets or sets the device descriptor heap every pool is a range of, as on Direct3D 12: a pool is admitted
    /// into it at creation and returns its range when destroyed, and <see cref="IGpuBindings.CanAdmit"/> checks a
    /// candidate against it. <see langword="null"/> admits every pool, as on Vulkan.</summary>
    public GpuDescriptorHeapBudget? DescriptorHeap { get; set; }
    /// <summary>Gets the number of creations so far.</summary>
    public int CreationCount => CreatedObjects.Count;
    /// <summary>Gets the bytes of every image and buffer created and not yet disposed: an image is its width times its
    /// height times its format's texel size, a buffer its size.</summary>
    public ulong LiveBytes { get; private set; }
    /// <summary>Gets the most <see cref="LiveBytes"/> has been since the fake was created or
    /// <see cref="ResetPeakBytes"/> last ran.</summary>
    public ulong PeakLiveBytes { get; private set; }

    /// <summary>Gets the handles of the images cleared to zero, in recording order.</summary>
    public List<nint> ClearedImages { get; } = [];
    /// <summary>Gets the source and destination handles of every image copy, in recording order.</summary>
    public List<(nint Source, nint Destination)> CopiedImages { get; } = [];
    /// <summary>Gets every barrier recorded while <see cref="Recording"/> is on, with the image or buffer handle it names
    /// (zero for a memory barrier), in recording order.</summary>
    public List<(ShaderPipelineBarrier Barrier, nint Handle)> Barriers { get; } = [];
    /// <summary>Gets every render pass begun while <see cref="Recording"/> is on: its description, and the handles of the
    /// color images and depth image (zero for none) its framebuffer binds, in recording order.</summary>
    public List<(GpuRenderPassDescription Pass, nint[] Colors, nint Depth)> RenderPasses { get; } = [];
    /// <summary>Gets every geometry bind and draw recorded while <see cref="Recording"/> is on, in recording order:
    /// <c>vertices</c> (buffer, size, stride as the count), <c>indices16</c> or <c>indices32</c> (buffer, offset, size),
    /// <c>draw</c> (vertex count) and <c>draw-indexed</c> (index count).</summary>
    public List<(string Command, nint Buffer, ulong OffsetBytes, ulong SizeBytes, uint Count)> GraphicsCommands { get; } = [];
    /// <summary>Gets every geometry buffer created, with its usages and the bytes it was filled with.</summary>
    public List<(nint Handle, GpuBufferUsage Usage, byte[] Data)> GeometryBuffers { get; } = [];
    /// <summary>Gets every graphics pipeline created, with the render pass and description it was created for.</summary>
    public List<(GpuRenderPassDescription Pass, GpuGraphicsPipelineDescription Description)> GraphicsPipelines { get; } = [];
    /// <summary>Gets the ordered creations, fence waits, device drains, disposals, buffer clears and buffer copies, while
    /// <see cref="Recording"/> is on.</summary>
    public List<string> Events { get; } = [];
    /// <summary>Gets every descriptor write while <see cref="Recording"/> is on, in writing order: the set, the binding,
    /// and the image view or buffer handle written.</summary>
    public List<(nint Set, uint Binding, nint Handle)> DescriptorWrites { get; } = [];
    /// <summary>Gets every readback, in reading order: the image read and the layout it was read in.</summary>
    public List<(nint Image, GpuImageLayout Layout)> Readbacks { get; } = [];
    /// <summary>Gets every push-constant write recorded while <see cref="Recording"/>: its bind point, stages and bytes.</summary>
    public List<(GpuBindPoint BindPoint, GpuShaderStage Stages, byte[] Data)> PushedConstants { get; } = [];
    /// <summary>Gets every descriptor set bound while <see cref="Recording"/> is on, in binding order: the group and the
    /// set.</summary>
    public List<(uint Group, nint Set)> BoundSets { get; } = [];

    /// <summary>Gets or sets the one-based creation number that throws instead of creating; 0 never throws.</summary>
    public int FailAtCreation { get; set; }
    /// <summary>Gets the objects created when the injected failure (<see cref="FailAtCreation"/>) fired, or zero before it
    /// fires. Builds that run beside the failing one may create more after it.</summary>
    public int CreatedBeforeFailure { get; private set; }
    /// <summary>Gets or sets the device memory ledger every creation that occupies bytes asks and is counted in, as a
    /// backend's creation doors do: a creation the ledger's account refuses throws before anything is created.
    /// <see langword="null"/> asks nothing.</summary>
    public GpuDeviceMemoryWork? Memory { get; init; }

    /// <summary>The native device the fake's allocations are counted on in <see cref="Memory"/>.</summary>
    public const nint MemoryDevice = 1;

    /// <summary>Gets or sets the family the fake's allocations are counted under in <see cref="Memory"/>.</summary>
    public string MemoryFamily { get; set; } = "feedback/graph";

    /// <summary>Gets or sets the bytes the device adds to every allocation it makes beyond what the object holds, as a
    /// real device's alignment and block size do; they are asked of <see cref="Memory"/> and never counted in
    /// <see cref="LiveBytes"/>.</summary>
    public ulong PaddingBytes { get; set; }
    /// <summary>Gets or sets whether <see cref="Events"/> and <see cref="Barriers"/> record.</summary>
    public bool Recording { get; set; }
    /// <summary>Gets or sets whether the next fenced submission throws before any commands reach the queue.</summary>
    public bool RefuseNextSubmission { get; set; }
    /// <summary>Gets or sets whether the next submission reports device loss before any commands reach the queue.</summary>
    public bool LoseNextSubmission { get; set; }
    /// <summary>Gets or sets a creation count after which fence queries report device loss; zero disables it.</summary>
    public int LoseFenceQueryAfterCreation { get; set; }
    /// <summary>Gets or sets whether the next fenced submission is abandoned, as a batch whose hand-off failed before the
    /// queue leaves it: nothing reaches the queue, and its fence reports <see cref="GpuSubmissionAbandonedException"/>
    /// until a wait drains it.</summary>
    public bool AbandonNextSubmission { get; set; }
    /// <summary>Gets or sets whether the queue holds every submission unfinished: while set, no fence reads as
    /// signaled, though a wait still returns at once.</summary>
    public bool QueueHeld { get; set; }
    /// <summary>Gets or sets whether <see cref="CreateReadback()"/> creates a readback. Unset, it throws, so a capture
    /// that reaches the published image fails there. Set, each read creates a staging buffer of the read's width times
    /// its height times its texel size, counted in <see cref="LiveBytes"/>, and replaces it when a read's size differs.</summary>
    public bool ReadbackSupported { get; set; }
    /// <summary>Gets or sets whether the next surface read reports device loss instead of reading.</summary>
    public bool LoseNextReadback { get; set; }
    /// <summary>Gets or sets a gate every shader module and pipeline creation waits on before it creates, or
    /// <see langword="null"/> for none: a held gate is a driver compiling on a cold cache. The thread that sets it is the
    /// one producing frames; a creation on that thread while the gate is held would wait forever, so it throws instead.</summary>
    public ManualResetEventSlim? PipelineGate {
        get;
        set {
            field = value;
            m_gateThread = Environment.CurrentManagedThreadId;
        }
    }

    /// <summary>Gets the event set when a creation first reaches a held <see cref="PipelineGate"/>.</summary>
    public ManualResetEventSlim PipelineGateEntered { get; } = new(initialState: false);

    /// <summary>Gets the number of raw (byte-address) buffer descriptor writes.</summary>
    public int RawBufferWrites { get; private set; }
    /// <summary>Gets the number of structured storage-buffer descriptor writes.</summary>
    public int StructuredBufferWrites { get; private set; }
    /// <summary>Gets the number of queue submissions.</summary>
    public int Submissions { get; private set; }
    /// <summary>Gets the number of whole-device drains.</summary>
    public int WaitIdleCount { get; private set; }
    public long AdapterLuid => 1L;
    public GpuDeviceCapabilities? Capabilities => null;
    public GpuDeviceIdentity? Identity => null;
    /// <summary>Gets or sets the memory profile the device reports; the default reports nothing.</summary>
    public GpuMemoryProfile MemoryProfile { get; set; }
    public GpuMemoryReading MemoryReading => GpuMemoryReading.Absent;

    public void RefreshMemoryReading() { }

    /// <summary>Gets this fake as every one of its own services.</summary>
    public GpuDeviceServices Services => field ??= new GpuDeviceServices {
        Bindings = this,
        BufferFactory = this,
        CommandPoolFactory = this,
        ImageFactory = this,
        PipelineFactory = this,
        Retirement = new GpuDeviceRetirement(),
        QueueSubmitter = this,
        Recorder = this,
        RenderPassFactory = this,
        ShaderModuleFactory = this,
        SurfaceTransferFactory = this,
    };

    // The texel size of a storage image format, stated here independently of the node's own table.
    private static ulong TexelBytes(GpuPixelFormat format) => format switch {
        GpuPixelFormat.R8G8B8A8Unorm or GpuPixelFormat.B8G8R8A8Unorm or GpuPixelFormat.D32Float => 4UL,
        GpuPixelFormat.R16G16B16A16Float => 8UL,
        GpuPixelFormat.R32G32B32A32Float => 16UL,
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "The fake has no texel size for this format."),
    };
    // A node creates its pipeline and module set on a pool thread, so creation is serialized here; each object records
    // the thread that created it and the bytes it occupies.
    private Created Create(string kind, ulong bytes = 0UL) {
        lock (m_gate) {
            if (
                (FailAtCreation != 0) &&
                ((CreationCount + 1) == FailAtCreation)
            ) {
                FailAtCreation = 0;
                CreatedBeforeFailure = CreationCount;

                throw new InvalidOperationException(message: $"Injected allocation failure at creation {(CreationCount + 1)} ({kind}).");
            }

            // The ledger is asked at the size the device would be, before the object exists.
            var grant = (((Memory is not null) && (bytes > 0UL))
                ? Memory.Admit(bytes: checked((long)(bytes + PaddingBytes)), device: MemoryDevice, family: MemoryFamily, payer: MemoryFamily, payerBytes: checked((long)(bytes + PaddingBytes)), role: GpuMemoryRole.DeviceLocal, segment: GpuMemorySegments.DirectXLocal)
                : null);

            var created = new Created(
                bytes: bytes,
                gpu: this,
                handle: ((nint)(m_nextHandle += 0x10)),
                kind: kind,
                number: (CreationCount + 1)
            );

            if (grant is not null) { Memory!.CountAllocated(allocation: created.Handle, grant: grant); }
            LiveBytes += bytes;
            PeakLiveBytes = Math.Max(
                val1: PeakLiveBytes,
                val2: LiveBytes
            );
            CreatedObjects.Add(item: created);
            m_byHandle.Add(
                key: created.Handle,
                value: created
            );
            Record(text: $"create {kind} #{created.Number}");

            return created;
        }
    }
    // A shader module or pipeline: the driver's compiler work, which waits on the pipeline gate when one is held.
    private Created CreateCompiled(string kind) {
        if (PipelineGate is { IsSet: false } gate) {
            if (Environment.CurrentManagedThreadId == m_gateThread) {
                throw new InvalidOperationException(message: $"A {kind} was created on the thread producing frames while the driver was held.");
            }

            PipelineGateEntered.Set();
            gate.Wait();
        }

        return Create(kind: kind);
    }
    private void Destroy(nint handle) {
        Created created;

        lock (m_gate) {
            created = m_byHandle[handle];
        }

        created.Dispose();
    }
    private void RecordGraphics(string command, nint buffer, ulong offsetBytes, ulong sizeBytes, uint count) {
        if (Recording) {
            GraphicsCommands.Add(item: (command, buffer, offsetBytes, sizeBytes, count));
        }
    }
    private void RecordImageBarrier(nint commandBufferHandle, nint imageHandle, ShaderPipelineBarrier barrier) {
        NoteUse(commandBuffer: commandBufferHandle, handle: imageHandle, use: "barrier");
        RecordBarrierIn(barrier: barrier, commandBufferHandle: commandBufferHandle, handle: imageHandle);
    }
    private void RecordBarrierIn(nint commandBufferHandle, ShaderPipelineBarrier barrier, nint handle) {
        RecordBarrier(barrier: barrier, handle: handle);
        TraceQueue(commandBuffer: commandBufferHandle, entry: null);
    }

    /// <summary>Gets or sets whether the fake keeps each command buffer's dispatches and barriers and appends them to
    /// <see cref="QueueOrder"/> as submissions hand their buffers to the queue, in the order the queue runs them.</summary>
    public bool TracksQueueOrder { get; set; }
    /// <summary>Gets the dispatches and barriers submitted while <see cref="TracksQueueOrder"/> is on, in queue order: a
    /// dispatch as its X and Y group counts, a barrier as <see langword="null"/>.</summary>
    public List<(uint X, uint Y)?> QueueOrder { get; } = [];
    private readonly Dictionary<nint, List<(uint X, uint Y)?>> m_queueTraces = [];

    // Notes a dispatch or a barrier in its command buffer's trace, which its submission appends to QueueOrder.
    private void TraceQueue(nint commandBuffer, (uint X, uint Y)? entry) {
        if (!TracksQueueOrder) { return; }
        lock (m_gate) {
            if (!m_queueTraces.TryGetValue(key: commandBuffer, value: out var trace)) {
                m_queueTraces.Add(key: commandBuffer, value: (trace = []));
            }
            trace.Add(item: entry);
        }
    }
    // The object a handle names, an image's view naming its image, or null for a handle the fake did not create.
    private Created? CreatedOf(nint handle) {
        lock (m_gate) {
            if (m_byHandle.TryGetValue(key: handle, value: out var created)) {
                return created;
            }

            return ((m_byHandle.TryGetValue(key: (handle - 1), value: out var image) && image.Kind.EndsWith(comparisonType: StringComparison.Ordinal, value: " image"))
                ? image
                : null);
        }
    }
    // Records a command that names an object the fake has already released, and, while pending reads are tracked, the
    // image a command buffer names.
    private void NoteUse(nint handle, string use, nint commandBuffer = 0) {
        var created = CreatedOf(handle: handle);

        if (created is { DisposeCount: > 0 } released) {
            lock (m_gate) {
                UsesAfterRelease.Add(item: $"{use} of {released}");
            }
        }
        if (
            !TracksPendingReads ||
            (created is null) ||
            (commandBuffer == 0)
        ) {
            return;
        }

        lock (m_gate) {
            ReadsOf(key: commandBuffer, map: m_commandReads).Add(item: created.Handle);
        }
    }
    // While pending reads are tracked, records the image a descriptor write names in its set's binding, replacing what
    // the binding named before.
    private void NoteSetWrite(nint set, uint binding, uint arrayElement, nint handle) {
        if (
            !TracksPendingReads ||
            (CreatedOf(handle: handle) is not { } created)
        ) {
            return;
        }

        lock (m_gate) {
            if (!m_setReads.TryGetValue(key: set, value: out var bindings)) {
                bindings = [];
                m_setReads.Add(key: set, value: bindings);
            }

            bindings[(binding, arrayElement)] = created.Handle;
        }
    }
    private static HashSet<nint> ReadsOf(Dictionary<nint, HashSet<nint>> map, nint key) {
        if (!map.TryGetValue(key: key, value: out var reads)) {
            reads = [];
            map.Add(key: key, value: reads);
        }

        return reads;
    }
    // Numbers a submission in queue order and, while pending reads are tracked, records it as the latest reader of every
    // image its command buffers named.
    private long Submitted(ReadOnlySpan<nint> commandBufferHandles) {
        lock (m_gate) {
            var number = ++m_submitted;

            foreach (var command in commandBufferHandles) {
                if (m_queueTraces.TryGetValue(key: command, value: out var trace)) {
                    QueueOrder.AddRange(collection: trace);
                }
            }
            if (TracksPendingReads) {
                foreach (var command in commandBufferHandles) {
                    if (!m_commandReads.TryGetValue(key: command, value: out var reads)) {
                        continue;
                    }

                    foreach (var image in reads) {
                        m_lastRead[image] = number;
                    }
                }
            }

            return number;
        }
    }
    // The queue finishes every submission through a number, in order.
    private void Complete(long through) {
        lock (m_gate) {
            CompletedThrough = Math.Max(val1: CompletedThrough, val2: through);
        }
    }
    // A pending submission that reads an image being disposed, or null.
    private long? PendingReader(nint imageHandle) => (
        (TracksPendingReads && m_lastRead.TryGetValue(key: imageHandle, value: out var number) && (QueueHeld || (number > CompletedThrough)))
            ? number
            : null);

    /// <summary>Returns whether a handle, an image's or its view's, names an object the fake created and has released:
    /// a surface handed to the display that names one is presented after release.</summary>
    /// <param name="handle">The handle.</param>
    /// <returns><see langword="true"/> when the object is released.</returns>
    public bool IsReleased(nint handle) => (CreatedOf(handle: handle) is { DisposeCount: > 0 });

    private void RecordBarrier(ShaderPipelineBarrier barrier, nint handle) {
        if (Recording) {
            Barriers.Add(item: (barrier, handle));
        }
    }
    private void Record(string text) {
        if (Recording) {
            Events.Add(item: text);
        }
    }

    // Each set is its own handle, above every object handle, so a law can tell apart the sets it binds.
    public nint AllocateSet(nint poolHandle, nint descriptorSetLayoutHandle, in GpuObjectName name) => ((nint)(SetHandleBase + Interlocked.Increment(location: ref m_sets)));
    public void BeginCommandBuffer(nint commandBufferHandle) {
        lock (m_gate) {
            if (m_commandReads.TryGetValue(key: commandBufferHandle, value: out var reads)) {
                reads.Clear();
            }
            if (m_queueTraces.TryGetValue(key: commandBufferHandle, value: out var trace)) {
                trace.Clear();
            }

            if (m_byHandle.TryGetValue(
                key: commandBufferHandle,
                value: out var pool
            )) {
                pool.Use();
            }
        }
    }
    public void BeginDebugGroup(nint commandBufferHandle, string label) { }
    public void BeginRenderPass(nint commandBufferHandle, IGpuFramebuffer framebuffer, GpuPixelRect? area = null) {
        var fake = ((FakeFramebuffer)framebuffer);

        foreach (var color in fake.Colors) {
            NoteUse(commandBuffer: commandBufferHandle, handle: color, use: "color attachment");
        }
        if (fake.Depth != 0) {
            NoteUse(commandBuffer: commandBufferHandle, handle: fake.Depth, use: "depth attachment");
        }
        if (Recording) {
            RenderPasses.Add(item: (fake.RenderPass.Description, fake.Colors, fake.Depth));
        }
    }
    public void BindDescriptorSet(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, uint group, nint descriptorSetHandle) {
        if (TracksPendingReads) {
            lock (m_gate) {
                if (m_setReads.TryGetValue(key: descriptorSetHandle, value: out var reads)) {
                    ReadsOf(key: commandBufferHandle, map: m_commandReads).UnionWith(other: reads.Values);
                }
            }
        }
        if (Recording) {
            BoundSets.Add(item: (group, descriptorSetHandle));
        }
    }
    public void BindIndexBuffer(nint commandBufferHandle, nint bufferHandle, ulong offsetBytes, ulong sizeBytes, GpuIndexFormat format) => RecordGraphics(buffer: bufferHandle, command: ((format == GpuIndexFormat.UInt16) ? "indices16" : "indices32"), count: 0, offsetBytes: offsetBytes, sizeBytes: sizeBytes);
    public void BindPipeline(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineHandle) { }
    public void BindVertexBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, uint strideBytes) => RecordGraphics(buffer: bufferHandle, command: "vertices", count: strideBytes, offsetBytes: 0, sizeBytes: sizeBytes);
    public void ClearStorageBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes = 0) {
        if (Recording) {
            Record(text: $"clear buffer {bufferHandle}");
        }
    }
    public void ClearStorageImage(nint commandBufferHandle, nint imageHandle, GpuPixelFormat format) {
        NoteUse(commandBuffer: commandBufferHandle, handle: imageHandle, use: "clear");
        ClearedImages.Add(item: imageHandle);
    }
    public void CopyImage(nint commandBufferHandle, nint sourceImageHandle, nint destinationImageHandle, uint width, uint height) {
        NoteUse(commandBuffer: commandBufferHandle, handle: sourceImageHandle, use: "copy from");
        NoteUse(commandBuffer: commandBufferHandle, handle: destinationImageHandle, use: "copy to");
        CopiedImages.Add(item: (sourceImageHandle, destinationImageHandle));
    }

    public bool SupportsResubmission { get; set; } = true;
    public long DescriptorRevision { get; set; }
    public Puck.Abstractions.Collections.ReferenceRevision CommandPublication(nint descriptorSetHandle) =>
        new(this, DescriptorRevision);
    public uint CopyRowAlignment => 1U;

    public void CopyBufferToImage(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint) =>
        NoteUse(commandBuffer: commandBufferHandle, handle: imageHandle, use: "copy to");
    public void CopyImageToBuffer(nint commandBufferHandle, nint imageHandle, nint bufferHandle, in GpuCopyFootprint footprint) =>
        NoteUse(commandBuffer: commandBufferHandle, handle: imageHandle, use: "copy from");
    public void CopyBuffer(nint commandBufferHandle, nint sourceBufferHandle, nint destinationBufferHandle, ulong sizeBytes, ulong sourceOffsetBytes = 0, ulong destinationOffsetBytes = 0) {
        if (Recording) {
            Record(text: $"copy buffer {sourceBufferHandle} to {destinationBufferHandle}");
        }
    }
    public IGpuCommandPool Create(in GpuObjectName name) => new FakeCommandPool(created: Create(kind: "command pool"));
    public IGpuComputePipeline Create(IGpuShaderModule computeShaderModule, GpuComputePipelineDescription description, in GpuObjectName name) => new FakePipeline(
        created: CreateCompiled(kind: "compute pipeline"),
        layout: description.Layout
    );
    public IGpuShaderModule Create(GpuShaderStage stage, ReadOnlyMemory<byte> bytecode, string name = "") => new FakeModule(created: CreateCompiled(kind: $"{stage} module"));
    public IGpuStorageBuffer CreateHostVisible(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        GpuBufferUsages.Validate(
            sizeBytes: sizeBytes,
            usage: usage
        );

        var buffer = new FakeHostBuffer(
            created: Create(
                bytes: sizeBytes,
                kind: $"host {usage} buffer"
            ),
            sizeBytes: sizeBytes
        );

        lock (m_gate) {
            m_hostBuffers[buffer.BufferHandle] = buffer;
        }

        return buffer;
    }
    // The fake has one memory, so a host-visible device-local buffer is a host-visible one.
    public IGpuStorageBuffer CreateHostVisibleDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) => CreateHostVisible(
        name: in name,
        sizeBytes: sizeBytes,
        usage: usage
    );
    public IGpuImage Create(GpuPixelFormat format, uint width, uint height, GpuImageUsage usage, in GpuObjectName name) {
        GpuImageUsages.ValidateCreate(
            format: format,
            height: height,
            usage: usage,
            width: width
        );

        return Image(
            format: format,
            height: height,
            usage: usage,
            width: width
        );
    }
    public IGpuImage CreateDepth(in GpuDepthAttachment attachment, uint width, uint height, bool sampled, in GpuObjectName name) {
        var usage = GpuImageUsages.ValidateDepth(
            attachment: in attachment,
            height: height,
            sampled: sampled,
            width: width
        );

        return Image(
            format: attachment.Format,
            height: height,
            usage: usage,
            width: width
        );
    }

    private FakeImage Image(GpuPixelFormat format, uint width, uint height, GpuImageUsage usage) => new(
        created: Create(
            bytes: ((((ulong)width) * height) * TexelBytes(format: format)),
            kind: $"{format} image"
        ),
        format: format,
        height: height,
        usage: usage,
        width: width
    );

    public IGpuPipeline Create(IGpuRenderPass renderPass, IGpuShaderModule vertexShaderModule, IGpuShaderModule? fragmentShaderModule, GpuGraphicsPipelineDescription description, in GpuObjectName name) {
        description.ValidateAgainst(renderPass: renderPass);

        var created = CreateCompiled(kind: "graphics pipeline");

        lock (m_gate) {
            GraphicsPipelines.Add(item: (renderPass.Description, description));
        }

        return new FakePipeline(
            created: created,
            layout: description.Layout
        );
    }
    public IGpuStorageBuffer CreateHostVisible(ReadOnlySpan<byte> data, GpuBufferUsage usage, in GpuObjectName name) {
        GpuBufferUsages.Validate(
            sizeBytes: ((ulong)data.Length),
            usage: usage
        );

        var created = Create(
            bytes: ((ulong)data.Length),
            kind: $"{usage} buffer"
        );

        GeometryBuffers.Add(item: (created.Handle, usage, data.ToArray()));

        return new FakeBuffer(
            created: created,
            sizeBytes: ((ulong)data.Length)
        );
    }
    public IGpuRenderPass Create(GpuRenderPassDescription description, in GpuObjectName name) => new FakeRenderPass(
        created: Create(kind: "render pass"),
        description: description
    );
    public IGpuFramebuffer CreateFramebuffer(IGpuRenderPass renderPass, IReadOnlyList<IGpuImage> colors, IGpuImage? depth, (uint Width, uint Height)? extent = null) {
        var (width, height) = GpuFramebuffers.Validate(
            colors: colors,
            depth: depth,
            description: renderPass.Description,
            stated: extent
        );

        return new FakeFramebuffer(
            colors: [.. colors.Select(selector: static image => image.ImageHandle)],
            created: Create(kind: "framebuffer"),
            depth: (depth?.ImageHandle ?? 0),
            height: height,
            renderPass: renderPass,
            width: width
        );
    }
    public IGpuBuffer CreateDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) => new FakeBuffer(
        created: Create(
            bytes: sizeBytes,
            kind: "buffer"
        ),
        sizeBytes: sizeBytes
    );
    public IGpuReadbackBuffer CreateReadback(ulong sizeBytes, in GpuObjectName name) => new FakeBuffer(
        created: Create(
            bytes: sizeBytes,
            kind: "buffer"
        ),
        sizeBytes: sizeBytes
    );
    public IGpuSurfaceImport CreateImport() => throw new NotSupportedException();
    public bool CanAdmit(string owner, IReadOnlyList<GpuDescriptorPoolSizes> pools, out string refusal) {
        lock (m_gate) {
            if (DescriptorHeap is { } heap) {
                return heap.CanAdmit(
                    owner: owner,
                    pools: pools,
                    refusal: out refusal
                );
            }
        }

        refusal = string.Empty;

        return true;
    }

    public long HeapReleaseRevision => (DescriptorHeap?.ReleaseRevision ?? 0L);
    public ulong MaxConstantBufferBytes => GpuDeviceCapabilities.DirectXConstantBufferBytes;
    public ulong MaxStorageBufferBytes => uint.MaxValue;

    public nint CreatePool(in GpuDescriptorPoolSizes sizes, in GpuObjectName name) {
        GpuDescriptorAdmission? admission = null;

        lock (m_gate) {
            if (
                (DescriptorHeap is { } heap) &&
                !heap.TryAdmit(
                    admission: out admission,
                    owner: "descriptor pool",
                    pools: [sizes],
                    refusal: out var refusal
                )
            ) {
                throw new GpuDescriptorHeapRefusalException(message: refusal);
            }
        }

        nint handle;

        try {
            handle = Create(kind: "descriptor pool").Handle;
        } catch {
            if (admission is not null) {
                lock (m_gate) {
                    DescriptorHeap!.Release(admission: admission);
                }
            }

            throw;
        }

        DescriptorPools.Add(item: sizes);

        if (admission is not null) {
            lock (m_gate) {
                m_poolRanges.Add(
                    key: handle,
                    value: admission
                );
            }
        }

        return handle;
    }
    public IGpuSurfaceReadback CreateReadback() => (ReadbackSupported
        ? new FakeReadback(gpu: this)
        : throw new NotSupportedException());
    public nint CreateSampler(GpuSamplerFilter filter = GpuSamplerFilter.Linear) => Create(kind: "sampler").Handle;
    public IGpuSubmissionFence CreateSubmissionFence(GpuObjectName name = default) {
        var created = Create(kind: "fence");
        return m_batch is null ? new FakeFence(this, created) : new BatchFence(this, created, name);
    }
    public IGpuSurfaceUpload CreateUpload() => throw new NotSupportedException();
    public bool TryImportFence(nint sharedHandle, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IGpuSharedFence? fence, out string refusal) {
        fence = null;
        refusal = "the fake device imports no fence";

        return false;
    }
    public bool TryImportWritable(nint sharedHandle, nint sharedFenceHandle, GpuPixelFormat format, uint width, uint height, GpuImageUsage usage, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IGpuExportableImage? image, out string refusal) {
        image = null;
        refusal = "the fake device imports no image";

        return false;
    }
    public void AddExternalWait(GpuExternalWait wait) => throw new NotSupportedException();
    public void DestroyPool(nint poolHandle) {
        if (0 == poolHandle) {
            return;
        }

        lock (m_gate) {
            if (m_poolRanges.Remove(
                key: poolHandle,
                value: out var admission
            )) {
                DescriptorHeap!.Release(admission: admission);
            }
        }

        Destroy(handle: poolHandle);
    }
    public void DestroySampler(nint samplerHandle) => Destroy(handle: samplerHandle);
    public void Dispatch(nint commandBufferHandle, uint groupCountX, uint groupCountY, uint groupCountZ) {
        if (Recording) {
            Dispatches.Add(item: (groupCountX, groupCountY, groupCountZ));
        }
        TraceQueue(commandBuffer: commandBufferHandle, entry: (groupCountX, groupCountY));
    }
    public void DispatchIndirect(nint commandBufferHandle, nint argumentBufferHandle, ulong argumentBufferOffset) { }

    public void DrawIndirectCount(nint commandBufferHandle, nint pipelineLayoutHandle, nint argumentBufferHandle, ulong argumentBufferOffset, nint countBufferHandle, ulong countBufferOffset, uint maxDrawCount) =>
        throw new NotSupportedException();
    public void Draw(nint commandBufferHandle, in GpuDrawParameters parameters) => RecordGraphics(command: "draw", buffer: 0, offsetBytes: 0, sizeBytes: 0, count: parameters.VertexCount);
    public void DrawIndexed(nint commandBufferHandle, uint indexCount) => RecordGraphics(buffer: 0, command: "draw-indexed", count: indexCount, offsetBytes: 0, sizeBytes: 0);
    public void EndCommandBuffer(nint commandBufferHandle) { }
    public void EndDebugGroup(nint commandBufferHandle) { }
    public void EndRenderPass(nint commandBufferHandle) { }
    public void MemoryBarrier(nint commandBufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) => RecordBarrierIn(commandBufferHandle: commandBufferHandle, barrier: new ShaderPipelineBarrier(DestinationAccess: destinationAccessMask, DestinationStage: destinationStageMask, Kind: ShaderPipelineBarrierKind.Buffer, NewLayout: GpuImageLayout.Undefined, OldLayout: GpuImageLayout.Undefined, SourceAccess: sourceAccessMask, SourceStage: sourceStageMask), handle: 0);
    /// <summary>Starts a new <see cref="PeakLiveBytes"/> window at the current <see cref="LiveBytes"/>.</summary>
    public void ResetPeakBytes() {
        lock (m_gate) {
            PeakLiveBytes = LiveBytes;
        }
    }
    public void PushConstants(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint offset, ReadOnlySpan<byte> data) {
        if (Recording) {
            PushedConstants.Add(item: (bindPoint, stageFlags, data.ToArray()));
        }
    }
    public void SetScissor(nint commandBufferHandle, GpuPixelRect rect) { }
    public void Submit(ReadOnlySpan<nint> commandBufferHandles) {
        if (m_batch?.TryDefer(commandBufferHandles, commandBufferHandles.Length, null) == true) { return; }
        Submissions++;
        _ = Submitted(commandBufferHandles: commandBufferHandles);
    }
    public void Submit(ReadOnlySpan<nint> commandBufferHandles, IGpuSubmissionFence fence) {
        if (fence is BatchFence batched) {
            if (!m_batch!.TryDefer(commandBufferHandles, commandBufferHandles.Length, batched)) {
                batched.Arm(Submitted(commandBufferHandles));
            }
            Submissions++;
            return;
        }
        if (LoseNextSubmission) { LoseNextSubmission = false; throw new DeviceLostException(message: "Injected loss before submission."); }
        if (RefuseNextSubmission) { RefuseNextSubmission = false; throw new InvalidOperationException(message: "Injected pre-submit failure."); }
        if (AbandonNextSubmission && (fence is FakeFence abandoned)) {
            AbandonNextSubmission = false;
            abandoned.Abandoned = true;

            return;
        }
        Submissions++;

        var number = Submitted(commandBufferHandles: commandBufferHandles);

        if (fence is FakeFence fake) {
            fake.Number = number;
        }
    }
    public void SubmitAndWait(ReadOnlySpan<nint> commandBufferHandles) {
        m_batch?.Split(GpuQueueCause.Drain);
        Submissions++;
        Complete(through: Submitted(commandBufferHandles: commandBufferHandles));
    }

    // Order-sensitive laws use the backends' actual hand-off and aliasing. Other laws count individual submissions.
    private Batch? m_batch;
    public Action<IGpuSubmissionFence>? BeforeQueue { get; set; }
    public void BatchSubmissions() => m_batch = new Batch(this);
    public int BatchesFlushed { get; private set; }

    public void BeginBatch() => m_batch?.Begin();
    public void FlushBatch() {
        BatchesFlushed++;
        m_batch?.Flush();
    }

    private sealed class Batch(FakePipelineGpu gpu) : GpuSubmissionBatch<nint> {
        protected override void Submit(ReadOnlySpan<nint> entries, GpuBatchedSubmissionFence? owner) {
            if (owner is not null) { gpu.BeforeQueue?.Invoke(owner); }
            var number = gpu.Submitted(entries);
            ((BatchFence?)owner)?.Arm(number);
        }
    }

    private sealed class BatchFence(FakePipelineGpu gpu, Created created, GpuObjectName name) : GpuBatchedSubmissionFence(name) {
        private long m_number;
        public void Arm(long number) {
            m_number = number;
            MarkArmed();
        }
        protected override bool NativeSignaled() => m_number <= gpu.CompletedThrough;
        protected override void WaitNative() {
            Assert.True(m_number > 0, "The driver was asked to wait before submission.");
            created.Wait();
            gpu.Complete(m_number);
        }
        protected override void DrainNative() => m_number = 0;
        protected override void DisposeNative() => created.Dispose();
        protected override bool TrySignalNative(EventWaitHandle signal) => signal.Set();
        protected override bool WaitNativeFor(TimeSpan slice) => throw new NotSupportedException();
    }
    public void TransitionBuffer(nint commandBufferHandle, nint bufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) => RecordBarrierIn(commandBufferHandle: commandBufferHandle, barrier: new ShaderPipelineBarrier(DestinationAccess: destinationAccessMask, DestinationStage: destinationStageMask, Kind: ShaderPipelineBarrierKind.Buffer, NewLayout: GpuImageLayout.Undefined, OldLayout: GpuImageLayout.Undefined, SourceAccess: sourceAccessMask, SourceStage: sourceStageMask), handle: bufferHandle);
    public void TransitionImageLayout(nint commandBufferHandle, nint imageHandle, GpuImageLayout oldLayout, GpuImageLayout newLayout, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) => RecordImageBarrier(commandBufferHandle: commandBufferHandle, imageHandle: imageHandle, barrier: new ShaderPipelineBarrier(DestinationAccess: destinationAccessMask, DestinationStage: destinationStageMask, Kind: ShaderPipelineBarrierKind.Image, NewLayout: newLayout, OldLayout: oldLayout, SourceAccess: sourceAccessMask, SourceStage: sourceStageMask));
    public void WaitIdle() {
        m_batch?.Split(GpuQueueCause.Drain);
        WaitIdleCount++;
        Record(text: "device drain");
        Complete(through: m_submitted);
    }
    public void WriteBuffer(nint descriptorSetHandle, uint binding, nint bufferHandle, ulong bufferSize, GpuBindingKind kind, uint elementStride, uint arrayElement, ulong offsetBytes) {
        lock (m_gate) {
            m_storageBuffers[(descriptorSetHandle, binding)] = bufferHandle;
        }
        if (Recording) {
            DescriptorWrites.Add(item: (descriptorSetHandle, binding, bufferHandle));
        }
        if (0 == elementStride) {
            RawBufferWrites++;
        } else {
            StructuredBufferWrites++;
        }
    }
    /// <summary>Returns the first <paramref name="sizeBytes"/> bytes of the host-visible buffer last written as the constant
    /// buffer at binding 0 of <paramref name="set"/>: the block a draw or dispatch binding that set reads.</summary>
    /// <param name="set">The descriptor set.</param>
    /// <param name="sizeBytes">The block's size.</param>
    /// <returns>The block's bytes.</returns>
    public byte[] ConstantBlock(nint set, int sizeBytes) {
        lock (m_gate) {
            return m_hostBuffers[m_constantBuffers[(set, 0U)]].Contents[..sizeBytes];
        }
    }
    /// <summary>Returns the handle of the buffer last written at a binding of <paramref name="set"/>.</summary>
    /// <param name="set">The descriptor set.</param>
    /// <param name="binding">The binding.</param>
    /// <returns>The buffer's handle.</returns>
    public nint StorageBuffer(nint set, uint binding) {
        lock (m_gate) {
            return m_storageBuffers[(set, binding)];
        }
    }
    /// <summary>Returns the first <paramref name="sizeBytes"/> bytes of the host-visible buffer last written at a binding
    /// of <paramref name="set"/>: what a dispatch binding that set reads there.</summary>
    /// <param name="set">The descriptor set.</param>
    /// <param name="binding">The binding.</param>
    /// <param name="sizeBytes">The bytes to read.</param>
    /// <returns>The buffer's bytes.</returns>
    public byte[] StorageBytes(nint set, uint binding, int sizeBytes) {
        lock (m_gate) {
            return m_hostBuffers[m_storageBuffers[(set, binding)]].Contents[..sizeBytes];
        }
    }
    public void WriteConstantBuffer(nint descriptorSetHandle, uint binding, uint arrayElement, nint bufferHandle, ulong bufferSize) {
        lock (m_gate) {
            m_constantBuffers[(descriptorSetHandle, binding)] = bufferHandle;
        }
    }
    public void WriteSampledImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) {
        NoteUse(handle: imageViewHandle, use: "sampled descriptor");
        NoteSetWrite(arrayElement: arrayElement, binding: binding, handle: imageViewHandle, set: descriptorSetHandle);
        if (Recording) {
            DescriptorWrites.Add(item: (descriptorSetHandle, binding, imageViewHandle));
        }
    }
    public void WriteSampler(nint descriptorSetHandle, uint binding, uint arrayElement, nint samplerHandle) { }
    public void WriteStorageImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) {
        NoteUse(handle: imageViewHandle, use: "storage descriptor");
        NoteSetWrite(arrayElement: arrayElement, binding: binding, handle: imageViewHandle, set: descriptorSetHandle);
        if (Recording) {
            DescriptorWrites.Add(item: (descriptorSetHandle, binding, imageViewHandle));
        }
    }

    /// <summary>One created object: its creation number, kind, handle, the bytes it occupies, and how often it was
    /// disposed.</summary>
    internal sealed class Created(FakePipelineGpu gpu, nint handle, string kind, int number, ulong bytes) {
        public ulong Bytes { get; } = bytes;

        public int DisposeCount { get; private set; }

        public nint Handle { get; } = handle;
        public string Kind { get; } = kind;
        public int Number { get; } = number;
        /// <summary>Gets the managed thread that created the object.</summary>
        public int ThreadId { get; } = Environment.CurrentManagedThreadId;

        /// <summary>Gets how often the object was used: a fence waited on, or a command pool's buffer begun.</summary>
        public int UseCount { get; private set; }

        public void Dispose() {
            lock (gpu.m_gate) {
                DisposeCount++;

                if (DisposeCount == 1) {
                    gpu.LiveBytes -= Bytes;
                    _ = gpu.Memory?.CountReleased(allocation: Handle, device: MemoryDevice);

                    if (gpu.PendingReader(imageHandle: Handle) is { } pending) {
                        gpu.UsesAfterRelease.Add(item: $"dispose of {this} while submission {pending} that reads it is pending");
                    }
                }

                if (gpu.Recording) {
                    gpu.Record(text: $"dispose {Kind} #{Number}");
                }
            }
        }
        public void Use() => UseCount++;
        public void Wait() {
            UseCount++;

            if (gpu.Recording) {
                gpu.Record(text: $"wait {Kind} #{Number}");
            }
        }
        public override string ToString() => $"#{Number} {Kind} (disposed {DisposeCount}x)";
    }

    private sealed class FakeBuffer(Created created, ulong sizeBytes) : IGpuStorageBuffer, IGpuReadbackBuffer {
        public nint BufferHandle => created.Handle;
        public ulong SizeBytes => sizeBytes;

        public void Dispose() => created.Dispose();
        public void Write<T>(ReadOnlySpan<T> data) where T : unmanaged => throw new NotSupportedException();
        public void Read(Span<byte> destination, ulong sourceOffsetBytes = 0UL) => destination.Clear();
        public void Write<T>(ReadOnlySpan<T> data, ulong destinationOffsetBytes) where T : unmanaged => throw new NotSupportedException();
    }
    // A host-visible buffer: the bytes a host write puts in it, which a law reads back as the GPU would.
    private sealed class FakeHostBuffer(Created created, ulong sizeBytes) : IGpuStorageBuffer {
        public nint BufferHandle => created.Handle;
        public byte[] Contents { get; } = new byte[sizeBytes];
        public ulong SizeBytes => sizeBytes;

        public void Dispose() => created.Dispose();
        public void Write<T>(ReadOnlySpan<T> data) where T : unmanaged => Write(
            data: data,
            destinationOffsetBytes: 0
        );
        public void Write<T>(ReadOnlySpan<T> data, ulong destinationOffsetBytes) where T : unmanaged =>
            System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: data).CopyTo(destination: Contents.AsSpan(start: checked((int)destinationOffsetBytes)));
    }
    private sealed class FakeCommandPool(Created created) : IGpuCommandPool {
        public nint CommandBufferHandle => created.Handle;

        public void Dispose() => created.Dispose();
    }
    private sealed class QueueTimeline(FakePipelineGpu gpu) : GpuQueueTimeline {
        private readonly Queue<(ulong Value, long Submission)> m_checkpoints = new();
        private ulong m_completed;

        protected override void BeforeCheckpoint() => gpu.m_batch?.Split(GpuQueueCause.QueueDoor);
        protected override void Signal(ulong value) => m_checkpoints.Enqueue((value, gpu.SubmissionsMade));

        protected override ulong ReadCompleted() {
            while (!gpu.QueueHeld && m_checkpoints.TryPeek(out var checkpoint) && (checkpoint.Submission <= gpu.CompletedThrough)) {
                m_completed = m_checkpoints.Dequeue().Value;
            }

            return m_completed;
        }

        protected override void DisposeNative() => m_checkpoints.Clear();
    }

    private sealed class FakeFence(FakePipelineGpu gpu, Created created) : IGpuSubmissionFence {
        // The submission the fence was last armed with, in queue order.
        public long Number;
        // Whether the fence's submission never reached the queue.
        public bool Abandoned;

        public bool ReachedQueue => !Abandoned;
        // The fake queue finishes every submission as it is made, unless the law holds it or stops it at a submission.
        public bool IsSignaled => ((gpu.LoseFenceQueryAfterCreation > 0 && gpu.CreationCount > gpu.LoseFenceQueryAfterCreation)
            ? throw new DeviceLostException("Injected loss during fence query after allocation.")
            : (Abandoned ? throw new GpuSubmissionAbandonedException() : (!gpu.QueueHeld && (Number <= gpu.CompletedThrough))));

        public void Dispose() => created.Dispose();
        // The fake queue has no completion to hand a signal to: it sets the signal, so whoever waits on it polls.
        public void SignalOnCompletion(EventWaitHandle signal) => _ = signal.Set();
        // The fake queue defers nothing.
        public void HandOff() { }
        public void Wait() {
            if (Abandoned) {
                Abandoned = false;

                throw new GpuSubmissionAbandonedException();
            }
            created.Wait();
            gpu.Complete(through: Number);
        }
    }
    private sealed class FakeImage(Created created, GpuPixelFormat format, uint width, uint height, GpuImageUsage usage) : IGpuImage {
        public GpuPixelFormat Format => format;
        public uint Height => height;
        public nint ImageHandle => created.Handle;
        public nint ImageViewHandle => (created.Handle + 1);
        public GpuImageUsage Usage => usage;
        public uint Width => width;

        public void Dispose() => created.Dispose();
    }
    private sealed class FakeModule(Created created) : IGpuShaderModule {
        public nint Handle => created.Handle;

        public void Dispose() => created.Dispose();
    }
    // A pipeline created from a layout has a set layout per group it binds, at its handle plus four plus the group's
    // ordinal, and zero where it binds none.
    private sealed class FakePipeline(Created created, GpuPipelineLayoutDescription? layout) : IGpuComputePipeline, IGpuPipeline {
        public nint DescriptorSetLayoutHandle => (created.Handle + 1);
        public IReadOnlyList<nint> GroupLayoutHandles { get; } = ((layout is null)
            ? []
            : [.. Enumerable.Range(
                count: ((int)(layout.Groups.Max(selector: static group => group.Ordinal) + 1)),
                start: 0
            ).Select(selector: ordinal => (layout.Groups.Any(predicate: group => (group.Ordinal == ordinal))
                ? ((created.Handle + 4) + ordinal)
                : 0))]);
        public nint Handle => created.Handle;
        public nint LayoutHandle => (created.Handle + 2);

        public void Dispose() => created.Dispose();
    }
    private sealed class FakeReadback(FakePipelineGpu gpu) : IGpuSurfaceReadback {
        private byte[] m_pixels = [];
        private Created? m_staging;

        public ulong OwnedBytes => StagingBytes;
        public ulong StagingBytes => ((m_staging is { DisposeCount: 0 } staging)
            ? staging.Bytes
            : 0UL);

        public void Dispose() => m_staging?.Dispose();
        public ReadOnlyMemory<byte> Read(nint sourceImageHandle, GpuPixelFormat format, uint width, uint height, GpuImageLayout sourceLayout) {
            var bytes = GpuPixelFormats.ImageByteLength(format: format, height: height, width: width);

            if (gpu.LoseNextReadback) {
                gpu.LoseNextReadback = false;

                throw new DeviceLostException(message: "Injected loss during readback.");
            }

            gpu.NoteUse(handle: sourceImageHandle, use: "readback");
            gpu.Readbacks.Add(item: (sourceImageHandle, sourceLayout));

            if (StagingBytes != bytes) {
                m_staging?.Dispose();
                m_staging = gpu.Create(
                    bytes: bytes,
                    kind: "readback staging"
                );
                m_pixels = new byte[bytes];
            }

            return m_pixels;
        }
    }
    private sealed class FakeFramebuffer(Created created, IGpuRenderPass renderPass, uint width, uint height, nint[] colors, nint depth) : IGpuFramebuffer {
        public nint[] Colors => colors;
        public nint Depth => depth;
        public uint Height => height;
        public IGpuRenderPass RenderPass => renderPass;
        public uint Width => width;

        public void Dispose() => created.Dispose();
    }
    private sealed class FakeRenderPass(Created created, GpuRenderPassDescription description) : IGpuRenderPass {
        public GpuRenderPassDescription Description => description;

        public void Dispose() => created.Dispose();
    }
}
