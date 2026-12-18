using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using static Puck.Testing.FakeGpuDevice;

namespace Puck.Testing;

/// <summary>
/// A device-free GPU that models memory for the one kernel whose effect a host law can predict: the region copy,
/// <c>region-copy.comp</c>, which every staged <see cref="GpuRegion"/> records. Every buffer has zero-filled storage and
/// carries its own handle; host writes land in those bytes and are tallied per buffer; descriptor sets remember which
/// buffer each binding names; and a dispatch recorded while the pipeline built from <see cref="RegionCopyBytecode"/> is
/// bound runs that kernel's copy at record time: binding 0 holds requests, binding 2 source data, and binding 1 the
/// destination. The seven-word header states count, runs, source/destination bases, row width and source/destination
/// strides. The run table maps thread ordinal to logical word (one ordered walk here, binary search in the kernel).
/// A zero row width reads packed source data by ordinal; a nonzero width maps the logical row and column through each
/// buffer's stride. Both modes copy uints bit-exactly; packed regions alias their request and source-data bindings. The
/// dispatch must carry exactly the groups the count needs, and nothing pushes constants to the copy. The copy runs when it
/// is recorded, which is its execution order only when the command buffers are submitted in the order they were recorded,
/// and does not model concurrent execution. A buffer clear zeroes its bytes, a copy copies them, and a readback reads them. A disposed buffer is forgotten. Everything else is <see cref="FakeGpuDevice"/>.
/// <para>Shader modules and pipelines are created on the job pool's workers, several at once
/// (<c>GpuPassPipelineCache.Jobs</c>), so handles come from an interlocked counter and the copy kernel is
/// identified by the handles of the modules built from its bytecode and the pipelines built from those modules, each a
/// concurrent set, never by one shared field a concurrent build could overwrite.</para>
/// </summary>
internal sealed class UploadModelGpu :
    IGpuDeviceContext,
    IGpuPipelineFactory,
    IGpuRecorder,
    IGpuBindings,
    IGpuShaderModuleFactory,
    IGpuBufferFactory,
    IGpuQueueSubmitter {
    /// <summary>The first bytecode byte that marks the region-copy kernel.</summary>
    public const byte RegionCopyBytecode = 0xF7;

    private readonly Dictionary<(nint Set, uint Binding), nint> m_bindings = [];
    private readonly ConcurrentDictionary<nint, MemoryBuffer> m_buffers = new();
    private readonly List<UploadModelBufferBarrier> m_bufferBarriers = [];
    private readonly Dictionary<string, ulong> m_copiedInto = new(comparer: StringComparer.Ordinal);

    private readonly FakeGpuDevice m_inner;

    private readonly ConcurrentDictionary<nint, byte> m_uploadModules = new();
    private readonly ConcurrentDictionary<nint, byte> m_uploadPipelines = new();
    private readonly ConcurrentDictionary<nint, string> m_pipelineNames = new();
    // The command buffers recorded since a barrier whose first scope holds the compute stage, which orders every earlier
    // compute read of a staged destination before a copy writes it, and the buffers a transition from the compute stage
    // orders the same way in one command buffer; a copy recorded under neither is refused.
    private readonly HashSet<nint> m_readsOrdered = [];
    private readonly HashSet<(nint CommandBuffer, nint Buffer)> m_bufferReadsOrdered = [];

    // The predicate that drops a reset command buffer's reads is made once, so recording allocates none.
    private Predicate<(nint CommandBuffer, nint Buffer)>? m_ofResetCommandBuffer;
    private nint m_resetCommandBuffer;

    private readonly nint[] m_boundSets = new nint[8];

    // The pass whose debug group is open, and the set each pass last bound at each group (BoundSetOf).
    private string? m_pass;

    private readonly Dictionary<(string Part, uint Group), nint> m_passSets = [];

    private nint m_boundPipeline;
    private nint m_boundSet;

    /// <summary>Gets the pipeline the most recent bind selected.</summary>
    public string BoundPipelineName => m_pipelineNames[m_boundPipeline];
    /// <summary>Gets the name of every compute pipeline the device has created, in no order.</summary>
    public IReadOnlyCollection<string> CreatedPipelineNames => [.. m_pipelineNames.Values];

    /// <summary>Initializes a new instance of the <see cref="UploadModelGpu"/> class.</summary>
    /// <param name="clock">The clock the device hands its background work (<see cref="IGpuDeviceContext.Time"/>), which a
    /// law steps by frames; <see langword="null"/> for the host's.</param>
    public UploadModelGpu(TimeProvider? clock = null) {
        m_inner = new FakeGpuDevice(clock: clock);
        Services = new GpuDeviceServices {
            Bindings = this,
            BufferFactory = this,
            CommandPoolFactory = m_inner.Services.CommandPoolFactory,
            ImageFactory = m_inner.Services.ImageFactory,
            PipelineFactory = this,
            Retirement = new GpuDeviceRetirement(),
            QueueSubmitter = this,
            Recorder = this,
            RenderPassFactory = m_inner.Services.RenderPassFactory,
            ShaderModuleFactory = this,
            SurfaceTransferFactory = m_inner.Services.SurfaceTransferFactory,
        };
    }

    /// <summary>Gets or sets the descriptor heap every pool is admitted into, or <see langword="null"/> for none; the heap
    /// of the wrapped <see cref="FakeGpuDevice"/>.</summary>
    public GpuDescriptorHeapBudget? DescriptorHeap {
        get => m_inner.DescriptorHeap;
        set => m_inner.DescriptorHeap = value;
    }
    /// <summary>Gets every descriptor pool created, in creation order, as its creation sized it.</summary>
    public IReadOnlyList<GpuDescriptorPoolSizes> PoolsCreated => m_inner.PoolsCreated;
    public long AdapterLuid => 0L;
    public GpuDeviceCapabilities? Capabilities => null;
    public GpuDeviceIdentity? Identity => null;
    /// <summary>Gets or sets the memory profile the device reports; the default reports nothing, which stages every
    /// region.</summary>
    public GpuMemoryProfile MemoryProfile { get; set; }
    public GpuMemoryReading MemoryReading => GpuMemoryReading.Absent;
    /// <summary>Gets the clock the device hands its background work: its inner device's
    /// (<see cref="FakeGpuDevice.Clock"/>).</summary>
    public TimeProvider Clock => m_inner.Clock;

    TimeProvider IGpuDeviceContext.Time => Clock;

    public void RefreshMemoryReading() { }

    /// <summary>Gets or sets the gate every compute pipeline named <see cref="ComputePipelineGateName"/> waits on before it
    /// is created, or <see langword="null"/> for none. Pipelines build on pool threads, never on the frame thread.</summary>
    public ManualResetEventSlim? ComputePipelineGate { get; set; }
    /// <summary>Gets or sets the name of the compute pipeline <see cref="ComputePipelineGate"/> holds.</summary>
    public string? ComputePipelineGateName { get; set; }

    /// <summary>Gets or sets the longest a held creation waits on <see cref="ComputePipelineGate"/> before it goes on
    /// anyway: a minute by default, so a law that never opens the gate still ends.</summary>
    public TimeSpan ComputePipelineGateTimeout { get; set; } = TimeSpan.FromSeconds(value: 60);

    /// <summary>Gets the model's buffers, bindings, pipelines, shader modules and recorder, and the
    /// <see cref="FakeGpuDevice"/>'s other services.</summary>
    public GpuDeviceServices Services { get; }
    /// <summary>Gets the buffer descriptors written into sets since the last <see cref="ResetTallies"/>.</summary>
    public int BufferDescriptorWrites { get; private set; }
    /// <summary>Gets the table-upload copies recorded since the last <see cref="ResetTallies"/>.</summary>
    public int UploadCopies { get; private set; }
    /// <summary>Gets the raw buffer-copy bytes recorded since the last tally reset.</summary>
    public ulong BufferCopyBytes { get; private set; }
    /// <summary>Gets every buffer barrier recorded, in recording order, with the accesses and stages it names.</summary>
    public IReadOnlyList<UploadModelBufferBarrier> BufferBarriers => m_bufferBarriers;

    /// <summary>Gets the bytes of the one device-local buffer of <paramref name="sizeBytes"/>.</summary>
    /// <param name="sizeBytes">The buffer's size; exactly one device-local buffer must have it.</param>
    /// <param name="part">An optional object-name part distinguishing equally sized tables.</param>
    /// <returns>The buffer's current contents.</returns>
    public byte[] DeviceLocal(ulong sizeBytes, string? part = null) => Single(
        hostVisible: false,
        part: part,
        sizeBytes: sizeBytes
    ).Memory;
    /// <summary>Gets the bytes of the one live device-local buffer created under an object-name part, whatever its size.</summary>
    /// <param name="part">The object-name part; exactly one live device-local buffer must carry it.</param>
    /// <returns>The buffer's current contents.</returns>
    public byte[] DeviceLocalOf(string part) => m_buffers.Values.Single(predicate: buffer =>
        (!buffer.Uniform && !buffer.HostVisible && string.Equals(a: buffer.Part, b: part, comparisonType: StringComparison.Ordinal))).Memory;

    /// <summary>Gets the host-visible buffers created in the device-local aperture
    /// (<see cref="IGpuBufferFactory.CreateHostVisibleDeviceLocal"/>) and still live.</summary>
    public int ApertureBuffers => m_buffers.Values.Count(predicate: static buffer => buffer.Aperture);
    /// <summary>Gets the bytes of every live buffer, at each buffer's created size.</summary>
    public ulong BufferBytes => m_buffers.Values.Aggregate(
        func: static (total, buffer) => (total + buffer.SizeBytes),
        seed: 0UL
    );
    /// <summary>Gets every live buffer as its object-name part and created size (<c>part:bytes</c>), in a stable order, so
    /// two readings name the buffers that came or went between them.</summary>
    public IReadOnlyList<string> LiveBuffers => [.. m_buffers.Values
        .Select(selector: static buffer => $"{(buffer.Part ?? "unnamed")}:{buffer.SizeBytes}")
        .Order(comparer: StringComparer.Ordinal)];
    /// <summary>Gets the host-visible buffers created in host memory and still live.</summary>
    public int HostBuffers => m_buffers.Values.Count(predicate: static buffer => (buffer.HostVisible && !buffer.Aperture));

    /// <summary>Gets the bytes of the one host-visible buffer of <paramref name="sizeBytes"/>.</summary>
    /// <param name="sizeBytes">The buffer's size; exactly one host-visible buffer must have it.</param>
    /// <returns>The buffer's current contents.</returns>
    public byte[] HostVisible(ulong sizeBytes) => Single(
        hostVisible: true,
        sizeBytes: sizeBytes
    ).Memory;
    /// <summary>Returns the set most recently bound at a group, or zero before one was.</summary>
    /// <param name="group">The group.</param>
    /// <returns>The set's handle.</returns>
    public nint BoundSet(uint group) => m_boundSets[group];
    /// <summary>Returns the set a pass most recently bound at a group, the pass named by the last segment of its debug
    /// group's label (a render graph pass's <c>package$part</c>), so a law reads one pass's block whatever passes record
    /// after it.</summary>
    /// <param name="part">The pass's part name.</param>
    /// <param name="group">The group.</param>
    /// <returns>The set's handle.</returns>
    /// <exception cref="KeyNotFoundException">No pass of that name has bound a set at the group.</exception>
    public nint BoundSetOf(string part, uint group) => m_passSets[(part, group)];

    /// <summary>Gets or sets the list every set bind is appended to, in recording order, as its group, its set and the part
    /// of the pass whose debug group it was bound in (BoundSetOf), or
    /// <see langword="null"/>, the default, to record none.</summary>
    public List<(uint Group, nint Set, string? Part)>? SetBinds { get; set; }

    /// <summary>Gets or sets how many fenced frame submissions (every category but background work's,
    /// <see cref="GpuQueueWork.IsBackground"/>) pass before the next one throws before any command reaches the queue,
    /// or -1, the default, for none. Background jobs neither count nor are refused, so a law that refuses a frame's
    /// render refuses it however far the background work has run.</summary>
    public int FencedSubmissionsBeforeRefusal { get; set; } = -1;
    /// <summary>Gets or sets how many fenced background submissions (<see cref="GpuQueueWork.IsBackground"/>) pass
    /// before the next one throws before any command reaches the queue, or -1, the default, for none.</summary>
    public int BackgroundSubmissionsBeforeRefusal { get; set; } = -1;

    /// <summary>Returns the handle of the buffer a set's binding names.</summary>
    /// <param name="set">The set.</param>
    /// <param name="binding">The binding.</param>
    /// <returns>The buffer's handle.</returns>
    public nint BufferAt(nint set, uint binding) => m_bindings[(set, binding)];
    /// <summary>Gets the bytes of the live buffer whose handle is <paramref name="bufferHandle"/>.</summary>
    /// <param name="bufferHandle">The buffer's handle.</param>
    /// <returns>The buffer's current contents.</returns>
    public byte[] Memory(nint bufferHandle) => m_buffers[bufferHandle].Memory;

    /// <summary>Gets every live buffer's handle, the part of its name and its size, so a law can find a table by name.</summary>
    public IReadOnlyList<(nint Handle, string? Part, ulong SizeBytes, bool HostVisible)> Buffers =>
        [.. m_buffers.Values.Select(selector: static buffer => (buffer.BufferHandle, buffer.Part, buffer.SizeBytes, buffer.HostVisible))];

    /// <summary>Gets the host-visible bytes written since the last <see cref="ResetTallies"/>, per buffer size, for
    /// every storage buffer that received any; uniform blocks are <see cref="BlockBytes"/>'s.</summary>
    /// <returns>Each written buffer's size and the bytes written to it.</returns>
    public (ulong SizeBytes, long Written)[] HostWrites() => [.. m_buffers.Values
        .Where(predicate: buffer => (!buffer.Uniform && (buffer.Written > 0L)))
        .Select(selector: buffer => (buffer.SizeBytes, buffer.Written))];
    public string DescribeHostWrites() => string.Join(separator: ", ", values: m_buffers.Values
        .Where(predicate: static buffer => (!buffer.Uniform && (buffer.Written > 0)))
        .Select(selector: static buffer => $"{(buffer.Part ?? "unnamed")}={buffer.Written}B"));
    /// <summary>Gets the host-visible bytes written to storage buffers since the last <see cref="ResetTallies"/>.</summary>
    /// <returns>The byte count.</returns>
    public long HostBytes() => m_buffers.Values.Where(predicate: static buffer => !buffer.Uniform).Sum(selector: buffer => buffer.Written);
    /// <summary>Gets the host-visible bytes written since the last <see cref="ResetTallies"/> to the storage buffers created
    /// under an object-name part, so a law reads one table's writes whatever else the upload records.</summary>
    /// <param name="part">The object-name part.</param>
    /// <returns>The byte count.</returns>
    public long HostBytes(string part) => m_buffers.Values
        .Where(predicate: buffer => (!buffer.Uniform && buffer.HostVisible && string.Equals(a: buffer.Part, b: part, comparisonType: StringComparison.Ordinal)))
        .Sum(selector: static buffer => buffer.Written);
    /// <summary>Gets the raw buffer-copy bytes recorded into the buffers created under an object-name part since the last
    /// <see cref="ResetTallies"/>.</summary>
    /// <param name="part">The destination's object-name part.</param>
    /// <returns>The byte count.</returns>
    public ulong BufferCopyBytesInto(string part) => (m_copiedInto.TryGetValue(key: part, value: out var bytes) ? bytes : 0UL);
    /// <summary>Gets the bytes written to uniform blocks since the last <see cref="ResetTallies"/>.</summary>
    /// <returns>The byte count.</returns>
    public long BlockBytes() => m_buffers.Values.Where(predicate: static buffer => buffer.Uniform).Sum(selector: buffer => buffer.Written);
    /// <summary>Zeroes the host-write and upload-copy tallies.</summary>
    public void ResetTallies() {
        foreach (var buffer in m_buffers.Values) {
            buffer.Written = 0L;
        }

        UploadCopies = 0;
        BufferCopyBytes = 0;
        m_copiedInto.Clear();
        BufferDescriptorWrites = 0;
    }
    public void WaitIdle() { }

    IGpuComputePipeline IGpuPipelineFactory.Create(IGpuShaderModule computeShaderModule, GpuComputePipelineDescription description, in GpuObjectName name) {
        // A held gate is a driver compiling on a cold cache: the creation waits in the build's pool thread until the
        // harness opens it, so the frames produced meanwhile are the ones a slow build leaves to the installed graph.
        if ((ComputePipelineGate is { } gate) && string.Equals(a: description.Name, b: ComputePipelineGateName, comparisonType: StringComparison.Ordinal)) {
            _ = gate.Wait(timeout: ComputePipelineGateTimeout);
        }
        var pipeline = m_inner.Services.PipelineFactory.Create(computeShaderModule: computeShaderModule, description: description, name: name);

        m_pipelineNames[pipeline.Handle] = description.Name;

        if (m_uploadModules.ContainsKey(key: computeShaderModule.Handle)) {
            _ = m_uploadPipelines.TryAdd(
                key: pipeline.Handle,
                value: 0
            );
        }

        return pipeline;
    }
    IGpuShaderModule IGpuShaderModuleFactory.Create(GpuShaderStage stage, ReadOnlyMemory<byte> bytecode, string name) {
        var module = m_inner.Services.ShaderModuleFactory.Create(bytecode: bytecode, name: name, stage: stage);

        if (
            !bytecode.IsEmpty &&
            (bytecode.Span[0] == RegionCopyBytecode)
        ) {
            _ = m_uploadModules.TryAdd(
                key: module.Handle,
                value: 0
            );
        }

        return module;
    }
    IGpuStorageBuffer IGpuBufferFactory.CreateHostVisible(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        _ = HostVisibleFamilies.Add(item: name.MemoryFamily());

        return Buffer(hostVisible: true, sizeBytes: sizeBytes, uniform: usage.HasFlag(flag: GpuBufferUsage.Uniform), part: name.Part);
    }

    /// <summary>Gets the families every host-visible buffer was created under.</summary>
    public HashSet<string> HostVisibleFamilies { get; } = new(comparer: StringComparer.Ordinal);

    IGpuStorageBuffer IGpuBufferFactory.CreateHostVisibleDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) => Buffer(aperture: true, hostVisible: true, sizeBytes: sizeBytes, uniform: usage.HasFlag(flag: GpuBufferUsage.Uniform), part: name.Part);

    public Func<GpuObjectName, ulong, GpuBufferPages?>? DestinationPages { get; set; }

    IGpuBuffer IGpuBufferFactory.CreateDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        var pages = DestinationPages?.Invoke(name, sizeBytes);
        var buffer = Buffer(hostVisible: false, sizeBytes: sizeBytes, part: name.Part);

        return ((pages is null) ? buffer : new PagedBuffer(buffer: buffer, pages: pages));
    }

    private sealed class PagedBuffer(IGpuBuffer buffer, GpuBufferPages pages) : IGpuPagedBuffer {
        public nint BufferHandle => buffer.BufferHandle;
        public GpuBufferPages Pages => pages;
        public ulong SizeBytes => buffer.SizeBytes;

        public void Dispose() => buffer.Dispose();
    }

    IGpuReadbackBuffer IGpuBufferFactory.CreateReadback(ulong sizeBytes, in GpuObjectName name) => Buffer(hostVisible: true, sizeBytes: sizeBytes);
    IGpuPipeline IGpuPipelineFactory.Create(IGpuRenderPass renderPass, IGpuShaderModule vertexShaderModule, IGpuShaderModule? fragmentShaderModule, GpuGraphicsPipelineDescription description, in GpuObjectName name) =>
        m_inner.Services.PipelineFactory.Create(description: description, fragmentShaderModule: fragmentShaderModule, name: name, renderPass: renderPass, vertexShaderModule: vertexShaderModule);

    /// <summary>Gets or sets the modeled device's constant-buffer view limit.</summary>
    public ulong MaxConstantBufferBytes { get; set; } = GpuDeviceCapabilities.DirectXConstantBufferBytes;
    /// <summary>Gets or sets the modeled device's storage-buffer view limit.</summary>
    public ulong MaxStorageBufferBytes { get; set; } = uint.MaxValue;

    long IGpuBindings.HeapReleaseRevision => m_inner.Services.Bindings.HeapReleaseRevision;

    nint IGpuBindings.AllocateSet(nint poolHandle, nint descriptorSetLayoutHandle, in GpuObjectName name) =>
        m_inner.Services.Bindings.AllocateSet(descriptorSetLayoutHandle: descriptorSetLayoutHandle, name: name, poolHandle: poolHandle);
    bool IGpuBindings.CanAdmit(string owner, IReadOnlyList<GpuDescriptorPoolSizes> pools, out string refusal) => m_inner.Services.Bindings.CanAdmit(owner: owner, pools: pools, refusal: out refusal);
    nint IGpuBindings.CreatePool(in GpuDescriptorPoolSizes sizes, in GpuObjectName name) => m_inner.Services.Bindings.CreatePool(name: name, sizes: sizes);
    nint IGpuBindings.CreateSampler(GpuSamplerFilter filter) => m_inner.Services.Bindings.CreateSampler(filter: filter);
    void IGpuBindings.DestroyPool(nint poolHandle) { }
    void IGpuBindings.DestroySampler(nint samplerHandle) { }
    void IGpuBindings.WriteBuffer(nint descriptorSetHandle, uint binding, nint bufferHandle, ulong bufferSize, GpuBindingKind kind, uint elementStride, uint arrayElement, ulong offsetBytes) {
        m_bindings[(descriptorSetHandle, binding)] = bufferHandle;
        BufferDescriptorWrites++;
    }
    void IGpuBindings.WriteConstantBuffer(nint descriptorSetHandle, uint binding, uint arrayElement, nint bufferHandle, ulong bufferSize) {
        IGpuBindings.RequireConstantBufferSize(bufferSize: bufferSize, maximumBytes: MaxConstantBufferBytes);
        m_bindings[(descriptorSetHandle, binding)] = bufferHandle;
    }
    void IGpuBindings.WriteSampledImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) { }
    void IGpuBindings.WriteSampler(nint descriptorSetHandle, uint binding, uint arrayElement, nint samplerHandle) { }
    void IGpuBindings.WriteStorageImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) { }
    void IGpuRecorder.BeginCommandBuffer(nint commandBufferHandle) {
        _ = m_readsOrdered.Remove(item: commandBufferHandle);
        m_resetCommandBuffer = commandBufferHandle;
        _ = m_bufferReadsOrdered.RemoveWhere(match: (m_ofResetCommandBuffer ??= (entry => (entry.CommandBuffer == m_resetCommandBuffer))));
    }
    void IGpuRecorder.EndCommandBuffer(nint commandBufferHandle) { }
    void IGpuRecorder.BeginDebugGroup(nint commandBufferHandle, string label) => m_pass = label[(label.LastIndexOf(value: '$') + 1)..];
    void IGpuRecorder.EndDebugGroup(nint commandBufferHandle) => m_pass = null;
    void IGpuRecorder.BeginRenderPass(nint commandBufferHandle, IGpuFramebuffer framebuffer, GpuPixelRect? area) { }
    void IGpuRecorder.EndRenderPass(nint commandBufferHandle) { }
    void IGpuRecorder.BindVertexBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, uint strideBytes) { }
    void IGpuRecorder.BindIndexBuffer(nint commandBufferHandle, nint bufferHandle, ulong offsetBytes, ulong sizeBytes, GpuIndexFormat format) { }
    void IGpuRecorder.SetScissor(nint commandBufferHandle, GpuPixelRect rect) { }
    void IGpuRecorder.Draw(nint commandBufferHandle, in GpuDrawParameters parameters) { }
    void IGpuRecorder.DrawIndexed(nint commandBufferHandle, uint indexCount) { }
    void IGpuRecorder.DispatchIndirect(nint commandBufferHandle, nint argumentBufferHandle, ulong argumentBufferOffset) { }

    /// <summary>Gets or sets an optional log of every counted indirect draw: its argument buffer and first record's byte
    /// offset, the records it may execute (<c>maxDrawCount</c>), and how many of those hold a nonzero index or instance
    /// count. The model runs no compaction kernel, so every record a counted draw reaches should read empty here; a record
    /// that does not is one a backend without counted draws would execute.</summary>
    public List<(nint Buffer, ulong Offset, uint Records, int Occupied)>? CountedDraws { get; set; }

    // The model rasterizes nothing, so a counted indirect draw records nothing but its argument records' state.
    void IGpuRecorder.DrawIndirectCount(nint commandBufferHandle, nint pipelineLayoutHandle, nint argumentBufferHandle, ulong argumentBufferOffset, nint countBufferHandle, ulong countBufferOffset, uint maxDrawCount) {
        if ((CountedDraws is not { } log) || !m_buffers.TryGetValue(key: argumentBufferHandle, value: out var buffer)) { return; }
        var occupied = 0;
        Span<uint> words = stackalloc uint[GpuDrawIndirectCommand.Words];

        for (var record = 0u; (record < maxDrawCount); record++) {
            var at = checked((argumentBufferOffset + (((ulong)record) * GpuDrawIndirectCommand.StrideBytes)));

            buffer.Read(destination: MemoryMarshal.AsBytes(span: words), sourceOffsetBytes: at);

            if ((words[GpuDrawIndirectCommand.IndexCountWord] != 0u) || (words[GpuDrawIndirectCommand.InstanceCountWord] != 0u)) { occupied++; }
        }
        log.Add(item: (argumentBufferHandle, argumentBufferOffset, maxDrawCount, occupied));
    }
    void IGpuRecorder.ClearStorageImage(nint commandBufferHandle, nint imageHandle, GpuPixelFormat format) { }
    void IGpuRecorder.ClearStorageBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes) {
        if (m_buffers.TryGetValue(key: bufferHandle, value: out var buffer)) {
            buffer.Clear(length: sizeBytes, offset: offsetBytes);
        }
    }
    void IGpuRecorder.CopyImage(nint commandBufferHandle, nint sourceImageHandle, nint destinationImageHandle, uint width, uint height) { }

    uint IGpuRecorder.CopyRowAlignment => 1U;

    void IGpuRecorder.CopyBufferToImage(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint) { }
    void IGpuRecorder.CopyImageToBuffer(nint commandBufferHandle, nint imageHandle, nint bufferHandle, in GpuCopyFootprint footprint) { }
    void IGpuRecorder.CopyBuffer(nint commandBufferHandle, nint sourceBufferHandle, nint destinationBufferHandle, ulong sizeBytes, ulong sourceOffsetBytes, ulong destinationOffsetBytes) {
        m_buffers[sourceBufferHandle].CopyTo(destination: m_buffers[destinationBufferHandle], from: sourceOffsetBytes, to: destinationOffsetBytes, length: sizeBytes);
        BufferCopyBytes += sizeBytes;
        if (m_buffers[destinationBufferHandle].Part is { } part) {
            m_copiedInto[part] = (BufferCopyBytesInto(part: part) + sizeBytes);
        }
    }
    void IGpuRecorder.TransitionImageLayout(nint commandBufferHandle, nint imageHandle, GpuImageLayout oldLayout, GpuImageLayout newLayout, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) { }
    void IGpuRecorder.TransitionBuffer(nint commandBufferHandle, nint bufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        m_bufferBarriers.Add(item: new UploadModelBufferBarrier(
            Buffer: bufferHandle,
            DestinationAccess: destinationAccessMask,
            DestinationStages: destinationStageMask,
            SourceAccess: sourceAccessMask,
            SourceStages: sourceStageMask
        ));

        if (sourceStageMask.HasFlag(flag: GpuStage.ComputeShader)) {
            _ = m_bufferReadsOrdered.Add(item: (commandBufferHandle, bufferHandle));
        }
    }
    void IGpuRecorder.MemoryBarrier(nint commandBufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        if (sourceStageMask.HasFlag(flag: GpuStage.ComputeShader)) {
            _ = m_readsOrdered.Add(item: commandBufferHandle);
        }
    }
    void IGpuRecorder.BindDescriptorSet(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, uint group, nint descriptorSetHandle) {
        m_boundSet = descriptorSetHandle;
        m_boundSets[group] = descriptorSetHandle;
        if (m_pass is { } pass) { m_passSets[(pass, group)] = descriptorSetHandle; }
        SetBinds?.Add(item: (group, descriptorSetHandle, m_pass));
    }
    void IGpuRecorder.BindPipeline(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineHandle) => m_boundPipeline = pipelineHandle;
    void IGpuRecorder.Dispatch(nint commandBufferHandle, uint groupCountX, uint groupCountY, uint groupCountZ) {
        if (!m_uploadPipelines.ContainsKey(key: m_boundPipeline)) {
            return;
        }
        if (
            !m_readsOrdered.Contains(item: commandBufferHandle) &&
            !m_bufferReadsOrdered.Contains(item: (commandBufferHandle, m_bindings[(m_boundSet, 1u)]))
        ) {
            throw new InvalidOperationException(message: "A region copy was recorded with no barrier ordering the earlier compute reads of its destination before it.");
        }

        var request = m_buffers[m_bindings[(m_boundSet, GpuRegion.CopyRequestBinding)]];
        var source = m_buffers[m_bindings[(m_boundSet, GpuRegion.CopySourceBinding)]];
        var destination = m_buffers[m_bindings[(m_boundSet, 1u)]];

        var (count, runCount, blockBase, destinationBase) = (request[0], request[1], request[2], request[3]);
        const uint Header = GpuRegion.CopyHeaderWords;

        if ((groupCountX, groupCountY) != GpuRegion.CopyGroups(count: count)) {
            throw new InvalidOperationException(message: $"A copy of {count} words dispatched {groupCountX}×{groupCountY} groups.");
        }

        // The kernel's thread t is its row times CopyRowThreads plus its column, and copies every word from t in steps of
        // the dispatch's threads, so together they copy each word below the count once.
        // Unlike simultaneous shader threads the model visits ordinals in order. Each run boundary
        // needs one lookup, even when a probe upload scatters millions of words across many pages.
        var run = 0u;
        var next = ((runCount > 1) ? request[(((int)Header) + 3)] : count);

        for (var thread = 0u; (thread < count); thread++) {
            while (thread >= next) {
                run++;
                next = (((run + 1) < runCount) ? request[((int)((Header + (run * 2)) + 3))] : count);
            }
            var word = (request[((int)(Header + (run * 2u)))] + (thread - request[((int)((Header + (run * 2u)) + 1u))]));
            var sourceWord = (blockBase + thread);
            var destinationWord = (destinationBase + word);

            if (request[4] != 0) {
                var row = (word / request[4]);
                var column = (word % request[4]);

                sourceWord = ((blockBase + (row * request[5])) + column);
                destinationWord = ((destinationBase + (row * request[6])) + column);
            } else if (request[5] != 0) {
                // A run with its own source word, which follows the run table: a move reads the destination, a gather the
                // source.
                var runSource = (request[((int)((Header + (runCount * 2u)) + run))] + (thread - request[((int)((Header + (run * 2u)) + 1u))]));

                destination[((int)destinationWord)] = ((request[5] == GpuRegion.CopyMoveMode) ? destination[((int)(destinationBase + runSource))] : source[((int)(blockBase + runSource))]);
                continue;
            }

            destination[((int)destinationWord)] = source[((int)sourceWord)];
        }

        UploadCopies++;
    }
    void IGpuRecorder.PushConstants(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint offset, ReadOnlySpan<byte> data) {
        if (m_uploadPipelines.ContainsKey(key: m_boundPipeline)) {
            throw new InvalidOperationException(message: "The region copy takes no push constants.");
        }
    }

    private MemoryBuffer Buffer(bool hostVisible, ulong sizeBytes, bool aperture = false, bool uniform = false, string? part = null) {
        var buffer = new MemoryBuffer(
            aperture: aperture,
            handle: NextHandle(),
            hostVisible: hostVisible,
            owner: m_buffers,
            part: part,
            sizeBytes: sizeBytes,
            uniform: uniform
        );

        m_buffers[buffer.BufferHandle] = buffer;

        return buffer;
    }
    private MemoryBuffer Single(bool hostVisible, ulong sizeBytes, string? part = null) => m_buffers.Values.Single(predicate: buffer =>
        (!buffer.Uniform &&
        (buffer.HostVisible == hostVisible) &&
        (buffer.SizeBytes == sizeBytes) && ((part is null) || (buffer.Part == part)))
    );

    void IGpuQueueSubmitter.AddExternalWait(GpuExternalWait wait) => m_inner.Services.QueueSubmitter.AddExternalWait(wait: wait);

    GpuQueueTimeline IGpuQueueSubmitter.Timeline => m_inner.Services.QueueSubmitter.Timeline;

    IGpuSubmissionFence IGpuQueueSubmitter.CreateSubmissionFence(GpuObjectName name) => m_inner.Services.QueueSubmitter.CreateSubmissionFence(name: name);
    void IGpuQueueSubmitter.Submit(ReadOnlySpan<nint> commandBufferHandles) {
        m_inner.Services.QueueSubmitter.Submit(commandBufferHandles: commandBufferHandles);
    }
    void IGpuQueueSubmitter.Submit(ReadOnlySpan<nint> commandBufferHandles, IGpuSubmissionFence fence) {
        var background = GpuQueueWork.IsBackground(category: GpuQueueWork.Current);
        var remaining = (background ? BackgroundSubmissionsBeforeRefusal : FencedSubmissionsBeforeRefusal);

        if (remaining >= 0) {
            // A refusal disarms itself, so only the one submission it names is refused.
            var next = ((remaining == 0) ? -1 : (remaining - 1));

            if (background) { BackgroundSubmissionsBeforeRefusal = next; } else { FencedSubmissionsBeforeRefusal = next; }
            if (remaining == 0) { throw new InvalidOperationException(message: "Injected submission refusal."); }
        }
        m_inner.Services.QueueSubmitter.Submit(
            commandBufferHandles: commandBufferHandles,
            fence: fence
        );
    }
    void IGpuQueueSubmitter.SubmitAndWait(ReadOnlySpan<nint> commandBufferHandles) {
        m_inner.Services.QueueSubmitter.SubmitAndWait(commandBufferHandles: commandBufferHandles);
    }
    void IGpuQueueSubmitter.BeginBatch() => m_inner.Services.QueueSubmitter.BeginBatch();
    void IGpuQueueSubmitter.FlushBatch() => m_inner.Services.QueueSubmitter.FlushBatch();

    private sealed class MemoryBuffer(nint handle, bool hostVisible, bool aperture, ConcurrentDictionary<nint, MemoryBuffer> owner, ulong sizeBytes, bool uniform, string? part) : IGpuStorageBuffer, IGpuReadbackBuffer {
        // A model can bind hundreds of MiB of probe, mesh and readback space without running a shader
        // that writes a byte. Back only written pages. A law asking for the array borrows a live view,
        // so from that point onward all reads and writes must use that same contiguous storage.
        private const int Page = (16 * 1024);

        private byte[]? m_bytes = ((sizeBytes <= Page) ? new byte[sizeBytes] : null);
        private byte[]?[]? m_pages = ((sizeBytes > Page) ? new byte[(1 + ((checked((int)sizeBytes) - 1) / Page))][] : null);

        public byte[] Memory {
            get {
                if (m_bytes is null) {
                    var bytes = new byte[sizeBytes];

                    Read(bytes);
                    m_bytes = bytes;
                    m_pages = null;
                }
                return m_bytes;
            }
        }

        // The copy kernel addresses aligned words. A word never straddles two pages.
        public uint this[int word] {
            get {
                var offset = checked((word * sizeof(uint)));

                CheckRange(length: sizeof(uint), offset: ((ulong)offset));
                var bytes = PartAt(offset, sizeof(uint), write: false);

                return (bytes.IsEmpty ? 0 : MemoryMarshal.Read<uint>(source: bytes));
            }
            set {
                var offset = checked((word * sizeof(uint)));

                CheckRange(length: sizeof(uint), offset: ((ulong)offset));
                var bytes = PartAt(offset, sizeof(uint), write: (value != 0));

                if (!bytes.IsEmpty) { MemoryMarshal.Write(destination: bytes, value: in value); }
            }
        }

        private void CheckRange(ulong offset, ulong length) {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(offset, sizeBytes);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(length, (sizeBytes - offset));
        }
        // Empty denotes an untouched page. Even a copy from one must erase old destination bytes.
        private Span<byte> PartAt(int offset, int count, bool write) {
            if (m_bytes is not null) { return m_bytes.AsSpan(length: count, start: offset); }
            ref var page = ref m_pages![(offset / Page)];

            if (write) { page ??= new byte[Page]; }
            return ((page is null) ? default : page.AsSpan(length: count, start: (offset % Page)));
        }

        public void Clear(ulong offset, ulong length) {
            CheckRange(length: length, offset: offset);
            while (length > 0) {
                var count = Math.Min(val1: length, val2: (Page - (offset % Page)));

                PartAt(((int)offset), ((int)count), write: false).Clear();
                offset += count;
                length -= count;
            }
        }
        public void CopyTo(MemoryBuffer destination, ulong from, ulong to, ulong length) {
            CheckRange(length: length, offset: from);
            destination.CheckRange(length: length, offset: to);
            while (length > 0) {
                var count = Math.Min(val1: length, val2: (Page - Math.Max(val1: (from % Page), val2: (to % Page))));
                var source = PartAt(((int)from), ((int)count), write: false);
                var target = destination.PartAt(((int)to), ((int)count), write: !source.IsEmpty);

                if (source.IsEmpty) { target.Clear(); } else { source.CopyTo(destination: target); }
                from += count;
                to += count;
                length -= count;
            }
        }

        public bool Aperture => aperture;
        public nint BufferHandle => handle;
        public bool HostVisible => hostVisible;
        public string? Part => part;
        public ulong SizeBytes => sizeBytes;
        public bool Uniform => uniform;
        public long Written { get; set; }

        public void Dispose() => _ = owner.TryRemove(key: handle, value: out _);
        public void Read(Span<byte> destination, ulong sourceOffsetBytes = 0UL) {
            CheckRange(offset: sourceOffsetBytes, length: ((ulong)destination.Length));
            var offset = ((int)sourceOffsetBytes);

            while (!destination.IsEmpty) {
                var count = Math.Min(val1: destination.Length, val2: (Page - (offset % Page)));
                var source = PartAt(offset, count, write: false);

                if (source.IsEmpty) { destination[..count].Clear(); } else { source.CopyTo(destination: destination); }
                destination = destination[count..];
                offset += count;
            }
        }
        public void Write<T>(ReadOnlySpan<T> data) where T : unmanaged => Write(
            data: data,
            destinationOffsetBytes: 0UL
        );
        public void Write<T>(ReadOnlySpan<T> data, ulong destinationOffsetBytes) where T : unmanaged {
            var bytes = MemoryMarshal.AsBytes(span: data);

            CheckRange(offset: destinationOffsetBytes, length: ((ulong)bytes.Length));
            Written += bytes.Length;
            var offset = ((int)destinationOffsetBytes);

            while (!bytes.IsEmpty) {
                var count = Math.Min(val1: bytes.Length, val2: (Page - (offset % Page)));

                bytes[..count].CopyTo(destination: PartAt(offset, count, write: true));
                bytes = bytes[count..];
                offset += count;
            }
        }
    }
}
/// <summary>One buffer barrier <see cref="UploadModelGpu"/> recorded.</summary>
/// <param name="Buffer">The buffer's handle.</param>
/// <param name="SourceAccess">The accesses the barrier orders before it.</param>
/// <param name="DestinationAccess">The accesses the barrier orders after it.</param>
/// <param name="SourceStages">The stages the barrier waits on.</param>
/// <param name="DestinationStages">The stages the barrier holds back.</param>
internal readonly record struct UploadModelBufferBarrier(nint Buffer, GpuAccess SourceAccess, GpuAccess DestinationAccess, GpuStage SourceStages, GpuStage DestinationStages);
