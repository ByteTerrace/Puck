using System.Numerics;
using System.Runtime.InteropServices;
using Puck.Abstractions.Gpu;
using Puck.Hosting.Jobs;
using Puck.Maths;
using Puck.Shaders;
using Puck.SignedDistance;
using Puck.SignedDistance.Baking;

namespace Puck.SdfVm;

/// <summary>
/// The mesh bake's sampling as background GPU work (<see cref="SdfGpuWork"/>): each job is a batch the residency's bake
/// takes (<see cref="SdfMeshPathBake.TryTake(Puck.SignedDistance.SdfProgram?, out SdfMeshBakeBatch?, long)"/>), sampled by the field interpreter
/// over instance runs (values) or their bit masks (derivatives), its samples copied back and answered
/// (<see cref="SdfMeshPathBake.Complete(SdfMeshBakeBatch, ReadOnlySpan{byte})"/>). Each slot holds the batch's own inputs and outputs: its pass block, its
/// point table (sample points, then saved poses), its sampled table, its instance masks and samples, and a World set
/// binding the tables' current tables with that point table and sampled table in place of theirs.
/// <para>A slot's point and sampled tables, instance masks and samples are the service's
/// (<see cref="SdfGpuWorkRecording.HostBuffer"/>, <see cref="SdfGpuWorkRecording.DeviceBuffer"/>): reserved before they
/// are allocated, grown to the slot's largest batch and gone once no batch has needed them for
/// <see cref="SdfGpuWork.IdleSeconds"/>, so a settled bake holds none.</para>
/// <para>Invariant: a batch samples the program the tables last uploaded. The bake takes a batch only for the program
/// it meshes, and only when that is the tables' uploaded program (<see cref="SdfWorldTables.BackgroundProgram"/>), so
/// the field the World set binds is the field the batch's groups were planned from.</para>
/// <para>Invariant: a lattice samples exactly the snapshots its group's geometry hashed. The sampled values the kernel
/// reads come from one place, the slot's sampled table, written here from the batch's snapshots
/// (<see cref="SdfMeshBakeBatch.WriteSampledDirectory"/>), which the bake takes from its groups' sealed snapshots
/// (<see cref="SdfMeshBakeGroup.SampledSnapshots"/>), one snapshot a handle; the tables bind a filler there.</para>
/// <para>Invariant: a glyph samples exactly the atlas its group's geometry hashed. A group whose geometry samples the
/// glyph atlas (<see cref="SdfMeshGeometryBuilder.ContainsGlyph"/>) is taken only while the tables bind the atlas the program
/// names (<see cref="SdfWorldTables.GlyphAtlasContent"/> equal to <see cref="SdfProgram.GlyphAtlas"/>), so no bake meshes
/// the filler or another atlas and stores that under the key of these pixels.</para>
/// </summary>
internal sealed partial class SdfMeshBakeGpuWork : ISdfGpuWorkClient {
    // The words the work counters' one row and its details take at most.
    private const int CounterBytes = 256;
    private const int PointRowBytes = 16;
    // The parts of a slot's buffers, by which the service keeps them for the slot's next batch.
    private const string PointsPart = "points";
    private const string SampledPart = "sampled";
    private const string MasksPart = "masks";
    private const string SamplesPart = "samples";

    private readonly SdfWorldTables m_tables;
    private readonly SdfMeshPathBake m_bake;
    private readonly SdfMeshBakeCaptureArm? m_captureArm;
    private readonly GpuDeviceServices m_gpu;
    private readonly nint m_pool;
    private readonly nint m_frameSet;
    private readonly IGpuStorageBuffer m_frameBlock;
    private readonly IGpuBuffer m_counters;

    private readonly SlotResources[] m_slots = new SlotResources[SdfGpuWork.SlotCount];
    private readonly byte[] m_block = new byte[SdfMeshBakeBlock.SizeBytes];
    // The jobs' rate: a fixed part a dispatch, a part a priced walk (its own setup) and a part an instruction a priced walk
    // runs under its lattice's instance mask (PricedFeaturesOf: each kernel's rows at its walks, BakePrice.Walks), sized in
    // instruction walks, a walk counting as the price's setup (BakePrice.Setup, the rate's exchange of a walk). Its
    // features count the work a take priced the job at, so its estimate of a job's units holds whatever each kernel's
    // rows cost against the others'. The prior is the old price: no fixed part, a walk at SampleSetupWork instructions and
    // an instruction at a quarter nanosecond.
    private readonly SdfGpuWorkRate m_rate = new(mostExchange: [MostSetupWork], priorSecondsPerFeature: [4e-9, (4e-9 / SdfMeshPathBake.SampleSetupWork)], priorSecondsPerJob: 0.0);
    // The most instructions a tap's own setup may cost (BakePrice.Setup): a fit that finds instructions nearly free still
    // sizes jobs by their taps.
    private const double MostSetupWork = 4096.0;
    // The jobs' rate is kept across runs as a warm prior (SdfMeshStore.KeepModel), in the set of the bake kernel's
    // bytecode, since what a job costs is a function of the kernel it dispatches and the device; a machine's store serves
    // its one device. Read once, on the store's writer, at the first take whose bake knows its kernel; written every
    // KeptEvery measurements and when the client is disposed. A miss starts from the prior.
    private static readonly UInt128 RateModelKey = System.IO.Hashing.XxHash128.HashToUInt128(source: "sdf.mesh-bake.rate"u8);
    private const int KeptEvery = 64;
    private int m_rateWarmed;
    private int m_sinceKept;
    // The value, gradient and surface kernels' own rates, each over its rows' prior-priced work (KernelWork) and its span
    // of the jobs' timestamps: what the price (Price) learns each kernel's walks a row from.
    private readonly SdfGpuWorkRate[] m_kernelRates = [
        new(priorSecondsPerUnit: 4e-9 / SdfMeshPathBake.SampleSetupWork, rise: SdfGpuWorkRate.Fall),
        new(priorSecondsPerUnit: 4e-9 / SdfMeshPathBake.SampleSetupWork, rise: SdfGpuWorkRate.Fall),
        new(priorSecondsPerUnit: 4e-9 / SdfMeshPathBake.SampleSetupWork, rise: SdfGpuWorkRate.Fall),
    ];
    // The most and least a measured kernel's price may stray from its prior, so one odd reading never prices a kind
    // beyond reason.
    private const double MostPriceRatio = 16.0;
    // The fewest rows of one kernel a job's span teaches its rate from (NoteKernels): past the lanes any device Puck is
    // judged on runs at once, four times a window's least rows.
    private const long ThroughputRows = (4L * SdfMeshPathBake.BakePrice.LeastRows);
    private const double LeastPriceRatio = 0.25;

    private bool m_disposed;

    /// <summary>Returns the descriptors the client's pool holds: a frame set, and a World set and two pass sets a
    /// slot.</summary>
    internal static GpuDescriptorPoolSizes PoolSizes {
        get {
            var groups = SdfWorldInterfaces.MeshBakeLayout.PipelineLayout(stages: GpuShaderStage.Compute).Groups;
            var sizes = GpuDescriptorPoolSizes.ForGroups(groups: groups.Where(predicate: static group => (group.Ordinal == ((uint)ShaderInterfaceGroup.Frame))).ToArray());
            var world = GpuDescriptorPoolSizes.ForGroups(groups: groups.Where(predicate: static group => (group.Ordinal == ((uint)ShaderInterfaceGroup.World))).ToArray());
            var pass = GpuDescriptorPoolSizes.ForGroups(groups: groups.Where(predicate: static group => (group.Ordinal == ((uint)ShaderInterfaceGroup.Pass))).ToArray());

            for (var slot = 0; (slot < SdfGpuWork.SlotCount); slot++) {
                for (var ring = 0; ring < SdfWorldTables.FrameRingSize; ring++) { sizes += world; }
                sizes += pass;
                sizes += pass;
            }
            return sizes;
        }
    }

    /// <summary>Initializes a new instance of the <see cref="SdfMeshBakeGpuWork"/> class: its descriptor pool, its frame
    /// set and the counters its kernels count into; each slot's buffers are created on its first job.</summary>
    /// <param name="tables">The tables whose World set and bake pipelines the jobs use, and whose device creates the
    /// client's objects.</param>
    /// <param name="bake">The bake whose batches the jobs dispatch.</param>
    /// <param name="capture">The capture a console may arm of the next batch with gradients, or <see langword="null"/>.</param>
    internal SdfMeshBakeGpuWork(SdfWorldTables tables, SdfMeshPathBake bake, SdfMeshBakeCaptureArm? capture = null) {
        m_tables = tables;
        m_bake = bake;
        m_captureArm = capture;
        bake.SamplesOnGpu = true;
        m_gpu = tables.Gpu;

        using var scope = new GpuCreationScope();
        var layouts = tables.Pipeline(kernel: SdfKernel.MeshBake).GroupLayoutHandles;
        var parameters = SdfWorldInterfaces.MeshBakeParameters;

        m_pool = scope.Own(handle: m_gpu.Bindings.CreatePool(name: Name(part: "descriptors"), sizes: PoolSizes), release: m_gpu.Bindings.DestroyPool);
        m_frameBlock = scope.Own(created: m_gpu.BufferFactory.CreateHostVisible(name: Name(part: "frame block"),
            sizeBytes: ((ulong)IGpuBindings.ConstantBufferBytes(blockBytes: parameters.FrameBlockSizeBytes)), usage: GpuBufferUsage.Uniform));

        var frameBytes = new byte[parameters.FrameBlockSizeBytes];

        parameters.WriteFrame(block: frameBytes, frame: 0UL, values: default);
        m_frameBlock.Write<byte>(data: frameBytes);
        m_frameSet = m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: layouts[((int)ShaderInterfaceGroup.Frame)], name: Name(part: "frame group"), poolHandle: m_pool);
        m_gpu.Bindings.WriteConstantBuffer(arrayElement: 0, binding: 0, bufferHandle: m_frameBlock.BufferHandle, bufferSize: m_frameBlock.SizeBytes, descriptorSetHandle: m_frameSet);
        m_counters = scope.Own(created: m_gpu.BufferFactory.CreateDeviceLocal(name: Name(part: "counters"), sizeBytes: CounterBytes, usage: GpuBufferUsage.Storage));
        for (var slot = 0; (slot < m_slots.Length); slot++) {
            var worlds = new SdfWorldTables.BackgroundBindings[SdfWorldTables.FrameRingSize];
            for (var ring = 0; ring < worlds.Length; ring++) {
                var set = m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: layouts[(int)ShaderInterfaceGroup.World],
                    name: Name(index: slot, part: $"world group {ring}"), poolHandle: m_pool);
                worlds[ring] = new(set);
            }
            m_slots[slot] = new SlotResources(
                Block: scope.Own(created: m_gpu.BufferFactory.CreateHostVisible(name: Name(index: slot, part: "pass block"),
                    sizeBytes: ((ulong)IGpuBindings.ConstantBufferBytes(blockBytes: ((uint)SdfMeshBakeBlock.SizeBytes))), usage: GpuBufferUsage.Uniform)),
                MaskSet: m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: layouts[((int)ShaderInterfaceGroup.Pass)], name: Name(index: slot, part: "mask group"), poolHandle: m_pool),
                BakeSet: m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: layouts[((int)ShaderInterfaceGroup.Pass)], name: Name(index: slot, part: "bake group"), poolHandle: m_pool),
                Worlds: worlds
            );
        }
        scope.Complete();
    }

    /// <inheritdoc/>
    public TimeSpan? UntilDue => m_bake.AdmissionBlocked
        ? TimeSpan.FromSeconds((double)MemoryAccount.AvailableInterval / System.Diagnostics.Stopwatch.Frequency)
        : null;

    /// <inheritdoc/>
    /// <remarks>Prices each lattice by its field work and dispatches consecutive sample windows when a whole
    /// lattice would exceed the allowance.</remarks>
    public bool TryTake(SdfWorldTables tables, int uploadBytes, SdfGpuWorkAllowance allowance, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out object? job, out double estimatedSeconds) =>
        Take(allowance: allowance, estimatedSeconds: out estimatedSeconds, job: out job, owed: false, tables: tables);
    /// <inheritdoc/>
    /// <remarks>Takes the lattices of groups that owe the frame, priced as in <see cref="TryTake"/>.</remarks>
    public bool TryTakeOwed(SdfWorldTables tables, int uploadBytes, SdfGpuWorkAllowance allowance, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out object? job, out double estimatedSeconds) =>
        Take(allowance: allowance, estimatedSeconds: out estimatedSeconds, job: out job, owed: true, tables: tables);

    private bool Take(SdfWorldTables tables, SdfGpuWorkAllowance allowance, bool owed, [System.Diagnostics.CodeAnalysis.NotNullWhen(returnValue: true)] out object? job, out double estimatedSeconds) {
        job = null;
        estimatedSeconds = 0.0;
        if (tables.BackgroundProgram is not { } field) { return false; }
        if (m_bake.TakeGeometry(owed, allowance, m_geometryRates, out estimatedSeconds) is { } geometry) {
            job = geometry;
            return true;
        }
        if (estimatedSeconds > 0.0) { return false; }

        WarmRate();

        var mostWork = allowance.UnitsWithin(most: long.MaxValue, rate: m_rate);
        var held = 0.0;
        var price = Price;
        job = TryResume(field, mostWork, allowance.Queued, owed, allowance.Seconds, ref held);
        if (job is null) {
            ref var pending = ref (owed ? ref m_owedSampling : ref m_backgroundSampling);

            // The atlas a glyph samples is the one bound where the batch records (Record binds m_tables' World set), which
            // the residency binds its atlas into; the service's own tables may be another's.
            if (!m_bake.TryTakeGpu(field, out var batch, mostWork, allowance.Queued, owed, canSplit: pending is null, price: price, heldWork: out var heldWork,
                    glyphAtlas: m_tables.GlyphAtlasContent, exact: allowance.Exact)) {
                estimatedSeconds = heldWork == 0L ? held :
                    m_rate.SecondsOf(Math.Max(heldWork, m_rate.LeastUnits(most: long.MaxValue, span: allowance.Seconds)));
                return false;
            }
            job = batch.SplitSampleWork == 0L ? batch : (pending = new Sampling(batch, price)).Take(mostWork, batch.Sampled, batch.SampledHandles);
        }
        var units = DispatchOf(job).GpuWork;
        estimatedSeconds = m_rate.SecondsOf(units);
        if (job is BakeWindow window) {
            m_bake.NoteWindow(samples: window.Batch.Samples);
            estimatedSeconds = Math.Max(estimatedSeconds, units * window.Owner.SecondsPerUnit);
        }
        lock (m_taken) { m_taken[job] = new Taken(Field: field, PricedFromPrior: !m_rate.Measured, Price: ((job is BakeWindow taken) ? taken.Owner.Price : price)); }
        return true;
    }
    // Each job taken and not yet answered or handed back: the program it samples, whether its estimate came from the
    // rate's prior, no job of the kind having been measured yet, which its job line reports (SdfMeshBakeReport.Job), and
    // the price its work was counted at, which its measurement's features count its walks at (PricedFeaturesOf).
    private readonly Dictionary<object, Taken> m_taken = new(comparer: ReferenceEqualityComparer.Instance);
    private readonly record struct Taken(SdfProgram Field, bool PricedFromPrior, SdfMeshPathBake.BakePrice Price);

    // What the rate measures a job by, at the price its work was counted at: its walks (BakePrice.Walks) and their
    // instructions, whose work and a walk's setup at the rate's exchange are the job's units, so the rate converts to time
    // the very work a take priced the job at.
    private static (double Walks, double Work) PricedFeaturesOf(SdfMeshBakeBatch batch, SdfMeshPathBake.BakePrice price) {
        var (walks, work) = (0.0, 0.0);

        foreach (var lattice in batch.Lattices) {
            var latticeWalks = price.Walks(request: in lattice);

            walks += latticeWalks;
            work += (latticeWalks * lattice.Instructions);
        }
        return (walks, work);
    }

    // The job's take, which leaves the jobs in hand.
    private Taken? Forget(object job) {
        lock (m_taken) { return (m_taken.Remove(key: job, value: out var taken) ? taken : null); }
    }
    /// <inheritdoc/>
    /// <remarks>Writes the slot's pass block and point table, binds them with the tables' current World set, and records
    /// the mask dispatch, one workgroup a lattice, then the bake dispatch, one invocation a sample, and the samples'
    /// copy back.</remarks>
    public void Record(object job, in SdfGpuWorkRecording recording) {
        if (job is SdfMeshPathBake.GeometryWork geometry) {
            RecordGeometry(geometry.Packet, in recording);
            return;
        }
        var batch = DispatchOf(job);
        var program = m_tables.BackgroundProgram!;
        var index = recording.Slot;
        var slot = m_slots[index];
        var samples = batch.Samples;
        var sampleBytes = (ulong)batch.OutputBytes;
        var maskWords = program.InstanceMaskWordCount;
        var maskBytes = (((ulong)(SdfWorldPackage.MeshBakeBatch * program.InstanceMaskStorageWordCount)) * sizeof(uint));
        var pointBytes = (((ulong)Math.Max(val1: 1, val2: batch.InputRows)) * PointRowBytes);
        var sampledBytes = (((ulong)batch.SampledWords) * sizeof(uint));
        // Every buffer the batch holds is asked for before anything is recorded or written, so a batch the device has
        // no room for is handed back whole.
        var points = recording.HostBuffer(bytes: pointBytes, part: PointsPart, usage: GpuBufferUsage.Storage);
        var sampled = recording.HostBuffer(bytes: sampledBytes, part: SampledPart, usage: GpuBufferUsage.Storage);
        var masks = recording.DeviceBuffer(bytes: Math.Max(val1: maskBytes, val2: sizeof(uint)), part: MasksPart, usage: GpuBufferUsage.Storage);
        var samplesBuffer = recording.DeviceBuffer(bytes: Math.Max(val1: sampleBytes, val2: sizeof(uint)), part: SamplesPart, usage: GpuBufferUsage.Storage);

        // A split lattice's windows share one instance mask (a function of the lattice's selection and the program's
        // instance count alone, never of its sample window), so a window this slot's mask buffer already holds the
        // mask for, written by an earlier window of the same lattice under the same program, dispatches no mask: the
        // earlier window's fence signaled before this slot was handed out again, so its writes stand.
        var window = job as BakeWindow;
        var masked = ((window is not null) && ReferenceEquals(objA: slot.MaskOwner, objB: window.Owner) && ReferenceEquals(objA: slot.MaskProgram, objB: program) && ReferenceEquals(objA: slot.PassMasks, objB: masks));

        // The pass sets name the buffers they were written with, so a replaced one is written again.
        if (!ReferenceEquals(objA: slot.PassMasks, objB: masks) || !ReferenceEquals(objA: slot.PassSamples, objB: samplesBuffer)) {
            WritePassSets(masks: masks, samples: samplesBuffer, slot: slot);
            slot.PassMasks = masks;
            slot.PassSamples = samplesBuffer;
        }
        foreach (var (row, rows) in batch.PointRuns()) {
            points.Write<Vector4>(data: rows.Span, destinationOffsetBytes: (((ulong)row) * PointRowBytes));
        }
        // The slot keeps the table its last job wrote: a batch of the same snapshots at the same handles rewrites nothing.
        if (!ReferenceEquals(slot.SampledTable, sampled) || !SameSampled(batch, slot)) {
            var previous = ReferenceEquals(slot.SampledTable, sampled) ? slot.SampledWritten : null;
            slot.SampledTable = null;
            var directory = new uint[batch.SampledHandles];
            batch.WriteSampledDirectory(directory);
            if (previous is null || !directory.AsSpan().SequenceEqual(slot.Directory)) {
                if (directory.Length > 0) { sampled.Write<uint>(directory); }
            }
            // A voxel run can stand across different batches if its immutable snapshot and exact address stand.
            var prior = 0;
            var priorOffset = slot.SampledHandles;
            foreach (var (handle, snapshot) in batch.Sampled) {
                var offset = directory[handle];
                while (previous is not null && prior < previous.Length && priorOffset < offset) {
                    priorOffset += previous[prior++].Snapshot.Count;
                }
                if (previous is null || prior >= previous.Length || priorOffset != offset || !ReferenceEquals(previous[prior].Snapshot, snapshot)) {
                    sampled.Write<float>(snapshot.Values, (ulong)offset * sizeof(uint));
                }
            }
            slot.Directory = directory;
            slot.SampledHandles = batch.SampledHandles;
            slot.SampledWritten = batch.Sampled;
            slot.SampledTable = sampled;
        }
        Array.Clear(array: m_block);
        SdfMeshBakeBlock.Write(batch: batch, block: m_block, instanceMaskWordCount: ((uint)maskWords), workCounterDetailRow: 0u, workCounterRow: GpuKernelCounters.DisabledRow);
        slot.Block.Write<byte>(data: m_block);
        var world = m_tables.BackgroundWorldSet(slot.Worlds, points, sampled);

        var recorder = recording.Recorder;
        var commandBuffer = recording.CommandBuffer;
        var values = false;
        var gradients = false;
        var searches = false;

        foreach (var lattice in batch.Lattices) {
            if (lattice.WithGradient) { gradients = true; } else { values = true; }
            searches |= lattice.Searches;
        }

        if (gradients && !masked) {
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: masks.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            Dispatch(groups: (uint)batch.Lattices.Length, kernel: SdfKernel.MeshBakeMask, pass: slot.MaskSet, recording: in recording, world: world);
            recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: masks.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
        }
        recording.Mark();
        recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: samplesBuffer.BufferHandle,
            sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        // The three samplers write disjoint rows' words, each leaving the others' samples alone: the value sampler the
        // lattices that ask no gradient, the gradient sampler every other one's plain samples, and the surface sampler
        // the rows a surface lattice searches. Each is marked when it completes (Kernel), and each waits for the one
        // before it, so its span on the queue is its own work, not the overlap of two.
        var groups = ((uint)samples.CeilingDivide(divisor: 64));
        var dispatched = false;

        foreach (var (kernel, sampling, count) in (ReadOnlySpan<(SdfKernel, bool, uint)>)[(SdfKernel.MeshBake, values, groups), (SdfKernel.MeshBakeGradient, gradients, groups), (SdfKernel.MeshBakeSurface, searches, SurfaceGroups(groups: groups))]) {
            if (sampling) {
                if (dispatched) {
                    recorder.TransitionBuffer(commandBufferHandle: commandBuffer, bufferHandle: samplesBuffer.BufferHandle,
                        sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                        destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
                }
                Dispatch(groups: count, kernel: kernel, pass: slot.BakeSet, recording: in recording, world: world);
                dispatched = true;
            }
            recording.Mark();
        }
        if (gradients) { RecordCapture(batch: batch, groups: groups, masks: masks, program: program, recording: in recording); }
        recording.CopyToReadback(bytes: sampleBytes, source: samplesBuffer);
        // A value-only batch walks the runs directly. Never credit its slot with a mask it did not build.
        slot.MaskOwner = (gradients ? window?.Owner : null);
        slot.MaskProgram = (gradients ? program : null);
        if (gradients && masked) { m_bake.NoteMaskReused(); }
    }
    /// <inheritdoc/>
    /// <remarks>Hands the readback over whole to a job of the bake's own on the engine's pool (<see cref="ReadJob"/>),
    /// its one holder from here: the frame's thread neither reads nor releases it again. The job ranks ahead of every
    /// stage of its bake; its first unit copies the samples out and releases the slot, and its later units decode the
    /// batch, each lattice's answer queued on the pool ahead of the bake's stages; a batch whose samples could not be read
    /// goes back to its groups.</remarks>
    public void Complete(object job, SdfGpuWorkReadback readback) {
        if (job is SdfMeshPathBake.GeometryWork geometry) {
            CompleteGeometry(geometry, readback);
            return;
        }
        var taken = Forget(job: job);
        var dispatch = DispatchOf(job);
        m_bake.NoteFieldRows(dispatch.Samples);

        if (readback.Measured && readback.GpuSeconds is { } seconds) {
            var (walks, work) = PricedFeaturesOf(batch: dispatch, price: (taken?.Price ?? Price));

            if (job is BakeWindow window && dispatch.GpuWork > 0) {
                window.Owner.SecondsPerUnit = seconds / dispatch.GpuWork;
            }
            m_rate.Observe(features: [walks, work], seconds: seconds, units: dispatch.GpuWork);
            KeepRate(now: false);
            m_bake.NoteGpu(seconds: seconds);
            NoteKernels(batch: dispatch, readback: readback);
        }

        var read = new ReadJob(job: job, owner: this, readback: readback, taken: taken);

        lock (m_readsGate) { _ = m_reads.Add(item: read); }
        m_bake.SubmitJob(job: read);
    }
    /// <inheritdoc/>
    /// <remarks>Cancels the readbacks no worker has begun to copy: each releases its slot and hands its batch back to its
    /// groups on the calling thread, so the service's wait for its slots' readbacks waits only for the copies a worker
    /// holds.</remarks>
    public void Stop() {
        ReadJob[] reads;

        lock (m_readsGate) { reads = [.. m_reads]; }
        foreach (var read in reads) { read.CancelUnread(); }
    }

    // The done line's account of the dispatches (the residency's SdfMeshPathBake.DispatchReport): the jobs' work, then the
    // price a row is charged at, the jobs' rate's fit and each kernel's.
    internal string DescribeDispatches() {
        var price = Price;

        return m_tables.GpuWork.Describe() + string.Create(provider: System.Globalization.CultureInfo.InvariantCulture,
            handler: $" price=[gradient:{price.Gradient:0.###},search:{price.Search:0.###},setup:{price.Setup:0.#}] rate=[{m_rate.Describe()}] kernel-rates=[value:{m_kernelRates[0].SecondsPerUnit:G3}s,gradient:{m_kernelRates[1].SecondsPerUnit:G3}s,surface:{m_kernelRates[2].SecondsPerUnit:G3}s]");
    }

    /// <summary>Gets the price the next take charges each kind of sample (<see cref="SdfMeshPathBake.BakePrice"/>): the
    /// prior's walks a row times how much more or less a unit of each kernel's prior-priced work has measured than a
    /// unit of the value kernel's, once both have been measured, and a walk's setup at what a tap costs in instructions
    /// by the jobs' rate (<see cref="SdfGpuWorkRate.Exchange"/>).</summary>
    internal SdfMeshPathBake.BakePrice Price {
        get {
            var prior = SdfMeshPathBake.BakePrice.Prior;
            var value = m_kernelRates[0];
            var setup = m_rate.Exchange(feature: 0);

            if (!value.Measured) { return (prior with { Setup = setup }); }
            var unit = value.SecondsPerUnit;

            double Of(SdfGpuWorkRate rate, double walks) => (rate.Measured ? (walks * Math.Clamp(value: (rate.SecondsPerUnit / unit), min: LeastPriceRatio, max: MostPriceRatio)) : walks);

            return new(Gradient: Of(rate: m_kernelRates[1], walks: prior.Gradient), Search: Of(rate: m_kernelRates[2], walks: prior.Search), Setup: setup);
        }
    }

    // Starts the jobs' rate from the model an earlier run kept, once a take finds the bake's kernel known.
    private void WarmRate() {
        if ((Volatile.Read(location: ref m_rateWarmed) != 0) || !(m_bake.Identity is { HasParts: true } identity) || (m_bake.Library.Disk is not { } disk)) { return; }
        if (Interlocked.Exchange(location1: ref m_rateWarmed, value: 1) != 0) { return; }
        WarmRateFrom(disk: disk, identity: identity);
    }
    // The read's closure lives in its own frame, so the take that finds the rate warmed already allocates none: a lambda
    // over WarmRate's locals would make its closure at WarmRate's entry, on every take.
    private void WarmRateFrom(SdfMeshStore disk, SdfMeshBakeIdentity identity) =>
        disk.OnWriter(work: () => {
            if (disk.ReadModel(identity: identity.BakeKernel, key: RateModelKey) is { } model) { _ = m_rate.TryWarm(source: model); }
        });
    // Keeps the jobs' rate every KeptEvery measurements, or now.
    private void KeepRate(bool now) {
        if (!now && ((Interlocked.Increment(location: ref m_sinceKept) % KeptEvery) != 0)) { return; }
        if (!(m_bake.Identity is { HasParts: true } identity) || (m_bake.Library.Disk is not { } disk)) { return; }

        var model = m_rate.Persist();

        if (model.Length > 0) { disk.KeepModel(identity: identity.BakeKernel, key: RateModelKey, model: model); }
    }

    // Counts a measured job's parts (SdfMeshBakeReport.Kernel): each kernel's rows and their prior-priced work, a walk
    // of the field's instructions times the kernel's prior walks a row, and each part's span of the job's timestamps
    // (Record marks each), which also teaches each kernel's rate.
    private void NoteKernels(SdfMeshBakeBatch batch, SdfGpuWorkReadback readback) {
        const int Kernels = 5;
        var prior = SdfMeshPathBake.BakePrice.Prior;
        Span<long> rows = stackalloc long[Kernels];
        Span<long> work = stackalloc long[Kernels];
        Span<double> seconds = stackalloc double[Kernels];

        foreach (var lattice in batch.Lattices) {
            var walk = (SdfMeshPathBake.SampleSetupWork + lattice.Instructions);

            if (!lattice.WithGradient) {
                rows[(int)SdfMeshBakeReport.Kernel.Value] += lattice.Samples;
                work[(int)SdfMeshBakeReport.Kernel.Value] += ((long)walk * lattice.Samples);
                continue;
            }

            var searched = lattice.SearchedRows;

            rows[(int)SdfMeshBakeReport.Kernel.Mask] = batch.Lattices.Length;
            rows[(int)SdfMeshBakeReport.Kernel.Gradient] += (lattice.Samples - searched);
            work[(int)SdfMeshBakeReport.Kernel.Gradient] += (long)(walk * prior.Gradient * (lattice.Samples - searched));
            rows[(int)SdfMeshBakeReport.Kernel.Surface] += searched;
            work[(int)SdfMeshBakeReport.Kernel.Surface] += (long)(walk * prior.Search * searched);
        }
        if (readback.SpanCount == Kernels) {
            for (var kernel = 0; (kernel < Kernels); kernel++) { seconds[kernel] = readback.SpanSeconds(span: kernel); }
            for (var kernel = (int)SdfMeshBakeReport.Kernel.Value; (kernel <= (int)SdfMeshBakeReport.Kernel.Surface); kernel++) {
                // A kernel's rate prices its rows at the device's throughput, so it learns only from a span wide enough to
                // fill the device: a narrower one takes its heaviest row's walk whatever its rows, and taught as throughput
                // it priced a searched row past its time, which held the surface lattices' windows at the least rows and
                // kept them latency-bound (a window of 1,024 searched rows priced 355 ms ran 1.4 ms on the RTX 4070).
                if (rows[kernel] < ThroughputRows) { continue; }
                m_kernelRates[kernel - (int)SdfMeshBakeReport.Kernel.Value].Observe(units: work[kernel], seconds: seconds[kernel]);
            }
        }
        m_bake.NoteKernels(rows: rows, seconds: seconds, work: work);
    }

    // The surface kernel's searches in a job's answers, from each searched row's flags (SdfEdgeRoot.WalkUnit): the rows,
    // their walks and the most a row took, and the walks the kernel's threads stood for with each workgroup taking its
    // rows as threads free (SdfEdgeRoot.GroupRows) and with each thread searching one row to the end. A plain row's flags
    // carry no walks.
    private struct SearchTally {
        public long Searched;
        public long Walks;
        public long Longest;
        public long Pulled;
        public long Unpulled;
        private long m_group;
        private long m_groupWalks;
        private long m_groupLongest;
        private long m_wave;
        private long m_waveLongest;

        public SearchTally() {
            m_group = -1L;
            m_wave = -1L;
        }

        // Adds a lattice's answers: a row's flags are the last of its answer's words, after the value plane; `first` is
        // the lattice's first sample among its dispatch's, which places its rows in the kernel's workgroups.
        public void Add(ReadOnlySpan<float> answers, int rows, long first) {
            for (var row = 0; (row < rows); row++) {
                var walks = (((int)answers[((row * (int)SdfEdgeRoot.AnswerWords) + ((int)SdfEdgeRoot.AnswerWords - 1))]) / (int)SdfEdgeRoot.WalkUnit);

                if (walks <= 0) { continue; }
                var index = (first + row);

                if ((index / SdfEdgeRoot.GroupRows) != m_group) {
                    CloseGroup();
                    m_group = (index / SdfEdgeRoot.GroupRows);
                }
                if ((index / 64L) != m_wave) {
                    Unpulled += (64L * m_waveLongest);
                    m_waveLongest = 0L;
                    m_wave = (index / 64L);
                }
                m_groupWalks += walks;
                m_groupLongest = Math.Max(val1: m_groupLongest, val2: walks);
                m_waveLongest = Math.Max(val1: m_waveLongest, val2: walks);
                Searched++;
                Walks += walks;
                Longest = Math.Max(val1: Longest, val2: walks);
            }
        }
        public void Finish(SdfMeshPathBake bake) {
            CloseGroup();
            Unpulled += (64L * m_waveLongest);
            m_waveLongest = 0L;
            bake.NoteSearches(longest: Longest, pulled: Pulled, searched: Searched, unpulled: Unpulled, walks: Walks);
        }
        private void CloseGroup() {
            Pulled += (64L * Math.Max(val1: m_groupWalks.CeilingDivide(divisor: 64L), val2: m_groupLongest));
            m_groupWalks = 0L;
            m_groupLongest = 0L;
        }
    }
    // Tallies a whole batch's searches from its samples, the lattices' outputs back to back.
    private void TallySearches(SdfMeshBakeBatch batch, ReadOnlySpan<byte> samples) {
        var tally = new SearchTally();
        var offset = 0;
        var first = 0L;

        foreach (var lattice in batch.Lattices) {
            if (lattice.Searches) {
                var answers = MemoryMarshal.Cast<byte, float>(samples.Slice(start: (offset + (lattice.Samples * sizeof(uint))), length: (lattice.Samples * (int)SdfEdgeRoot.AnswerWords * sizeof(float))));

                tally.Add(answers: answers, first: first, rows: lattice.Samples);
            }
            offset += lattice.OutputBytes;
            first += lattice.Samples;
        }
        tally.Finish(bake: m_bake);
    }
    // Tallies one window's searches from its rows' answers, its dispatch's only lattice.
    private static void TallySearches(SdfMeshPathBake bake, ReadOnlySpan<float> answers, int rows) {
        var tally = new SearchTally();

        tally.Add(answers: answers, first: 0L, rows: rows);
        tally.Finish(bake: bake);
    }

    // The surface kernel's workgroups over the samples the other kernels' 64-invocation workgroups cover: each takes
    // SdfEdgeRoot.GroupRows rows (passes/sdf-mesh-bake-stage.hlsli).
    internal static uint SurfaceGroups(uint groups) => ((uint)((groups * 64UL).CeilingDivide(divisor: (ulong)SdfEdgeRoot.GroupRows)));

    // The readbacks handed to the pool and not yet ended (ReadJob), which a stop cancels where no worker has begun them.
    private readonly Lock m_readsGate = new();
    private readonly HashSet<ReadJob> m_reads = new(comparer: ReferenceEqualityComparer.Instance);

    // Copies a completed job's samples out of its slot and releases the slot, on the read's worker: a whole batch's into
    // storage inside the bake's readback window, which it returns for the batch's answers; a window's into its lattice's
    // storage, which answers the lattice once its last window has (Sampling.Answer), returning null. A batch whose samples
    // could not be read goes back to its groups, returning null.
    private SdfMeshPathBake.AnsweredSamples? ReadOff(object job, SdfGpuWorkReadback readback, Taken? taken) {
        // The job's price and its timestamps as the service holds them (SdfGpuWorkReadback), off the recording thread,
        // since the line walks the job's fields for their operations. The take names its program without a claim, and a
        // program a reload replaced may be freed by now, so the line takes one, and is not written once it is gone.
        if ((taken is { } note) && note.Field.TryAcquire()) {
            try {
                SdfMeshBakeReport.Job(batch: DispatchOf(job), estimate: readback.EstimatedSeconds, gpu: (readback.Measured ? readback.GpuSeconds : null), pricedFromPrior: note.PricedFromPrior, program: note.Field, residencyId: m_bake.ResidencyId);
            } finally {
                note.Field.Release();
            }
        }

        var batch = DispatchOf(job);
        var window = job as BakeWindow;
        // Whether a window's settling is still this reader's: Answer settles it from the moment it is called.
        var unsettled = (window is not null);
        SdfMeshPathBake.AnsweredSamples? samples = null;

        try {
            // The copy is native storage from the bake's allocator inside the readback reservation the batch's take
            // granted it (SdfMeshPathBake.ReadbackBytes), so it never waits for room; its answers read it in place.
            try {
                if (TakeCapture(batch: batch) is { } capture) {
                    using (capture) {
                        var device = new byte[readback.Length];
                        readback.Read(destination: device);
                        FinishCapture(batch: batch, capture: capture, samples: device);
                    }
                }
                if (window is null) {
                    samples = m_bake.CopySamples(batch: batch, fill: static (destination, source) => source.Read(destination: destination), length: readback.Length, state: readback);
                    TallySearches(batch: batch, samples: samples.Storage.GetSpan());
                } else {
                    unsettled = false;
                    window.Owner.Answer(m_bake, window, readback);
                }
            } catch {
                if (unsettled) { window!.Owner.Fail(m_bake); }
                throw;
            } finally {
                // A window answered part of its lattice: what is left of it is this client's work outside a frame, so the
                // service, which may have rested with every window taken, is woken to take it (SdfGpuWork's quiescence
                // invariant).
                if (window is not null) { m_tables.GpuWork.Wake(); }
                readback.Release();
            }
            return samples;
        } catch (Exception exception) {
            samples?.Release();
            if (window is null) { m_bake.Abandon(batch: batch, sampled: true); }
            SdfMeshBakeReport.WorkFailed(exception: exception);
            return null;
        }
    }
    // Hands back a job whose readback the pool discarded before a worker copied it: its slot is released and its batch
    // (or window) goes back to its groups unanswered, its samples counted discarded.
    private void DropUnread(object job, SdfGpuWorkReadback readback) {
        var batch = DispatchOf(job);

        try {
            AbandonCapture(batch: batch);
            if (job is BakeWindow window) {
                window.Owner.Fail(m_bake);
                m_tables.GpuWork.Wake();
            } else {
                m_bake.Abandon(batch: batch, sampled: true);
            }
        } finally {
            readback.Release();
        }
    }
    private void EndRead(ReadJob read) {
        lock (m_readsGate) { _ = m_reads.Remove(item: read); }
    }

    // A completed job's readback on its way off its slot, a job of the bake's owner on the engine's pool: from the frame's
    // completion (Complete) it is the readback's one holder, the hand-over the transfer of the whole value. It ranks ahead
    // of every stage of its bake (SdfMeshPathBake's JobOrder), so a slot frees within a unit of a worker coming free, while
    // the bake's workers contour. Its first unit copies the samples out of the slot and releases it (ReadOff); its later
    // units answer a whole batch's lattices, as many as the unit's bound allows (SdfMeshPathBake.CompleteFrom). A read the
    // pool discards (the bake retired, the client stopped, the host settling the pool) releases the slot if it holds it
    // still and hands back what it has not answered.
    private sealed class ReadJob(SdfMeshBakeGpuWork owner, object job, SdfGpuWorkReadback readback, Taken? taken) : SdfMeshPathBake.BakeJob(kind: SdfMeshPathBake.BakeJob.Kind.Readback) {
        // Whether a worker has begun the copy, after which the readback is released whatever becomes of the job.
        private int m_read;
        private SdfMeshPathBake.AnsweredSamples? m_samples;
        private int m_next;

        // Cancels the read while no worker has begun it (SdfMeshBakeGpuWork.Stop); one begun runs on.
        public void CancelUnread() {
            if (Volatile.Read(location: ref m_read) == 0) { Cancel(); }
        }

        protected override JobStep Run(JobUnit unit) {
            var batch = DispatchOf(job);

            try {
                if (Interlocked.Exchange(location1: ref m_read, value: 1) == 0) {
                    m_samples = owner.ReadOff(job: job, readback: readback, taken: taken);
                    if (m_samples is null) { return End(); }
                }
                try {
                    m_next = owner.m_bake.CompleteFrom(batch: batch, first: m_next, samples: m_samples!, started: unit.Started);
                } catch (Exception exception) {
                    m_next = batch.Lattices.Length;
                    owner.m_bake.Abandon(batch: batch, sampled: true);
                    SdfMeshBakeReport.WorkFailed(exception: exception);
                }
                return ((m_next < batch.Lattices.Length) ? JobStep.Continue : End());
            } finally {
                // The copy and the answers freed their workspace into this worker's own heap, which only it gives back.
                owner.m_bake.HostAccount.ReturnThreadMemory();
            }
        }
        protected override void Drop() {
            try {
                if (Volatile.Read(location: ref m_read) == 0) {
                    owner.DropUnread(job: job, readback: readback);
                } else if (m_samples is { } samples) {
                    m_samples = null;
                    try {
                        owner.m_bake.Abandon(batch: DispatchOf(job), sampled: true);
                    } finally {
                        samples.Release();
                    }
                }
            } finally {
                owner.EndRead(read: this);
            }
        }

        private JobStep End() {
            m_samples?.Release();
            m_samples = null;
            owner.EndRead(read: this);
            return JobStep.Done;
        }
    }
    /// <inheritdoc/>
    public void Abandon(object job) {
        if (job is SdfMeshPathBake.GeometryWork geometry) {
            geometry.Drop();
            return;
        }
        _ = Forget(job: job);
        var batch = DispatchOf(job);
        AbandonCapture(batch: batch);
        if (job is BakeWindow window) { window.Owner.Return(m_bake, window); }
        else { m_bake.Abandon(batch: batch); }
    }
    /// <inheritdoc/>
    public GpuQueueCategory Category => GpuQueueCategory.Bake;
    /// <inheritdoc/>
    /// <remarks>The bake's boot arrival, edit or reload, until its groups land (<see cref="SdfMeshPathBake.Awaited"/>).</remarks>
    public bool Awaited => m_bake.Awaited;

    /// <inheritdoc/>
    /// <remarks>Names the samples each of the batch's kernels takes (its value, gradient and searched rows, as
    /// <see cref="Record"/> dispatches them), its lattices and the most instructions a lattice's field walks, so a job a
    /// stalled wait names (<see cref="SdfGpuWork"/>'s witness) is told apart by kernel and field size.</remarks>
    public string Describe(object job) {
        if (job is SdfMeshPathBake.GeometryWork geometry) {
            return $"bake-geometry kind={geometry.Packet.Kind} rows={geometry.Packet.Rows}";
        }
        var batch = DispatchOf(job);
        var (values, gradients, searched, instructions) = (0, 0, 0, 0);

        foreach (var lattice in batch.Lattices) {
            if (lattice.WithGradient) { gradients += lattice.Samples; } else { values += lattice.Samples; }
            if (lattice.Searches) { searched += lattice.SearchedRows; }
            instructions = Math.Max(val1: instructions, val2: lattice.Instructions);
        }
        return FormattableString.Invariant($"bake-batch samples={batch.Samples} field-work={batch.GpuWork} input-rows={batch.InputRows} lattices={batch.Lattices.Length} value-samples={values} gradient-samples={gradients} searched-rows={searched} most-instructions={instructions}");
    }

    /// <inheritdoc/>
    /// <remarks>Each slot's pass block and the frame block (host-visible) and the counters (device-local).</remarks>
    public GpuMemoryBytes OwnedBytes {
        get {
            var host = m_frameBlock.SizeBytes;

            foreach (var slot in m_slots) { host += slot.Block.SizeBytes; }
            return new GpuMemoryBytes(DeviceLocal: m_counters.SizeBytes, HostVisible: host);
        }
    }

    /// <inheritdoc/>
    /// <remarks>The service disposes its clients once no job of theirs is in flight.</remarks>
    public void Dispose() {
        if (m_disposed) { return; }
        m_disposed = true;
        KeepRate(now: true);
        m_owedSampling?.Dispose(m_bake);
        m_backgroundSampling?.Dispose(m_bake);
        foreach (var slot in m_slots) { slot.Block.Dispose(); }
        m_counters.Dispose();
        m_frameBlock.Dispose();
        m_gpu.Bindings.DestroyPool(poolHandle: m_pool);
    }

    // Whether a slot's sampled table holds a batch's snapshots at its handles, by snapshot object.
    private static bool SameSampled(SdfMeshBakeBatch batch, SlotResources slot) {
        var written = slot.SampledWritten;

        if ((written is null) || (slot.SampledHandles != batch.SampledHandles) || (written.Length != batch.Sampled.Length)) { return false; }
        for (var index = 0; (index < written.Length); index++) {
            if ((written[index].Handle != batch.Sampled[index].Handle) || !ReferenceEquals(objA: written[index].Snapshot, objB: batch.Sampled[index].Snapshot)) { return false; }
        }
        return true;
    }
    // Records one kernel's dispatch over its groups; the recorder names it as a step of the job by its kernel
    // (GpuRecorderSteps.DebugScope), so a queue that stalls inside the job names the kernel it stands at.
    private void Dispatch(in SdfGpuWorkRecording recording, SdfKernel kernel, nint pass, nint world, uint groups) {
        Bind(commandBuffer: recording.CommandBuffer, pass: pass, pipeline: m_tables.Pipeline(kernel: kernel), recorder: recording.Recorder, world: world);
        // The value kernel splits each range of 64 samples between two independent 32-lane groups.
        var rows = ((kernel == SdfKernel.MeshBake) ? 2u : 1u);
        recording.Recorder.Dispatch(commandBufferHandle: recording.CommandBuffer, groupCountX: groups, groupCountY: rows, groupCountZ: 1);
    }
    // Binds a kernel and its three groups: the client's frame set, the job's pass set and its World set.
    private void Bind(IGpuRecorder recorder, nint commandBuffer, IGpuComputePipeline pipeline, nint pass, nint world) {
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: m_frameSet, group: ((uint)ShaderInterfaceGroup.Frame), pipelineLayoutHandle: pipeline.LayoutHandle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: world, group: ((uint)ShaderInterfaceGroup.World), pipelineLayoutHandle: pipeline.LayoutHandle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: commandBuffer, descriptorSetHandle: pass, group: ((uint)ShaderInterfaceGroup.Pass), pipelineLayoutHandle: pipeline.LayoutHandle);
    }
    // Writes a slot's two pass sets: the mask's writes the instance masks, the bake's reads them and writes the samples,
    // and each binds the tables' unused-member buffer at what it does not touch, as the kernels' declarations require.
    private void WritePassSets(SlotResources slot, IGpuBuffer masks, IGpuBuffer samples) {
        var layout = SdfWorldInterfaces.MeshBakeLayout;
        var unused = m_tables.DummyBuffer;

        foreach (var set in ((ReadOnlySpan<nint>)[slot.MaskSet, slot.BakeSet])) {
            m_gpu.Bindings.WriteConstantBuffer(arrayElement: 0, binding: 0, bufferHandle: slot.Block.BufferHandle, bufferSize: slot.Block.SizeBytes, descriptorSetHandle: set);
            m_tables.WriteInterfaceBuffer(buffer: m_counters, layout: layout, member: ShaderWorkCounters.Buffer, set: set);
        }
        m_tables.WriteInterfaceBuffer(buffer: masks, layout: layout, member: SdfWorldPackage.InstanceMasksWritten, set: slot.MaskSet);
        m_tables.WriteInterfaceBuffer(buffer: unused, layout: layout, member: SdfWorldPackage.InstanceMasks, set: slot.MaskSet);
        m_tables.WriteInterfaceBuffer(buffer: unused, layout: layout, member: SdfWorldPackage.MeshBakeSamplesWritten, set: slot.MaskSet);
        m_tables.WriteInterfaceBuffer(buffer: masks, layout: layout, member: SdfWorldPackage.InstanceMasks, set: slot.BakeSet);
        m_tables.WriteInterfaceBuffer(buffer: unused, layout: layout, member: SdfWorldPackage.InstanceMasksWritten, set: slot.BakeSet);
        m_tables.WriteInterfaceBuffer(buffer: samples, layout: layout, member: SdfWorldPackage.MeshBakeSamplesWritten, set: slot.BakeSet);
    }
    private static GpuObjectName Name(string part, int index = GpuObjectName.NoIndex) =>
        new(index: index, owner: SdfWorldTables.ObjectOwner, part: $"mesh-bake {part}");

    // One slot's own resources: its pass block, its two pass sets and World set, the buffers its pass sets name, and
    // the sampled table it last wrote with what it wrote. The buffers are the service's, kept here only to tell a
    // replaced one by its object.
    private sealed class SlotResources(IGpuStorageBuffer Block, nint MaskSet, nint BakeSet, SdfWorldTables.BackgroundBindings[] Worlds) {
        public IGpuStorageBuffer Block { get; } = Block;
        public nint MaskSet { get; } = MaskSet;
        public nint BakeSet { get; } = BakeSet;
        public SdfWorldTables.BackgroundBindings[] Worlds { get; } = Worlds;

        public uint[] Directory { get; set; } = [];
        public IGpuBuffer? PassMasks { get; set; }
        // The split lattice and program whose instance mask the slot's mask buffer holds, from its last job (Record):
        // none after a whole batch, whose masks are its own lattices'.
        public object? MaskOwner { get; set; }
        public Puck.SignedDistance.SdfProgram? MaskProgram { get; set; }
        public IGpuBuffer? PassSamples { get; set; }
        public IGpuBuffer? SampledTable { get; set; }
        // The batch snapshots and handle count the sampled table was last written with.
        public (int Handle, Puck.SignedDistance.SdfSampledSnapshot Snapshot)[]? SampledWritten { get; set; }
        public int SampledHandles { get; set; }
    }
}
