using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Bottom = Puck.SdfVm.SdfMeshTraceBottoms.Bottom;
using BottomState = Puck.SdfVm.SdfMeshTraceBottoms.State;

namespace Puck.SdfVm;

// The probe scene's acceleration structures, on a device created with ray queries whose pipeline set holds the probe
// kernels' ray-query variants (SdfKernelSet.RaysOf): one bottom level a geometry of the published scene, built from the
// mesh region's words in place and compacted, and claimed from the device's table (SdfMeshTraceBottoms), so the residencies
// of one world, whose scenes hold the same geometries, build each bottom once; then one top level over the scene's draws,
// the client's own, each draw an instance whose
// index is its record's in the uploaded scene. A query whose kernel traces takes the variant once the top level stands for
// the published scene; until then, and wherever the frame's lever leaves ray queries off, it takes the software walk.
//
// Invariant: a structure is disposed only once no job that could read it can still run. Every job is given a serial as
// TryTake admits it and keeps it in m_flying until it is answered or handed back, so every serial below the oldest flying
// one has landed: that is the client's completion point, the shape GpuRetirementQueue releases by. A structure leaves
// service only through Retire, which holds it until the last serial admitted so far has landed, and DrainRetired releases
// it then. A job admitted before Retire may hold the structure (its query's Top, its build's inputs); one admitted after
// cannot, since Retire runs under the gate after the structure stopped being published. A shared bottom leaves the
// client's service the same way, as its claim (RetireClaim), and the table disposes the structure with the last claim any
// client gives back. Nothing else disposes a structure while the client lives: Top exposes none, and Dispose, which frees
// the rest and gives back its claims, runs after the service drained.
internal sealed partial class SdfMeshProbeGpuWork {
    private readonly IGpuAccelerationStructures? m_structures;
    private readonly nint m_raysPool;
    private readonly Dictionary<SdfMeshIrradianceScene.Geometry, Bottom> m_bottoms = new(ReferenceEqualityComparer.Instance);
    // TryTakeStructures' scratch: the bottoms one pass has already taken into its build or compaction, and the builds and
    // compactions it takes, which a job copies out.
    private readonly HashSet<Bottom> m_takenBottoms = new(ReferenceEqualityComparer.Instance);
    private readonly List<(Bottom Bottom, SdfMesh Mesh)> m_takenBuilds = [];
    private readonly List<Bottom> m_takenCompactions = [];
    // What leaves service once every job admitted before it has landed: the structures the client alone made (a top, a
    // compaction's uncompacted build, a handed-back job's outputs) and its claims on the device's shared bottoms.
    private readonly GpuRetirementQueue<IDisposable> m_retired = new();
    private readonly SdfMeshTraceBottoms m_shared;
    private readonly List<long> m_flying = [];
    // Seconds a structure job takes a unit, by its kind (StructureKind): a triangle of a bottom's build or of its
    // compaction's copy, or an instance of a top's build. Each kind is measured apart, since a compaction copies a
    // built structure while a build sorts its triangles, and one rate over both sizes neither.
    // Each rate rises at once and its first measurement replaces its prior, so a prior prices the first job alone: it is
    // set past what the slowest device measured (a bottom's triangle 380 ns on the RTX 2060, whose first build of 743 559
    // triangles ran 283 ms against 14.9 estimated at 20 ns), so that job is cut short rather than holding the queue.
    private readonly SdfGpuWorkRate[] m_structureRates = [new(priorSecondsPerUnit: 4e-7), new(priorSecondsPerUnit: 1e-7), new(priorSecondsPerUnit: 2e-7)];
    private long m_nextSerial = 1;
    private Top? m_top;
    private bool m_structureInFlight;
    // A structure job the service handed back (no room, a failed recording) waits this long before the next is offered,
    // doubling to MostStructureBackoff while they keep coming back, so the software walk's queries are taken meanwhile.
    // A finished structure job or a new published scene clears it.
    private static readonly TimeSpan LeastStructureBackoff = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MostStructureBackoff = TimeSpan.FromSeconds(8);
    private TimeSpan m_structureBackoff;
    private long m_structureRetryAt;
    private SdfMeshIrradianceScene? m_structureBackoffScene;
    private long m_structureBytes;
    private long m_topsBuilt;

    /// <summary>Returns the descriptors the client's ray-query pool holds on a device that runs the variants: a trace
    /// set and a relight set a slot, the whole of each ray-query interface's groups.</summary>
    internal static GpuDescriptorPoolSizes RaysPoolSizes {
        get {
            var sizes = GpuDescriptorPoolSizes.ForGroups(SdfWorldInterfaces.ProbeTraceRaysLayout.PipelineLayout(GpuShaderStage.Compute).Groups) + GpuDescriptorPoolSizes.ForGroups(SdfWorldInterfaces.ProbeRelightRaysLayout.PipelineLayout(GpuShaderStage.Compute).Groups);
            var total = sizes;

            for (var slot = 1; (slot < SdfGpuWork.SlotCount); slot++) { total += sizes; }

            return total;
        }
    }

    /// <summary>Returns whether a device runs the probe kernels' ray-query variants and has acceleration structures: the
    /// one predicate the client creates its ray-query pool and sets by, and the tables' admission counts that pool by
    /// (<see cref="SdfWorldTables.DescriptorPoolsOf"/>).</summary>
    /// <param name="device">The device.</param>
    /// <returns><see langword="true"/> when the device runs every variant the client dispatches.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="device"/> is <see langword="null"/>.</exception>
    internal static bool RunsRays(IGpuDeviceContext device) {
        ArgumentNullException.ThrowIfNull(argument: device);

        return ((device.Services.AccelerationStructures is not null) &&
            SdfWorldPipelines.Runs(device: device, kernel: SdfKernel.ProbeTraceRays) && SdfWorldPipelines.Runs(device: device, kernel: SdfKernel.ProbeRelightRays) &&
            SdfWorldPipelines.Runs(device: device, kernel: SdfKernel.ProbeCameraSampleRays));
    }
    // The device's structures when it runs every ray-query variant the client dispatches, or null. The pipeline set leases
    // exactly the variants the device runs (SdfWorldPipelines.Acquire), so this agrees with RunsRays.
    private static IGpuAccelerationStructures? StructuresOf(SdfWorldTables tables) =>
        RunsRays(device: tables.Device) ? tables.Gpu.AccelerationStructures : null;
    // The top level a query whose kernel traces takes: the published one when it stands for the published scene, the
    // frame's lever leaves ray queries on and the variant's pipeline is built; null takes the software walk. Under the
    // gate, as TryTake admits the query.
    private Top? TopFor(Job query) {
        var kernel = KernelOf(query: query);

        return ((m_structures is not null) && m_volume.RayQueries && (m_top is { } top) && SdfMeshIrradianceScene.SameGpuContent(first: top.Scene, second: m_scene) &&
            (SdfKernelSet.RaysOf(kernel: kernel) is var rays) && (rays != kernel) && m_tables.Pipelines.IsBuilt(kernel: rays))
            ? top
            : null;
    }
    private static SdfKernel KernelOf(Job query) => KernelOf(kind: KindOf(query: query));
    private static SdfKernel KernelOf(JobKind kind) => kind switch {
        JobKind.CameraSample => SdfKernel.ProbeCameraSample,
        JobKind.Select => SdfKernel.ProbeSelect,
        JobKind.Relight => SdfKernel.ProbeRelight,
        _ => SdfKernel.ProbeTrace,
    };
    // Whether a query taken now would find a top level for the published scene with ray queries on: TopFor's answer short
    // of the variant's own pipeline. Under the gate.
    private bool RaysStandLocked =>
        ((m_structures is not null) && m_volume.RayQueries && (m_top is { } top) && SdfMeshIrradianceScene.SameGpuContent(first: top.Scene, second: m_scene));
    // The measured rate of a kind's jobs on one path, the ray-query variant's or the software walk's; a kind with no ray
    // variant (a selection) has the walk's alone.
    private SdfGpuWorkRate RateOf(JobKind kind, bool rays) =>
        m_rates[((int)kind * 2) + ((rays && (SdfKernelSet.RaysOf(kernel: KernelOf(kind: kind)) != KernelOf(kind: kind))) ? 1 : 0)];
    // The rate the coordinator cuts a kind's jobs by: the path the latest take found standing (m_raysStand).
    private SdfGpuWorkRate CutRateOf(JobKind kind) => RateOf(kind: kind, rays: m_raysStand);

    // Admits a job under the gate: its serial joins the flying set, so nothing it may read is disposed before its answer.
    private long Admit() {
        var serial = m_nextSerial++;

        m_flying.Add(item: serial);

        return serial;
    }
    // Ends a job's flight, then disposes what no flying job can still read. Under the gate.
    private void Land(long serial) {
        if (serial != 0L) { _ = m_flying.Remove(item: serial); }
        DrainRetired();
    }
    // Takes a structure out of service: it is disposed once every job admitted before now has landed. Under the gate.
    private void Retire(IGpuAccelerationStructure? structure) {
        if (structure is null) { return; }
        m_retired.Retire(after: (ulong)(m_nextSerial - 1L), item: structure);
    }
    // Stops naming a shared bottom: the claim goes back once every job admitted before now has landed, and the bottom's
    // structure goes with the last claim any client holds. Under the gate.
    private void RetireClaim(Bottom bottom) => m_retired.Retire(after: (ulong)(m_nextSerial - 1L), item: new Claim(bottoms: m_shared, bottom: bottom));
    // A claim on a shared bottom, given back when disposed.
    private sealed class Claim(SdfMeshTraceBottoms bottoms, Bottom bottom) : IDisposable {
        public void Dispose() => bottoms.Release(bottom: bottom)?.Dispose();
    }
    // Releases what every job admitted before its retirement has landed past: every serial below the oldest flying one,
    // or every serial admitted when none flies. Under the gate.
    private void DrainRetired() {
        var oldest = m_nextSerial;

        foreach (var serial in m_flying) { oldest = Math.Min(val1: oldest, val2: serial); }
        m_retired.Release(completed: (ulong)(oldest - 1L), release: m_releaseStructure ??= ReleaseStructure);
    }
    private Action<IDisposable>? m_releaseStructure;
    private void ReleaseStructure(IDisposable item) {
        if (item is IGpuAccelerationStructure { Level: GpuAccelerationStructureLevel.Top } top) { m_structureBytes -= (long)top.SizeBytes; }
        item.Dispose();
    }
    // Creates a structure. m_structureBytes counts the client's top levels alone: a bottom belongs to the device's shared
    // table, which any claimant may be the last to let go of.
    private IGpuAccelerationStructure CreateStructure(GpuAccelerationStructureLevel level, ulong bytes, string part) {
        var structure = m_structures!.Create(level: level, name: StructureName(part: part), sizeBytes: bytes);

        if (level == GpuAccelerationStructureLevel.Top) { m_structureBytes += (long)structure.SizeBytes; }

        return structure;
    }

    // Takes the next structure job the published scene owes, one at a time: the compaction of the bottoms built so far,
    // else the bottoms its geometries lack, each cut to the allowance by its kind's measured rate (a bottom is never
    // split, so one costlier than the allowance goes alone); then the top level over its draws. While work is queued a job past what is left of the
    // allowance waits, decided before any bottom changes state. Under the gate.
    private bool TryTakeStructures(SdfWorldTables tables, SdfGpuWorkAllowance allowance, [NotNullWhen(true)] out object? job, out double estimatedSeconds) {
        job = null;
        estimatedSeconds = 0;
        if (m_structures is null) { return false; }
        ReleaseStaleStructures();
        // A structure job passes the same scene door as a trace (KeepsGpuScene): no structure is built for a scene the
        // volume has replaced.
        if (m_structureInFlight || !m_volume.RayQueries || (m_scene is not { } scene) ||
            ((m_top is { } top) && SdfMeshIrradianceScene.SameGpuContent(first: top.Scene, second: scene)) || !m_volume.KeepsGpuScene(scene: scene)) { return false; }
        if ((m_structureBackoff != TimeSpan.Zero) && SdfMeshIrradianceScene.SameGpuContent(first: m_structureBackoffScene, second: scene) &&
            (Stopwatch.GetTimestamp() < m_structureRetryAt)) { return false; }

        var count = scene.GpuInstanceCount;

        if (count > (int)GpuAccelerationStructureInstance.MaxIndex) { return false; }

        var build = m_takenBuilds;
        var compact = m_takenCompactions;

        build.Clear();
        compact.Clear();
        var buildRate = m_structureRates[(int)StructureKind.Bottoms];
        var compactRate = m_structureRates[(int)StructureKind.Compaction];
        var topRate = m_structureRates[(int)StructureKind.Top];
        var most = allowance.UnitsWithin(most: long.MaxValue, rate: buildRate);
        var mostCompacted = allowance.UnitsWithin(most: long.MaxValue, rate: compactRate);
        var units = 0L;
        var compacted = 0L;
        // The first bottom held back while work is queued, whose build or compaction the next take waits for room for.
        var held = 0L;
        var heldCompaction = 0L;
        var ready = true;

        // The bottoms' states are the device's, shared with every client whose scene holds the same geometry: they are
        // chosen and marked under the shared gate, so no two clients take one bottom, and a bottom another client builds
        // or compacts is waited for, not taken.
        lock (m_shared.Gate) {
            // Many instances share one geometry's bottom: each bottom is taken once, whichever instance names it first.
            m_takenBottoms.Clear();
            for (var index = 0; (index < count); index++) {
                var (geometry, mesh, _) = scene.GpuInstance(index: index);

                if (geometry.Count == 0) { continue; }
                if (!m_bottoms.TryGetValue(key: geometry, value: out var bottom)) {
                    bottom = m_shared.Claim(geometry: geometry);
                    m_bottoms.Add(key: geometry, value: bottom);
                }
                if (bottom.State == BottomState.Ready) { continue; }
                ready = false;
                if (bottom.State == BottomState.Wanted) {
                    if (((build.Count != 0) || allowance.Queued) && ((units + geometry.Count) > most)) {
                        if ((build.Count == 0) && (held == 0L)) { held = geometry.Count; }
                        continue;
                    }
                    if (!m_takenBottoms.Add(item: bottom)) { continue; }
                    build.Add(item: (bottom, mesh));
                    units += geometry.Count;
                } else if ((bottom.State == BottomState.Built) && !m_takenBottoms.Contains(item: bottom)) {
                    if (((compact.Count != 0) || allowance.Queued) && ((compacted + geometry.Count) > mostCompacted)) {
                        if ((compact.Count == 0) && (heldCompaction == 0L)) { heldCompaction = geometry.Count; }
                        continue;
                    }
                    _ = m_takenBottoms.Add(item: bottom);
                    compact.Add(item: bottom);
                    compacted += geometry.Count;
                }
            }
            // Compaction comes first: the top level waits for every bottom to be compacted anyway, so compacting each build
            // job's bottoms before the next build holds the uncompacted structures to one job's worth instead of building
            // every new bottom of an arrival uncompacted, several times its compacted size, before any is compacted.
            if (compact.Count != 0) {
                units = compacted;
                foreach (var bottom in compact) { bottom.State = BottomState.Compacting; }
                job = new StructureJob(serial: Admit(), kind: StructureKind.Compaction) { Compactions = [.. compact], Units = units };
            } else if (build.Count != 0) {
                if (!tables.TryProbeScene(scene: scene, placements: out var placements, meshes: out var meshes, version: out _, unplaced: out _)) { return false; }
                var builds = new StructureJob.Build[build.Count];

                for (var index = 0; (index < build.Count); index++) {
                    var (bottom, mesh) = build[index];
                    var placement = placements[mesh];
                    // The vertex section's header is the vertices' transform and each vertex's first two words their
                    // high halves as the ray hardware reads them (SdfMeshVertexGrid).
                    var inputs = GpuAccelerationStructureInputs.Triangles(
                        indexOffsetBytes: (ulong)(placement.IndexWord + (3 * bottom.Geometry.FirstTriangle)) * sizeof(uint),
                        source: meshes,
                        transformOffsetBytes: (ulong)placement.VertexWord * sizeof(uint),
                        triangleCount: (uint)bottom.Geometry.Count,
                        vertexCount: (uint)bottom.Geometry.Mesh.VertexCount,
                        vertexOffsetBytes: (ulong)(placement.VertexWord + SdfMeshVertexGrid.HeaderWords) * sizeof(uint),
                        vertexStrideBytes: (uint)SdfMeshRecord.VertexWords * sizeof(uint)
                    );

                    builds[index] = new StructureJob.Build(Bottom: bottom, Inputs: inputs, Sizes: m_structures.Size(inputs: in inputs));
                    bottom.State = BottomState.Building;
                }
                job = new StructureJob(serial: Admit(), kind: StructureKind.Bottoms) { Builds = builds, Units = units };
            } else if (ready) {
                if (!allowance.Admits(seconds: topRate.SecondsOf(units: count))) {
                    estimatedSeconds = topRate.SecondsOf(units: count);
                    return false;
                }
                var bottoms = new Bottom?[count];

                for (var index = 0; (index < count); index++) {
                    var geometry = scene.GpuInstance(index: index).Geometry;

                    bottoms[index] = ((geometry.Count == 0) ? null : m_bottoms[geometry]);
                }
                job = new StructureJob(serial: Admit(), kind: StructureKind.Top) { Scene = scene.Acquire(), Instances = bottoms, Units = count };
            } else {
                estimatedSeconds = ((held != 0L) ? buildRate.SecondsOf(units: held) : compactRate.SecondsOf(units: heldCompaction));
                return false;
            }
        }

        m_structureInFlight = true;
        estimatedSeconds = m_structureRates[(int)((StructureJob)job).Kind].SecondsOf(units: ((StructureJob)job).Units);

        return true;
    }

    // Records a structure job: every buffer and readback it holds is reserved before any structure is created, so a job
    // the device has no room for is handed back owning nothing.
    private void RecordStructures(StructureJob job, in SdfGpuWorkRecording recording) {
        var recorder = recording.Recorder;
        var command = recording.CommandBuffer;

        switch (job.Kind) {
            case StructureKind.Bottoms: {
                var builds = job.Builds!;
                var scratchBytes = builds.Max(selector: static build => build.Sizes.ScratchBytes);
                var sizeBytes = (ulong)builds.Length * sizeof(ulong);
                var scratch = recording.DeviceBuffer(part: "structure-scratch", bytes: scratchBytes, sizing: GpuBufferSizing.Fit, usage: (GpuBufferUsage.Storage | GpuBufferUsage.AccelerationStructureInput));
                var sizes = recording.DeviceBuffer(part: "structure-sizes", bytes: sizeBytes, sizing: GpuBufferSizing.Fit, usage: GpuBufferUsage.Storage);

                recording.ReserveReadback(bytes: sizeBytes);
                for (var index = 0; (index < builds.Length); index++) {
                    var build = builds[index];
                    var inputs = build.Inputs;
                    var structure = CreateStructure(bytes: build.Sizes.StructureBytes, level: GpuAccelerationStructureLevel.Bottom, part: "bottom");

                    job.Created.Add(item: structure);
                    recorder.BuildAccelerationStructure(commandBufferHandle: command, destination: structure, inputs: in inputs, scratch: scratch);
                    recorder.WriteCompactedSize(commandBufferHandle: command, destination: sizes, destinationOffsetBytes: (ulong)index * sizeof(ulong), source: structure);
                }
                recording.CopyToReadback(bytes: sizeBytes, source: sizes);
                break;
            }
            case StructureKind.Compaction:
                foreach (var bottom in job.Compactions!) {
                    var compacted = CreateStructure(bytes: bottom.CompactedBytes, level: GpuAccelerationStructureLevel.Bottom, part: "bottom compacted");

                    job.Created.Add(item: compacted);
                    recorder.CompactAccelerationStructure(commandBufferHandle: command, destination: compacted, source: bottom.Structure!);
                }
                break;
            default: {
                var bottoms = job.Instances!;
                const int RecordBytes = GpuAccelerationStructureInstance.Bytes;
                var instanceBytes = (ulong)Math.Max(val1: 1, val2: bottoms.Length) * (ulong)RecordBytes;
                var instances = recording.HostBuffer(part: "structure-instances", bytes: instanceBytes, sizing: GpuBufferSizing.Fit, usage: (GpuBufferUsage.Storage | GpuBufferUsage.AccelerationStructureInput));
                var inputs = GpuAccelerationStructureInputs.Instances(instanceCount: 0U, instanceOffsetBytes: 0UL, source: instances);
                var written = 0U;

                using (var records = OwnedBuffer<byte>.OfLength(allocator: null, clear: false, length: (int)instanceBytes)) {
                    for (var index = 0; (index < bottoms.Length); index++) {
                        if (bottoms[index] is not { Structure: { } bottom }) { continue; }
                        var transform = job.Scene!.GpuInstance(index: index).ObjectToWorld;

                        GpuAccelerationStructureInstance.Write(bottom: bottom, destination: records.AsSpan(start: (int)(written * (uint)RecordBytes), length: RecordBytes), index: (uint)index, objectToWorld: in transform);
                        written++;
                    }
                    instances.Write<byte>(data: records.AsSpan(start: 0, length: (int)(written * (uint)RecordBytes)));
                }

                inputs = inputs with { Count = written };
                var sizes = m_structures!.Size(inputs: in inputs);
                var scratch = recording.DeviceBuffer(part: "structure-scratch", bytes: Math.Max(val1: 1UL, val2: sizes.ScratchBytes), sizing: GpuBufferSizing.Fit, usage: (GpuBufferUsage.Storage | GpuBufferUsage.AccelerationStructureInput));
                var structure = CreateStructure(bytes: Math.Max(val1: 1UL, val2: sizes.StructureBytes), level: GpuAccelerationStructureLevel.Top, part: "top");

                job.Created.Add(item: structure);
                recorder.BuildAccelerationStructure(commandBufferHandle: command, destination: structure, inputs: in inputs, scratch: scratch);
                break;
            }
        }
    }

    // Answers a structure job: a bottom build reads each compacted size, a compaction puts its copies in service and
    // retires the uncompacted builds, and a top level is published, retiring the one it replaces and every bottom
    // neither it nor the published scene names.
    private void CompleteStructures(StructureJob job, SdfGpuWorkReadback readback) {
        Span<byte> sizes = stackalloc byte[0];
        byte[]? read = null;

        try {
            if (readback.Length != 0) {
                read = new byte[readback.Length];
                readback.Read(destination: read);
                sizes = read;
            }
        } finally {
            readback.Release();
        }
        lock (m_gate) {
            m_structureInFlight = false;
            m_structureBackoff = TimeSpan.Zero;
            if (readback.GpuSeconds is { } seconds) {
                m_structureRates[(int)job.Kind].Observe(seconds: seconds, units: Math.Max(val1: 1L, val2: job.Units));
                m_volume.Counters.Add(SdfMeshIrradiance.GpuStructureNanoseconds, (long)(seconds * 1e9));
            }
            switch (job.Kind) {
                case StructureKind.Bottoms:
                    lock (m_shared.Gate) {
                        for (var index = 0; (index < job.Builds!.Length); index++) {
                            var bottom = job.Builds[index].Bottom;

                            bottom.Structure = job.Created[index];
                            bottom.CompactedBytes = BinaryPrimitives.ReadUInt64LittleEndian(source: sizes[(index * sizeof(ulong))..]);
                            // A size the driver did not answer keeps the uncompacted build in service.
                            bottom.State = ((bottom.CompactedBytes == 0UL) ? BottomState.Ready : BottomState.Built);
                        }
                    }
                    m_volume.Counters.Add(SdfMeshIrradiance.StructuresBuilt, job.Builds.Length);
                    break;
                case StructureKind.Compaction:
                    lock (m_shared.Gate) {
                        for (var index = 0; (index < job.Compactions!.Length); index++) {
                            var bottom = job.Compactions[index];

                            Retire(structure: bottom.Structure);
                            bottom.Structure = job.Created[index];
                            bottom.State = BottomState.Ready;
                        }
                    }
                    break;
                default:
                    var replaced = m_top;

                    m_top = new Top(structure: job.Created[0], instances: job.Instances!) { Scene = job.Scene! };
                    job.Scene = null;
                    m_topsBuilt++;
                    if (replaced is not null) {
                        Retire(structure: replaced.Structure);
                        replaced.Scene.Dispose();
                    }
                    RetireUnnamedBottoms();
                    break;
            }
            job.Created.Clear();
            Land(serial: job.Serial);
        }
    }
    // Hands a structure job back: what it created leaves service unused, its bottoms are owed again, and structure work
    // backs off for the scene so the software walk's queries are taken first. Under the gate.
    private void AbandonStructures(StructureJob job) {
        m_structureInFlight = false;
        m_structureBackoff = TimeSpan.FromTicks(ExponentialBackoff.Next(ceiling: MostStructureBackoff.Ticks, current: m_structureBackoff.Ticks, first: LeastStructureBackoff.Ticks));
        m_structureRetryAt = Stopwatch.GetTimestamp() + (long)(m_structureBackoff.TotalSeconds * Stopwatch.Frequency);
        m_structureBackoffScene?.Dispose();
        m_structureBackoffScene = m_scene?.Acquire();
        foreach (var structure in job.Created) { Retire(structure: structure); }
        job.Created.Clear();
        lock (m_shared.Gate) {
            if (job.Builds is { } builds) {
                foreach (var build in builds) { build.Bottom.State = BottomState.Wanted; }
            }
            if (job.Compactions is { } compactions) {
                foreach (var bottom in compactions) { bottom.State = BottomState.Built; }
            }
        }
        job.Scene?.Dispose();
        job.Scene = null;
        Land(serial: job.Serial);
    }
    // Takes out of service what the current publication no longer uses: with the lever off, every structure; otherwise a
    // top level whose scene is no longer the published one, and the bottoms only it named. A top whose scene the client
    // replaced with one exporting the same words (a trimmed copy) claims the replacement instead, so it pins no scene the
    // client let go. Under the gate.
    private void ReleaseStaleStructures() {
        if (m_top is { } top) {
            if (!m_volume.RayQueries || !SdfMeshIrradianceScene.SameGpuContent(first: top.Scene, second: m_scene)) {
                Retire(structure: top.Structure);
                top.Scene.Dispose();
                m_top = null;
                RetireUnnamedBottoms();
            } else if (!ReferenceEquals(objA: top.Scene, objB: m_scene)) {
                var adopted = m_scene!.Acquire();

                top.Scene.Dispose();
                top.Scene = adopted;
            }
        }
        if (!m_volume.RayQueries && (m_bottoms.Count != 0)) { RetireUnnamedBottoms(); }
        if ((m_structureBackoffScene is { } deferred) && !SdfMeshIrradianceScene.SameGpuContent(first: deferred, second: m_scene)) {
            deferred.Dispose();
            m_structureBackoffScene = null;
            m_structureBackoff = TimeSpan.Zero;
        }
        // What it retired goes now if no job admitted before it still flies, rather than at the next job's landing, which
        // a residency nothing renders may never reach.
        DrainRetired();
    }
    // Retires every bottom neither the published top nor, while the lever is on, the published scene names. Under the
    // gate.
    private void RetireUnnamedBottoms() {
        var named = new HashSet<SdfMeshIrradianceScene.Geometry>(comparer: ReferenceEqualityComparer.Instance);

        if (m_top is { } top) {
            foreach (var bottom in top.Instances) {
                if (bottom is not null) { _ = named.Add(item: bottom.Geometry); }
            }
        }
        if (m_volume.RayQueries && (m_scene is { } scene)) {
            for (var index = 0; (index < scene.GpuInstanceCount); index++) { _ = named.Add(item: scene.GpuInstance(index: index).Geometry); }
        }
        lock (m_shared.Gate) {
            foreach (var (geometry, bottom) in m_bottoms.ToArray()) {
                if (named.Contains(item: geometry) || (bottom.State is BottomState.Building or BottomState.Compacting)) { continue; }
                RetireClaim(bottom: bottom);
                _ = m_bottoms.Remove(key: geometry);
            }
        }
    }
    // What the structures hold, for the volume's memory line: every byte still held (retired ones included), the bottoms'
    // bytes and the triangles they cover, whose ratio is the driver's and compares backends apart from scenes, the top's
    // bytes, and the ready bottoms kept uncompacted because the driver answered no compacted size.
    private string DescribeStructures() {
        var ready = 0;
        var uncompacted = 0;
        var bottomBytes = 0UL;
        var triangles = 0L;
        var shared = 0;

        lock (m_shared.Gate) {
            foreach (var bottom in m_bottoms.Values) {
                if (bottom.State == BottomState.Ready) {
                    ready++;
                    if (bottom.CompactedBytes == 0UL) { uncompacted++; }
                }
                bottomBytes += bottom.Structure?.SizeBytes ?? 0UL;
                if (bottom.Structure is not null) { triangles += bottom.Geometry.Count; }
                if (bottom.Claims > 1) { shared++; }
            }
        }
        return FormattableString.Invariant($"trace-structures={((m_structures is null) ? "unsupported" : (m_volume.RayQueries ? "on" : "off"))} trace-structure-top-device-bytes={m_structureBytes} trace-structure-bottom-bytes={bottomBytes} trace-structure-bottoms-shared={shared} trace-structure-bottom-triangles={triangles} trace-structure-top-bytes={m_top?.Structure.SizeBytes ?? 0UL} trace-structure-bottoms={m_bottoms.Count} trace-structure-bottoms-ready={ready} trace-structure-bottoms-uncompacted={uncompacted} trace-structure-top-instances={m_top?.Instances.Length ?? 0} trace-structure-tops-built={m_topsBuilt} trace-structure-retired={m_retired.Count}");
    }
    // Frees every structure the client holds; the service has drained, so no submission reads them.
    private void DisposeStructures() {
        m_retired.Release(completed: ulong.MaxValue, release: static item => item.Dispose());
        foreach (var bottom in m_bottoms.Values) { m_shared.Release(bottom: bottom)?.Dispose(); }
        m_bottoms.Clear();
        if (m_top is { } top) {
            top.Structure.Dispose();
            top.Scene.Dispose();
            m_top = null;
        }
        m_structureBackoffScene?.Dispose();
        m_structureBackoffScene = null;
        m_structureBytes = 0;
        if (m_raysPool != 0) { m_gpu.Bindings.DestroyPool(m_raysPool); }
    }


    // The published top level, the scene whose draws are its instances (a claim, moved to an equivalent scene the client
    // adopts), and each instance's bottom (null for a draw of no triangles, which has no instance).
    private sealed class Top(IGpuAccelerationStructure structure, Bottom?[] instances) {
        public IGpuAccelerationStructure Structure { get; } = structure;
        public required SdfMeshIrradianceScene Scene { get; set; }
        public Bottom?[] Instances { get; } = instances;
    }
    private enum StructureKind { Bottoms, Compaction, Top }
    private sealed class StructureJob(long serial, StructureKind kind) {
        public readonly record struct Build(Bottom Bottom, GpuAccelerationStructureInputs Inputs, GpuAccelerationStructureSizes Sizes);

        public long Serial { get; } = serial;
        public StructureKind Kind { get; } = kind;
        public Build[]? Builds { get; init; }
        public Bottom[]? Compactions { get; init; }
        public SdfMeshIrradianceScene? Scene { get; set; }
        public Bottom?[]? Instances { get; init; }
        public long Units { get; init; }
        // The structures the job's recording created, in its builds' or compactions' order.
        public List<IGpuAccelerationStructure> Created { get; } = [];
    }
}
