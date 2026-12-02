using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;

namespace Puck.Testing;

/// <summary>
/// A device-free stand-in for every neutral GPU service: each call does nothing, and every handle is a fixed nonzero
/// value. It lets a node run its whole CPU path — recording, submission, fence waits, uploads — so the GPU work it counts
/// can be checked exactly without a device. By default a fence reads signaled once submitted, so every submission
/// completes as soon as a node polls it.
/// <para>
/// A readback returns zeroed pixels. Nothing here allocates once a node has created its resources.
/// </para>
/// <para>
/// Two modes serve the laws over the counting wrappers themselves. With <c>countCalls</c>, each member of a wrapped
/// interface adds one to its own entry in <see cref="Calls"/>, keyed <c>Interface.Member</c>, and allocates nothing once
/// that key exists; the dictionary is not synchronized, so a harness whose node builds on the thread pool leaves it off.
/// With <c>holdFences</c>, a submitted fence stays unsignaled until the test sets its <see cref="Fence.Completed"/>, and
/// a fence submitted again before its wait is refused. The submitter arms a fence by casting, as both backends do, so a
/// fence that is not this fake's own type fails the submit. With <c>trackObjects</c>, every object a factory, the
/// bindings or the submitter creates is a <see cref="Creation"/> in <see cref="Created"/> that counts its releases, and
/// every image and device-local buffer is counted in <see cref="Memory"/> as device-local memory, so a law compares what
/// was created with what was released, and reads the bytes still held.
/// </para>
/// </summary>
internal sealed class FakeGpuDevice :
    IGpuRecorder,
    IGpuCommandPoolFactory,
    IGpuPipelineFactory,
    IGpuBindings,
    IGpuDeviceContext,
    IGpuQueueSubmitter,
    IGpuShaderModuleFactory,
    IGpuBufferFactory,
    IGpuImageFactory,
    IGpuRenderPassFactory,
    IGpuSurfaceTransferFactory,
    IGpuTimestampFactory {
    private readonly bool m_countCalls;
    private readonly bool m_holdFences;
    private readonly bool m_mappedBuffers;

    // The queue order of held fences' submissions, and the latest one a wait has completed: one queue completes its
    // submissions in order, so a wait completes every submission made before the one it waits on.
    private long m_armed;
    private long m_waitedThrough;

    private readonly GpuObjectNaming m_naming;

    private readonly Dictionary<nint, Creation> m_trackedHandles = [];
    private readonly Lock m_trackGate = new();
    // Pipeline builds record on worker threads, so every count goes through one gate.
    private readonly Lock m_callGate = new();

    private readonly bool m_trackObjects;

    private int m_admissions;

    // Each live pool's admission into DescriptorHeap, by pool handle, and the next handle a pool takes while a heap is
    // set and objects are not tracked, so each such pool is released by its own handle.
    private readonly Dictionary<nint, (GpuDescriptorHeapBudget Heap, GpuDescriptorAdmission Admission)> m_heapPools = [];
    private nint m_nextHeapPool = 0x10000;

    /// <summary>Initializes a new instance of the <see cref="FakeGpuDevice"/> class.</summary>
    /// <param name="countCalls">Whether each wrapped member counts its calls into <see cref="Calls"/>.</param>
    /// <param name="holdFences">Whether a submitted fence waits for the test to complete it.</param>
    /// <param name="trackObjects">Whether every created object is tracked in <see cref="Created"/> and
    /// <see cref="Memory"/>.</param>
    /// <param name="naming">The naming every creating member hands its object to, as a backend's do, or
    /// <see langword="null"/> for <see cref="GpuObjectNaming.Off"/>.</param>
    /// <param name="clock">The clock the device hands its background work (<see cref="IGpuDeviceContext.Time"/>), which a
    /// law steps by frames so the frames it drives decide when background work lands; <see langword="null"/> for the
    /// host's.</param>
    /// <param name="mappedBuffers">Whether <see cref="IGpuBufferFactory.TryCreateMapped"/> returns a fake mapped
    /// buffer rather than <see langword="null"/>.</param>
    public FakeGpuDevice(bool countCalls = false, bool holdFences = false, bool trackObjects = false, GpuObjectNaming? naming = null, TimeProvider? clock = null, bool mappedBuffers = false) {
        Clock = (clock ?? TimeProvider.System);
        m_countCalls = countCalls;
        m_naming = (naming ?? GpuObjectNaming.Off);
        m_holdFences = holdFences;
        m_mappedBuffers = mappedBuffers;
        m_trackObjects = trackObjects;
        Services = new GpuDeviceServices {
            Bindings = this,
            BufferFactory = this,
            CommandPoolFactory = this,
            ImageFactory = this,
            Naming = m_naming,
            PipelineFactory = this,
            Retirement = new GpuDeviceRetirement(),
            QueueSubmitter = this,
            Recorder = this,
            RenderPassFactory = this,
            ShaderModuleFactory = this,
            SurfaceTransferFactory = this,
            TimestampFactory = this,
        };
    }

    // The images created with a handle of their own, while DistinctImages is set.
    private int m_distinctImages;

    public long AdapterLuid { get; init; }
    /// <summary>Gets or sets whether an open batch defers its fenced submissions as the backends' batches do: a deferred
    /// fence reads unsignaled and holds the completion signal it was asked for until the batch's flush, a wait on it or
    /// its hand-off (<see cref="IGpuSubmissionFence.HandOff"/>) puts it on the queue.</summary>
    public bool DefersBatches { get; set; }
    /// <summary>Gets how often an open batch was handed to the queue before its flush.</summary>
    public int BatchSplits { get; private set; }
    private bool m_batchOpen;
    private readonly List<Fence> m_deferred = [];
    // Puts every deferred submission on the queue, in order, setting the signals their completions owe.
    private void HandOffBatch(bool split) {
        if (m_deferred.Count == 0) { return; }
        if (split) { BatchSplits++; }
        foreach (var fence in m_deferred) { fence.Undefer(); }
        m_deferred.Clear();
    }
    public Action<ulong, ulong>? OnBufferCopy { get; set; }
    /// <summary>Gets or sets optional observations of the actual direct dispatch group counts.</summary>
    public Action<uint, uint, uint>? OnDispatch { get; set; }
    /// <summary>Gets or sets optional observations of actual buffer copy handles and byte ranges.</summary>
    public List<(nint Source, nint Destination, ulong Bytes, ulong SourceOffset, ulong DestinationOffset)>? BufferCopies { get; set; }
    /// <summary>Gets or sets optional observations of the buffers and ranges cleared.</summary>
    public List<(nint Buffer, ulong Bytes)>? BufferClears { get; set; }
    /// <summary>Gets or sets optional observations of actual buffer access transitions.</summary>
    public List<(nint Buffer, GpuAccess SourceAccess, GpuAccess DestinationAccess, GpuStage SourceStage, GpuStage DestinationStage)>? BufferTransitions { get; set; }
    public Action<int>? OnReadback { get; set; }

    public delegate void ReadbackWriter(GpuObjectName name, Span<byte> destination);

    public ReadbackWriter? WriteReadback { get; set; }
    /// <summary>Gets or sets whether each image created from now on carries an image and view handle of its own rather than
    /// the fake's one fixed pair, so a law can tell images apart by handle.</summary>
    public bool DistinctImages { get; set; }
    /// <summary>Gets or sets whether buffers expose their unique tracked creation handles instead of the fixed
    /// handle, so a law can associate actual published buffers with their disposal records. Requires object tracking.</summary>
    public bool DistinctBuffers { get; set; }
    /// <summary>Gets or sets a hook every compute pipeline creation runs first, with the pipeline's description, on
    /// whatever thread creates it — a law holds a pipeline build by blocking here, and counts or orders creations.</summary>
    public Action<GpuComputePipelineDescription>? BeforeComputePipeline { get; set; }
    /// <summary>Gets or sets a hook every graphics pipeline creation runs first, with the pipeline's description, on
    /// whatever thread creates it — a law holds one graphics pipeline's build, such as the display encode's, by blocking
    /// here.</summary>
    public Action<GpuGraphicsPipelineDescription>? BeforeGraphicsPipeline { get; set; }
    /// <summary>Gets or sets what every service call does besides being counted, given the call's key (such as
    /// <c>IGpuBindings.WriteSampledImage</c>): a law throws from it to fail that call, as a lost device does.</summary>
    public Action<string>? OnCall { get; set; }

    /// <summary>Gets each wrapped member's call count, keyed <c>Interface.Member</c>; empty unless the device counts
    /// calls.</summary>
    public Dictionary<string, int> Calls { get; } = new(comparer: StringComparer.Ordinal);

    /// <summary>Gets or sets the list every host draw the device records is added to, in order, with the first word the
    /// recorder pushed before it (a mesh draw's index), or <see langword="null"/>, the default, to keep none.</summary>
    public List<(GpuDrawParameters Parameters, uint Pushed)>? Draws { get; set; }

    private uint m_pushed;

    public GpuDeviceCapabilities? Capabilities => null;

    /// <summary>Gets every object created while the device tracks objects, in creation order; read it once no creation
    /// is running.</summary>
    public List<Creation> Created { get; } = [];

    /// <summary>The native device handle the fake's tracked memory is counted under.</summary>
    public const nint DeviceHandle = 1;

    // The fake device registers one discrete adapter's segments, so its device-local creations count in the local one.
    private static GpuDeviceMemoryWork RegisteredMemory() {
        var memory = new GpuDeviceMemoryWork(backend: "fake");

        memory.BeginDevice(device: DeviceHandle, segments: GpuMemorySegments.FromDirectX(profile: default));

        return memory;
    }

    public GpuDeviceIdentity? Identity => null;
    /// <summary>Gets the fence created last.</summary>
    public Fence? LastCreatedFence { get; private set; }
    /// <summary>Gets the fence submitted last, as it reached the device.</summary>
    public IGpuSubmissionFence? LastSubmittedFence { get; private set; }

    /// <summary>Gets every fence a submission has reached the device with.</summary>
    public HashSet<Fence> SubmittedFences { get; } = [];
    /// <summary>Gets the device-local memory of the tracked images and device-local buffers: an image is its width times
    /// its height times four bytes, a buffer its size.</summary>
    public GpuDeviceMemoryWork Memory { get; } = RegisteredMemory();

    /// <summary>Gets or sets the memory profile the device reports; the default reports nothing.</summary>
    public GpuMemoryProfile MemoryProfile { get; set; }
    public GpuMemoryReading MemoryReading => GpuMemoryReading.Absent;
    /// <summary>Gets the clock the device hands its background work (<see cref="IGpuDeviceContext.Time"/>): the one it was
    /// made with, the host's when it was made with none.</summary>
    public TimeProvider Clock { get; }
    TimeProvider IGpuDeviceContext.Time => Clock;

    public void RefreshMemoryReading() { }

    /// <summary>Gets this device as every one of its own services.</summary>
    public GpuDeviceServices Services { get; }

    /// <summary>Gets every descriptor pool created, in creation order, as its creation sized it.</summary>
    public List<GpuDescriptorPoolSizes> PoolsCreated { get; } = [];

    /// <summary>Gets or sets the list every recorded image transition is appended to, in recording order, or
    /// <see langword="null"/> (the default) to record none, so a steady-frame allocation law is unaffected.</summary>
    public List<(nint Image, GpuImageLayout Old, GpuImageLayout New)>? ImageTransitions { get; set; }
    /// <summary>Gets the number of <see cref="IGpuBindings.CanAdmit"/> calls, admitted or refused. Counted whether or not
    /// the device counts calls, and synchronized, so a harness whose pipelines build on the thread pool can read it.</summary>
    public int Admissions => Volatile.Read(location: ref m_admissions);
    /// <summary>Gets or sets the descriptor heap <see cref="IGpuBindings.CanAdmit"/> checks a candidate against, or
    /// <see langword="null"/> to admit every candidate, as a Vulkan device does. While one is set, each created pool is
    /// admitted into it, or refused with <see cref="GpuDescriptorHeapRefusalException"/>, and returns its ranges when
    /// destroyed, as a Direct3D 12 device's pools do.</summary>
    public GpuDescriptorHeapBudget? DescriptorHeap { get; set; }

    /// <summary>Gets every external wait added, in the order the submitter took them.</summary>
    public List<GpuExternalWait> ExternalWaits { get; } = [];
    /// <summary>Gets every external wait a submission carried, with the 1-based submission that carried it and whether
    /// that submission was fenced: each submission with command buffers carries the waits added since the one before, as
    /// a backend's submitter does.</summary>
    public List<(int Submission, bool Fenced, GpuExternalWait Wait)> CarriedWaits { get; } = [];

    // The waits added since the last submission with command buffers.
    private readonly List<GpuExternalWait> m_pendingWaits = [];

    /// <summary>Gets the number of submissions made, fenced or not.</summary>
    public int Submissions { get; private set; }
    /// <summary>Gets or sets whether the next fenced submission is abandoned, as a batch whose hand-off failed before it
    /// reached the queue leaves its fences: the fence's next wait reports <see cref="GpuSubmissionAbandonedException"/>.</summary>
    public bool AbandonNextFencedSubmission { get; set; }

    /// <summary>Returns how many times a member was called.</summary>
    /// <param name="key">The member, keyed <c>Interface.Member</c>.</param>
    /// <returns>Its call count; zero unless the device counts calls.</returns>
    public int Count(string key) => (Calls.TryGetValue(key: key, value: out var count) ? count : 0);
    public void WaitIdle() => Hit(key: "IGpuDeviceContext.WaitIdle");

    // Records one creation when the device tracks objects: a unique handle, and the device-local bytes it holds.
    private Creation? Track(string kind, ulong deviceLocalBytes = 0UL, bool deviceLocal = false) {
        if (!m_trackObjects) {
            return null;
        }

        Creation creation;

        lock (m_trackGate) {
            var number = (Created.Count + 1);

            creation = new Creation(
                deviceLocal: deviceLocal,
                gpu: this,
                handle: ((nint)(0x1000 + (0x10 * number))),
                kind: kind,
                number: number
            );
            Created.Add(item: creation);
            m_trackedHandles.Add(
                key: creation.Handle,
                value: creation
            );
        }

        if (deviceLocal) {
            Memory.CountAllocated(
                allocation: creation.Handle,
                grant: Memory.Admit(
                    bytes: ((long)deviceLocalBytes),
                    device: DeviceHandle,
                    family: GpuObjectName.UnnamedFamily,
                    payer: GpuObjectName.UnnamedFamily,
                    payerBytes: ((long)deviceLocalBytes),
                    role: GpuMemoryRole.DeviceLocal,
                    segment: GpuMemorySegments.DirectXLocal
                )
            );
        }

        return creation;
    }
    // Releases the tracked creation behind a pool or sampler handle.
    private void ReleaseHandle(nint handle) {
        Creation? creation;

        lock (m_trackGate) {
            _ = m_trackedHandles.TryGetValue(
                key: handle,
                value: out creation
            );
        }

        creation?.Release();
    }
    private void Hit(string key) {
        if (m_countCalls) {
            lock (m_callGate) {
                CollectionsMarshal.GetValueRefOrAddDefault(dictionary: Calls, key: key, exists: out _)++;
            }
        }

        OnCall?.Invoke(obj: key);
    }

    void IGpuRecorder.BeginCommandBuffer(nint commandBufferHandle) => Hit(key: "IGpuRecorder.BeginCommandBuffer");
    void IGpuRecorder.EndCommandBuffer(nint commandBufferHandle) => Hit(key: "IGpuRecorder.EndCommandBuffer");
    void IGpuRecorder.BeginDebugGroup(nint commandBufferHandle, string label) => Hit(key: "IGpuRecorder.BeginDebugGroup");
    void IGpuRecorder.EndDebugGroup(nint commandBufferHandle) => Hit(key: "IGpuRecorder.EndDebugGroup");
    void IGpuRecorder.BeginRenderPass(nint commandBufferHandle, IGpuFramebuffer framebuffer, GpuPixelRect? area) => Hit(key: "IGpuRecorder.BeginRenderPass");
    void IGpuRecorder.EndRenderPass(nint commandBufferHandle) => Hit(key: "IGpuRecorder.EndRenderPass");
    void IGpuRecorder.BindPipeline(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineHandle) => Hit(key: "IGpuRecorder.BindPipeline");
    void IGpuRecorder.BindDescriptorSet(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, uint group, nint descriptorSetHandle) => Hit(key: "IGpuRecorder.BindDescriptorSet");
    void IGpuRecorder.PushConstants(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint offset, ReadOnlySpan<byte> data) {
        if ((Draws is not null) && (data.Length >= sizeof(uint))) {
            m_pushed = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source: data);
        }
        Hit(key: "IGpuRecorder.PushConstants");
    }
    void IGpuRecorder.PushIndex(nint commandBufferHandle, GpuBindPoint bindPoint, nint pipelineLayoutHandle, GpuShaderStage stageFlags, uint index) {
        if (Draws is not null) {
            m_pushed = index;
        }
        Hit(key: "IGpuRecorder.PushIndex");
    }
    void IGpuRecorder.BindVertexBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, uint strideBytes) => Hit(key: "IGpuRecorder.BindVertexBuffer");
    void IGpuRecorder.BindIndexBuffer(nint commandBufferHandle, nint bufferHandle, ulong offsetBytes, ulong sizeBytes, GpuIndexFormat format) => Hit(key: "IGpuRecorder.BindIndexBuffer");
    void IGpuRecorder.SetScissor(nint commandBufferHandle, GpuPixelRect rect) => Hit(key: "IGpuRecorder.SetScissor");
    void IGpuRecorder.Draw(nint commandBufferHandle, in GpuDrawParameters parameters) {
        Draws?.Add(item: (parameters, m_pushed));
        Hit(key: "IGpuRecorder.Draw");
    }
    void IGpuRecorder.DrawIndexed(nint commandBufferHandle, uint indexCount) => Hit(key: "IGpuRecorder.DrawIndexed");
    void IGpuRecorder.Dispatch(nint commandBufferHandle, uint groupCountX, uint groupCountY, uint groupCountZ) {
        Hit(key: "IGpuRecorder.Dispatch");
        OnDispatch?.Invoke(groupCountX, groupCountY, groupCountZ);
    }
    void IGpuRecorder.DispatchIndirect(nint commandBufferHandle, nint argumentBufferHandle, ulong argumentBufferOffset) => Hit(key: "IGpuRecorder.DispatchIndirect");

    void IGpuRecorder.DrawIndirectCount(nint commandBufferHandle, nint pipelineLayoutHandle, nint argumentBufferHandle, ulong argumentBufferOffset, nint countBufferHandle, ulong countBufferOffset, uint maxDrawCount) => Hit(key: "IGpuRecorder.DrawIndirectCount");
    void IGpuRecorder.ClearStorageImage(nint commandBufferHandle, nint imageHandle, GpuPixelFormat format) => Hit(key: "IGpuRecorder.ClearStorageImage");
    void IGpuRecorder.ClearStorageBuffer(nint commandBufferHandle, nint bufferHandle, ulong sizeBytes, ulong offsetBytes) {
        BufferClears?.Add(item: (bufferHandle, sizeBytes));
        Hit(key: "IGpuRecorder.ClearStorageBuffer");
    }
    void IGpuRecorder.CopyImage(nint commandBufferHandle, nint sourceImageHandle, nint destinationImageHandle, uint width, uint height) => Hit(key: "IGpuRecorder.CopyImage");

    uint IGpuRecorder.CopyRowAlignment {
        get {
            Hit(key: "IGpuRecorder.CopyRowAlignment");
            return 1U;
        }
    }

    void IGpuRecorder.CopyBufferToImage(nint commandBufferHandle, nint bufferHandle, nint imageHandle, in GpuCopyFootprint footprint) => Hit(key: "IGpuRecorder.CopyBufferToImage");
    void IGpuRecorder.CopyImageToBuffer(nint commandBufferHandle, nint imageHandle, nint bufferHandle, in GpuCopyFootprint footprint) => Hit(key: "IGpuRecorder.CopyImageToBuffer");
    void IGpuRecorder.CopyBuffer(nint commandBufferHandle, nint sourceBufferHandle, nint destinationBufferHandle, ulong sizeBytes, ulong sourceOffsetBytes, ulong destinationOffsetBytes) {
        OnBufferCopy?.Invoke(arg1: sourceOffsetBytes, arg2: sizeBytes);
        BufferCopies?.Add(item: (sourceBufferHandle, destinationBufferHandle, sizeBytes, sourceOffsetBytes, destinationOffsetBytes));
        Hit(key: "IGpuRecorder.CopyBuffer");
    }
    void IGpuRecorder.TransitionImageLayout(nint commandBufferHandle, nint imageHandle, GpuImageLayout oldLayout, GpuImageLayout newLayout, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        ImageTransitions?.Add(item: (imageHandle, oldLayout, newLayout));
        Hit(key: "IGpuRecorder.TransitionImageLayout");
    }
    void IGpuRecorder.BuildAccelerationStructure(nint commandBufferHandle, in GpuAccelerationStructureInputs inputs, IGpuAccelerationStructure destination, IGpuBuffer scratch) => Hit(key: "IGpuRecorder.BuildAccelerationStructure");
    void IGpuRecorder.WriteCompactedSize(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuBuffer destination, ulong destinationOffsetBytes) => Hit(key: "IGpuRecorder.WriteCompactedSize");
    void IGpuRecorder.CompactAccelerationStructure(nint commandBufferHandle, IGpuAccelerationStructure source, IGpuAccelerationStructure destination) => Hit(key: "IGpuRecorder.CompactAccelerationStructure");
    void IGpuRecorder.MemoryBarrier(nint commandBufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) => Hit(key: "IGpuRecorder.MemoryBarrier");
    void IGpuRecorder.BeginBarriers(nint commandBufferHandle) => Hit(key: "IGpuRecorder.BeginBarriers");
    void IGpuRecorder.EndBarriers(nint commandBufferHandle) => Hit(key: "IGpuRecorder.EndBarriers");
    void IGpuRecorder.TransitionBuffer(nint commandBufferHandle, nint bufferHandle, GpuAccess sourceAccessMask, GpuAccess destinationAccessMask, GpuStage sourceStageMask, GpuStage destinationStageMask) {
        BufferTransitions?.Add(item: (bufferHandle, sourceAccessMask, destinationAccessMask, sourceStageMask, destinationStageMask));
        Hit(key: "IGpuRecorder.TransitionBuffer");
    }
    IGpuCommandPool IGpuCommandPoolFactory.Create(in GpuObjectName name) {
        Hit(key: "IGpuCommandPoolFactory.Create");

        return Named(
            kind: GpuObjectKind.CommandPool,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "command pool"),
                gpu: this
            )
        );
    }
    IGpuComputePipeline IGpuPipelineFactory.Create(IGpuShaderModule computeShaderModule, GpuComputePipelineDescription description, in GpuObjectName name) {
        BeforeComputePipeline?.Invoke(obj: description);
        Hit(key: "IGpuPipelineFactory.Create(compute)");

        return Named(
            kind: GpuObjectKind.Pipeline,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "compute pipeline"),
                gpu: this,
                groupLayouts: GroupLayoutsOf(layout: description?.Layout)
            )
        );
    }
    IGpuPipeline IGpuPipelineFactory.Create(IGpuRenderPass renderPass, IGpuShaderModule vertexShaderModule, IGpuShaderModule? fragmentShaderModule, GpuGraphicsPipelineDescription description, in GpuObjectName name) {
        BeforeGraphicsPipeline?.Invoke(obj: description);
        Hit(key: "IGpuPipelineFactory.Create(graphics)");

        return Named(
            kind: GpuObjectKind.Pipeline,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "graphics pipeline"),
                gpu: this,
                groupLayouts: GroupLayoutsOf(layout: description?.Layout)
            )
        );
    }
    nint IGpuBindings.AllocateSet(nint poolHandle, nint descriptorSetLayoutHandle, in GpuObjectName name) {
        Hit(key: "IGpuBindings.AllocateSet");
        m_naming.Name(
            handle: 7,
            kind: GpuObjectKind.DescriptorSet,
            name: in name
        );

        return 7;
    }
    bool IGpuBindings.CanAdmit(string owner, IReadOnlyList<GpuDescriptorPoolSizes> pools, out string refusal) {
        Hit(key: "IGpuBindings.CanAdmit");
        _ = Interlocked.Increment(location: ref m_admissions);

        if (DescriptorHeap is { } heap) {
            return heap.CanAdmit(
                owner: owner,
                pools: pools,
                refusal: out refusal
            );
        }

        refusal = string.Empty;

        return true;
    }

    long IGpuBindings.HeapReleaseRevision {
        get {
            Hit(key: "IGpuBindings.HeapReleaseRevision");

            return (DescriptorHeap?.ReleaseRevision ?? 0L);
        }
    }
    ulong IGpuBindings.MaxConstantBufferBytes {
        get {
            Hit(key: "IGpuBindings.MaxConstantBufferBytes");

            return GpuDeviceCapabilities.DirectXConstantBufferBytes;
        }
    }
    ulong IGpuBindings.MaxStorageBufferBytes {
        get {
            Hit(key: "IGpuBindings.MaxStorageBufferBytes");

            return uint.MaxValue;
        }
    }

    nint IGpuBindings.CreatePool(in GpuDescriptorPoolSizes sizes, in GpuObjectName name) {
        Hit(key: "IGpuBindings.CreatePool");

        GpuDescriptorAdmission? admission = null;
        var heap = DescriptorHeap;

        if (
            (heap is not null) &&
            !heap.TryAdmit(
                admission: out admission,
                owner: "descriptor pool",
                pools: [sizes],
                refusal: out var refusal
            )
        ) {
            throw new GpuDescriptorHeapRefusalException(message: refusal);
        }

        PoolsCreated.Add(item: sizes);

        var handle = (Track(kind: "descriptor pool")?.Handle ?? ((heap is null)
            ? 8
            : m_nextHeapPool++));

        if (heap is not null) {
            m_heapPools[handle] = (heap, admission!);
        }

        m_naming.Name(
            handle: handle,
            kind: GpuObjectKind.DescriptorPool,
            name: in name
        );

        return handle;
    }
    nint IGpuBindings.CreateSampler(GpuSamplerFilter filter) {
        Hit(key: "IGpuBindings.CreateSampler");

        return (Track(kind: "sampler")?.Handle ?? 9);
    }
    void IGpuBindings.DestroyPool(nint poolHandle) {
        Hit(key: "IGpuBindings.DestroyPool");

        if (m_heapPools.Remove(
            key: poolHandle,
            value: out var admitted
        )) {
            admitted.Heap.Release(admission: admitted.Admission);
        }

        ReleaseHandle(handle: poolHandle);
    }
    void IGpuBindings.DestroySampler(nint samplerHandle) {
        Hit(key: "IGpuBindings.DestroySampler");
        ReleaseHandle(handle: samplerHandle);
    }
    void IGpuBindings.WriteBuffer(nint descriptorSetHandle, uint binding, nint bufferHandle, ulong bufferSize, GpuBindingKind kind, uint elementStride, uint arrayElement, ulong offsetBytes) => Hit(key: "IGpuBindings.WriteBuffer");
    void IGpuBindings.WriteConstantBuffer(nint descriptorSetHandle, uint binding, uint arrayElement, nint bufferHandle, ulong bufferSize) => Hit(key: "IGpuBindings.WriteConstantBuffer");
    void IGpuBindings.WriteSampledImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) => Hit(key: "IGpuBindings.WriteSampledImage");
    void IGpuBindings.WriteSampler(nint descriptorSetHandle, uint binding, uint arrayElement, nint samplerHandle) => Hit(key: "IGpuBindings.WriteSampler");
    void IGpuBindings.WriteStorageImage(nint descriptorSetHandle, uint binding, uint arrayElement, nint imageViewHandle) => Hit(key: "IGpuBindings.WriteStorageImage");
    // Builds create their slots' fences on pool threads side by side, so each call returns its own fence, never the
    // shared LastCreatedFence another thread may have replaced in between.
    IGpuSubmissionFence IGpuQueueSubmitter.CreateSubmissionFence() {
        Hit(key: "IGpuQueueSubmitter.CreateSubmissionFence");
        var fence = new Fence(
            creation: Track(kind: "fence"),
            gpu: this
        );

        LastCreatedFence = fence;

        return fence;
    }
    GpuQueueTimeline IGpuQueueSubmitter.Timeline {
        get {
            Hit(key: "IGpuQueueSubmitter.Timeline");

            return (m_timeline ??= new SubmissionTimeline(this));
        }
    }
    private SubmissionTimeline? m_timeline;
    private sealed class SubmissionTimeline(FakeGpuDevice gpu) : GpuQueueTimeline {
        private readonly Queue<(ulong Value, long Order)> m_pending = new();
        private ulong m_completed;
        protected override void Signal(ulong value) => m_pending.Enqueue((value, gpu.m_armed));
        protected override ulong ReadCompleted() {
            while (m_pending.TryPeek(out var point)) {
                foreach (var fence in gpu.SubmittedFences) {
                    if (fence.Order <= point.Order && !fence.Abandoned && !fence.IsSignaled) { return m_completed; }
                }
                m_completed = m_pending.Dequeue().Value;
            }
            return m_completed;
        }
        protected override void DisposeNative() { }
    }
    void IGpuQueueSubmitter.Submit(ReadOnlySpan<nint> commandBufferHandles) {
        Hit(key: "IGpuQueueSubmitter.Submit");
        Submissions++;
        CarryWaits(
            commandBuffers: commandBufferHandles.Length,
            fenced: false
        );
    }

    // Moves the pending waits onto the submission just made, when it has command buffers.
    private void CarryWaits(int commandBuffers, bool fenced) {
        if (commandBuffers == 0) {
            return;
        }

        foreach (var wait in m_pendingWaits) {
            CarriedWaits.Add(item: (Submissions, fenced, wait));
        }

        m_pendingWaits.Clear();
    }

    void IGpuQueueSubmitter.Submit(ReadOnlySpan<nint> commandBufferHandles, IGpuSubmissionFence fence) {
        Hit(key: "IGpuQueueSubmitter.Submit(fence)");
        LastSubmittedFence = fence;
        // A backend accepts only its own fence type; a counting fence reaching here is a missed unwrap.
        if (AbandonNextFencedSubmission) {
            AbandonNextFencedSubmission = false;
            ((Fence)fence).Abandoned = true;

            return;
        }
        ((Fence)fence).Arm();
        if (DefersBatches && m_batchOpen) {
            ((Fence)fence).Deferred = true;
            m_deferred.Add(item: ((Fence)fence));
        }
        _ = SubmittedFences.Add(item: ((Fence)fence));
        Submissions++;
        CarryWaits(
            commandBuffers: commandBufferHandles.Length,
            fenced: true
        );
    }
    void IGpuQueueSubmitter.AddExternalWait(GpuExternalWait wait) {
        Hit(key: "IGpuQueueSubmitter.AddExternalWait");
        ExternalWaits.Add(item: wait);
        m_pendingWaits.Add(item: wait);
    }
    void IGpuQueueSubmitter.SubmitAndWait(ReadOnlySpan<nint> commandBufferHandles) {
        Hit(key: "IGpuQueueSubmitter.SubmitAndWait");
        Submissions++;
        CarryWaits(
            commandBuffers: commandBufferHandles.Length,
            fenced: false
        );
    }
    // The fake submits at once unless it defers batches (DefersBatches); otherwise a batch only records that it was
    // opened and flushed.
    void IGpuQueueSubmitter.BeginBatch() {
        Hit(key: "IGpuQueueSubmitter.BeginBatch");
        m_batchOpen = true;
    }
    void IGpuQueueSubmitter.FlushBatch() {
        Hit(key: "IGpuQueueSubmitter.FlushBatch");
        m_batchOpen = false;
        HandOffBatch(split: false);
    }
    IGpuRenderPass IGpuRenderPassFactory.Create(GpuRenderPassDescription description, in GpuObjectName name) {
        Hit(key: "IGpuRenderPassFactory.Create");

        return Named(
            kind: GpuObjectKind.RenderPass,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "render pass"),
                gpu: this
            )
        );
    }
    IGpuFramebuffer IGpuRenderPassFactory.CreateFramebuffer(IGpuRenderPass renderPass, IReadOnlyList<IGpuImage> colors, IGpuImage? depth, (uint Width, uint Height)? extent) {
        Hit(key: "IGpuRenderPassFactory.CreateFramebuffer");

        // A depth-only framebuffer takes its extent from the depth attachment, and one with no attachment states its own.
        var image = ((colors.Count > 0) ? colors[0] : depth);

        return new Resource(
            creation: Track(kind: "framebuffer"),
            gpu: this,
            height: (image?.Height ?? extent?.Height ?? 1U),
            width: (image?.Width ?? extent?.Width ?? 1U)
        );
    }
    IGpuShaderModule IGpuShaderModuleFactory.Create(GpuShaderStage stage, ReadOnlyMemory<byte> bytecode) {
        Hit(key: "IGpuShaderModuleFactory.Create");

        return new Resource(
            creation: Track(kind: "shader module"),
            gpu: this
        );
    }
    IGpuStorageBuffer IGpuBufferFactory.CreateHostVisible(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        Hit(key: "IGpuBufferFactory.CreateHostVisible");

        return Named(
            kind: GpuObjectKind.Buffer,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "host-visible buffer"),
                gpu: this,
                sizeBytes: sizeBytes
            )
        );
    }
    IGpuStorageBuffer IGpuBufferFactory.CreateHostVisibleDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        Hit(key: "IGpuBufferFactory.CreateHostVisibleDeviceLocal");

        return Named(
            kind: GpuObjectKind.Buffer,
            name: in name,
            resource: new Resource(
                creation: Track(
                    deviceLocal: true,
                    deviceLocalBytes: sizeBytes,
                    kind: "host-visible device-local buffer"
                ),
                gpu: this,
                sizeBytes: sizeBytes
            )
        );
    }
    IGpuStorageBuffer IGpuBufferFactory.CreateHostVisible(ReadOnlySpan<byte> data, GpuBufferUsage usage, in GpuObjectName name) {
        Hit(key: "IGpuBufferFactory.CreateHostVisible(data)");

        return Named(
            kind: GpuObjectKind.Buffer,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "host-visible buffer"),
                gpu: this,
                sizeBytes: ((ulong)data.Length)
            )
        );
    }
    IGpuReadbackBuffer IGpuBufferFactory.CreateReadback(ulong sizeBytes, in GpuObjectName name) {
        Hit(key: "IGpuBufferFactory.CreateReadback");

        return Named(
            kind: GpuObjectKind.Buffer,
            name: in name,
            resource: new Resource(
                creation: Track(kind: "readback buffer"),
                gpu: this,
                readbackName: name,
                sizeBytes: sizeBytes
            )
        );
    }
    // The fake backs no buffer a chunk at a time unless opted in, so regions it serves normally take an ordinary destination.
    IGpuMappedBuffer? IGpuBufferFactory.TryCreateMapped(ulong reservedBytes, GpuBufferUsage usage, in GpuObjectName name) {
        Hit(key: "IGpuBufferFactory.TryCreateMapped");
        if (!m_mappedBuffers) { return null; }

        var created = new MappedBuffer(
            creation: Track(kind: "mapped buffer"),
            gpu: this,
            sizeBytes: reservedBytes
        );

        m_naming.Name(
            handle: created.BufferHandle,
            kind: GpuObjectKind.Buffer,
            name: in name
        );

        return created;
    }
    ulong IGpuBufferFactory.MappedChunkBytes {
        get {
            Hit(key: "IGpuBufferFactory.MappedChunkBytes");

            return 0UL;
        }
    }
    IGpuBuffer IGpuBufferFactory.CreateDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) {
        Hit(key: "IGpuBufferFactory.CreateDeviceLocal");

        return Named(
            kind: GpuObjectKind.Buffer,
            name: in name,
            resource: new Resource(
                creation: Track(
                    deviceLocal: true,
                    deviceLocalBytes: sizeBytes,
                    kind: "device-local buffer"
                ),
                gpu: this,
                sizeBytes: sizeBytes
            )
        );
    }
    IGpuImage IGpuImageFactory.Create(GpuPixelFormat format, uint width, uint height, GpuImageUsage usage, in GpuObjectName name) {
        Hit(key: "IGpuImageFactory.Create");
        GpuImageUsages.ValidateCreate(
            format: format,
            height: height,
            usage: usage,
            width: width
        );

        var distinct = (DistinctImages
            ? Interlocked.Increment(location: ref m_distinctImages)
            : 0);

        return Named(
            kind: GpuObjectKind.Image,
            name: in name,
            resource: new Resource(
                creation: Track(
                    deviceLocal: true,
                    deviceLocalBytes: ((((ulong)width) * height) * 4UL),
                    kind: "image"
                ),
                gpu: this,
                height: height,
                imageHandle: ((distinct == 0) ? 4 : (0x1000 + distinct)),
                imageViewHandle: ((distinct == 0) ? 5 : (0x2000 + distinct)),
                width: width
            )
        );
    }
    IGpuImage IGpuImageFactory.CreateDepth(in GpuDepthAttachment attachment, uint width, uint height, bool sampled, in GpuObjectName name) {
        Hit(key: "IGpuImageFactory.CreateDepth");
        _ = GpuImageUsages.ValidateDepth(
            attachment: in attachment,
            height: height,
            sampled: sampled,
            width: width
        );

        return Named(
            kind: GpuObjectKind.Image,
            name: in name,
            resource: new Resource(
                creation: Track(
                    deviceLocal: true,
                    deviceLocalBytes: ((((ulong)width) * height) * 4UL),
                    kind: "image"
                ),
                gpu: this,
                height: height,
                width: width
            )
        );
    }

    // Hands a created object to the device's naming, as a backend's creating members do, under the fake's fixed handle
    // for its kind.
    private Resource Named(Resource resource, GpuObjectKind kind, in GpuObjectName name) {
        m_naming.Name(
            handle: kind switch {
                GpuObjectKind.Buffer => resource.BufferHandle,
                GpuObjectKind.CommandPool => resource.CommandBufferHandle,
                GpuObjectKind.Image => resource.ImageHandle,
                _ => ((IGpuPipeline)resource).Handle,
            },
            kind: kind,
            name: in name
        );

        return resource;
    }

    IGpuSurfaceImport IGpuSurfaceTransferFactory.CreateImport() => throw new NotSupportedException();
    bool IGpuSurfaceTransferFactory.TryImportFence(nint sharedHandle, [NotNullWhen(true)] out IGpuSharedFence? fence, out string refusal) {
        fence = null;
        refusal = "the fake device imports no fence";

        return false;
    }
    bool IGpuSurfaceTransferFactory.TryImportWritable(nint sharedHandle, nint sharedFenceHandle, GpuPixelFormat format, uint width, uint height, GpuImageUsage usage, [NotNullWhen(true)] out IGpuExportableImage? image, out string refusal) {
        image = null;
        refusal = "the fake device imports no image";

        return false;
    }
    IGpuTimestampPool IGpuTimestampFactory.Create(uint count, in GpuObjectName name) {
        Hit(key: "IGpuTimestampFactory.Create");
        var created = Track(kind: "timestamp pool");

        m_naming.Name(kind: GpuObjectKind.TimestampPool, handle: (created?.Handle ?? 19), name: in name);
        return new TimestampPool(created: created, gpu: this);
    }

    private sealed class TimestampPool(FakeGpuDevice gpu, Creation? created) : IGpuTimestampPool {
        public double NanosecondsPerTick => 2;
        public uint ValidBits => 32;

        public void Reset(nint command, uint first, uint count) => gpu.Hit(key: "IGpuTimestampPool.Reset");
        public void Write(nint command, uint index) => gpu.Hit(key: "IGpuTimestampPool.Write");
        public void Resolve(nint command, uint first, uint count, nint destination, ulong offset) => gpu.Hit(key: "IGpuTimestampPool.Resolve");
        public void Dispose() { gpu.Hit(key: "IGpuTimestampPool.Dispose"); created?.Release(); }
    }

    IGpuSurfaceReadback IGpuSurfaceTransferFactory.CreateReadback() => new Readback();
    IGpuSurfaceUpload IGpuSurfaceTransferFactory.CreateUpload() => new SurfaceUpload();

    /// <summary>A submission fence. It reads signaled once submitted unless the device holds fences; a held fence reads
    /// signaled when nothing is armed, the test has completed it, or a wait has completed a submission made after it, as
    /// the backends' fences on one queue do. A pinned fence does not read signaled for a later wait: a submission whose
    /// completion no later submission implies, as one on another queue would be.</summary>
    public sealed class Fence(FakeGpuDevice gpu, Creation? creation = null) : IGpuSubmissionFence {
        private long m_order;
        internal long Order => m_order;
        private bool m_completed;
        private EventWaitHandle? m_signal;

        /// <summary>Gets whether a submission is outstanding on the fence.</summary>
        public bool Armed { get; private set; }
        /// <summary>Gets or sets whether a held fence's outstanding submission has completed. Completing it sets the
        /// signal its submission asked for.</summary>
        public bool Completed {
            get => m_completed;
            set {
                m_completed = value;
                if (value && !Deferred) { _ = m_signal?.Set(); }
            }
        }
        /// <summary>Gets or sets whether the fence's submission never reached the queue.</summary>
        public bool Abandoned { get; set; }
        /// <summary>Gets or sets whether only the test's completion, or a wait on this fence, signals it.</summary>
        public bool Pinned { get; set; }
        /// <summary>Gets the signal the outstanding submission asked to be set on its completion, or null.</summary>
        public EventWaitHandle? CompletionSignal => m_signal;
        public bool ReachedQueue {
            get {
                gpu.Hit(key: "IGpuSubmissionFence.ReachedQueue");

                return (!Abandoned && !Deferred);
            }
        }
        public bool IsSignaled {
            get {
                gpu.Hit(key: "IGpuSubmissionFence.IsSignaled");

                if (Abandoned) { throw new GpuSubmissionAbandonedException(); }

                return Retired;
            }
        }

        /// <summary>Gets whether an open batch still defers the fence's submission (<see cref="DefersBatches"/>).</summary>
        public bool Deferred { get; internal set; }

        private bool Retired => (!Deferred && (!gpu.m_holdFences || !Armed || Completed || (!Pinned && (m_order <= gpu.m_waitedThrough))));

        public void SignalOnCompletion(EventWaitHandle signal) {
            gpu.Hit(key: "IGpuSubmissionFence.SignalOnCompletion");
            m_signal = signal;
            if (!Deferred && (Abandoned || Retired)) { _ = signal.Set(); }
        }
        public void HandOff() {
            gpu.Hit(key: "IGpuSubmissionFence.HandOff");
            if (Deferred) { gpu.HandOffBatch(split: true); }
        }
        internal void Undefer() {
            Deferred = false;
            if (Retired) { _ = m_signal?.Set(); }
        }

        public void Dispose() {
            gpu.Hit(key: "IGpuSubmissionFence.Dispose");
            creation?.Release();
        }
        public void Wait() {
            gpu.Hit(key: "IGpuSubmissionFence.Wait");
            if (Deferred) { gpu.HandOffBatch(split: true); }

            if (Abandoned) {
                Abandoned = false;

                throw new GpuSubmissionAbandonedException();
            }
            if (Armed) {
                gpu.m_waitedThrough = Math.Max(val1: gpu.m_waitedThrough, val2: m_order);
            }

            Armed = false;
            m_completed = false;
            m_signal = null;
        }

        internal void Arm() {
            if (
                gpu.m_holdFences &&
                Armed
            ) {
                throw new InvalidOperationException(message: "A submission is already outstanding on this fence.");
            }

            Armed = true;
            m_completed = false;
            m_signal = null;
            m_order = ++gpu.m_armed;
        }
    }
    /// <summary>One object created while the device tracks objects: its kind, its one-based creation number, its unique
    /// handle (the one a descriptor pool or sampler creation returns), and how often it was released.</summary>
    public sealed class Creation(FakeGpuDevice gpu, string kind, int number, nint handle, bool deviceLocal) {
        /// <summary>Gets how often the object was released.</summary>
        public int DisposeCount { get; private set; }
        /// <summary>Gets the object's unique handle.</summary>
        public nint Handle => handle;
        /// <summary>Gets the object's kind.</summary>
        public string Kind => kind;
        /// <summary>Gets the object's one-based creation number.</summary>
        public int Number => number;

        internal void Release() {
            lock (gpu.m_trackGate) {
                DisposeCount++;
            }

            if (deviceLocal) {
                _ = gpu.Memory.CountReleased(
                    allocation: handle,
                    device: DeviceHandle
                );
            }
        }

        public override string ToString() => $"#{number} {kind} (released {DisposeCount}x)";
    }

    // Every resource kind in one: a nonzero handle for each member, the requested extent, and, when the device tracks
    // objects, the creation its disposal releases.
    // The set layout a pipeline created from a layout allocates each group's sets against: 20 plus the group's ordinal
    // where it binds one, and zero where it binds none; none for a pipeline created without a layout.
    private static IReadOnlyList<nint> GroupLayoutsOf(GpuPipelineLayoutDescription? layout) => ((layout is null)
        ? []
        : [.. Enumerable.Range(
            count: ((int)(layout.Groups.Max(selector: static group => group.Ordinal) + 1)),
            start: 0
        ).Select(selector: ordinal => (layout.Groups.Any(predicate: group => (group.Ordinal == ordinal))
            ? ((nint)(20 + ordinal))
            : 0))]);

    private sealed class MappedBuffer(FakeGpuDevice gpu, Creation? creation, ulong sizeBytes) : IGpuMappedBuffer {
        public nint BufferHandle => (gpu.DistinctBuffers ? (creation?.Handle ?? 3) : 3);
        public ulong ChunkBytes => ((ulong)GpuBufferPages.MinimumPageBytes);
        public ulong MappedBytes => 0UL;
        public GpuBufferPages Pages { get; } = new(bytes: checked((long)Math.Max(sizeBytes, sizeof(uint))), writable: false);
        public ulong SizeBytes => sizeBytes;
        public ulong SpareBytes => 0UL;

        public void Dispose() => creation?.Release();
        public void Map(ulong offset, ulong bytes) { }
        public GpuMappedRelease Unmap(ulong offset, ulong bytes) => GpuMappedRelease.None;
    }
    private sealed class Resource(FakeGpuDevice gpu, Creation? creation = null, uint width = 1, uint height = 1, ulong sizeBytes = 0, IReadOnlyList<nint>? groupLayouts = null, nint imageHandle = 4, nint imageViewHandle = 5, GpuObjectName readbackName = default) :
        IGpuCommandPool,
        IGpuComputePipeline,
        IGpuFramebuffer,
        IGpuImage,
        IGpuPipeline,
        IGpuRenderPass,
        IGpuReadbackBuffer,
        IGpuShaderModule,
        IGpuStorageBuffer {
        public nint BufferHandle => (gpu.DistinctBuffers ? (creation?.Handle ?? 3) : 3);
        public nint CommandBufferHandle => 2;
        public nint DescriptorSetLayoutHandle => 10;
        public IReadOnlyList<nint> GroupLayoutHandles => (groupLayouts ?? []);
        public GpuRenderPassDescription Description { get; } = new(Colors: [new GpuColorAttachment(FinalLayout: GpuImageLayout.ShaderReadOnly, Format: GpuPixelFormat.R8G8B8A8Unorm, Load: GpuAttachmentLoad.Clear, Store: GpuAttachmentStore.Store)]);
        public GpuPixelFormat Format => GpuPixelFormat.R8G8B8A8Unorm;
        public IGpuRenderPass RenderPass => this;
        public GpuImageUsage Usage => GpuImageUsage.Sampled;

        nint IGpuComputePipeline.Handle => 11;
        nint IGpuPipeline.Handle => 11;
        nint IGpuShaderModule.Handle => 6;

        public uint Height => height;
        public nint ImageHandle => imageHandle;
        public nint ImageViewHandle => imageViewHandle;
        public nint LayoutHandle => 13;
        public ulong SizeBytes => sizeBytes;
        public uint Width => width;

        public void Dispose() => creation?.Release();
        public void Write<T>(ReadOnlySpan<T> data) where T : unmanaged => gpu.Hit(key: "IGpuStorageBuffer.Write");
        public void Write<T>(ReadOnlySpan<T> data, ulong destinationOffsetBytes) where T : unmanaged => gpu.Hit(key: "IGpuStorageBuffer.Write(offset)");
        public void Read(Span<byte> destination, ulong sourceOffsetBytes = 0UL) {
            gpu.OnReadback?.Invoke(obj: destination.Length);
            gpu.Hit(key: "IGpuReadbackBuffer.Read");
            destination.Clear();
            gpu.WriteReadback?.Invoke(name: readbackName, destination: destination);
        }
    }
    // Every upload lands on one fixed view handle.
    private sealed class SurfaceUpload : IGpuSurfaceUpload {
        public const nint ViewHandle = 11;

        public void Dispose() { }
        public nint Upload(ReadOnlyMemory<byte> pixels, GpuPixelFormat format, uint width, uint height) => ViewHandle;
    }
    private sealed class Readback : IGpuSurfaceReadback {
        private byte[] m_pixels = [];

        public ulong OwnedBytes => ((ulong)m_pixels.Length);

        public void Dispose() { }
        public ReadOnlyMemory<byte> Read(nint sourceImageHandle, GpuPixelFormat format, uint width, uint height, GpuImageLayout sourceLayout) {
            var length = checked((int)GpuPixelFormats.ImageByteLength(format: format, height: height, width: width));

            if (m_pixels.Length != length) {
                m_pixels = new byte[length];
            }

            return m_pixels;
        }
    }
}
