using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Testing;

namespace Puck.Abstractions.Tests;

/// <summary>
/// Laws for residency. The memory profile's Vulkan and Direct3D 12 fills are pure functions of the native values they
/// read. The selector pins one policy for each of four synthetic devices — coherent unified memory, a discrete adapter
/// with a small host-visible aperture, one with none, and a profile reporting nothing — with and without a reader in
/// flight, and stages a region past its share of the aperture. One region's bytes are identical under all three
/// policies, frame by frame, read back through the device-free memory model that runs the copy kernel. A staged copy
/// states its header and runs in the staging buffer and owes only differing words; an external destination takes the
/// region at its target, and a retarget owes every word written after it.
/// </summary>
public sealed class GpuResidencyLawTests {
    [Fact]
    public void WorkerGrowthBindsBetweenTheEarlierSubmissionAndTheFirstReader() {
        var gpu = new UploadModelGpu();
        var batch = new MappingBatch(gpu.Services.QueueSubmitter.Timeline);
        var buffers = new RecordingBuffers(gpu.Services.BufferFactory) { Batch = batch };
        using var copy = CopyPipeline(gpu);
        const int Chunk = 1 << 20;
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings, buffers: buffers, byteCount: Chunk, copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host, policy: GpuResidencyPolicy.Staged, recorder: gpu.Services.Recorder,
            slotCount: 1, name: default, mapped: true);
        Assert.False(region.OwesCarry);
        Assert.True(region.OwesCopy);
        batch.Begin();
        Assert.True(batch.TryDefer([10], 1, null));
        Exception? failure = null;
        var worker = new Thread(() => {
            try {
                using var deferral = GpuMemoryProvisioning.Defer();
                using var replaced = region.Grow(2 * Chunk);
            } catch (Exception error) { failure = error; }
        });
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(10)));
        Assert.Null(failure);
        Assert.Equal(2UL * Chunk, region.DestinationBytes);
        Assert.Equal([0], batch.Events);
        Assert.True(batch.TryDefer([11], 1, null));
        batch.Flush();
        Assert.Equal([0, 10, 1, 11], batch.Events);
        region.Dispose();
        batch.Split(GpuQueueCause.QueueDoor);
        batch.Prepared.Close();
        Assert.Equal([0, 10, 1, 11, -1, -2, -2], batch.Events);
    }

    [Fact]
    public void ADelayedReleasePreservesAReboundChunkAndWaitsForTheQueue() {
        var gpu = new FakeGpuDevice(holdFences: true);
        IGpuQueueSubmitter queue = gpu;
        var batch = new MappingBatch(queue.Timeline);
        using var fence = queue.CreateSubmissionFence();
        using var buffer = new Mapped(1 << 20, batch);
        batch.Begin();
        buffer.Map(0, 1);
        batch.Split(GpuQueueCause.QueueDoor);
        queue.Submit([10], fence);
        using var old = buffer.Unmap(0, buffer.SizeBytes);
        buffer.Map(0, 1);
        old.Dispose();
        batch.Flush();
        Assert.Equal([0, 0], batch.Events);
        Assert.Single(gpu.SubmittedFences).Completed = true;
        batch.Split(GpuQueueCause.QueueDoor);
        Assert.Equal([0, 0, -2], batch.Events);
        buffer.Dispose();
        batch.Split(GpuQueueCause.QueueDoor);
        Assert.Equal([0, 0, -2, -1, -2], batch.Events);
        batch.Prepared.Close();
    }

    private sealed class MappingBatch : GpuSubmissionBatch<int> {
        public List<int> Events { get; } = [];
        public GpuBufferMappings<int> Prepared { get; }
        protected override GpuBufferMappings Mappings => Prepared;
        public MappingBatch(GpuQueueTimeline timeline) {
            var owner = Environment.CurrentManagedThreadId;
            Prepared = new(() => timeline, (bindings, _) => {
                Split(GpuQueueCause.QueueDoor);
                Assert.Equal(owner, Environment.CurrentManagedThreadId);
                foreach (var (_, chunks) in bindings) { Events.AddRange(chunks); }
                return null;
            });
        }
        protected override void Submit(ReadOnlySpan<int> entries, GpuBatchedSubmissionFence? owner) => Events.AddRange(entries);
    }

    private sealed class Mapped(ulong bytes, MappingBatch batch) : GpuMappedBuffer<int, int>(7, bytes, 1 << 20, batch.Prepared) {
        public override ulong SpareBytes => SizeBytes;
        public override void EnsureRoom(ulong bytes) { }
        public override void Map(ulong offset, ulong bytes) => MapHeld(offset, bytes);
        protected override int Place(ulong bytes) => 1;
        protected override void Return(int placement) => batch.Events.Add(-2);
        protected override void Destroy(nint buffer) => batch.Events.Add(-1);
        protected override int[] Prepare(List<(int Chunk, int Backing)> runs, bool unbind) =>
            runs.ConvertAll(run => unbind ? ~run.Chunk : run.Chunk).ToArray();
    }

    [InlineData(16384L)]
    [InlineData(65536L)]
    [Theory]
    public void UniformConstructionGrowthAndWritesShareTheDeviceViewLimit(long limit) {
        var gpu = new UploadModelGpu { MaxConstantBufferBytes = ((ulong)limit) };
        var bindings = gpu.Services.Bindings;

        GpuRegion Create(long bytes) => new(
            bindings: bindings, buffers: gpu.Services.BufferFactory, byteCount: bytes, copyPipeline: null,
            memory: GpuHostVisibleMemory.Host, policy: GpuResidencyPolicy.Ring, name: default,
            recorder: gpu.Services.Recorder, slotCount: 2, usage: GpuBufferUsage.Uniform);

        using var region = Create(bytes: (limit - 256));
        using var retired = region.Grow(byteCount: limit);

        bindings.WriteConstantBuffer(descriptorSetHandle: 1, binding: 0, arrayElement: 0,
            bufferHandle: region.Buffer(slot: 0).BufferHandle, bufferSize: ((ulong)limit));
        var handle = region.Buffer(slot: 0).BufferHandle;

        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => Create(bytes: (limit + 256)));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => region.Grow(byteCount: (limit + 256)));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => bindings.WriteConstantBuffer(
            arrayElement: 0, binding: 0, bufferHandle: handle, bufferSize: ((ulong)(limit + 256)), descriptorSetHandle: 1));
        Assert.Equal(expected: limit, actual: region.ByteCount);
        Assert.Equal(expected: handle, actual: region.Buffer(slot: 0).BufferHandle);
    }

    private const uint DeviceLocal = 0x1U;
    private const uint DiscreteDevice = 2U;
    private const ulong GiB = (1UL << 30);
    private const ulong HeapDeviceLocal = 0x1UL;
    private const uint HostCached = 0x8U;
    private const uint HostCoherent = 0x4U;
    private const uint HostVisible = 0x2U;
    private const uint IntegratedDevice = 1U;
    private const ulong MiB = (1UL << 20);
    // A region the size of a small host table.
    private const ulong TableBytes = (64UL * 1024UL);

    // An integrated device whose device-local heap the host reaches coherently, beside host memory: a handheld's
    // unified memory. Types and heaps are in the native pair layout.
    // Records one region's owed copy for a slot as its owner does: through the owed-copy recording, into command buffer 2.
    private static void Copy(UploadModelGpu gpu, GpuRegion region, int slot) {
        var recording = new GpuRegionCopyRecording(
            begin: static () => 2,
            readers: GpuStage.ComputeShader,
            recorder: gpu.Services.Recorder
        );

        recording.Record(
            handsToReaders: true,
            region: region,
            slot: slot
        );
        _ = recording.Finish();
    }

    private static GpuMemoryProfile CoherentUnified => GpuMemoryProfile.FromVulkan(
        deviceType: IntegratedDevice,
        memoryHeaps: [(4UL * GiB), HeapDeviceLocal, (8UL * GiB), 0UL],
        memoryTypes: [
            DeviceLocal, 0U,
            (HostVisible | HostCoherent), 1U,
            (DeviceLocal | HostVisible | HostCoherent), 0U,
            (HostVisible | HostCoherent | HostCached), 1U,
        ]
    );
    // A discrete adapter that exposes a 256 MiB aperture onto its device memory.
    private static GpuMemoryProfile DiscreteSmallAperture => GpuMemoryProfile.FromVulkan(
        deviceType: DiscreteDevice,
        memoryHeaps: [(12UL * GiB), HeapDeviceLocal, (32UL * GiB), 0UL, (256UL * MiB), HeapDeviceLocal],
        memoryTypes: [
            DeviceLocal, 0U,
            (HostVisible | HostCoherent), 1U,
            (HostVisible | HostCoherent | HostCached), 1U,
            (DeviceLocal | HostVisible | HostCoherent), 2U,
        ]
    );
    // A discrete adapter the host reaches only through host memory.
    private static GpuMemoryProfile DiscreteNoAperture => GpuMemoryProfile.FromVulkan(
        deviceType: DiscreteDevice,
        memoryHeaps: [(8UL * GiB), HeapDeviceLocal, (16UL * GiB), 0UL],
        memoryTypes: [
            DeviceLocal, 0U,
            (HostVisible | HostCoherent), 1U,
            (HostVisible | HostCoherent | HostCached), 1U,
        ]
    );

    [Fact]
    public void TheVulkanFillReadsTheNativeTypesAndHeaps() {
        Assert.Equal(
            expected: new GpuMemoryProfile(
                CoherentUnifiedMemory: true,
                DeviceLocalBytes: (4UL * GiB),
                HostVisibleDeviceLocalBytes: (4UL * GiB),
                LargestDeviceLocalHeapBytes: (4UL * GiB),
                UnifiedMemory: true
            ),
            actual: CoherentUnified
        );
        Assert.Equal(
            expected: new GpuMemoryProfile(
                CoherentUnifiedMemory: false,
                DeviceLocalBytes: ((12UL * GiB) + (256UL * MiB)),
                HostVisibleDeviceLocalBytes: (256UL * MiB),
                LargestDeviceLocalHeapBytes: (12UL * GiB),
                UnifiedMemory: false
            ),
            actual: DiscreteSmallAperture
        );
        Assert.Equal(
            expected: new GpuMemoryProfile(
                CoherentUnifiedMemory: false,
                DeviceLocalBytes: (8UL * GiB),
                HostVisibleDeviceLocalBytes: 0UL,
                LargestDeviceLocalHeapBytes: (8UL * GiB),
                UnifiedMemory: false
            ),
            actual: DiscreteNoAperture
        );
        Assert.True(condition: DiscreteSmallAperture.IsDeviceLocalHostVisible);
        Assert.False(condition: DiscreteNoAperture.IsDeviceLocalHostVisible);
        // An integrated device the host cannot write device-local memory on coherently is not coherent unified memory.
        Assert.False(condition: GpuMemoryProfile.FromVulkan(
            deviceType: IntegratedDevice,
            memoryHeaps: [(2UL * GiB), HeapDeviceLocal],
            memoryTypes: [DeviceLocal, 0U, (DeviceLocal | HostVisible | HostCached), 0U]
        ).CoherentUnifiedMemory);
    }
    [Fact]
    public void TheVulkanFillRefusesWhatIsNotTheNativeLayout() {
        _ = Assert.Throws<ArgumentException>(testCode: () => GpuMemoryProfile.FromVulkan(
            deviceType: DiscreteDevice,
            memoryHeaps: [GiB, HeapDeviceLocal],
            memoryTypes: [DeviceLocal]
        ));
        _ = Assert.Throws<ArgumentException>(testCode: () => GpuMemoryProfile.FromVulkan(
            deviceType: DiscreteDevice,
            memoryHeaps: [GiB, HeapDeviceLocal],
            memoryTypes: [DeviceLocal, 1U]
        ));
    }
    [Fact]
    public void TheDirectXFillReadsTheArchitectureAndTheAdapter() {
        Assert.Equal(
            expected: new GpuMemoryProfile(
                CoherentUnifiedMemory: true,
                DeviceLocalBytes: ((512UL * MiB) + (8UL * GiB)),
                HostVisibleDeviceLocalBytes: ((512UL * MiB) + (8UL * GiB)),
                LargestDeviceLocalHeapBytes: ((512UL * MiB) + (8UL * GiB)),
                UnifiedMemory: true
            ),
            actual: GpuMemoryProfile.FromDirectX(
                cacheCoherentUnifiedMemory: true,
                dedicatedVideoMemory: (512UL * MiB),
                gpuUploadHeapSupported: false,
                sharedSystemMemory: (8UL * GiB),
                unifiedMemory: true
            )
        );
        Assert.False(condition: GpuMemoryProfile.FromDirectX(
            cacheCoherentUnifiedMemory: false,
            dedicatedVideoMemory: (512UL * MiB),
            gpuUploadHeapSupported: false,
            sharedSystemMemory: (8UL * GiB),
            unifiedMemory: true
        ).CoherentUnifiedMemory);
        Assert.Equal(
            expected: new GpuMemoryProfile(
                CoherentUnifiedMemory: false,
                DeviceLocalBytes: (12UL * GiB),
                HostVisibleDeviceLocalBytes: (12UL * GiB),
                LargestDeviceLocalHeapBytes: (12UL * GiB),
                UnifiedMemory: false
            ),
            actual: GpuMemoryProfile.FromDirectX(
                cacheCoherentUnifiedMemory: false,
                dedicatedVideoMemory: (12UL * GiB),
                gpuUploadHeapSupported: true,
                sharedSystemMemory: (16UL * GiB),
                unifiedMemory: false
            )
        );
        Assert.Equal(
            expected: new GpuMemoryProfile(
                CoherentUnifiedMemory: false,
                DeviceLocalBytes: (12UL * GiB),
                HostVisibleDeviceLocalBytes: 0UL,
                LargestDeviceLocalHeapBytes: (12UL * GiB),
                UnifiedMemory: false
            ),
            actual: GpuMemoryProfile.FromDirectX(
                cacheCoherentUnifiedMemory: false,
                dedicatedVideoMemory: (12UL * GiB),
                gpuUploadHeapSupported: false,
                sharedSystemMemory: (16UL * GiB),
                unifiedMemory: false
            )
        );
    }
    // The policy table: each synthetic device, with and without a reader in flight while the host writes. Only coherent
    // unified memory with no reader in flight writes in place; a reader in flight turns it into a ring, as every
    // per-frame owner's frame ring does.
    [InlineData("coherent-unified", false, GpuResidencyPolicy.InPlace)]
    [InlineData("coherent-unified", true, GpuResidencyPolicy.Ring)]
    [InlineData("discrete-small-aperture", false, GpuResidencyPolicy.Ring)]
    [InlineData("discrete-small-aperture", true, GpuResidencyPolicy.Ring)]
    [InlineData("discrete-no-aperture", false, GpuResidencyPolicy.Staged)]
    [InlineData("discrete-no-aperture", true, GpuResidencyPolicy.Staged)]
    [InlineData("default", false, GpuResidencyPolicy.Staged)]
    [InlineData("default", true, GpuResidencyPolicy.Staged)]
    [Theory]
    public void TheSelectorPinsOnePolicyPerDeviceAndReaders(string device, bool readersInFlight, GpuResidencyPolicy policy) {
        var profile = device switch {
            "coherent-unified" => CoherentUnified,
            "discrete-small-aperture" => DiscreteSmallAperture,
            "discrete-no-aperture" => DiscreteNoAperture,
            _ => default,
        };

        Assert.Equal(
            expected: policy,
            actual: GpuResidency.Select(
                byteCount: TableBytes,
                profile: profile,
                readersInFlight: readersInFlight
            )
        );
    }
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ARegionPastItsShareOfTheApertureIsStaged(bool readersInFlight) {
        var share = ((256UL * MiB) / GpuResidency.HostVisibleShare);

        Assert.Equal(
            expected: GpuResidencyPolicy.Ring,
            actual: GpuResidency.Select(byteCount: share, profile: DiscreteSmallAperture, readersInFlight: readersInFlight)
        );
        Assert.Equal(
            expected: GpuResidencyPolicy.Staged,
            actual: GpuResidency.Select(byteCount: (share + 1UL), profile: DiscreteSmallAperture, readersInFlight: readersInFlight)
        );
        Assert.Equal(
            expected: GpuResidencyPolicy.Staged,
            actual: GpuResidency.Select(byteCount: (((4UL * GiB) / GpuResidency.HostVisibleShare) + 1UL), profile: CoherentUnified, readersInFlight: readersInFlight)
        );
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => GpuResidency.Select(byteCount: 0UL, profile: CoherentUnified, readersInFlight: readersInFlight));
        Assert.Equal(
            expected: new[] { "staged", "ring", "in-place" },
            actual: Enum.GetValues<GpuResidencyPolicy>().Select(selector: static policy => GpuResidency.Name(policy: policy))
        );
    }
    [Fact]
    public void OneRegionReadsTheSameBytesUnderEveryPolicy() {
        const int ByteCount = 8192;
        const int Slots = 3;
        var readings = new Dictionary<GpuResidencyPolicy, List<byte[]>>();

        foreach (var policy in Enum.GetValues<GpuResidencyPolicy>()) {
            var gpu = new UploadModelGpu();
            using var copy = CopyPipeline(gpu: gpu);
            using var region = new GpuRegion(
                bindings: gpu.Services.Bindings,
                buffers: gpu.Services.BufferFactory,
                byteCount: ByteCount,
                copyPipeline: copy,
                memory: GpuHostVisibleMemory.Host,
                policy: policy,
                recorder: gpu.Services.Recorder,
                slotCount: Slots,
                name: default
            );
            var expected = new byte[ByteCount];
            var frames = new List<byte[]>();
            var random = new Random(Seed: 7);

            for (var frame = 0; (frame < 24); frame++) {
                var slot = (frame % Slots);

                foreach (var (offset, bytes) in Writes(frame: frame, random: random)) {
                    _ = region.Write(
                        bytes: bytes,
                        offset: offset
                    );
                    bytes.CopyTo(array: expected, index: offset);
                }
                Copy(gpu: gpu, region: region, slot: slot);

                var read = gpu.Memory(bufferHandle: region.Buffer(slot: slot).BufferHandle)[..ByteCount];

                Assert.Equal(
                    actual: read,
                    expected: expected
                );
                Assert.Equal(
                    expected: expected,
                    actual: region.Contents.ToArray()
                );
                frames.Add(item: read);
            }

            Assert.Equal(
                expected: (policy == GpuResidencyPolicy.Staged),
                actual: (gpu.UploadCopies > 0)
            );
            readings[policy] = frames;
        }

        Assert.Equal(
            expected: readings[GpuResidencyPolicy.Staged],
            actual: readings[GpuResidencyPolicy.Ring]
        );
        Assert.Equal(
            expected: readings[GpuResidencyPolicy.Staged],
            actual: readings[GpuResidencyPolicy.InPlace]
        );
    }
    // An owner records a frame's owed copies through one recording. Nothing owed begins no command buffer and records
    // nothing; the first owed copy begins the buffer once, behind the barrier ordering the earlier reads of every staged
    // destination before the copies write it, which the memory model requires of every copy it runs.
    [Fact]
    public void ARecordingBeginsOnlyForAnOwedCopyAndOrdersTheEarlierReadsBeforeIt() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 256,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            name: default
        );
        var begun = 0;
        var recording = new GpuRegionCopyRecording(
            begin: () => {
                begun++;

                return 7;
            },
            readers: GpuStage.ComputeShader,
            recorder: gpu.Services.Recorder
        );

        Copy(gpu: gpu, region: region, slot: 0);
        gpu.ResetTallies();
        recording.Record(handsToReaders: true, region: region, slot: 1);
        Assert.Equal(expected: 0, actual: recording.Finish());
        Assert.Equal(expected: (0, 0), actual: (begun, gpu.UploadCopies));

        _ = region.Write(bytes: [1, 2, 3, 4], offset: 16);
        recording.Record(handsToReaders: true, region: region, slot: 1);
        recording.Record(handsToReaders: true, region: region, slot: 1);
        Assert.Equal(expected: 7, actual: recording.Finish());
        Assert.Equal(expected: (1, 1), actual: (begun, gpu.UploadCopies));
        Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle));
    }
    // A slot is flushed once per recording: recording it again before the recording is finished leaves the staging the
    // first copy reads where it stands (a second flush would release its ring block and give back the idle ring), and a
    // write between the two is refused rather than restaged under that copy.
    [Fact]
    public void ARecordingNeverReleasesTheStagingItsOwnCopyReads() {
        const int Bytes = (4 << 20);
        const int Update = (2 << 20);
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: Bytes,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            name: default
        );
        var recording = new GpuRegionCopyRecording(begin: static () => 7, readers: GpuStage.ComputeShader, recorder: gpu.Services.Recorder);

        _ = region.Write(bytes: Enumerable.Repeat(element: ((byte)9), count: Update).ToArray(), offset: 0);
        recording.Record(handsToReaders: true, region: region, slot: 0);
        var staged = region.OwnedBytes.HostVisible;

        Assert.True(condition: (staged >= ((ulong)Update)));
        recording.Record(handsToReaders: true, region: region, slot: 0);
        Assert.Equal(expected: staged, actual: region.OwnedBytes.HostVisible);
        _ = region.Write(bytes: [1, 2, 3, 4], offset: 64);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => recording.Record(handsToReaders: true, region: region, slot: 0));
        Assert.Equal(expected: 7, actual: recording.Finish());
        Assert.Equal(expected: staged, actual: region.OwnedBytes.HostVisible);
    }
    // The memory model refuses a copy recorded where nothing ordered the earlier reads of its destination before it.
    [Fact]
    public void ACopyRecordedWithNoBarrierOrderingTheEarlierReadsIsRefused() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 1,
            name: default
        );

        _ = region.Write(bytes: [1, 2, 3, 4], offset: 0);
        region.Flush(slot: 0);
        gpu.Services.Recorder.BeginCommandBuffer(commandBufferHandle: 9);
        Assert.Contains(
            actualString: Assert.Throws<InvalidOperationException>(testCode: () => region.RecordCopy(commandBuffer: 9, slot: 0)).Message,
            expectedSubstring: "no barrier ordering the earlier compute reads"
        );
    }
    [Fact]
    public void AStagedCopyOfASlotNotFlushedSinceTheLastWriteIsRefused() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            name: default
        );

        _ = region.Write(bytes: [9, 9, 9, 9], offset: 0);
        region.Flush(slot: 0);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => region.RecordCopy(commandBuffer: 2, slot: 1));
        _ = region.Write(bytes: [1, 2, 3], offset: 5);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => region.RecordCopy(commandBuffer: 2, slot: 0));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 6,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Ring,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            name: default
        ));
    }
    [InlineData(GpuResidencyPolicy.InPlace)]
    [InlineData(GpuResidencyPolicy.Ring)]
    [InlineData(GpuResidencyPolicy.Staged)]
    [Theory]
    public void TheCopyPoolARegionStatesIsThePoolItCreates(GpuResidencyPolicy policy) {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: policy,
            recorder: gpu.Services.Recorder,
            slotCount: 3,
            name: default
        );

        Assert.Equal(
            actual: gpu.PoolsCreated,
            expected: ((policy == GpuResidencyPolicy.Staged)
                ? [GpuRegionCopyPool.SizesOf(regionCount: 1, slotCount: 3)]
                : [])
        );
    }
    /// <summary>A region's buffers hold exactly the bytes <see cref="GpuRegion.BytesOf"/> states for its policy (a staged
    /// region once it has staged one whole update), and disposing it releases them.</summary>
    [InlineData(GpuResidencyPolicy.InPlace)]
    [InlineData(GpuResidencyPolicy.Ring)]
    [InlineData(GpuResidencyPolicy.Staged)]
    [Theory]
    public void ARegionOwnsTheBytesItsPolicyStates(GpuResidencyPolicy policy) {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        var before = gpu.BufferBytes;
        var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 96,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: policy,
            recorder: gpu.Services.Recorder,
            slotCount: 3,
            name: default
        );

        if (policy == GpuResidencyPolicy.Staged) {
            _ = region.Write(bytes: Enumerable.Repeat(element: ((byte)7), count: 96).ToArray(), offset: 0);
            region.Flush(slot: 0);
        }
        Assert.Equal(
            actual: (gpu.BufferBytes - before),
            expected: GpuRegion.BytesOf(
                byteCount: 96,
                policy: policy,
                slotCount: 3
            )
        );
        region.Dispose();
        Assert.Equal(expected: before, actual: gpu.BufferBytes);
    }
    /// <summary>A staged region on reserved copy sets moves to a share of another pool, as a bound host buffer port does
    /// when a replacement graph installs: its next copies go through the new share, the old pool can be disposed at
    /// once, and the destination stays byte-exact. A region under another policy, or one that owns its pool, refuses a
    /// move, as does a share of another number of slots.</summary>
    [Fact]
    public void AStagedRegionMovesToAnotherShareAndCopiesThroughIt() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        var first = new GpuRegionCopyPool(
            bindings: gpu.Services.Bindings,
            copyPipeline: copy,
            name: default,
            regions: [default],
            slotCount: 2
        );
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            copySets: first.Region(index: 0),
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        _ = region.Write(bytes: [1, 2, 3, 4], offset: 8);
        Copy(gpu: gpu, region: region, slot: 0);

        using var second = new GpuRegionCopyPool(
            bindings: gpu.Services.Bindings,
            copyPipeline: copy,
            name: default,
            regions: [default, default],
            slotCount: 2
        );

        region.MoveCopySets(copySets: second.Region(index: 1));
        first.Dispose();

        for (var slot = 0; (slot < 2); slot++) {
            _ = region.Write(bytes: [((byte)(5 + slot)), 6, 7, 8], offset: (16 + (slot * 4)));
            Copy(gpu: gpu, region: region, slot: slot);
            Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: slot).BufferHandle));
        }

        using var three = new GpuRegionCopyPool(
            bindings: gpu.Services.Bindings,
            copyPipeline: copy,
            name: default,
            regions: [default],
            slotCount: 3
        );
        using var ring = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: null,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Ring,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        using var owning = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        _ = Assert.Throws<ArgumentException>(testCode: () => region.MoveCopySets(copySets: three.Region(index: 0)));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => ring.MoveCopySets(copySets: second.Region(index: 0)));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => owning.MoveCopySets(copySets: second.Region(index: 0)));
    }
    /// <summary>A staged region writes no copy set when it is created: each slot's set is written the first time that
    /// slot records a copy, inside the pass recording it, and not again while the region still holds it, so the writes
    /// are counted with the upload's own work and a slot that never copies writes nothing.</summary>
    [Fact]
    public void AStagedRegionWritesEachSlotsCopySetAtItsFirstCopyAndNotAtCreation() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        Assert.Equal(expected: 0, actual: gpu.BufferDescriptorWrites);

        _ = region.Write(bytes: [1, 2, 3, 4], offset: 8);
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.Equal(expected: 3, actual: gpu.BufferDescriptorWrites);

        _ = region.Write(bytes: [5, 6, 7, 8], offset: 12);
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.Equal(expected: 3, actual: gpu.BufferDescriptorWrites);

        _ = region.Write(bytes: [9, 10, 11, 12], offset: 16);
        Copy(gpu: gpu, region: region, slot: 1);
        Assert.Equal(expected: 6, actual: gpu.BufferDescriptorWrites);
        Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle));
    }
    /// <summary>A region under the ring or in-place policy writes no copy set at all, though it is handed the copy
    /// pipeline: created, written, flushed and asked to record its copy on every slot, it writes no descriptor.</summary>
    [InlineData(GpuResidencyPolicy.Ring)]
    [InlineData(GpuResidencyPolicy.InPlace)]
    [Theory]
    public void ARingOrInPlaceRegionWritesNoCopySet(GpuResidencyPolicy policy) {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: policy,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        for (var slot = 0; (slot < 2); slot++) {
            _ = region.Write(bytes: [((byte)(1 + slot)), 2, 3, 4], offset: (8 + (slot * 4)));
            region.Flush(slot: slot);
            Copy(gpu: gpu, region: region, slot: slot);
        }

        Assert.Equal(expected: 0, actual: gpu.BufferDescriptorWrites);
    }
    /// <summary>Regions created on their shares of one reserved copy pool create no pool of their own, whatever number
    /// of regions the pool serves, and a region whose set another region wrote since (a replacement its owner abandoned)
    /// rewrites it before it records that slot's copy, so the copy lands in its own destination; a region writing its
    /// own share never disturbs another region's.</summary>
    [Fact]
    public void RegionsOnReservedCopySetsCreateNoPoolAndACopyRewritesASetAnotherRegionWrote() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var pool = new GpuRegionCopyPool(
            bindings: gpu.Services.Bindings,
            copyPipeline: copy,
            name: default,
            regions: [default, default, default],
            slotCount: 2
        );

        GpuRegion Region(int byteCount, int share) => new(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: byteCount,
            copyPipeline: copy,
            copySets: pool.Region(index: share),
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        using var kept = Region(byteCount: 64, share: 0);
        using var beside = Region(byteCount: 32, share: 2);
        using var abandoned = Region(byteCount: 128, share: 0);

        Assert.Equal(
            actual: gpu.PoolsCreated,
            expected: [GpuRegionCopyPool.SizesOf(regionCount: 3, slotCount: 2)]
        );
        Assert.Equal(
            actual: gpu.PoolsCreated[0],
            expected: GpuDescriptorPoolSizes.ForSets(sets: [.. Enumerable.Repeat(count: 6, element: GpuRegion.CopyBindings)])
        );

        for (var slot = 0; (slot < 2); slot++) {
            // Establish both slots' writers, then let the replacement actually take this slot's set. Construction
            // writes no set, and a staged destination owes nothing after its first copy unless it is changed or owed.
            kept.OweAll(slot: slot);
            Copy(gpu: gpu, region: kept, slot: slot);
            beside.OweAll(slot: slot);
            Copy(gpu: gpu, region: beside, slot: slot);
            _ = abandoned.Write(bytes: [((byte)(21 + slot)), 22, 23, 24], offset: 12);
            Copy(gpu: gpu, region: abandoned, slot: slot);
            var abandonedContents = gpu.Memory(bufferHandle: abandoned.Buffer(slot: slot).BufferHandle).ToArray();

            gpu.ResetTallies();
            _ = kept.Write(bytes: [((byte)(1 + slot)), 2, 3, 4, 5, 6, 7, 8], offset: 12);
            _ = beside.Write(bytes: [((byte)(9 + slot)), 10, 11, 12], offset: 4);
            Copy(gpu: gpu, region: kept, slot: slot);
            Assert.Equal(expected: 3, actual: gpu.BufferDescriptorWrites);
            Copy(gpu: gpu, region: beside, slot: slot);
            Assert.Equal(expected: 3, actual: gpu.BufferDescriptorWrites);
            Assert.Equal(expected: kept.Contents.ToArray(), actual: gpu.Memory(bufferHandle: kept.Buffer(slot: slot).BufferHandle));
            Assert.Equal(expected: beside.Contents.ToArray(), actual: gpu.Memory(bufferHandle: beside.Buffer(slot: slot).BufferHandle));
            Assert.Equal(expected: abandonedContents, actual: gpu.Memory(bufferHandle: abandoned.Buffer(slot: slot).BufferHandle));
        }

        // Each region's set of a slot is its own: the shares name distinct sets.
        Assert.Equal(
            actual: new[] { pool.Region(index: 0).SetOf(slot: 0), pool.Region(index: 0).SetOf(slot: 1), pool.Region(index: 1).SetOf(slot: 0), pool.Region(index: 2).SetOf(slot: 1) }.Distinct().Count(),
            expected: 4
        );
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => pool.Region(index: 3));
        _ = Assert.Throws<ArgumentException>(testCode: () => new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            copySets: pool.Region(index: 1),
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 3
        ));
    }
    /// <summary>A pool keeps no disposed region alive through a slot the replacement has not copied through yet, nor
    /// through an old share a region moved away from. Releasing an old writer preserves a later writer of its sets.</summary>
    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void ACopyPoolLetsGoOfADisposedWriterEvenWhenAReplacementHasNotUsedEverySlot(bool moved) {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var pool = new GpuRegionCopyPool(
            bindings: gpu.Services.Bindings,
            copyPipeline: copy,
            name: default,
            regions: [default, default],
            slotCount: 2
        );

        GpuRegion Region(int share) => new(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            copySets: pool.Region(index: share),
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        [MethodImpl(MethodImplOptions.NoInlining)]
        WeakReference RetireWriter(out GpuRegion replacement) {
            var region = Region(share: 0);

            for (var slot = 0; (slot < 2); slot++) {
                region.OweAll(slot: slot);
                Copy(gpu: gpu, region: region, slot: slot);
            }

            // The replacement takes only slot 0; slot 1 still names the old writer. Disposal must leave slot 0's
            // replacement writer intact, while dropping the old writer from slot 1 or from the share it moved off.
            replacement = Region(share: 0);
            replacement.OweAll(slot: 0);
            Copy(gpu: gpu, region: replacement, slot: 0);
            if (moved) {
                region.MoveCopySets(copySets: pool.Region(index: 1));
            }
            var retired = new WeakReference(target: region);

            region.Dispose();

            return retired;
        }

        var retired = RetireWriter(replacement: out var next);
        using var replacement = next;

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(condition: retired.IsAlive);
        gpu.ResetTallies();
        _ = replacement.Write(bytes: [1, 2, 3, 4], offset: 0);
        Copy(gpu: gpu, region: replacement, slot: 0);
        Assert.Equal(expected: 0, actual: gpu.BufferDescriptorWrites);
        Assert.Equal(expected: replacement.Contents.ToArray(), actual: gpu.Memory(bufferHandle: replacement.Buffer(slot: 0).BufferHandle));
        GC.KeepAlive(obj: pool);
    }
    [Fact]
    public void AStagedCopyStatesItselfInTheStagingBufferAndOwesOnlyTheWordsThatDiffer() {
        const int RunEntryBytes = 8;
        const int HeaderBytes = (GpuRegion.CopyHeaderWords * sizeof(uint));
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 256,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        Copy(gpu: gpu, region: region, slot: 0);
        gpu.ResetTallies();

        // Two words far apart are two runs: the header, a run-table entry per run and each word. The same bytes again
        // owe nothing, and a slot owing nothing writes and dispatches nothing.
        _ = region.Write(bytes: [1, 0, 0, 0], offset: 8);
        _ = region.Write(bytes: [2], offset: 200);
        Assert.False(condition: region.Write(bytes: [1, 0, 0, 0], offset: 8));
        Assert.True(condition: region.OwesCopy);
        Copy(gpu: gpu, region: region, slot: 1);
        Assert.Equal(expected: ((long)((HeaderBytes + (2 * RunEntryBytes)) + (2 * sizeof(uint)))), actual: gpu.HostBytes());
        Assert.Equal(expected: 1, actual: gpu.UploadCopies);
        Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle));
        Assert.False(condition: region.OwesCopy);

        gpu.ResetTallies();
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.Equal(expected: (0L, 0), actual: (gpu.HostBytes(), gpu.UploadCopies));
        Assert.Null(@object: GpuRegion.CopyPipeline.PushConstantBinding);
    }
    // THE LAW: words written by their known runs are copied and owed without a compare. The runs a diff of the words the
    // region holds against new ones finds, a word past the old words' end among them, stage exactly those words and leave
    // the destination holding the new words; an empty diff owes nothing, a run past the words is refused, and a region
    // whose destination is external, whose contents it does not know, refuses the write.
    [Fact]
    public void WordsWrittenByTheirDifferingRunsStageOnlyThoseWordsAndReadBackExact() {
        const int RunEntryBytes = 8;
        const int HeaderBytes = (GpuRegion.CopyHeaderWords * sizeof(uint));
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 256,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        uint[] before = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10];
        uint[] after = [1, 2, 30, 40, 5, 6, 7, 8, 9, 10, 11];

        _ = region.Write(bytes: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: before.AsSpan()), offset: 0);
        Copy(gpu: gpu, region: region, slot: 0);
        gpu.ResetTallies();

        var runs = new GpuUploadRuns(capacity: GpuRegion.MaxCopyRuns, mergeGap: GpuRegion.StagedMergeGapWords);
        var none = new GpuUploadRuns(capacity: GpuRegion.MaxCopyRuns);

        runs.AddDifferences(current: after, previous: before);
        none.AddDifferences(current: before, previous: before);
        Assert.Equal(expected: 2, actual: runs.Count);
        Assert.False(condition: region.WriteRuns(runs: none, words: before));
        Assert.True(condition: region.WriteRuns(runs: runs, words: after));
        Copy(gpu: gpu, region: region, slot: 1);
        Assert.Equal(expected: ((long)((HeaderBytes + (2 * RunEntryBytes)) + (3 * sizeof(uint)))), actual: gpu.HostBytes());
        Assert.Equal(
            expected: System.Runtime.InteropServices.MemoryMarshal.AsBytes(span: after.AsSpan()).ToArray(),
            actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle)[..(after.Length * sizeof(uint))]
        );
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => region.WriteRuns(runs: runs, words: before));

        using var destination = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: 64, usage: GpuBufferUsage.Storage);
        using var external = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            destination: destination,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        _ = Assert.Throws<InvalidOperationException>(testCode: () => external.WriteRuns(runs: none, words: before));
    }
    [Fact]
    public void BridgingDirtyRangesCopyEveryWordOnceInEitherInsertionOrder() {
        int[][] orders = [[0, 1, 2], [2, 1, 0], [1, 2, 0]];

        foreach (var order in orders) {
            var runs = new GpuUploadRuns(capacity: 8);

            foreach (var index in order) { runs.Add(length: 2, start: (10 * index)); }
            runs.Add(length: 20, start: 1);
            var writes = new int[22];

            for (var run = 0; (run < runs.Count); run++) {
                for (var word = runs.Start(index: run); (word < (runs.Start(index: run) + runs.Length(index: run))); word++) { writes[word]++; }
            }
            Assert.All(collection: writes, action: count => Assert.Equal(actual: count, expected: 1));
        }
    }
    // A run list past its capacity closes its narrowest gaps: runs packed at a table's head merge among themselves and a
    // run at its far end stays apart, so the units a flush stages stay near the units written rather than spanning the
    // table, as a mesh region's draw records and a mesh landing at its end would.
    [Fact]
    public void RunsPastTheirCapacityCloseTheNarrowestGapsAndKeepAFarRunApart() {
        const int Far = 1_000_000;
        var runs = new GpuUploadRuns(capacity: 8);

        for (var run = 0; (run < 5); run++) {
            runs.Add(length: 1, start: (run * 3));
        }

        runs.Add(length: 1, start: 40);
        runs.Add(length: 4, start: Far);
        // Out of order, as a write behind the table's last one lands.
        runs.Add(length: 1, start: 20);
        runs.Add(length: 1, start: 30);

        var owed = 0L;
        var farApart = false;

        for (var index = 0; (index < runs.Count); index++) {
            owed += runs.Length(index: index);
            farApart |= ((runs.Start(index: index) == Far) && (runs.Length(index: index) == 4));
        }

        Assert.InRange(actual: runs.Count, high: 8, low: 2);
        Assert.True(condition: farApart);
        Assert.InRange(actual: owed, high: 64L, low: 12L);
    }
    [Fact]
    public void AnExternalDestinationTakesTheRegionAtItsTargetAndARetargetOwesEveryWordWrittenAfterIt() {
        const int DestinationWords = 64;
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var destination = gpu.Services.BufferFactory.CreateDeviceLocal(
            name: default,
            sizeBytes: (DestinationWords * sizeof(uint)),
            usage: GpuBufferUsage.Storage
        );
        var memory = gpu.Memory(bufferHandle: destination.BufferHandle);

        memory.AsSpan().Fill(value: 0xEE);

        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 32,
            copyPipeline: copy,
            destination: destination,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        byte[] block = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

        // A new external region owes nothing: what the destination holds is its owner's.
        Assert.Equal(expected: GpuResidencyPolicy.Staged, actual: region.Policy);
        Assert.Same(expected: destination, actual: region.Buffer(slot: 1));
        Assert.False(condition: region.OwesCopy);

        region.Target(destinationWord: 40);
        Assert.True(condition: region.Write(bytes: block, offset: 0));
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.Equal(expected: block, actual: memory[160..172]);
        Assert.All(collection: memory[..160].Concat(second: memory[172..]), action: static value => Assert.Equal(actual: value, expected: 0xEE));

        // Other work writes the destination; the same bytes retargeted there are owed whole, and without a retarget
        // they would be owed nothing.
        memory.AsSpan(length: 12, start: 160).Clear();
        Assert.False(condition: region.Write(bytes: block, offset: 0));
        region.Target(destinationWord: 40);
        Assert.True(condition: region.Write(bytes: block, offset: 0));
        Copy(gpu: gpu, region: region, slot: 1);
        Assert.Equal(expected: block, actual: memory[160..172]);

        // A retarget waits for the copy of what the region owes, and a write stays inside the destination.
        _ = region.Write(bytes: [9], offset: 0);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => region.Target(destinationWord: 0));
        Copy(gpu: gpu, region: region, slot: 0);
        region.Target(destinationWord: (DestinationWords - 4));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => region.Write(bytes: new byte[20], offset: 0));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => region.Target(destinationWord: DestinationWords));
    }
    [Fact]
    public void ARingLivesInTheApertureOnlyWhereTheDeviceExposesOneOntoDedicatedMemory() {
        Assert.Equal(expected: GpuHostVisibleMemory.DeviceLocal, actual: GpuResidency.RingMemory(profile: DiscreteSmallAperture));
        Assert.Equal(expected: GpuHostVisibleMemory.Host, actual: GpuResidency.RingMemory(profile: CoherentUnified));
        Assert.Equal(expected: GpuHostVisibleMemory.Host, actual: GpuResidency.RingMemory(profile: DiscreteNoAperture));
        Assert.Equal(expected: GpuHostVisibleMemory.Host, actual: GpuResidency.RingMemory(profile: default));
        Assert.Equal(expected: GpuHostVisibleMemory.Host, actual: GpuResidency.RingMemory(profile: GpuMemoryProfile.FromDirectX(
            cacheCoherentUnifiedMemory: false,
            dedicatedVideoMemory: (512UL * MiB),
            gpuUploadHeapSupported: false,
            sharedSystemMemory: (8UL * GiB),
            unifiedMemory: true
        )));

        foreach (var (profile, aperture) in ((ReadOnlySpan<(GpuMemoryProfile, int)>)[(DiscreteSmallAperture, 3), (CoherentUnified, 0)])) {
            var gpu = new UploadModelGpu();
            using var copy = CopyPipeline(gpu: gpu);
            using var region = new GpuRegion(
                bindings: gpu.Services.Bindings,
                buffers: gpu.Services.BufferFactory,
                byteCount: 64,
                copyPipeline: copy,
                memory: GpuResidency.RingMemory(profile: profile),
                policy: GpuResidency.Select(byteCount: 64UL, profile: profile, readersInFlight: true),
                name: default,
                recorder: gpu.Services.Recorder,
                slotCount: 3
            );

            Assert.Equal(expected: GpuResidencyPolicy.Ring, actual: region.Policy);
            Assert.Equal(expected: aperture, actual: gpu.ApertureBuffers);
            Assert.Equal(expected: (3 - aperture), actual: gpu.HostBuffers);
        }
    }
    [Fact]
    public void AStagedCopyPastOneRowOfGroupsDispatchesMoreRowsAndStaysExact() {
        var words = (((int)GpuRegion.CopyRowThreads) + 1000);
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: (words * sizeof(uint)),
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        var bytes = new byte[(words * sizeof(uint))];

        new Random(Seed: 11).NextBytes(buffer: bytes);
        _ = region.Write(bytes: bytes, offset: 0);
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.Equal(expected: bytes, actual: gpu.Memory(bufferHandle: region.Buffer(slot: 0).BufferHandle));
        Assert.Equal(expected: (GpuRegion.CopyMaxGroupsPerDimension, 2U), actual: GpuRegion.CopyGroups(count: ((uint)words)));
        Assert.Equal(expected: (1U, 1U), actual: GpuRegion.CopyGroups(count: 1U));
        Assert.Equal(expected: (GpuRegion.CopyMaxGroupsPerDimension, 1U), actual: GpuRegion.CopyGroups(count: GpuRegion.CopyRowThreads));
        // Past the most rows the dispatch stays at them, within Direct3D 12's 4,194,303 groups, and its threads copy several
        // words each: the debug world's boot flush of its whole mesh region is about 86 rows of words.
        Assert.Equal(expected: (GpuRegion.CopyMaxGroupsPerDimension, GpuRegion.CopyMaxRows), actual: GpuRegion.CopyGroups(count: (86U * GpuRegion.CopyRowThreads)));
        Assert.True(condition: ((((ulong)GpuRegion.CopyMaxGroupsPerDimension) * GpuRegion.CopyMaxRows) <= 4_194_303UL));
        Assert.Equal(expected: (GpuRegion.CopyRowThreads * GpuRegion.CopyMaxRows), actual: GpuRegion.CopyThreads(count: uint.MaxValue));
        Assert.Equal(expected: 64U, actual: GpuRegion.CopyThreads(count: 1U));
    }
    [Fact]
    public void OnlyARegionWithAnExternalDestinationRetargets() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        _ = Assert.Throws<InvalidOperationException>(testCode: () => region.Target(destinationWord: 0));
    }
    /// <summary>A uniform region is a constant buffer of whole 256-byte views that a host writes: under the ring and in
    /// place it needs no copy kernel and gives each slot its buffer, and it is refused staged or at a size a
    /// constant-buffer view cannot take. A staged region of either usage is refused without its copy kernel.</summary>
    [Fact]
    public void AUniformRegionIsAHostWrittenConstantBufferOfWholeViews() {
        var gpu = new UploadModelGpu();
        var alignment = ((int)IGpuBindings.ConstantBufferAlignment);

        GpuRegion Uniform(GpuResidencyPolicy policy, int byteCount) => new(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: byteCount,
            copyPipeline: null,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: policy,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            usage: GpuBufferUsage.Uniform
        );

        using (var ring = Uniform(byteCount: alignment, policy: GpuResidencyPolicy.Ring)) {
            Assert.NotSame(
                expected: ring.Buffer(slot: 0),
                actual: ring.Buffer(slot: 1)
            );
            // A uniform region grows by whole views only.
            _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => ring.Grow(byteCount: (alignment + 4)));
            ring.Grow(byteCount: (alignment * 2)).Dispose();
            Assert.Equal(expected: ((ulong)(alignment * 2)), actual: ring.Buffer(slot: 1).SizeBytes);
        }
        using (var inPlace = Uniform(byteCount: (alignment * 2), policy: GpuResidencyPolicy.InPlace)) {
            Assert.Same(
                expected: inPlace.Buffer(slot: 0),
                actual: inPlace.Buffer(slot: 1)
            );
        }

        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => Uniform(byteCount: alignment, policy: GpuResidencyPolicy.Staged));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => Uniform(byteCount: (alignment - 4), policy: GpuResidencyPolicy.Ring));
        _ = Assert.Throws<ArgumentNullException>(testCode: () => new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: null,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            usage: GpuBufferUsage.Storage
        ));
    }
    [Fact]
    public void ASlotOwingEverythingAgainSendsTheWholeRegionWhateverItHeld() {
        var gpu = new UploadModelGpu();
        var alignment = ((int)IGpuBindings.ConstantBufferAlignment);
        using var ring = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: alignment,
            copyPipeline: null,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Ring,
            recorder: gpu.Services.Recorder,
            slotCount: 2,
            usage: GpuBufferUsage.Uniform
        );

        _ = ring.Write(
            bytes: [1, 2, 3, 4],
            offset: 0
        );
        ring.Flush(slot: 0);
        ring.Flush(slot: 1);

        // Each slot holds the region now, so an unchanged write owes nothing and a flush sends nothing.
        var settled = gpu.BlockBytes();

        _ = ring.Write(
            bytes: [1, 2, 3, 4],
            offset: 0
        );
        ring.Flush(slot: 0);
        Assert.Equal(
            actual: gpu.BlockBytes(),
            expected: settled
        );

        ring.OweAll(slot: 0);
        ring.Flush(slot: 0);
        Assert.Equal(
            actual: (gpu.BlockBytes() - settled),
            expected: alignment
        );
        Assert.Equal(
            actual: gpu.Memory(bufferHandle: ring.Buffer(slot: 0).BufferHandle)[..4],
            expected: [1, 2, 3, 4]
        );
    }
    // A staged region grows without staging what it held: the next recording clears the new destination and copies the
    // old one into it on the GPU, behind the barriers Direct3D 12's states need, and stages only the owed words packed. A
    // second grow before that recording carries from the destination last written and hands back the one never written.
    // A staging buffer too small for what a slot owes is replaced by a larger one.
    [Fact]
    public void AStagedRegionGrowsByCarryingItsDestinationOnTheGpu() {
        const int HeaderBytes = (GpuRegion.CopyHeaderWords * sizeof(uint));
        const int RunEntryBytes = 8;
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        var held = new byte[64];

        new Random(Seed: 5).NextBytes(buffer: held);
        _ = region.Write(bytes: held, offset: 0);
        Copy(gpu: gpu, region: region, slot: 0);

        var first = region.Buffer(slot: 0);

        _ = region.Write(bytes: [9, 9, 9, 9], offset: 8);
        Assert.Same(expected: first, actual: region.Grow(byteCount: 256));
        Assert.True(condition: region.OwesCarry);
        _ = region.Write(bytes: [7, 7, 7, 7], offset: 200);

        var unwritten = region.Grow(byteCount: 512);

        Assert.NotSame(actual: unwritten, expected: first);
        Assert.Equal(expected: 512, actual: region.ByteCount);
        Assert.Equal(expected: 512UL, actual: region.CpuShadowBytes);
        Assert.All(collection: region.Contents[256..].ToArray(), action: static value => Assert.Equal(actual: value, expected: 0));
        unwritten.Dispose();
        gpu.ResetTallies();

        var recording = new GpuRegionCopyRecording(begin: static () => 2, readers: GpuStage.ComputeShader, recorder: gpu.Services.Recorder);

        recording.Record(handsToReaders: true, region: region, slot: 1);
        gpu.Services.QueueSubmitter.Submit(commandBufferHandles: [recording.Finish()]);
        first.Dispose();
        Assert.False(condition: region.OwesCarry);
        Assert.Equal(expected: 64UL, actual: gpu.BufferCopyBytes);
        Assert.Equal(expected: ((long)((HeaderBytes + (2 * RunEntryBytes)) + 8)), actual: gpu.HostBytes());
        Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle));

        // A grown region with nothing owed hands its carried destination to the readers itself.
        Assert.NotSame(expected: first, actual: region.Grow(byteCount: 1024));
        recording.Record(handsToReaders: true, region: region, slot: 0);
        Assert.False(condition: region.OwesCopy);
        gpu.Services.QueueSubmitter.Submit(commandBufferHandles: [recording.Finish()]);
        Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 0).BufferHandle));

        // Owing the whole region outgrows the staging buffer created for 64 bytes.
        var before = region.OwnedBytes.HostVisible;
        var whole = new byte[1024];

        new Random(Seed: 6).NextBytes(buffer: whole);
        _ = region.Write(bytes: whole, offset: 0);
        Copy(gpu: gpu, region: region, slot: 1);
        Assert.Equal(expected: whole, actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle));
        Assert.True(condition: (region.OwnedBytes.HostVisible > before));
    }
    // A staged region's ring holds only what its slots stage: it starts at the floor, grows past a flush it has no room
    // for while the blocks of the ring it replaced stay readable until their slots release them, shrinks when it holds
    // more than four times what its live blocks take, and is released once idle. A staged region shrinks to a smaller
    // destination, keeping its leading bytes and any carry the prior destination owed below the shrunk size.
    [Fact]
    public void AStagedRegionShrinksAndGivesBackStagingItNoLongerNeeds() {
        const long Bytes = (64L << 20);
        const ulong Reserve = (((ulong)(GpuRegion.CopyHeaderWords + (GpuRegion.MaxCopyRuns * 2))) * sizeof(uint));
        var gpu = new UploadModelGpu();
        var buffers = new RecordingBuffers(inner: gpu.Services.BufferFactory);
        using var copy = CopyPipeline(gpu: gpu);
        using var destination = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: ((ulong)Bytes), usage: GpuBufferUsage.Storage);
        using var external = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: Bytes,
            copyPipeline: copy,
            destination: destination,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        const ulong Large = (8UL << 20);
        var floor = GpuRegion.StagingFloorBytes;

        // Only the request buffers until a flush stages words; then a ring of the floor.
        Assert.Equal(expected: (2UL * Reserve), actual: external.OwnedBytes.HostVisible);
        _ = external.Write(bytes: [1, 2, 3, 4], offset: 400);
        Copy(gpu: gpu, region: external, slot: 0);
        Assert.Equal(expected: ((2UL * Reserve) + floor), actual: external.OwnedBytes.HostVisible);
        // A flush past its room grows a ring holding it and the live block; the old one keeps slot 0's block.
        _ = external.Write(bytes: Enumerable.Repeat(element: ((byte)3), count: (((int)Large) - 4)).ToArray(), offset: 4096);
        Copy(gpu: gpu, region: external, slot: 1);
        Assert.Equal(expected: (((2UL * Reserve) + floor) + Large), actual: external.OwnedBytes.HostVisible);
        // Slot 0 releasing its block releases the old ring with it.
        _ = external.Write(bytes: [5, 6, 7, 8], offset: 400);
        Copy(gpu: gpu, region: external, slot: 0);
        Assert.Equal(expected: ((2UL * Reserve) + Large), actual: external.OwnedBytes.HostVisible);
        // A small flush into a ring far larger than its live blocks takes a ring of the floor; slot 0's block keeps the
        // large one until slot 0 flushes again.
        _ = external.Write(bytes: [9, 9, 9, 9], offset: 800);
        Copy(gpu: gpu, region: external, slot: 1);
        Assert.Equal(expected: (((2UL * Reserve) + floor) + Large), actual: external.OwnedBytes.HostVisible);
        Copy(gpu: gpu, region: external, slot: 0);
        Assert.Equal(expected: ((2UL * Reserve) + floor), actual: external.OwnedBytes.HostVisible);
        // An idle ring of the floor stays; retiring a slot early releases its block.
        external.Retire(slot: 1);
        Assert.Equal(expected: ((2UL * Reserve) + floor), actual: external.OwnedBytes.HostVisible);
        Assert.Equal(expected: gpu.Memory(bufferHandle: destination.BufferHandle)[400..404], actual: new byte[] { 5, 6, 7, 8 });

        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: buffers,
            byteCount: Bytes,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        // A new destination owes its clear; once recorded, a grow owes a carry.
        Assert.True(condition: region.OwesCarry);
        region.RecordCarry(commandBuffer: 2, copies: false, readers: GpuStage.ComputeShader);
        Assert.False(condition: region.OwesCarry);
        _ = region.Write(bytes: [1, 2, 3, 4], offset: 400);

        var carried = region.Grow(byteCount: (2L * Bytes));

        Assert.True(condition: region.OwesCarry);

        var replaced = Assert.IsAssignableFrom<IGpuBuffer>(@object: region.Shrink(byteCount: (Bytes / 2L)));

        Assert.True(condition: region.OwesCarry);
        Assert.Equal(expected: (2UL * ((ulong)Bytes)), actual: replaced.SizeBytes);
        Assert.Equal(expected: (Bytes / 2L), actual: region.ByteCount);
        Assert.Equal(expected: ((ulong)(Bytes / 2L)), actual: region.Buffer(slot: 0).SizeBytes);
        Assert.True(condition: region.ContentsAt(length: 4, offset: 400).SequenceEqual(other: new byte[] { 1, 2, 3, 4 }));
        Assert.True(condition: region.OwesCopy);
        // Only the dirty bytes below the shrunk size stage into a ring of the floor.
        region.Flush(slot: 1);
        Assert.Equal(expected: ((2UL * Reserve) + floor), actual: region.OwnedBytes.HostVisible);
        carried.Dispose();
        replaced.Dispose();
    }
    // A region whose source holds the words past its host copy keeps only that copy, stages every owed word past it from
    // the source and reads back exact; a host copy that grows owes its new bytes until written, whatever they compare to.
    // The copy stays put as the region grows, and shrinks with a region shrunk below it.
    [Fact]
    public void ASourcedRegionStagesTheWordsPastItsHostCopyFromItsSource() {
        const int Bytes = 4096;
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: Bytes,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        var truth = new uint[(Bytes / sizeof(uint))];
        var source = new ArraySource(words: truth);

        for (var index = 0; (index < truth.Length); index++) { truth[index] = ((uint)((index * 2654435761U) | 1U)); }
        region.Shadow(shadowBytes: 128, source: source);
        Assert.Equal(expected: 128L, actual: region.ShadowBytes);
        Assert.Equal(expected: 128UL, actual: region.CpuShadowBytes);
        Assert.Equal(expected: 128, actual: region.Contents.Length);
        // A new destination starts cleared, so the owner owes the words its source holds.
        region.OweSourced(length: (Bytes - 128), offset: 128);
        _ = region.Write(bytes: MemoryMarshal.AsBytes(span: truth.AsSpan(length: 32, start: 0)), offset: 0);
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.Equal(expected: MemoryMarshal.AsBytes(span: truth.AsSpan()).ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 0).BufferHandle));
        Assert.Equal(expected: ((Bytes - 128) / sizeof(uint)), actual: source.Words);

        // Changed source words reach the destination once owed, and only those.
        truth[300] = 7U;
        truth[301] = 8U;
        source.Words = 0;
        region.OweSourced(length: 8, offset: (300 * sizeof(uint)));
        Copy(gpu: gpu, region: region, slot: 1);
        Assert.Equal(expected: 2, actual: source.Words);
        Assert.Equal(expected: MemoryMarshal.AsBytes(span: truth.AsSpan()).ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: 1).BufferHandle));

        // The grown copy's new bytes start unknown: zeros the destination does not hold are owed and land.
        region.Shadow(shadowBytes: 256, source: source);
        Assert.True(condition: region.Write(bytes: new byte[128], offset: 128));
        Copy(gpu: gpu, region: region, slot: 0);
        Assert.All(collection: gpu.Memory(bufferHandle: region.Buffer(slot: 0).BufferHandle)[128..256], action: static value => Assert.Equal(actual: value, expected: 0));
        region.Shadow(shadowBytes: 256, source: source);
        Assert.False(condition: region.Write(bytes: new byte[128], offset: 128));

        var grown = region.Grow(byteCount: (2 * Bytes));

        Assert.Equal(expected: 256L, actual: region.ShadowBytes);

        var shrunk = region.Shrink(byteCount: Bytes);

        Assert.Equal(expected: 256L, actual: region.ShadowBytes);

        var below = region.Shrink(byteCount: 128);

        Assert.Equal(expected: 128L, actual: region.ShadowBytes);
        Assert.True(condition: region.Contents.SequenceEqual(other: MemoryMarshal.AsBytes(span: truth.AsSpan(length: 32, start: 0))));
        region.Shadow(shadowBytes: 64, source: source);
        Assert.Equal(expected: 64, actual: region.Contents.Length);
        grown.Dispose();
        shrunk.Dispose();
        below.Dispose();
    }
    [Fact]
    public void OnlyAStagedRegionOwningItsDestinationTakesASource() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        var source = new ArraySource(words: new uint[16]);
        using var ring = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Ring,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        using var destination = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: 64, usage: GpuBufferUsage.Storage);
        using var external = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            destination: destination,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        var staged = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        _ = Assert.Throws<InvalidOperationException>(testCode: () => ring.Shadow(shadowBytes: 32, source: source));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => external.Shadow(shadowBytes: 32, source: source));
        _ = Assert.Throws<ArgumentNullException>(testCode: () => staged.Shadow(shadowBytes: 32, source: null!));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Shadow(shadowBytes: -4, source: source));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Shadow(shadowBytes: 68, source: source));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Shadow(shadowBytes: 30, source: source));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => staged.OweSourced(length: 4, offset: 32));
        staged.Shadow(shadowBytes: 32, source: source);
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.OweSourced(length: 4, offset: 28));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.OweSourced(length: 0, offset: 32));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.OweSourced(length: 8, offset: 60));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.OweSourced(length: 4, offset: 34));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.OweSourced(length: 2, offset: 32));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Write(bytes: [1, 2, 3, 4], offset: 32));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.ContentsAt(length: 4, offset: 32));
        staged.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => staged.Shadow(shadowBytes: 32, source: source));
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => staged.OweSourced(length: 4, offset: 32));
    }

    // A source over an array of the region's words, counting the words it is asked for.
    // An exact source answers only the words it was owed: owing more disjoint runs than a coarsening list holds asks it
    // for no word between them, the destination receives every owed word and keeps every other, and handing the region
    // the next source drops what the previous one was owed and no flush staged.
    [Fact]
    public void AnExactSourceIsAskedOnlyForTheWordsItWasOwed() {
        const int Bytes = (64 << 10);
        const int Runs = (GpuRegion.MaxCopyRuns + 44);
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: Bytes,
            copyPipeline: copy,
            hostCopyBytes: 0,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        var truth = new uint[(Bytes / sizeof(uint))];
        var owed = new HashSet<int>();

        for (var index = 0; (index < truth.Length); index++) { truth[index] = ((uint)index | 0x8000_0000U); }
        Assert.Equal(expected: 0UL, actual: region.CpuShadowBytes);
        var source = new CheckedSource(words: truth, owed: owed);

        region.Shadow(exact: true, shadowBytes: 0, source: source);
        for (var run = 0; (run < Runs); run++) {
            owed.Add(item: (run * 5));
            region.OweSourced(length: sizeof(uint), offset: ((run * 5L) * sizeof(uint)));
        }
        Copy(gpu: gpu, region: region, slot: 0);
        var held = MemoryMarshal.Cast<byte, uint>(span: gpu.Memory(bufferHandle: region.Buffer(slot: 0).BufferHandle)).ToArray();

        Assert.Equal(expected: Runs, actual: source.Words);
        for (var word = 0; (word < held.Length); word++) { Assert.Equal(expected: (owed.Contains(item: word) ? truth[word] : 0U), actual: held[word]); }

        // The upload consumed everything the source was owed, so the region let it go; words owed from a source that
        // never flushed are dropped when the next exact source is handed over.
        _ = Assert.Throws<InvalidOperationException>(testCode: () => region.OweSourced(length: sizeof(uint), offset: 4));
        region.Shadow(exact: true, shadowBytes: 0, source: new CheckedSource(words: truth, owed: [1]));
        region.OweSourced(length: sizeof(uint), offset: 4);
        region.Shadow(exact: true, shadowBytes: 0, source: new CheckedSource(words: truth, owed: []));
        Assert.False(condition: region.OwesCopy);
    }
    private sealed class CheckedSource(uint[] words, HashSet<int> owed) : IGpuRegionSource {
        public int Words { get; private set; }

        public void WriteWords(IGpuStorageBuffer buffer, ulong destinationOffsetBytes, int word, int count) {
            for (var at = word; (at < (word + count)); at++) { Assert.Contains(expected: at, collection: owed); }
            Words += count;
            buffer.Write<uint>(data: words.AsSpan(length: count, start: word), destinationOffsetBytes: destinationOffsetBytes);
        }
    }
    private sealed class ArraySource(uint[] words) : IGpuRegionSource {
        public int Words { get; set; }

        public void WriteWords(IGpuStorageBuffer buffer, ulong destinationOffsetBytes, int word, int count) {
            Words += count;
            buffer.Write<uint>(data: words.AsSpan(length: count, start: word), destinationOffsetBytes: destinationOffsetBytes);
        }
    }

    // A region grows under whichever policy GpuResidency.Select gave it: a staged region carries its destination on the
    // GPU, and a ring or in-place region replaces its host-visible buffers and owes each the whole region, so every slot
    // then reads the grown region exact, the words held before the grow included. A device whose host-visible
    // device-local heap is large gives a small per-frame table a ring, where the CPU device's default profile stages it.
    [Theory]
    [InlineData(GpuResidencyPolicy.Staged)]
    [InlineData(GpuResidencyPolicy.Ring)]
    [InlineData(GpuResidencyPolicy.InPlace)]
    public void ARegionGrowsUnderEveryPolicyAndEverySlotReadsItExact(GpuResidencyPolicy policy) {
        const int Slots = 3;
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: policy,
            recorder: gpu.Services.Recorder,
            slotCount: Slots
        );
        var held = new byte[64];

        new Random(Seed: 11).NextBytes(buffer: held);
        _ = region.Write(bytes: held, offset: 0);
        for (var slot = 0; (slot < Slots); slot++) { Copy(gpu: gpu, region: region, slot: slot); }

        var before = Enumerable.Range(count: Slots, start: 0).Select(selector: slot => region.Buffer(slot: slot)).ToArray();
        var replaced = region.Grow(byteCount: 256);

        Assert.Equal(expected: 256, actual: region.ByteCount);
        Assert.Equal(expected: held, actual: region.Contents[..64].ToArray());
        _ = region.Write(bytes: [5, 6, 7, 8], offset: 200);

        for (var slot = 0; (slot < Slots); slot++) {
            Copy(gpu: gpu, region: region, slot: slot);
            Assert.NotSame(expected: before[slot], actual: region.Buffer(slot: slot));
            Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: slot).BufferHandle)[..256]);
        }

        replaced.Dispose();
    }
    // A region created from the device's profile chooses its policy again at each size it grows to: within a ring's
    // share of the aperture it keeps its ring (or in-place buffer), and past it moves to the staged policy, staging
    // through its owner's reserved sets or a pool of its own, with every slot reading the grown region exact.
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void ARegionThatChoosesItsResidencyIsRestagedWhenItGrowsPastARingsShare(bool coherentUnified, bool reserved) {
        const int Slots = 3;
        // An aperture of 4 KiB: a ring's share is 256 bytes.
        var profile = new GpuMemoryProfile(
            CoherentUnifiedMemory: coherentUnified,
            DeviceLocalBytes: GiB,
            HostVisibleDeviceLocalBytes: (4UL * 1024UL),
            LargestDeviceLocalHeapBytes: GiB,
            UnifiedMemory: coherentUnified
        );
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var pool = new GpuRegionCopyPool(
            bindings: gpu.Services.Bindings,
            copyPipeline: copy,
            name: default,
            regions: [default],
            slotCount: Slots
        );
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            copySets: (reserved ? pool.Region(index: 0) : null),
            name: default,
            profile: profile,
            readersInFlight: !coherentUnified,
            recorder: gpu.Services.Recorder,
            slotCount: Slots
        );
        var direct = (coherentUnified ? GpuResidencyPolicy.InPlace : GpuResidencyPolicy.Ring);
        var held = new byte[64];

        Assert.Equal(expected: direct, actual: region.Policy);
        new Random(Seed: 5).NextBytes(buffer: held);
        _ = region.Write(bytes: held, offset: 0);
        for (var slot = 0; (slot < Slots); slot++) { region.Flush(slot: slot); }

        region.Grow(byteCount: 256).Dispose();
        Assert.Equal(expected: direct, actual: region.Policy);

        var poolsBefore = gpu.PoolsCreated.Count;
        var before = region.Buffer(slot: 0);
        var replaced = region.Grow(byteCount: 512);

        Assert.Equal(expected: GpuResidencyPolicy.Staged, actual: region.Policy);
        Assert.Equal(expected: GpuHostVisibleMemory.Host, actual: region.Memory);
        Assert.Equal(expected: (reserved ? poolsBefore : (poolsBefore + 1)), actual: gpu.PoolsCreated.Count);
        Assert.Equal(expected: held, actual: region.Contents[..64].ToArray());
        Assert.Equal(expected: 512L, actual: region.OwedCopyBytes);
        _ = region.Write(bytes: [5, 6, 7, 8], offset: 400);

        for (var slot = 0; (slot < Slots); slot++) {
            Copy(gpu: gpu, region: region, slot: slot);
            Assert.NotSame(expected: before, actual: region.Buffer(slot: slot));
            Assert.Equal(expected: region.Contents.ToArray(), actual: gpu.Memory(bufferHandle: region.Buffer(slot: slot).BufferHandle)[..512]);
        }
        // Having staged the whole region once, it holds what its policy states.
        Assert.Equal(expected: GpuRegion.BytesOf(byteCount: 512, policy: GpuResidencyPolicy.Staged, slotCount: Slots), actual: (region.OwnedBytes.DeviceLocal + region.OwnedBytes.HostVisible));

        replaced.Dispose();
    }
    [Fact]
    public void OnlyARegionOwningItsBuffersGrowsAndOnlyAStagedOneShrinks() {
        var gpu = new UploadModelGpu();
        using var copy = CopyPipeline(gpu: gpu);
        using var ring = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Ring,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        using var destination = gpu.Services.BufferFactory.CreateDeviceLocal(name: default, sizeBytes: 64, usage: GpuBufferUsage.Storage);
        using var external = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            destination: destination,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );
        var staged = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: gpu.Services.BufferFactory,
            byteCount: 64,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            policy: GpuResidencyPolicy.Staged,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 2
        );

        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => ring.Grow(byteCount: 64));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => external.Grow(byteCount: 128));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Grow(byteCount: 64));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Grow(byteCount: 130));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => ring.Shrink(byteCount: 32));
        _ = Assert.Throws<InvalidOperationException>(testCode: () => external.Shrink(byteCount: 32));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Shrink(byteCount: 64));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Shrink(byteCount: 0));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => staged.Shrink(byteCount: 30));
        staged.Dispose();
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => staged.Grow(byteCount: 128));
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => staged.Shrink(byteCount: 32));
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => staged.RecordCarry(commandBuffer: 2, copies: false, readers: GpuStage.ComputeShader));
        _ = Assert.Throws<ObjectDisposedException>(testCode: () => staged.Contents.Length);
    }
    // No run of the debug world reaches 2 GiB of mesh region, so a region past it is held here, through buffers that
    // record their writes and hold no bytes. An in-place region owes its whole 3 GiB at first and writes it in pieces of
    // at most a gibibyte, then a word at the region's end at its byte offset past 2 GiB.
    [Fact]
    public void AnInPlaceRegionPastTwoGiBFlushesInPiecesOfAtMostAGibibyte() {
        const long Bytes = (3L << 30);
        var gpu = new UploadModelGpu();
        var buffers = new RecordingBuffers(inner: gpu.Services.BufferFactory);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: buffers,
            byteCount: Bytes,
            copyPipeline: null,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.InPlace,
            recorder: gpu.Services.Recorder,
            slotCount: 1
        );

        Assert.Equal(expected: Bytes, actual: region.ByteCount);
        Assert.Equal(expected: ((ulong)Bytes), actual: region.CpuShadowBytes);
        _ = Assert.Throws<InvalidOperationException>(testCode: () => region.Contents.Length);
        Assert.True(condition: region.Write(bytes: [1, 2, 3, 4, 5], offset: ((2L << 30) + 2)));
        Assert.True(condition: region.ContentsAt(length: 5, offset: ((2L << 30) + 2)).SequenceEqual(other: new byte[] { 1, 2, 3, 4, 5 }));
        Assert.True(condition: region.ContentsAt(length: 4, offset: (Bytes - 4)).SequenceEqual(other: new byte[4]));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => region.ContentsAt(length: 5, offset: (Bytes - 4)).Length);
        region.Flush(slot: 0);
        Assert.Equal(
            actual: buffers.Created[0].Writes.Select(selector: static write => (write.Offset, write.Length)),
            expected: [(0UL, (1 << 30)), ((1UL << 30), (1 << 30)), ((2UL << 30), (1 << 30))]
        );

        buffers.Created[0].Writes.Clear();
        Assert.True(condition: region.Write(bytes: [6, 7, 8, 9, 10, 11, 12, 13], offset: (Bytes - 8)));
        region.Flush(slot: 0);

        var tail = Assert.Single(collection: buffers.Created[0].Writes);

        Assert.Equal(actual: tail.Offset, expected: ((ulong)(Bytes - 8)));
        Assert.Equal(actual: tail.Head, expected: new byte[] { 6, 7, 8, 9, 10, 11, 12, 13 });
    }
    // A staged region past 2 GiB over an external destination owes nothing until written; its copy runs name the region
    // words past 2 GiB in uints, and the staging buffer carries only the owed words behind the header and run table.
    [Fact]
    public void AStagedRegionPastTwoGiBNamesWordsPastTwoGiBInItsCopyRuns() {
        const long Bytes = (3L << 30);
        var gpu = new UploadModelGpu();
        var buffers = new RecordingBuffers(inner: gpu.Services.BufferFactory);
        using var copy = CopyPipeline(gpu: gpu);
        using var destination = buffers.CreateDeviceLocal(
            name: default,
            sizeBytes: ((ulong)Bytes),
            usage: GpuBufferUsage.Storage
        );
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: buffers,
            byteCount: Bytes,
            copyPipeline: copy,
            destination: destination,
            name: default,
            recorder: gpu.Services.Recorder,
            slotCount: 1
        );

        Assert.False(condition: region.OwesCopy);
        Assert.True(condition: region.Write(bytes: [1, 2, 3, 4], offset: (2L << 30)));
        Assert.True(condition: region.Write(bytes: [5, 6, 7, 8, 9, 10, 11, 12], offset: (Bytes - 8)));
        Assert.True(condition: region.OwesCopy);
        region.Flush(slot: 0);

        // The flush takes a ring of the floor for the owed words and writes the header into the slot's request buffer.
        var request = buffers.Created[1];
        var ring = buffers.Created[^1];

        Assert.Equal(expected: 3, actual: buffers.Created.Count);
        Assert.Equal(expected: GpuRegion.StagingFloorBytes, actual: ring.SizeBytes);
        var header = Assert.Single(collection: request.Writes);
        var words = MemoryMarshal.Cast<byte, uint>(span: header.Head.AsSpan(length: ((GpuRegion.CopyHeaderWords + 4) * sizeof(uint)), start: 0)).ToArray();

        // A packed region's copy states no row width or strides (header words 4 to 6); its block starts the ring.
        Assert.Equal(
            actual: words,
            expected: [3U, 2U, 0U, 0U, 0U, 0U, 0U, ((uint)((2L << 30) / sizeof(uint))), 0U, ((uint)((Bytes - 8) / sizeof(uint))), 1U]
        );
        Assert.Equal(
            actual: ring.Writes.Select(selector: static write => (write.Offset, write.Length)),
            expected: [(0UL, 4), (4UL, 8)]
        );
        Assert.Equal(
            actual: ring.Writes.Single(predicate: static write => (write.Length == 8)).Head,
            expected: [5, 6, 7, 8, 9, 10, 11, 12]
        );
    }
    // A staged region grows past 2 GiB without a span over its host copy: the held bytes carry over, the new tail is
    // zero and writable, and a region past what its storage view binds is refused by name.
    [Fact]
    public void AStagedRegionGrowsPastTwoGiBAndRefusesPastItsMost() {
        const long Bytes = (3L << 30);
        var gpu = new UploadModelGpu();
        var buffers = new RecordingBuffers(inner: gpu.Services.BufferFactory);
        using var copy = CopyPipeline(gpu: gpu);
        using var region = new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: buffers,
            byteCount: 4096,
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 1
        );

        _ = region.Write(bytes: [9, 8, 7, 6], offset: 100);

        var replaced = Assert.IsAssignableFrom<IGpuBuffer>(@object: region.Grow(byteCount: Bytes));

        Assert.Equal(expected: 4096UL, actual: replaced.SizeBytes);
        Assert.Equal(expected: Bytes, actual: region.ByteCount);
        Assert.Equal(expected: ((ulong)Bytes), actual: region.Buffer(slot: 0).SizeBytes);
        Assert.True(condition: region.ContentsAt(length: 4, offset: 100).SequenceEqual(other: new byte[] { 9, 8, 7, 6 }));
        Assert.True(condition: region.ContentsAt(length: 4, offset: (2L << 30)).SequenceEqual(other: new byte[4]));
        Assert.True(condition: region.Write(bytes: [1, 2, 3, 4], offset: (Bytes - 4)));
        Assert.True(condition: region.ContentsAt(length: 4, offset: (Bytes - 4)).SequenceEqual(other: new byte[] { 1, 2, 3, 4 }));
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => region.Grow(byteCount: (GpuRegion.MaxByteCount + sizeof(uint))));
        Assert.Equal(expected: Bytes, actual: region.ByteCount);
        _ = Assert.Throws<ArgumentOutOfRangeException>(testCode: () => new GpuRegion(
            bindings: gpu.Services.Bindings,
            buffers: buffers,
            byteCount: (GpuRegion.MaxByteCount + sizeof(uint)),
            copyPipeline: copy,
            memory: GpuHostVisibleMemory.Host,
            name: default,
            policy: GpuResidencyPolicy.Staged,
            recorder: gpu.Services.Recorder,
            slotCount: 1
        ));
        replaced.Dispose();
    }

    private static IGpuComputePipeline CopyPipeline(UploadModelGpu gpu) {
        using var module = gpu.Services.ShaderModuleFactory.Create(
            bytecode: new byte[] { UploadModelGpu.RegionCopyBytecode },
            stage: GpuShaderStage.Compute
        );

        return gpu.Services.PipelineFactory.Create(
            computeShaderModule: module,
            description: GpuRegion.CopyPipeline,
            name: default
        );
    }
    // A frame's writes: none on the first frame, one straddling words, more separate ranges than a host buffer keeps
    // runs for, a write of what is already there, more separate ranges than one copy carries, then scattered runs.
    private static IEnumerable<(int Offset, byte[] Bytes)> Writes(int frame, Random random) {
        switch (frame) {
            case 0:
                yield break;
            case 1:
                yield return (6, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);

                break;
            case 2:
                for (var index = 0; (index < 20); index++) {
                    yield return ((index * 100), [((byte)(index + 1))]);
                }

                break;
            case 3:
                yield return (6, [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]);

                break;
            case 4:
                for (var index = 0; (index < 300); index++) {
                    yield return ((index * 20), [((byte)(0x80 | index)), 0x5A]);
                }

                break;
            default:
                for (var index = random.Next(maxValue: 12); (index > 0); index--) {
                    var length = random.Next(maxValue: 40, minValue: 1);
                    var bytes = new byte[length];

                    random.NextBytes(buffer: bytes);

                    yield return (random.Next(maxValue: (8192 - length)), bytes);
                }

                break;
        }
    }

    // A buffer factory whose buffers hold no bytes: each records the offset, length and first bytes of every host write, so a
    // region of any size can be flushed. Readback buffers and buffers made from data are the wrapped factory's.
    private sealed class RecordingBuffers(IGpuBufferFactory inner) : IGpuBufferFactory {
        public MappingBatch? Batch { get; init; }
        public IGpuMappedBuffer? TryCreateMapped(ulong reservedBytes, GpuBufferUsage usage, in GpuObjectName name) =>
            Batch is null ? null : new Mapped(reservedBytes, Batch);

        private long m_handle = 0x7000_0000L;

        public List<RecordingBuffer> Created { get; } = [];

        public IGpuBuffer CreateDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) => Add(sizeBytes: sizeBytes);
        public IGpuStorageBuffer CreateHostVisible(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) => Add(sizeBytes: sizeBytes);
        public IGpuStorageBuffer CreateHostVisible(ReadOnlySpan<byte> data, GpuBufferUsage usage, in GpuObjectName name) => inner.CreateHostVisible(
            data: data,
            name: name,
            usage: usage
        );
        public IGpuStorageBuffer CreateHostVisibleDeviceLocal(ulong sizeBytes, GpuBufferUsage usage, in GpuObjectName name) => Add(sizeBytes: sizeBytes);
        public IGpuReadbackBuffer CreateReadback(ulong sizeBytes, in GpuObjectName name) => inner.CreateReadback(
            name: name,
            sizeBytes: sizeBytes
        );

        private RecordingBuffer Add(ulong sizeBytes) {
            var buffer = new RecordingBuffer(
                handle: ((nint)Interlocked.Increment(location: ref m_handle)),
                sizeBytes: sizeBytes
            );

            Created.Add(item: buffer);

            return buffer;
        }
    }
    private sealed class RecordingBuffer(nint handle, ulong sizeBytes) : IGpuStorageBuffer {
        // How many bytes of each write are kept: enough to read a header or a few words.
        private const int HeadBytes = 64;

        public nint BufferHandle { get; } = handle;
        public ulong SizeBytes { get; } = sizeBytes;
        public List<(ulong Offset, int Length, byte[] Head)> Writes { get; } = [];

        public void Dispose() { }
        public void Write<T>(ReadOnlySpan<T> data) where T : unmanaged => Write(
            data: data,
            destinationOffsetBytes: 0UL
        );
        public void Write<T>(ReadOnlySpan<T> data, ulong destinationOffsetBytes) where T : unmanaged {
            var bytes = MemoryMarshal.AsBytes(span: data);

            Assert.True(condition: ((destinationOffsetBytes + ((ulong)bytes.Length)) <= SizeBytes));
            Writes.Add(item: (destinationOffsetBytes, bytes.Length, bytes[..Math.Min(val1: bytes.Length, val2: HeadBytes)].ToArray()));
        }
    }
}
