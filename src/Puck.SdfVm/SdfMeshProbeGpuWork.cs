using System.Diagnostics;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Abstractions.Memory;
using Puck.Maths;
using Puck.Shaders;

namespace Puck.SdfVm;

/// <summary>The volume's batched hit queries on the residency's background GPU service.</summary>
internal sealed partial class SdfMeshProbeGpuWork : ISdfGpuWorkClient {
    private readonly SdfMeshIrradiance m_volume;
    private readonly GpuDeviceServices m_gpu;
    private readonly SdfWorldTables m_tables;
    private readonly IGpuStorageBuffer m_directions;
    private readonly IGpuStorageBuffer m_zero;
    // The scatters that place each probe's rows at its own slot in one dispatch apiece, one recording each a slot: a
    // trace's hits into the hit cache, and a publish step's records into the feedback volume, its traced-light lists into
    // the volume's list plane and its results into the hit cache (ScatterHits, ScatterRecords, ScatterLists,
    // ScatterResults). A job's host recording is then a fixed count of commands whatever its probes number.
    private readonly GpuBufferStridedCopy m_scatter;
    private int[] m_scatterRows = [];
    private const int ScatterHits = 0;
    private const int ScatterRecords = 1;
    private const int ScatterResults = 2;
    private const int ScatterLists = 3;
    internal const int ScatterRecordings = 4;
    // The occluded-light masks the publish steps key and write (SdfMeshProbeLightMasks, RecordLights); the tables the
    // latest recorded keying keyed them under, null to key again at the next step; and the mask buffer the World sets bind
    // (SdfWorldTables.BindMeshIrradianceLights), which trails the keyed one from the moment a growth replaces it until the
    // next upload binds the keyed replacement, every step meanwhile writing both. The recording thread's alone.
    private readonly GpuFittedBuffer m_lights;
    private SdfMeshProbeLightTables? m_lightsKeyed;
    // A publish step's mask-kernel slots as RecordLights stages them, kept across steps.
    private uint[] m_lightRows = [];
    private readonly nint m_pool;
    private readonly Slot[] m_slots = new Slot[SdfGpuWork.SlotCount];
    private readonly Lock m_gate = new();
    private readonly Queue<Job> m_pending = new();
    // The device's rates (Rates, SdfResidencySelector.ProbeRates): a record read's unit, a publish step's, each kind's unit
    // a path (RateOf) and each structure job's (StructureKind).
    private readonly SdfGpuWorkRate m_recordReadRate;
    private readonly SdfGpuWorkRate m_publishRate;
    private readonly SdfGpuWorkRate[] m_rates;
    // Whether the ray-query path stood at the latest take (RaysStandLocked), which the coordinator cuts jobs by: a job is
    // cut before any take knows which path it will run, and the path standing now is the one the next takes run.
    private volatile bool m_raysStand;
    // The coordinator's window (Begin, TryFinish): the parts it has submitted and not yet read, of any of its calls, oldest
    // first, at most SdfGpuWork.SlotCount; and the calls whose parts are not all submitted, oldest first. The arrays the
    // parts answer into are the caller's (Answers), never this client's: the coordinator reads them on whichever thread
    // runs it after a job's answer, so they live as long as the coordinator does, and a client the tables' retirement
    // disposes (a park, a device loss) frees nothing the coordinator still reads; a coordinator that stops with parts in
    // flight hands them here (Orphan). The coordinator's alone: one coordinator run calls BeginTrace, BeginSelect, Relight
    // and Publish at a time, one thread at a time, and finishes every call it began unless its volume is disposed.
    private readonly Queue<Job> m_window = new();
    private readonly Queue<Call> m_open = new();
    private long m_parts;
    // The selection's changes by geometry, ascending, each with the hierarchy walks of it and of every later one
    // (SelectTestsOf).
    private readonly List<(uint Geometry, int Walks)> m_selectNewer = [];
    private bool m_disposed;
    private bool m_stopping;
    // The feedback table, made for one volume size (m_feedbackWords) and one publication of the volume
    // (m_feedbackPublication, SdfMeshIrradiance.m_publication, which SdfMeshIrradiance.EndPublication alone advances);
    // whether its first clear is still owed; and the generation it shows (m_feedbackGeneration): that of the last publish
    // step recorded into it, zero for a table no step has written.
    // Invariant: a table holds records of its own publication alone, and no reader of it waits on a clear. Enforced at
    // TryTake, the one door a query is admitted through: a relight of another size or publication retires the table
    // (the relayout below) and its own first relight makes a new one, cleared, which no view or job has read; a camera
    // sample or record read of another size or publication is cancelled. A job of a past publication is cancelled before
    // it reaches the comparison (KeepsGpuCommit), so the table never moves back, and no record of an earlier volume of
    // the same size can be read as the new one's.
    // Invariant: the table shows exactly the generations the volume accepted, in order. Enforced by RecordPublish, the one
    // writer of a table's records, lists and cached results, and TryTake, which admits a step only as the generation after
    // the one the table shows (SdfMeshProbeGpuWork.Publish.cs).
    private GpuRegion? m_feedback;
    private bool m_feedbackClearOwed;
    private int m_feedbackPublication;
    private long m_feedbackGeneration;
    // Whether a relayout's old feedback table waits in the tables' retirement, and the callback that clears this when the
    // retirement releases it.
    private bool m_feedbackRetiring;
    private Action? m_feedbackReleased;
    private readonly GpuFittedBuffer m_hitCache;
    private readonly GpuFittedBuffer m_cameraSampleCache;
    // The stages: where a relight batch's jobs copy their results on the device, each job at its first probe's row, one
    // stage for each batch the volume keeps on the device at once. No view, relight or read binds a stage: only the
    // publish step of the batch that filled it copies from it (RecordPublish), and only the rows the volume accepted.
    private readonly GpuFittedBuffer[] m_stages = new GpuFittedBuffer[Stages];
    /// <summary>The relight batches a volume may keep on the device at once, each in a stage of its own from its first
    /// relight until its publish step is recorded: one for each slot of the background service.</summary>
    internal const int Stages = SdfGpuWork.SlotCount;
    // Whether a new hit cache's clear is still owed: set as the cache is made and discharged only by the completion of a job
    // that recorded it.
    private bool m_hitCacheOwed;
    // The camera-sample cache's slots a completed job filled since the cache was made, a bit a slot: a part that samples a
    // slot not yet filled traces it afresh whatever its origin asked, since a new cache holds nothing. Record and Complete
    // read and write it, both on the recording thread; a replacement of the cache runs alone (Exclusive), after every job
    // that recorded against the old one completed.
    private ulong[] m_cameraSampleFilled = [];
    private int m_feedbackWords;
    private SdfMeshIrradianceScene? m_scene;
    private IReadOnlyDictionary<SdfMesh, SdfMeshRegionMesh> m_scenePlacements = new Dictionary<SdfMesh, SdfMeshRegionMesh>();
    private long m_placementVersion = -1;
    // The queries taken and not yet answered or handed back, and whether one of them is exclusive (Exclusive).
    // Invariant: a query that replaces, clears or fills state every query shares (the hit cache, the camera-sample cache, the
    // feedback volume's size, a stage, the published scene) is taken only when no other query is in flight, and
    // no query is taken while it is in flight. TryTake is the one door that admits a query, so each such replacement
    // sees no recorded work that reads what it replaces; every other query reads shared state only through barriers its
    // own recording orders after earlier submissions on the one queue.
    private int m_inFlight;
    private bool m_exclusive;
    // The head job waiting for its scene's meshes to be resident, and since when; AdmissionWait also bounds a scene
    // upload that makes no progress (UploadStalled).
    private static readonly TimeSpan AdmissionWait = TimeSpan.FromSeconds(2);
    private Job? m_waiting;
    private long m_waitingSince;
    private long? m_feedbackRefusedAt;

    public TimeSpan? UntilDue {
        get {
            lock (m_gate) {
                if (m_feedbackRefusedAt is { } refused) { return SdfGpuWork.DeferralRetry - m_volume.Time.GetElapsedTime(refused); }
                if (m_sceneUpload is { Rooted: false, Withdrawn: false }) { return AdmissionWait - m_volume.Time.GetElapsedTime(m_uploadProgressAt); }
                return m_waiting is null ? null : AdmissionWait - m_volume.Time.GetElapsedTime(m_waitingSince);
            }
        }
    }

    /// <summary>Returns the descriptors the client's pool holds: a trace set and a relight set a slot, the whole of each
    /// interface's groups.</summary>
    internal static GpuDescriptorPoolSizes PoolSizes {
        get {
            var sizes = GpuDescriptorPoolSizes.ForGroups(SdfWorldInterfaces.ProbeTraceLayout.PipelineLayout(GpuShaderStage.Compute).Groups) + GpuDescriptorPoolSizes.ForGroups(SdfWorldInterfaces.ProbeRelightLayout.PipelineLayout(GpuShaderStage.Compute).Groups);
            var total = sizes;

            for (var slot = 1; (slot < SdfGpuWork.SlotCount); slot++) { total += sizes; }

            return total;
        }
    }

    internal SdfMeshProbeGpuWork(SdfWorldTables tables, SdfMeshIrradiance volume) {
        var rates = tables.Grant.Selector.ProbeRates;

        m_volume = volume;
        m_gpu = tables.Gpu;
        m_recordReadRate = rates.RecordRead;
        m_publishRate = rates.Publish;
        m_rates = rates.Jobs;
        m_structureRates = rates.Structures;
        // A stage is allocated at the largest batch it has held and no more, which the lighting reservation counts
        // (SdfMeshIrradiance.Reserve).
        for (var stage = 0; (stage < m_stages.Length); stage++) { m_stages[stage] = new(m_gpu.BufferFactory, Name(part: "stage", index: stage), sizing: GpuBufferSizing.Fit); }
        m_cameraSampleCache = new(m_gpu.BufferFactory, Name("camera-sample-cache"));
        m_hitCache = new(m_gpu.BufferFactory, Name("hit-cache"), sizing: GpuBufferSizing.Exact);
        m_lights = new(m_gpu.BufferFactory, Name("light-masks"));
        m_tables = tables;
        using var scope = new GpuCreationScope();
        var pipeline = tables.Pipeline(SdfKernel.ProbeTrace);
        var relightPipeline = tables.Pipeline(SdfKernel.ProbeRelight);
        m_pool = scope.Own(handle: m_gpu.Bindings.CreatePool(name: Name(part: "pool"), sizes: PoolSizes), release: m_gpu.Bindings.DestroyPool);
        m_directions = scope.Own(created: m_gpu.BufferFactory.CreateHostVisible(name: Name(part: "directions"),
            sizeBytes: SdfMeshProbeDepth.HitCount * 16, usage: GpuBufferUsage.Storage));
        var directions = new Vector4[SdfMeshProbeDepth.HitCount];
        for (var i = 0; i < directions.Length; i++) { directions[i] = new(SdfMeshProbeDepth.RayDirections[i], SdfMeshProbeDepth.RayWeights[i]); }
        m_directions.Write<Vector4>(directions);
        m_zero = scope.Own(created: m_gpu.BufferFactory.CreateHostVisible(name: Name(part: "zero"), sizeBytes: 4, usage: GpuBufferUsage.Storage));
        m_zero.Write<uint>([0]);
        m_scatter = scope.Own(created: new GpuBufferStridedCopy(buffers: m_gpu.BufferFactory, bindings: m_gpu.Bindings, recorder: m_gpu.Recorder,
            pipeline: tables.RegionCopyPipeline, frameSlotCount: SdfGpuWork.SlotCount, recordingCount: ScatterRecordings, name: Name(part: "scatter")));
        for (var i = 0; i < m_slots.Length; i++) {
            m_slots[i] = new Slot(
                m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: pipeline.GroupLayoutHandles[(int)ShaderInterfaceGroup.Pass], name: default, poolHandle: m_pool),
                m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: relightPipeline.GroupLayoutHandles[(int)ShaderInterfaceGroup.Pass], name: default, poolHandle: m_pool));
        }
        // A device that runs the ray-query variants holds a set of each ray-query interface a slot too, from a pool only
        // such a device lays out.
        m_structures = StructuresOf(tables: tables);
        m_shared = tables.Grant.Selector.TraceBottoms;
        if (m_structures is not null) {
            var tracePipeline = tables.Pipeline(SdfKernel.ProbeTraceRays);
            var relightRaysPipeline = tables.Pipeline(SdfKernel.ProbeRelightRays);
            m_raysPool = scope.Own(handle: m_gpu.Bindings.CreatePool(name: Name(part: "rays pool"), sizes: RaysPoolSizes), release: m_gpu.Bindings.DestroyPool);
            foreach (var slot in m_slots) {
                slot.RaysSet = m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: tracePipeline.GroupLayoutHandles[(int)ShaderInterfaceGroup.Pass], name: default, poolHandle: m_raysPool);
                slot.RaysRelightSet = m_gpu.Bindings.AllocateSet(descriptorSetLayoutHandle: relightRaysPipeline.GroupLayoutHandles[(int)ShaderInterfaceGroup.Pass], name: default, poolHandle: m_raysPool);
            }
        }
        scope.Complete();
    }

    // One coordinator (the volume's trace run, SdfMeshIrradiance.Trace.cs) submits a call's jobs and never blocks on their
    // answers: it begins a call, asks whether it has finished (TryFinish) and, while it has not, parks on the part it
    // waits for (Awaited), which every answer of one of its parts wakes (SdfMeshIrradiance.WakeTrace). It never holds the
    // device thread. A job owns a scene claim until completion or abandonment. The service owns every slot's fence and
    // readback token.
    // Each call is cut into jobs whose measured cost fits the live frame allowance, sized as each is submitted
    // from the kind's rate as it then stands (Begin). Its jobs are independent: each answers its own rows and writes only
    // its own cache slots or its own rows of its batch's stage.
    // A trace also copies each origin's hits into the device hit cache at its slot, so a relight reads them there and the
    // host never uploads hits it read back. Its rows, once TryFinish answers it finished, are Answered's: the borrow ends
    // at the caller's next trace or selection.
    internal Call BeginTrace(SdfMeshIrradianceScene scene, Memory<Vector4> origins, ReadOnlyMemory<Vector4> placement, ReadOnlyMemory<uint> cacheSlots, uint hitCapacity, Answers answer) =>
        Begin(count: origins.Length, parts: answer.Parts, rows: answer.Rows, rowWords: SdfMeshProbeTrace.PlacementWords, next: start => {
            var count = Math.Min(val1: TraceOriginsPerJob, val2: (origins.Length - start));

            return new Job(scene.Acquire(), origins.Slice(start, count)) {
                Placement = placement.Slice(start, count), CacheSlots = cacheSlots.Slice(start, count), HitCapacity = hitCapacity,
            };
        });
    // The GPU time one job is cut to, read again for every job: the presentation budget's live owed allowance while the
    // volume owes the views light (their first, or what a lighting jump left stale where they look, OwesViews), whose
    // jobs the service takes under it (TryTakeOwed), and its frame allowance otherwise.
    private double FrameAllowanceSeconds => (m_volume.OwesViews ? m_tables.GpuWork.OwedAllowanceSeconds : m_tables.GpuWork.FrameAllowanceSeconds);
    // The origins one trace job holds at most: those whose measured cost fits the frame allowance.
    private int TraceOriginsPerJob => (int)CutRateOf(kind: JobKind.Trace).UnitsWithin(most: int.MaxValue, seconds: FrameAllowanceSeconds);
    // The predicted rays one relight job holds at most: those whose measured cost fits the frame allowance,
    // within SdfMeshIrradiance.RelightRaysCeiling, and within SdfMeshIrradiance.RelightRaysPerJob until a relight's
    // timestamps have measured the rate (on a queue without timestamps, always). A probe predicted past it goes alone.
    private long RelightRaysWithinShare {
        get {
            var rate = CutRateOf(kind: JobKind.Relight);

            return rate.UnitsWithin(most: (rate.Measured ? SdfMeshIrradiance.RelightRaysCeiling : SdfMeshIrradiance.RelightRaysPerJob), seconds: FrameAllowanceSeconds);
        }
    }
    // Relights a batch's probes into the stage `stage`, where no reader sees them: each probe's result and the record it
    // would publish, at the probe's row. `rays` holds each probe's predicted rays, which cut the batch into jobs within
    // RelightRaysWithinShare. Every job of the batch reads the feedback volume with the publish steps submitted before
    // the batch was begun and no other, so a probe's bounce does not depend on how the batch was cut or on when its jobs
    // ran. A job is cancelled, and the call's Answered throws, when the volume's publication (`publication`,
    // SdfMeshIrradiance.KeepsGpuCommit) no longer stands as it is taken. Nothing a relight writes is published: the volume
    // accepts the answered batch row by row (SdfMeshIrradiance.Accept) and publishes what it accepted in a step of its own
    // (Publish).
    // Begins the batch's call into `rows` (Begin), which TryFinish finishes: each probe's SdfMeshProbeRelight.ResultWords
    // words, the probes in order. The arrays the memories view stay the caller's, unchanged, until the call has finished;
    // the coordinator may begin later calls, a later batch's relight among them, before it. The stage is the batch's from
    // this call until its publish step is recorded, and no other batch's relight is begun into it before that step is
    // submitted.
    internal Call Relight(SdfMeshIrradianceScene scene, Memory<Vector4> origins, ReadOnlyMemory<uint> input, ReadOnlyMemory<Vector4> lighting,
        int volumeWords, uint hitCapacity, ReadOnlyMemory<long> rays, int publication, int stage, OwnedBuffer<uint> rows, Answers answer) {
        ArgumentOutOfRangeException.ThrowIfNegative(stage);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(stage, Stages);

        var batch = new RelightBatch(Probes: origins.Length, Stage: stage);

        return Begin(count: origins.Length, parts: answer.Parts, rows: rows, rowWords: SdfMeshProbeRelight.ResultWords, next: start => {
            var predicted = rays.Span;
            var bound = RelightRaysWithinShare;
            var end = start + 1;
            var taken = predicted[start];

            for (; (end < origins.Length) && ((taken + predicted[end]) <= bound); end++) { taken += predicted[end]; }
            return new Job(scene.Acquire(), origins[start..end]) {
                Input = input.Slice(start: (start * SdfMeshProbeRelight.InputWords), length: ((end - start) * SdfMeshProbeRelight.InputWords)),
                Lighting = lighting, VolumeWords = volumeWords, HitCapacity = hitCapacity, Rays = taken,
                Batch = batch, Publication = publication,
            };
        });
    }
    // The feedback table the publish steps write and the relights and views read, or null while a relayout replaces it.
    internal IGpuBuffer? FeedbackBuffer => m_feedback?.Buffer(0);

    // A selection answers each probe from its own row alone (sdf-probe-select), so it is cut like a trace: jobs of at
    // most the probes whose tests (SelectTestsOf) fit the live frame allowance at the measured rate. A
    // selection over a settled scene is one job of a test a probe; one after the scene changed becomes several, never one
    // job a frame waits on. The rate is read again for every job, so a job measured costlier than its estimate shortens
    // the ones submitted after it, and the tests left are shared evenly among the jobs left, since a short last job would
    // measure its fixed cost as a high rate. Its rows (one word a probe), once TryFinish answers it finished, are
    // Answered's: the borrow ends at the caller's next trace or selection.
    internal Call BeginSelect(SdfMeshIrradianceScene scene, Memory<Vector4> centers, ReadOnlyMemory<uint> metadata, Vector4[] changes, uint hitCapacity, int publication, Answers answer) {
        // Each remembered change, oldest first, as SdfMeshIrradiance.SelectionRows packs it: its geometry and the rays'
        // walks of it a probe older than it pays, one a hierarchy level, summed with every later change's.
        var count = (int)changes[1].X;
        m_selectNewer.Clear();
        var walks = 0;
        for (var change = (count - 1); (change >= 0); change--) {
            var head = changes[SdfMeshProbeRelight.SelectionHeaderRows + change];
            var flags = BitConverter.SingleToUInt32Bits(value: head.W);
            walks += (((flags & 1u) != 0) || (BitConverter.SingleToUInt32Bits(value: head.Z) == 0)) ? 0 : (int)((flags >> 8) + 1u);
            m_selectNewer.Insert(index: 0, item: (BitConverter.SingleToUInt32Bits(value: head.X), walks));
        }
        var left = 0L;
        for (var probe = 0; (probe < centers.Length); probe++) {
            left += SelectTestsOf(row: metadata.Span.Slice(start: (probe * SdfMeshProbeRelight.SelectionInputWords), length: SdfMeshProbeRelight.SelectionInputWords), changes: changes);
        }
        return Begin(count: centers.Length, parts: answer.Parts, rows: answer.Rows, rowWords: 1, next: start => {
            var most = CutRateOf(kind: JobKind.Select).UnitsWithin(most: long.MaxValue, seconds: FrameAllowanceSeconds);
            var share = left.CeilingDivide(divisor: Math.Max(val1: 1L, val2: left.CeilingDivide(divisor: most)));
            var rows = metadata.Span;
            var count = 0;
            var tests = 0L;

            while ((start + count) < centers.Length) {
                var probe = SelectTestsOf(row: rows.Slice(start: ((start + count) * SdfMeshProbeRelight.SelectionInputWords), length: SdfMeshProbeRelight.SelectionInputWords), changes: changes);
                if ((count != 0) && ((tests + probe) > share)) { break; }
                tests += probe;
                count++;
            }
            left -= tests;
            return new Job(scene.Acquire(), centers.Slice(start: start, length: count)) {
                Input = metadata.Slice(start: (start * SdfMeshProbeRelight.SelectionInputWords), length: (count * SdfMeshProbeRelight.SelectionInputWords)),
                Lighting = changes, Selection = true, HitCapacity = hitCapacity, Tests = tests, Publication = publication,
            };
        });
    }
    // The tests one probe of a selection is expected to cost (sdf-probe-select): its own row, and for a probe traced
    // against an earlier geometry, its rays' walk down the hierarchy of each later change. The units are the rate's
    // only, which the jobs' timestamps measure: a walk that visits more of a change near the probe costs more than this
    // counts, and the measured rate follows.
    // A row is only ever a probe with an owned token and an older geometry the changes cover (SdfMeshIrradiance.ClassifyHits).
    private long SelectTestsOf(ReadOnlySpan<uint> row, Vector4[] changes) {
        var newer = 0;
        for (var index = (m_selectNewer.Count - 1); ((index >= 0) && (m_selectNewer[index].Geometry > row[0])); index--) { newer = m_selectNewer[index].Walks; }
        return (1L + ((long)newer * SdfMeshProbeDepth.HitCount));
    }
    // Samples the light at each origin (a view's eye or a bounded medium's centre), its W one where its cached hits no
    // longer stand, into `result`: SdfMeshProbeRelight.CameraSampleOutputWords words an origin, in order. The origins are
    // cut like a relight's probes, into jobs of at most the origins whose predicted rays (`rays`, CameraSampleRays) fit the
    // live frame allowance at the measured rate, at least one each; a job's origins keep their cache slots, its first
    // origin's index the one word of its input. Its completion ends once every job answered and their words are copied,
    // or with the first job's failure or cancellation, every job's admission being the volume's publication
    // (`publication`, SdfMeshIrradiance.KeepsGpuCommit).
    internal CameraSampleAnswer CameraSample(SdfMeshIrradianceScene scene, Memory<Vector4> origins, ReadOnlyMemory<long> rays, ReadOnlyMemory<Vector4> lighting, int words, int publication, uint[] result) {
        var parts = new List<(int Start, int Count, Task<Memory<uint>> Answer)>();

        try {
            var bound = CutRateOf(kind: JobKind.CameraSample).UnitsWithin(most: long.MaxValue, seconds: FrameAllowanceSeconds);
            var predicted = rays.Span;

            for (var start = 0; (start < origins.Length);) {
                var end = (start + 1);
                var taken = predicted[start];

                for (; (end < origins.Length) && ((taken + predicted[end]) <= bound); end++) { taken += predicted[end]; }
                var count = (end - start);
                var partResult = new uint[(count * SdfMeshProbeRelight.CameraSampleOutputWords) + 1];
                parts.Add(item: (start, count, SubmitAsync(job: new Job(scene.Acquire(), origins[start..end]) {
                    Input = new uint[] { (uint)start }, Lighting = lighting, CameraSample = true, VolumeWords = words, Publication = publication,
                    Rays = taken, Result = partResult,
                })));
                start = end;
            }
        } catch (Exception error) {
            // A part that could not be asked fails the sample through its completion, as a part's own failure does, and
            // only once every part already asked has answered: those read the lighting rows the next sample rewrites.
            return new CameraSampleAnswer(parts: [.. parts], result: result, unasked: ExceptionDispatchInfo.Capture(source: error));
        }

        return new CameraSampleAnswer(parts: [.. parts], result: result, unasked: null);
    }
    /// <summary>A camera sample asked of the device: one job's answer for each part of its origins, and the host's copy of
    /// their words into the sample's result once all have answered.</summary>
    internal sealed class CameraSampleAnswer {
        // The parts asked, until the copy has used or abandoned their readbacks; then none, so an idle sample holds no
        // part's words. Written on the pool by the copy and read under the volume's gate by HostWorking.
        private (int Start, int Count, Task<Memory<uint>> Answer)[] m_parts;
        private readonly ExceptionDispatchInfo? m_unasked;

        internal CameraSampleAnswer((int Start, int Count, Task<Memory<uint>> Answer)[] parts, uint[] result, ExceptionDispatchInfo? unasked) {
            m_parts = parts;
            m_unasked = unasked;
            Completion = CopyAsync(result: result);
        }

        /// <summary>Gets whether the device has answered every part, read from the parts' own answers: a job's answer
        /// completes on the thread that lands its fence and runs its continuations on the pool
        /// (<see cref="TaskCreationOptions.RunContinuationsAsynchronously"/>), so this reads the device's answer with no
        /// pool continuation between, where <see cref="Completion"/> waits for the host's copy.</summary>
        internal bool Answered {
            get {
                foreach (var part in Volatile.Read(location: ref m_parts)) {
                    if (!part.Answer.IsCompleted) { return false; }
                }
                return true;
            }
        }
        /// <summary>Gets the task that ends once every part answered and the host copied its words into the result, or, once
        /// every part asked answered, with the first part's failure or cancellation or with the failure that left a part
        /// unasked: no part is still in flight when it ends, so the next sample may rewrite the lighting rows its jobs
        /// read.</summary>
        internal Task Completion { get; }

        private async Task CopyAsync(uint[] result) {
            var parts = m_parts;

            try {
                await Task.WhenAll(tasks: parts.Select(selector: static part => part.Answer)).ConfigureAwait(false);
                m_unasked?.Throw();
                foreach (var (start, count, answer) in parts) {
                    // Every answer has landed (the WhenAll above), so each await completes at once.
                    var words = await answer.ConfigureAwait(false);

                    words.Span[..(count * SdfMeshProbeRelight.CameraSampleOutputWords)].CopyTo(destination: result.AsSpan(start: (start * SdfMeshProbeRelight.CameraSampleOutputWords)));
                }
            } finally {
                Volatile.Write(location: ref m_parts, value: []);
            }
        }
    }
    // The rays a camera sample's origin is predicted to run (sdf-probe-camera-sample), its rate's units: a ray toward each of
    // the eight probes about it where they answered it last; otherwise its hits shaded, and traced first where its cached
    // hits no longer stand (`fresh`).
    internal static long CameraSampleRays(bool probes, bool fresh) => (probes ? 8L : (fresh ? (2L * SdfMeshProbeDepth.HitCount) : SdfMeshProbeDepth.HitCount));
    // One receiver can inspect eight corners at each of the three levels. No caller can ask this door for a volume.
    internal const int ReadRecordLimit = 8 * SdfMeshIrradianceProbe.Levels;
    // A read record's words: the cached relight output, the published record, then the slot's published traced-light list
    // (ReadListWord), copied from the volume's list plane.
    internal const int ReadRecordWords = ReadListWord + SdfMeshIrradianceProbe.LightWords;
    internal const int ReadListWord = SdfMeshProbeRelight.OutputWords + SdfMeshIrradianceProbe.ProbeWords;
    // Reads each slot's published record and list and the cached output of the hit slot named beside it, and answers
    // them with the generation the device showed as it read: that of the last publish step recorded before the read,
    // which every copy of the read follows on the one queue. Every word of the answer is of that generation.
    internal Task<Memory<uint>> ReadTrace(SdfMeshIrradianceScene scene, Vector3 origin, float reach) =>
        SubmitAsync(new Job(scene.Acquire(), new Vector4[] { new(origin, reach) }) {
            Placement = new Vector4[] { new(reach, 0, 0, 0) },
            Result = new uint[SdfMeshProbeTrace.PlacementWords + 1],
        });

    internal Task<Memory<uint>> ReadVisibility(SdfMeshIrradianceScene scene, Memory<Vector4> origins, ReadOnlyMemory<Vector4> directions) =>
        SubmitAsync(new Job(scene.Acquire(), origins) {
            Placement = directions, VisibilityOnly = true, Result = new uint[origins.Length + 1],
        });

    internal async Task<(Memory<uint> Records, long Generation)> ReadRecords(SdfMeshIrradianceScene scene, int[] slots, uint[] cacheSlots, int words, int publication, uint[]? result = null) {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(slots.Length, ReadRecordLimit);
        if (slots.Length != cacheSlots.Length) { throw new ArgumentException("Each record names its cached lighting slot."); }
        if (result is not null && result.Length < slots.Length * ReadRecordWords + 1) { throw new ArgumentException("The readback must hold every requested record.", nameof(result)); }

        var job = new Job(scene.Acquire(), new Vector4[slots.Length]) {
            RecordSlots = slots, CacheSlots = cacheSlots, VolumeWords = words, Publication = publication,
            Result = result ?? new uint[slots.Length * ReadRecordWords + 1],
        };
        var records = await SubmitAsync(job: job).ConfigureAwait(false);

        return (records, job.Generation);
    }
    // Begins one call of `count` rows, `rowWords` words each, as the jobs `next` cuts from the row it is handed, and
    // submits as many of its parts as the window has room for; TryFinish submits the rest as earlier parts are read, and
    // Answered returns the rows. The window keeps up to SdfGpuWork.SlotCount parts in flight across every call begun and
    // not finished, so a coordinator that begins its next call before it finishes the last keeps the device fed through
    // the round trip: a call of many jobs, or several calls of one, wait about one round trip per SlotCount jobs rather than
    // one a job. Part k answers into the caller's part k mod SlotCount (Answers.Parts), which part k + SlotCount reuses only
    // once part k was read, and each part read is copied into its own call's rows, resized here to the call, which stay the
    // caller's until it has read them: the caller keeps its answers for its next call and frees them once it stops calling
    // (SdfMeshIrradiance's batches end), so no answer is an array on the large object heap.
    // Invariant: a call's parts reach the queue after every part of every call begun before it (m_open is drained in
    // order, Fill). A publish step is a call of one part on the same door (Publish), so every part of a relight batch
    // runs after exactly the steps begun before the batch was, however the batch was cut and whenever its parts were
    // submitted: what a relight reads of the volume is a function of the order its coordinator began its calls in, never
    // of timing.
    private Call Begin(int count, int rowWords, OwnedBuffer<uint> rows, OwnedBuffer<uint>[] parts, Func<int, object> next) {
        rows.Resize(clear: false, length: ((count * rowWords) + 1), preserve: false);

        var call = new Call(Count: count, Next: next, Parts: parts, Rows: rows, RowWords: rowWords);

        m_open.Enqueue(item: call);
        Fill();
        return call;
    }
    // Submits the open calls' next parts, oldest call first, while the window has room. A call whose part could not be cut
    // or given its answer's storage fails, and submits no more of its parts; the ring moves only past a part submitted, so
    // the parts in the window always hold distinct entries of it.
    private void Fill() {
        while (m_open.TryPeek(out var call)) {
            if (call.Submitted) {
                _ = m_open.Dequeue();
                continue;
            }
            // A publish step answers no rows, so it takes no entry of the window or its ring: it goes to the queue as soon
            // as every call begun before it has, and a relight begun after it is not held back by it.
            if (!call.Unwindowed && (m_window.Count >= SdfGpuWork.SlotCount)) { break; }

            Job job;

            try { job = (Job)call.Next(arg: call.Start); } catch (Exception failure) {
                call.Fail(failure: failure);
                continue;
            }
            if (call.Unwindowed) {
                job.Call = call;
                call.Start += job.Origins.Length;
                call.Published = SubmitAsync(job: job);
                continue;
            }

            var part = call.Parts[(int)(m_parts % SdfGpuWork.SlotCount)];

            try { part.Resize(clear: false, length: ((job.Origins.Length * call.RowWords) + 1), preserve: false); } catch (Exception failure) {
                job.Scene.Dispose();
                call.Fail(failure: failure);
                continue;
            }
            m_parts++;
            job.First = call.Start;
            job.Call = call;
            job.Result = part.Memory;
            m_window.Enqueue(item: job);
            call.Unread++;
            call.Start += job.Origins.Length;
            _ = SubmitAsync(job: job);
        }
    }
    // Finishes a call as far as the device has answered it, never waiting: reads the window's parts in order, each into
    // its own call's rows, until every part of this call was submitted and read and, for a publish step, its one part has
    // run. Answers false at the first part (of this call or of one begun before it) not yet answered, which Awaited then
    // names and on whose answer the coordinator is woken (SdfMeshIrradiance.WakeTrace); the coordinator asks again once
    // it has been, and the read goes on from that part, so the parts are read in the order the blocking read read them.
    // Answers true once nothing of the call is in flight, so the caller may then overwrite the arrays its jobs' memories
    // view; later calls' parts may still be in flight. One coordinator calls this, for each call it began.
    internal bool TryFinish(Call call) {
        while (true) {
            Fill();
            if (call.Submitted && (call.Unread == 0)) { break; }

            var done = m_window.Peek();

            if (done.Answer.Task is not { IsCompleted: true } landed) { return Awaiting(answer: done.Answer.Task); }
            _ = m_window.Dequeue();
            Read(done: done, landed: landed);
        }
        // A publish step is finished by its own answer: it ran on the device, or was cancelled with its publication.
        if ((call.Failure is null) && (call.Published is { IsCompleted: false } published)) { return Awaiting(answer: published); }
        Volatile.Write(location: ref m_awaitsDevice, value: false);
        return true;
    }
    // Reads one landed part into its own call's rows, or fails the call with the part's failure.
    private static void Read(Job done, Task<Memory<uint>> landed) {
        var owner = done.Call!;

        try {
            if (landed.IsCompleted) {
                landed.GetAwaiter().GetResult().Span.Slice(start: 0, length: (done.Origins.Length * owner.RowWords)).CopyTo(destination: owner.Rows.GetSpan().Slice(start: (done.First * owner.RowWords)));
            }
        } catch (Exception failure) {
            owner.Fail(failure: failure);
        } finally {
            owner.Unread--;
        }
    }
    // Returns the rows of a call TryFinish answered finished, or throws its first failure: a part that failed or was
    // cancelled, or a publish step that did not run. TryFinish answered finished only once the publish step's own answer
    // landed, so it is read and never waited for.
    internal ReadOnlySpan<uint> Answered(Call call) {
        call.Failure?.Throw();
        if (call.Published is { } published) {
            _ = (published.IsCompleted ? published.GetAwaiter().GetResult() : throw new InvalidOperationException(message: "A probe call's rows were read before its publish step answered."));
        }
        return call.Rows.GetSpan();
    }
    // Records the answer TryFinish stopped at, which the coordinator parks on, and answers false.
    private bool Awaiting(Task<Memory<uint>> answer) {
        Volatile.Write(location: ref m_awaited, value: answer);
        Volatile.Write(location: ref m_awaitsDevice, value: true);
        return false;
    }
    // The answer the coordinator's last TryFinish stopped at; the coordinator's alone to read.
    private Task<Memory<uint>>? m_awaited;
    /// <summary>Gets the answer the latest <see cref="TryFinish"/> that answered false stopped at: the part the coordinator
    /// waits for, whose completion wakes it.</summary>
    internal Task? Awaited => Volatile.Read(location: ref m_awaited);
    /// <summary>One coordinator call's parts (<see cref="Begin"/>): the rows it answers into and how they are cut, the row
    /// its next part starts at, its parts submitted and not yet read, and the first failure among them.</summary>
    internal sealed class Call(int Count, int RowWords, OwnedBuffer<uint> Rows, OwnedBuffer<uint>[] Parts, Func<int, object> Next) {
        internal int Count { get; } = Count;
        internal int RowWords { get; } = RowWords;
        internal OwnedBuffer<uint> Rows { get; } = Rows;
        internal OwnedBuffer<uint>[] Parts { get; } = Parts;
        internal Func<int, object> Next { get; } = Next;
        internal int Start { get; set; }
        internal int Unread { get; set; }
        // Whether the call is a publish step (Publish): one part that answers no rows and takes no entry of the window,
        // and that part's answer once it was submitted.
        internal bool Unwindowed { get; init; }
        internal Task<Memory<uint>>? Published { get; set; }
        // Whether nothing of the call is left to wait for: every part was read, and a publish step ran.
        internal bool Done => (Submitted && (Unread == 0) && (Failure is null) && (Published is null or { IsCompletedSuccessfully: true }));
        internal System.Runtime.ExceptionServices.ExceptionDispatchInfo? Failure { get; private set; }
        // Whether no part of the call is left to submit: every row is cut, or a part failed.
        internal bool Submitted => ((Start >= Count) || (Failure is not null));
        internal void Fail(Exception failure) => Failure ??= System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(source: failure);
    }
    /// <summary>The native buffers one coordinator's calls answer into: the rows a call returns, the rows of each relight
    /// batch the coordinator keeps on the device at once (<see cref="BeginStage"/>), and the ring of
    /// <see cref="SdfGpuWork.SlotCount"/> arrays the parts of every call answer into. They belong to the coordinator's owner
    /// (the volume), which disposes them only once its coordinator has stopped, never to the probe client, whose retirement
    /// can run while the coordinator still reads a part a job answered; a coordinator its volume's disposal stops while
    /// parts are in flight hands them to the client (<see cref="Orphan"/>), which releases them once none is.</summary>
    internal sealed class Answers : IDisposable {
        // A part borrows its input until it answers. The coordinator may leave before that happens
        // (Orphan), so the stage's input follows its answer all the way through device retirement.
        private readonly Puck.Hosting.Jobs.MemoryAccount.Owner m_owner;
        private readonly Stage[] m_stages = new Stage[Stages];
        private readonly OwnedBuffer<Vector4> m_placement;
        private readonly OwnedBuffer<uint> m_placementSlots;

        internal sealed class Stage(IAllocator? allocator, IAllocationObserver observer) : IDisposable {
            internal readonly OwnedBuffer<Vector4> Origins = new(allocator, observer);
            internal readonly OwnedBuffer<uint> Input = new(allocator, observer);
            internal readonly OwnedBuffer<uint> Rows = new(allocator, observer);
            internal readonly OwnedBuffer<long> Rays = new(allocator, observer);

            internal void Free() {
                Origins.Free();
                Input.Free();
                Rows.Free();
                Rays.Free();
            }
            public void Dispose() {
                Origins.Dispose();
                Input.Dispose();
                Rows.Dispose();
                Rays.Dispose();
            }
        }

        /// <summary>Initializes a new instance of the <see cref="Answers"/> class, holding no storage until a call sizes it.</summary>
        /// <param name="allocator">The native allocator the buffers take their storage from, or <see langword="null"/> for the process's.</param>
        /// <param name="account">The volume's host account for the staging buffers through device retirement.</param>
        internal Answers(IAllocator? allocator, Puck.Hosting.Jobs.MemoryAccount account) {
            m_owner = account.CreateOwner(name: "sdf.mesh-gi.probe-staging", memoryClass: MemoryClass.Fixed);
            Rows = new OwnedBuffer<uint>(allocator: allocator, observer: m_owner);
            m_placement = new(allocator, m_owner);
            m_placementSlots = new(allocator, m_owner);
            Parts = new OwnedBuffer<uint>[SdfGpuWork.SlotCount];
            for (var ring = 0; ring < Parts.Length; ring++) { Parts[ring] = new(allocator, m_owner); }
            for (var stage = 0; stage < Stages; stage++) { m_stages[stage] = new(allocator, m_owner); }
        }
        /// <summary>Gets the rows a call returns, in order.</summary>
        internal OwnedBuffer<uint> Rows { get; }
        /// <summary>Gets the arrays a call's parts answer into, part k into entry k mod <see cref="SdfGpuWork.SlotCount"/>.</summary>
        internal OwnedBuffer<uint>[] Parts { get; }
        // The coordinator places one batch at a time. Each round reads both planes
        // and every slot until its last part answers, even if the volume detaches.
        internal (Memory<Vector4> Origins, Memory<Vector4> Parameters, Memory<uint> Slots) BeginPlacement(int count) {
            m_placement.Resize(checked(count * 2), clear: false, preserve: false);
            m_placementSlots.Resize(count, clear: false, preserve: false);
            var planes = m_placement.Memory;
            return (planes[..count], planes[count..], m_placementSlots.Memory);
        }

        // A selection finishes before its batch starts relighting. The stage is then borrowed
        // until that relight answers. A relight skips some words, so starts with cleared rows.
        internal Stage BeginStage(int index, int count, bool relight) {
            var stage = m_stages[index];
            stage.Origins.Resize(count, clear: relight, preserve: false);
            stage.Input.Resize(count * (relight ? SdfMeshProbeRelight.InputWords : SdfMeshProbeRelight.SelectionInputWords), clear: relight, preserve: false);
            if (relight) { stage.Rays.Resize(count, clear: false, preserve: false); }
            return stage;
        }
        /// <summary>Frees every buffer's storage, keeping each usable for a later call; only with no call in flight.</summary>
        internal void Free() {
            Rows.Free();
            m_placement.Free();
            m_placementSlots.Free();
            foreach (var stage in m_stages) { stage.Free(); }
            foreach (var part in Parts) { part.Free(); }
        }
        /// <inheritdoc/>
        public void Dispose() {
            Rows.Dispose();
            m_placement.Dispose();
            m_placementSlots.Dispose();
            foreach (var stage in m_stages) { stage.Dispose(); }
            foreach (var part in Parts) { part.Dispose(); }
            m_owner.Dispose();
        }
    }
    // Whether the coordinator's latest TryFinish stopped at an answer (Awaiting) and it has not finished a call since.
    private bool m_awaitsDevice;
    /// <summary>Gets whether the coordinator waits on the answer of a job it submitted: its latest
    /// <see cref="TryFinish"/> stopped at one and it parked on it, so the volume's trace waits for the device, not for host
    /// work. Safe to read from any thread.</summary>
    internal bool AwaitsDevice => Volatile.Read(location: ref m_awaitsDevice);
    /// <summary>Describes what the coordinator waits on while it waits for the device (<see cref="AwaitsDevice"/>), for the
    /// volume's settling term: why the latest take refused the head query (the tables binding no background work, a scene
    /// upload under way, its scene's meshes not resident, the allowance) and the queries pending and in flight; null while
    /// it waits on nothing. Every figure is a moment's state, never a running total, so a reading that grows between two
    /// captures names work that grew. It takes no lock, since the volume reads it under its own gate, which a take holds
    /// this client's gate across, so it reads a moment's state that may be torn. Safe to read from any thread.</summary>
    internal string? DescribeWait() => (AwaitsDevice
        ? FormattableString.Invariant($"device:{Volatile.Read(location: ref m_takeRefusal)}:pending={m_pending.Count}:in-flight={Volatile.Read(location: ref m_inFlight)}")
        : null);
    // A part submitted while the client stops is answered cancelled, as every pending job is, so its coordinator's window
    // never waits on a job that cannot be taken.
    private Task<Memory<uint>> SubmitAsync(Job job) {
        lock (m_gate) {
            if (m_stopping || m_disposed) {
                job.Scene.Dispose();
                if (job.Step is { } step) { Lose(step: step); }
                job.Answer.TrySetCanceled();
                return job.Answer.Task;
            }
            job.SubmittedAt = Stopwatch.GetTimestamp();
            job.SubmittedFrame = m_tables.GpuWork.FramesPassed;
            m_pending.Enqueue(job);
        }
        m_tables.GpuWork.Wake();
        return job.Answer.Task;
    }
    // Answers a job cancelled that was never taken, or was handed back. A publish step that will not run ends its
    // publication (Lose). Under the gate.
    private void Cancel(Job job) {
        job.Scene.Dispose();
        m_volume.Counters.Add(SdfMeshIrradiance.GpuCancelled, 1);
        if (job.Step is { } step) { Lose(step: step); }
        job.Answer.TrySetCanceled();
        WakeCoordinator(job: job);
    }
    // Wakes the coordinator a part of one of its calls answers, which may be parked on it (SdfMeshIrradiance.WakeTrace):
    // a lock-free hand-off that at most submits the coordinator's next unit to the pool, so any thread that answers a job,
    // this client's gate held or not, may call it. A query asked alone (a camera sample, a record read) wakes nothing.
    private void WakeCoordinator(Job job) {
        if (job.Call is not null) { m_volume.WakeTrace(); }
    }
    // The answers of a coordinator that stopped with parts of its calls still in the window (its volume was disposed
    // mid-call, SdfMeshIrradiance.AbandonTrace): each part writes into them as it completes, so they are released only
    // as this client is disposed, after its service has abandoned every job it still held. Under the gate.
    private readonly List<Answers> m_orphans = [];

    /// <summary>Takes the answers of a coordinator that stopped while parts of its calls were still in flight, which they
    /// write into as they complete: released as this client is disposed, after every job is answered or abandoned, or at
    /// once where nothing is in flight. Called by the coordinator as it stops, so it reads the window as its own.</summary>
    /// <param name="answers">The answers.</param>
    internal void Orphan(Answers answers) {
        lock (m_gate) {
            if (!m_disposed && (m_window.Count > 0)) {
                m_orphans.Add(item: answers);
                return;
            }
        }
        answers.Dispose();
    }

    // Takes a scene that exports the words the published scene holds (SdfMeshIrradianceScene.SameGpuContent) as the
    // published one, releasing the claim on the scene it replaces: a scene trimmed of retained geometry needs no upload,
    // and the untrimmed scene's geometry is freed.
    internal void Adopt(SdfMeshIrradianceScene scene) {
        lock (m_gate) { AdoptLocked(scene: scene); }
    }
    private void AdoptLocked(SdfMeshIrradianceScene scene) {
        if (m_stopping || m_disposed || ReferenceEquals(m_scene, scene) || !SdfMeshIrradianceScene.SameGpuContent(m_scene, scene)) { return; }
        m_scene!.Dispose();
        m_scene = scene.Acquire();
        m_sceneAdoptions++;
    }
    private long m_sceneAdoptions;
    // What every query waits on before it can run, for the camera sample's read-back (SdfMeshIrradiance.CameraSampleWait):
    // "scene-upload" while a scene uploads, "scene" before the first stands, or null once one does.
    internal string? SceneWait {
        get { lock (m_gate) { return (m_sceneUpload is not null) ? "scene-upload" : (m_scene is null) ? "scene" : null; } }
    }

    // A scene chunk is cut at SdfGpuWork.UploadChunkBytes before any take, the least any allowance is. Queries are taken
    // in the order they were submitted, several at a time across the service's slots (m_inFlight), but a scene upload
    // starts only when none is in flight and no query is taken while it runs, and an exclusive query runs alone. Every
    // job is cut to the live frame allowance, a held frame's too: the coordinator cuts queries before any take knows
    // whose frame it serves, and a structure build held to the same span keeps a held frame's submissions as short.
    /// <inheritdoc/>
    /// <remarks>While the volume owes the views light (<see cref="SdfMeshIrradiance.OwesViews"/>) every job it has serves
    /// that light.</remarks>
    public bool OwesAll => m_volume.OwesViews;
    public bool TryTake(SdfWorldTables tables, int uploadBytes, SdfGpuWorkAllowance allowance, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out object? job, out double estimatedSeconds) {
        job = null;
        estimatedSeconds = 0;
        lock (m_gate) {
            m_raysStand = RaysStandLocked;
            if (m_exclusive) { return Refused(reason: "exclusive"); }
            if (!tables.BindsBackgroundWork) { return Refused(reason: "unbound"); }
            if (ServeSceneUpload()) {
                if (!m_uploadStalled) { return Refused(reason: "scene-upload"); }
                // The upload's end stop (UploadStalled): the head that began it is cancelled, so its coordinator lists
                // again and the next head begins the upload afresh once the withdrawn one has stopped.
                m_uploadStalled = false;
                // A publish step never begins an upload, and is never cancelled for one.
                if (m_pending.TryPeek(out var stalled) && (stalled.Step is null)) {
                    _ = m_pending.Dequeue();
                    m_waiting = null;
                    Cancel(job: stalled);
                }
                return Refused(reason: "scene-upload-stalled");
            }
            if (m_sceneStore?.Carrying ?? false) { return Refused(reason: "scene-carry"); }
            if (TryTakeStructures(allowance: (allowance with { Seconds = Math.Min(val1: allowance.Seconds, val2: FrameAllowanceSeconds) }), job: out job, estimatedSeconds: out estimatedSeconds, tables: tables)) { return true; }
            // A publish step handed back for want of room is the head until it runs: nothing was recorded after it.
            if (m_retry is { } retried) { return TryTakeStep(allowance: allowance, estimatedSeconds: out estimatedSeconds, job: out job, pending: retried, step: retried.Step!); }
            if (!m_pending.TryPeek(out var pending)) { return Refused(reason: "none"); }
            if (pending.Step is { } step) { return TryTakeStep(allowance: allowance, estimatedSeconds: out estimatedSeconds, job: out job, pending: pending, step: step); }
            // Two admission doors: a job that reads the volume's publication (a relight, a selection, a camera sample, a
            // record read) stands while its scene and publication do; a trace or structure job, while its scene does. A
            // publish step, the one job that writes the publication, has its own (TryTakeStep).
            if (!((pending.Batch is not null || pending.Selection || pending.CameraSample || pending.RecordSlots is not null) ? m_volume.KeepsGpuCommit(pending.Scene, pending.Publication) : m_volume.KeepsGpuScene(pending.Scene)) ||
                ((pending.CameraSample || pending.RecordSlots is not null) && !HoldsFeedbackOf(query: pending))) {
                m_pending.Dequeue();
                m_waiting = null;
                m_feedbackRefusedAt = null;
                Cancel(job: pending);
                if (m_pending.Count > 0) { m_tables.GpuWork.Wake(); }
                return Refused(reason: "cancelled");
            }
            if (!tables.TryProbeScene(pending.Scene, out var placements, out var meshes, out var version, out var unplaced)) {
                m_feedbackRefusedAt = null;
                // The volume builds a scene only from meshes whose words stand (SdfMeshIrradiance.TraceDraws), so a scene
                // that names one that does not stand names one the region took back since, and the region's copies in
                // flight settle at its next upload. A head that waits past AdmissionWait is cancelled like any obsolete
                // job, so its coordinator and the camera sample behind it are never held without bound; the coordinator
                // lists again on its next grant and asks for the scene as it then stands.
                if (!ReferenceEquals(m_waiting, pending)) { m_waiting = pending; m_waitingSince = m_volume.Time.GetTimestamp(); }
                else if (m_volume.Time.GetElapsedTime(m_waitingSince) >= AdmissionWait) {
                    m_pending.Dequeue();
                    m_waiting = null;
                    m_feedbackRefusedAt = null;
                    // A scene whose own meshes stayed unbound this long makes the volume build it again from the meshes
                    // that stand now, whatever its draws' key says, so the next head names a scene the region holds.
                    if (unplaced) { m_volume.NoteScenePlacement(scene: pending.Scene, placed: false); }
                    Cancel(job: pending);
                    // Every query queued on the same scene would wait out its own AdmissionWait on what bound none of it,
                    // a camera sample among them, so they are cancelled with the head and asked again of the rebuilt scene.
                    if (unplaced) { CancelQueuedOn(scene: pending.Scene); }
                    if (m_pending.Count > 0) { m_tables.GpuWork.Wake(); }
                }
                return Refused(reason: (unplaced ? "scene-placement" : "region-copies"));
            }
            m_waiting = null;
            m_volume.NoteScenePlacement(scene: pending.Scene, placed: true);
            AdoptLocked(scene: pending.Scene);
            // A changed mesh roster need not move any of this scene's addresses.
            if (ReferenceEquals(m_scene, pending.Scene) && m_placementVersion != version && pending.Scene.MatchesGpuPlacements(placements, m_scenePlacements)) {
                m_placementVersion = version;
            }
            // A scene is replaced only with no query in flight, and none is taken while it uploads, so no slot
            // descriptor or region is changed while a query reads it.
            if (!ReferenceEquals(m_scene, pending.Scene) || m_placementVersion != version) {
                if (m_inFlight == 0) { BeginSceneUpload(scene: pending.Scene, placements: placements, version: version); }
                return Refused(reason: "scene-replace");
            }
            var exclusive = Exclusive(query: pending);
            if (exclusive && (m_inFlight != 0)) { return Refused(reason: "exclusive-waits"); }
            // What can throw (a ray pipeline's poll can report a lost device) runs while the job is still queued, where a
            // device loss's teardown finds and answers it. The path it picks prices the job.
            var top = pending.RecordSlots is null ? TopFor(query: pending) : null;
            // The coordinator cut the query to the whole frame allowance: while work is queued it waits for room, which
            // its price asks the service to hold.
            var price = pending.RecordSlots is { } readSlots ? m_recordReadRate.SecondsOf((long)readSlots.Length * ReadRecordWords * sizeof(uint)) :
                RateOf(kind: KindOf(pending), rays: (top is not null)).SecondsOf(units: UnitsOf(pending));

            if (!allowance.Admits(seconds: price)) {
                estimatedSeconds = price;
                m_refusedPrice += price;
                m_refusedRoom += allowance.Seconds;
                return Refused(reason: "allowance");
            }
            pending.Meshes = meshes;
            if (!pending.Lighting.IsEmpty && !pending.Selection && !pending.CameraSample && !HoldsFeedbackOf(query: pending)) {
                if (m_feedbackRefusedAt is { } refused && m_volume.Time.GetElapsedTime(refused) < SdfGpuWork.DeferralRetry) {
                    return Refused(reason: "feedback-refused");
                }
                // A relayout, for a new size or a new era, gives the old table back before it makes the new one, so the
                // two never stand at once within the device budget: the old retires once no job in flight records against
                // it and no view's World set binds it (RetireBackgroundResource), and the new is made at the first take
                // after the retirement released it (m_feedbackRetiring).
                if (m_feedback is { } old) {
                    if (m_inFlight != 0) { return Refused(reason: "feedback-relayout"); }
                    m_feedback = null;
                    m_feedbackWords = 0;
                    m_feedbackRetiring = true;
                    tables.RetireBackgroundResource(replaced: old, released: m_feedbackReleased ??= () => Volatile.Write(location: ref m_feedbackRetiring, value: false));
                    return Refused(reason: "feedback-retiring");
                }
                if (Volatile.Read(location: ref m_feedbackRetiring)) { return Refused(reason: "feedback-retiring"); }
                // A slot of the service is the region's slot its job flushes through (Record), so a ring block is
                // rewritten only once the job that last staged through it completed. The region keeps no host copy: each
                // relight job hands it its own updates (Record).
                GpuRegion replacement;
                // The take runs on the frame thread, which never makes a device memory block: one not made yet refuses as
                // deferred, and the take asks again after the deferral's retry.
                try {
                    using (GpuMemoryProvisioning.Defer()) {
                        replacement = tables.CreateProbeRegion("probe-feedback", checked((int)FeedbackBytes(volumeWords: pending.VolumeWords)), SdfGpuWork.SlotCount, hostCopyBytes: 0);
                    }
                } catch (GpuMemoryRefusedException) {
                    m_feedbackRefusedAt = m_volume.Time.GetTimestamp();
                    return Refused(reason: "feedback-refused");
                }
                m_feedback = replacement;
                m_feedbackWords = pending.VolumeWords;
                m_feedbackPublication = pending.Publication;
                m_feedbackGeneration = 0L;
                m_feedbackClearOwed = true;
            }
            m_feedbackRefusedAt = null;
            // Admission grows the flying set, which can throw, while the job is still queued.
            var serial = Admit();

            m_takeRefusal = "taken";
            m_pending.Dequeue();
            m_inFlight++;
            pending.TakenAt = Stopwatch.GetTimestamp();
            pending.Price = price;
            pending.TakenFrame = m_tables.GpuWork.FramesPassed;
            pending.Serial = serial;
            pending.Top = top;
            pending.Exclusive = exclusive;
            m_exclusive = exclusive;
            job = pending;
            estimatedSeconds = price;
            return true;
        }
    }
    // Cancels every queued query whose scene exports the words a scene the region could not bind exports, keeping the
    // rest in their order, and every publish step, which binds no scene. Under the gate.
    private void CancelQueuedOn(SdfMeshIrradianceScene scene) {
        for (var left = m_pending.Count; (left > 0); left--) {
            var queued = m_pending.Dequeue();

            if ((queued.Step is null) && SdfMeshIrradianceScene.SameGpuContent(first: queued.Scene, second: scene)) { Cancel(job: queued); } else { m_pending.Enqueue(item: queued); }
        }
    }
    // Why the latest take refused (TryTake), or "taken": what DescribeWait prints of a coordinator whose head query waits.
    // Under the gate.
    private string m_takeRefusal = "unasked";
    // The refusals of each reason since the client was made, which DescribeJobs prints: what held the takes the
    // round trips' take times (GpuJobTakeNanoseconds) waited on. Under the gate.
    private readonly Dictionary<string, long> m_takeRefusals = new(comparer: StringComparer.Ordinal);
    // The prices the allowance refused and the room it had left, summed in seconds. Under the gate.
    private double m_refusedPrice;
    private double m_refusedRoom;
    private bool Refused(string reason) {
        m_takeRefusal = reason;
        if (reason != "none") { m_takeRefusals[reason] = (m_takeRefusals.GetValueOrDefault(key: reason) + 1L); }
        return false;
    }
    // Whether a query replaces, clears or fills state every query shares as it records (FitHitCache, the camera-sample cache's
    // fill, the feedback volume's size, its batch's stage's size), and so runs alone (m_exclusive). Under the gate, as
    // TryTake decides; Record makes the change on the same thread before any other take. A stage is replaced only by a
    // relight of the batch that owns it, alone, so the step that read its last batch has completed.
    private bool Exclusive(Job query) {
        if (query.RecordSlots is not null) { return true; }
        if ((query.HitCapacity != 0) && (m_hitCacheOwed || m_hitCache.NeedsFit(HitCacheBytes(query.HitCapacity)))) { return true; }
        if (query.CameraSample) { return m_cameraSampleCache.NeedsFit(CameraSampleCacheBytes(query)); }
        if (query.Batch is { } batch) { return (m_feedbackClearOwed || !HoldsFeedbackOf(query: query) || m_stages[batch.Stage].NeedsFit(BatchOutputBytes(batch.Probes))); }
        return false;
    }
    // Whether the feedback table stands for a query's volume: made for its size and its publication. Under the gate.
    private bool HoldsFeedbackOf(Job query) => ((m_feedback is not null) && (m_feedbackWords == query.VolumeWords) && (m_feedbackPublication == query.Publication));
    // The bytes of the service's caches: the one statement of their sizes, which the residency's lighting reservation
    // reads too (SdfMeshIrradiance.Reserve).
    internal static ulong HitCacheBytes(uint capacity) => (ulong)capacity * SdfMeshProbeRelight.CacheWords * sizeof(uint);
    internal static ulong CameraSampleCacheBytes(int origins) => (ulong)origins * (1 + SdfMeshProbeDepth.HitWords) * 4;
    // A part's slots run from its first (CameraSampleFirst) to its last origin's: the cache holds every part's.
    private static ulong CameraSampleCacheBytes(Job query) => CameraSampleCacheBytes(origins: (CameraSampleFirst(query) + query.Origins.Length));
    // The camera-sample cache slot of a part's first origin: its one input word, which the kernel adds to its group's index.
    private static int CameraSampleFirst(Job query) => (int)query.Input.Span[0];
    internal static ulong BatchOutputBytes(int probes) => (ulong)probes * SdfMeshProbeRelight.ResultWords * sizeof(uint);
    // The feedback table's bytes for a volume of `volumeWords` record words: every slot's record, then its traced-light
    // list in the list plane (SdfMeshIrradianceProbe.TableWords).
    internal static ulong FeedbackBytes(int volumeWords) => ((ulong)SdfMeshIrradianceProbe.TableWords(slots: (volumeWords / SdfMeshIrradianceProbe.ProbeWords)) * sizeof(uint));

    public void Record(object job, in SdfGpuWorkRecording recording) {
        if (job is StructureJob structures) { RecordStructures(job: structures, recording: in recording); return; }
        var query = (Job)job;
        if (query.RecordSlots is not null) { RecordRead(query, in recording); return; }
        if (query.Step is not null) { RecordPublish(query: query, recording: in recording); return; }
        var slot = m_slots[recording.Slot];
        var compute = !query.Lighting.IsEmpty;
        var relight = compute && !query.Selection && !query.CameraSample;
        var kernel = KernelOf(query: query);
        var pipeline = m_tables.Pipeline(kernel);
        var layout = compute ? SdfWorldInterfaces.ProbeRelightLayout : SdfWorldInterfaces.ProbeTraceLayout;
        var set = compute ? slot.RelightSet : slot.Set;
        // A query TryTake gave a top level dispatches its kernel's ray-query variant over a set of the variant's interface,
        // holding every buffer the software set holds and the top level; the helper kernels around it keep the software
        // set, whose layout theirs is.
        var top = query.Top;
        var raysLayout = compute ? SdfWorldInterfaces.ProbeRelightRaysLayout : SdfWorldInterfaces.ProbeTraceRaysLayout;
        var raysSet = (top is null) ? 0 : (compute ? slot.RaysRelightSet : slot.RaysSet);
        var tracedKernel = (top is null) ? kernel : SdfKernelSet.RaysOf(kernel: kernel);
        var traced = (top is null) ? pipeline : m_tables.Pipeline(tracedKernel);
        var bytes = (ulong)query.Origins.Length * (ulong)(query.CameraSample ? SdfMeshProbeRelight.CameraSampleOutputWords : query.Selection || query.VisibilityOnly ? 1 : relight ? SdfMeshProbeRelight.ResultWords : SdfMeshProbeTrace.PlacementWords) * 4;
        // A relight's slices write their partial sums behind the results and the fault word, where the readback never
        // reaches (sdf-probe-relight, sdf-probe-combine).
        var partialBytes = relight ? (ulong)query.Origins.Length * SdfMeshProbeRelight.Slices * SdfMeshProbeRelight.PartialWords * 4 : 0UL;
        // The slot's buffers are the service's, which reserves them: every one the job holds, its readback included, is
        // asked for here, then the client's own caches, before anything consumes state (the feedback region's copy), so a
        // job the device has no room for is handed back whole.
        var originBytes = (ulong)(query.Origins.Length + query.Placement.Length) * 16;
        var originTable = recording.HostBuffer(part: "origins", bytes: originBytes, usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit);
        // In granules, so a slot whose jobs grow a little each (a trace cut to a rising allowance) keeps one buffer across
        // them rather than making a heap for every step.
        var hits = recording.DeviceBuffer(part: "hits", bytes: bytes + 4 + partialBytes, usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Granule);
        var identities = recording.DeviceBuffer(part: "identities", bytes: 8, usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit);
        var input = compute ? recording.HostBuffer(part: "input", bytes: (ulong)MemoryMarshal.AsBytes(query.Input.Span).Length, usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit) : null;
        var lighting = compute ? recording.HostBuffer(part: "lighting", bytes: (ulong)MemoryMarshal.AsBytes(query.Lighting.Span).Length, usage: GpuBufferUsage.Storage, sizing: GpuBufferSizing.Fit) : null;
        var work = compute ? recording.DeviceBuffer(part: "work", bytes: (ulong)(query.Origins.Length + 3) * 4, usage: GpuBufferUsage.Storage | GpuBufferUsage.Indirect, sizing: GpuBufferSizing.Fit) : null;
        recording.ReserveReadback(bytes: bytes + 4);
        var command = recording.CommandBuffer;
        if (query.CameraSample) {
            if (m_cameraSampleCache.Fit(CameraSampleCacheBytes(query))) { Array.Clear(m_cameraSampleFilled); }
            // A slot holds nothing until a camera-sample job that filled it completes (Complete), so until then every job
            // that samples it traces it: one handed back unsubmitted leaves it unfilled.
            var origins = query.Origins.Span;
            var first = CameraSampleFirst(query);
            for (var i = 0; i < origins.Length; i++) {
                var cached = first + i;
                if (((cached >> 6) >= m_cameraSampleFilled.Length) || ((m_cameraSampleFilled[cached >> 6] & (1UL << cached)) == 0)) { origins[i].W = 1; }
            }
        }
        if (query.HitCapacity != 0) { FitHitCache(query, query.HitCapacity, command); }
        if (query.Batch is { } batch) { _ = m_stages[batch.Stage].Fit(BatchOutputBytes(batch.Probes)); }
        // The relight interface binds the masks, which only a publish step writes (RecordPublish).
        if (compute) { FitLights(bytes: ((ulong)SdfMeshProbeLightMasks.HeaderWords * sizeof(uint))); }
        originTable.Write<Vector4>(query.Origins.Span);
        if (!query.Placement.IsEmpty) { originTable.Write<Vector4>(query.Placement.Span, (ulong)query.Origins.Length * 16); }
        // New device feedback reads as unwritten until measured batches commit. The first clear is exclusive and stays
        // owed until its fence completes; abandoning an unsubmitted clear never certifies initialized storage. The table
        // is new (TryTake makes one for each size and era), so no earlier submission reads it and the clear waits on none.
        if (relight) {
            if (m_feedbackClearOwed) {
                var buffer = m_feedback!.Buffer(0);
                recording.Recorder.TransitionBuffer(recording.CommandBuffer, buffer.BufferHandle,
                    GpuAccess.None, GpuAccess.CopyWrite, GpuStage.TopOfPipe, GpuStage.Transfer);
                recording.Recorder.ClearStorageBuffer(recording.CommandBuffer, buffer.BufferHandle, FeedbackBytes(volumeWords: m_feedbackWords));
                recording.Recorder.TransitionBuffer(recording.CommandBuffer, buffer.BufferHandle,
                    GpuAccess.CopyWrite, GpuAccess.ShaderRead, GpuStage.Transfer, SdfWorldTables.TableReaders);
                query.ClearsFeedback = true;
            }
        }
        Bind(SdfKernelInterfaces.ProbeScene, m_sceneStore!.Buffer, 4);
        Bind(SdfWorldPackage.MeshRegion, query.Meshes!, 4);
        Bind(SdfKernelInterfaces.ProbeOrigins, originTable, 16, sizeBytes: originBytes);
        Bind(SdfKernelInterfaces.ProbeDirections, m_directions, 16);
        Bind(SdfKernelInterfaces.ProbeHitsWritten, hits, 4, written: true);
        if (compute) {
            input!.Write<byte>(MemoryMarshal.AsBytes(query.Input.Span));
            lighting!.Write<byte>(MemoryMarshal.AsBytes(query.Lighting.Span));
            Bind(SdfKernelInterfaces.ProbeInput, input, 4);
            Bind(SdfKernelInterfaces.ProbeLighting, lighting, 16);
            Bind(SdfWorldPackage.MeshIrradiance, m_feedback?.Buffer(0) ?? m_tables.DummyBuffer, 4);
            Bind(SdfKernelInterfaces.ProbeWorkWritten, work!, 4, written: true);
            Bind(SdfKernelInterfaces.ProbeWork, work!, 4);
            Bind(SdfKernelInterfaces.ProbeCacheWritten, query.CameraSample ? m_cameraSampleCache.Buffer! : m_hitCache.Buffer!, 4, written: true);
            Bind(SdfKernelInterfaces.ProbeCache, query.CameraSample ? m_cameraSampleCache.Buffer! : m_hitCache.Buffer!, 4);
            Bind(SdfKernelInterfaces.ProbeLightsWritten, m_lights.Buffer!, 4, written: true);
            Bind(SdfKernelInterfaces.ProbeTrailingLightsWritten, TrailingLights ?? m_lights.Buffer!, 4, written: true);
            Bind(SdfKernelInterfaces.ProbeDestinations, m_directions, 4);
        } else { Bind(SdfKernelInterfaces.ProbeIdentitiesWritten, identities, 8, written: true); }
        if (top is not null) {
            m_structures!.WriteDescriptor(binding: SdfKernelInterfaces.ResourceOf(raysLayout, SdfKernelInterfaces.ProbeStructure).Binding, descriptorSetHandle: raysSet, structure: top.Structure);
        }
        var recorder = recording.Recorder;
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: hits.BufferHandle,
            sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer);
        recorder.CopyBuffer(commandBufferHandle: command, sourceBufferHandle: m_zero.BufferHandle,
            destinationBufferHandle: hits.BufferHandle, sizeBytes: 4, destinationOffsetBytes: bytes);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: hits.BufferHandle,
            sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: identities.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        if (query.CameraSample) {
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: m_cameraSampleCache.Buffer!.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        }
        if (relight) {
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: m_hitCache.Buffer!.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            var cache = m_tables.Pipeline(SdfKernel.ProbeCache);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: cache.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: (uint)ShaderInterfaceGroup.Pass, pipelineLayoutHandle: cache.LayoutHandle);
            recorder.Dispatch(command, (uint)query.Origins.Length, 1, 1);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: hits.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: m_hitCache.Buffer!.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: work!.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead | GpuAccess.IndirectCommandRead, sourceStageMask: GpuStage.ComputeShader | GpuStage.DrawIndirect,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            var compact = m_tables.Pipeline(SdfKernel.ProbeCompact);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: compact.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: (uint)ShaderInterfaceGroup.Pass, pipelineLayoutHandle: compact.LayoutHandle);
            recorder.Dispatch(command, 1, 1, 1);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: work.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.IndirectCommandRead, destinationStageMask: GpuStage.ComputeShader | GpuStage.DrawIndirect);
        }
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: traced.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: ((top is null) ? set : raysSet),
            group: (uint)ShaderInterfaceGroup.Pass, pipelineLayoutHandle: traced.LayoutHandle);
        // The traced kernel reads the published scene's root words at the base it is pushed: every residency's scene
        // shares the probe scenes' buffer (sdfProbeRootWord).
        recorder.PushIndex(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, index: (uint)m_sceneExport!.Prefix,
            pipelineLayoutHandle: traced.LayoutHandle, stageFlags: GpuShaderStage.Compute);
        if (relight) {
            recorder.DispatchIndirect(command, work!.BufferHandle, 0);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: hits.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead | GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            var combine = m_tables.Pipeline(SdfKernel.ProbeCombine);
            recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: combine.Handle);
            recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: (uint)ShaderInterfaceGroup.Pass, pipelineLayoutHandle: combine.LayoutHandle);
            recorder.Dispatch(command, (uint)query.Origins.Length, 1, 1);
        } else {
            recorder.Dispatch(commandBufferHandle: command,
                groupCountX: (uint)(query.VisibilityOnly ? query.Origins.Length.CeilingDivide(SdfMeshProbeTrace.GroupSize) : query.Origins.Length), groupCountY: 1, groupCountZ: 1);
        }
        recording.CopyToReadback(hits, bytes + 4);
        if (!query.CacheSlots.IsEmpty) {
            // Each origin's hits land behind its cache slot's two token words, which the adopting relight's cache pass
            // stamps. The readback left the hits a transfer source, which they are again after the scatter reads them.
            var cache = m_hitCache.Buffer!;
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: hits.BufferHandle,
                sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: cache.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
            _ = m_scatter.RecordScatter(commandBuffer: command, slot: recording.Slot, recording: ScatterHits, source: hits, destination: cache,
                destinationRows: RowsOf(words: query.CacheSlots.Span, count: query.CacheSlots.Length, stride: 1, offset: 0),
                rowWords: SdfMeshProbeDepth.HitWords, sourceStrideWords: SdfMeshProbeTrace.PlacementWords,
                destinationStrideWords: SdfMeshProbeRelight.CacheWords, destinationBaseWord: 2);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: cache.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: hits.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
        }
        if (query.Batch is { } staged) {
            // The readback left the results a transfer source too. The stage rests as a transfer source between jobs, so
            // the batch's publish step reads every job's rows after the barrier that ended each copy.
            var stage = m_stages[staged.Stage].Buffer!;
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: stage.BufferHandle,
                sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.CopyWrite, destinationStageMask: GpuStage.Transfer);
            recorder.CopyBuffer(command, hits.BufferHandle, stage.BufferHandle, bytes, 0UL, (ulong)query.First * SdfMeshProbeRelight.ResultWords * sizeof(uint));
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: stage.BufferHandle,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
        }

        void Bind(string name, IGpuBuffer buffer, uint stride, bool written = false, ulong? sizeBytes = null) {
            var boundBytes = (sizeBytes ?? buffer.SizeBytes);
            var resource = SdfKernelInterfaces.ResourceOf(layout, name);
            m_gpu.Bindings.WriteBuffer(binding: resource.Binding, bufferHandle: buffer.BufferHandle, bufferSize: boundBytes,
                descriptorSetHandle: set, elementStride: stride, kind: written ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer);
            if (top is not null) {
                m_gpu.Bindings.WriteBuffer(binding: SdfKernelInterfaces.ResourceOf(raysLayout, name).Binding, bufferHandle: buffer.BufferHandle, bufferSize: boundBytes,
                    descriptorSetHandle: raysSet, elementStride: stride, kind: written ? GpuBindingKind.ReadWriteBuffer : GpuBindingKind.ReadOnlyBuffer);
            }
        }
    }

    // Sizes the hit cache to the volume's tier (SdfMeshIrradiance.GpuHitCapacity). A job that replaces or clears it is
    // exclusive (TryTake), so every earlier job's fence has signaled and no recorded work reads the cache it replaces.
    // A new cache is cleared, so its
    // token words match no allocation token, and left readable by compute. The clear stays owed until a job that
    // recorded it completes (Complete): a job handed back unsubmitted discarded it, and the next job clears again.
    private void FitHitCache(Job query, uint capacity, nint command) {
        var bytes = HitCacheBytes(capacity: capacity);
        // The old cache goes before the new is made, so a relayout never holds both at once.
        m_hitCacheOwed |= m_hitCache.Refit(bytes);
        if (!m_hitCacheOwed) { return; }
        query.ClearsHitCache = true;
        var recorder = m_gpu.Recorder;
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: m_hitCache.Buffer!.BufferHandle,
            sourceAccessMask: GpuAccess.None, sourceStageMask: GpuStage.TopOfPipe,
            destinationAccessMask: GpuAccess.TransferWrite, destinationStageMask: GpuStage.Transfer);
        recorder.ClearStorageBuffer(commandBufferHandle: command, bufferHandle: m_hitCache.Buffer!.BufferHandle, sizeBytes: bytes);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: m_hitCache.Buffer!.BufferHandle,
            sourceAccessMask: GpuAccess.TransferWrite, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
    }

    // Scatters each accepted row of a publish step from its batch's stage to where readers find it: its record into the
    // feedback volume at its destination slot, its traced-light list into the volume's list plane, and its relight
    // output into its hit slot's cached result: one dispatch apiece whatever the rows number, and nothing for a row whose
    // destination is negative. The views read the table as well as the relights (SdfWorldTables.PublishMeshIrradiance):
    // one queue carries both, so the barriers order the scatters after every earlier read in the views' stages and hand
    // the table to those stages after them. The stage rests as a transfer source between jobs, as it is again after the
    // scatters read it.
    private void RecordScatters(SdfMeshProbePublishStep step, IGpuRecorder recorder, nint command, int slot) {
        var source = m_stages[step.Stage].Buffer!;
        var destination = m_feedback!.Buffer(0);
        var cache = m_hitCache.Buffer!;
        var destinations = step.Destinations.AsSpan(start: 0, length: step.Count);

        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: source.BufferHandle,
            sourceAccessMask: GpuAccess.TransferRead, sourceStageMask: GpuStage.Transfer,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: cache.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: destination.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: SdfWorldTables.TableReaders,
            destinationAccessMask: GpuAccess.ShaderWrite, destinationStageMask: GpuStage.ComputeShader);
        _ = m_scatter.RecordScatter(commandBuffer: command, slot: slot, recording: ScatterRecords, source: source, destination: destination,
            destinationRows: destinations, rowWords: SdfMeshIrradianceProbe.ProbeWords, sourceStrideWords: SdfMeshProbeRelight.ResultWords,
            destinationStrideWords: SdfMeshIrradianceProbe.ProbeWords, sourceBaseWord: SdfMeshProbeRelight.OutputWords);
        // Each probe's traced-light list lands in the volume's list plane, from which the mask kernel keys it.
        _ = m_scatter.RecordScatter(commandBuffer: command, slot: slot, recording: ScatterLists, source: source, destination: destination,
            destinationRows: destinations, rowWords: SdfMeshIrradianceProbe.LightWords, sourceStrideWords: SdfMeshProbeRelight.ResultWords,
            destinationStrideWords: SdfMeshIrradianceProbe.LightWords, sourceBaseWord: SdfMeshProbeRelight.LightsOutputWord,
            destinationBaseWord: (uint)SdfMeshIrradianceProbe.ListPlaneWord(slots: (step.VolumeWords / SdfMeshIrradianceProbe.ProbeWords)));
        // The history a later relight of the probe compares against changes with the record, in the same step.
        _ = m_scatter.RecordScatter(commandBuffer: command, slot: slot, recording: ScatterResults, source: source, destination: cache,
            destinationRows: RowsOf(words: step.HitSlots, count: destinations.Length, stride: 1, offset: 0, destinations: destinations),
            rowWords: SdfMeshProbeRelight.OutputWords, sourceStrideWords: SdfMeshProbeRelight.ResultWords,
            destinationStrideWords: SdfMeshProbeRelight.CacheWords, destinationBaseWord: SdfMeshProbeRelight.CacheResultWord);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: destination.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: SdfWorldTables.TableReaders);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: cache.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: GpuStage.ComputeShader);
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: source.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderRead, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.TransferRead, destinationStageMask: GpuStage.Transfer);
    }
    // Each probe's cache slot as a scatter's destination row: the word at `offset` of its `stride` words, or none where
    // `destinations` names no slot for the probe. The rows stay valid until the next call.
    private ReadOnlySpan<int> RowsOf(ReadOnlySpan<uint> words, int count, int stride, int offset, ReadOnlySpan<int> destinations = default) {
        ArrayCapacity.EnsureLength(ref m_scatterRows, count);
        for (var row = 0; (row < count); row++) {
            m_scatterRows[row] = ((!destinations.IsEmpty && (destinations[row] < 0)) ? -1 : checked((int)words[((row * stride) + offset)]));
        }
        return m_scatterRows.AsSpan(start: 0, length: count);
    }

    // The mask buffer the World sets still bind while a grown one replaces it, or null where they bind the keyed one or
    // none.
    private bool m_detached;
    private IGpuBuffer? TrailingLights => !m_detached && m_tables.BoundMeshIrradianceLights is { } bound &&
        !ReferenceEquals(bound, m_lights.Buffer) ? bound : null;
    internal IGpuBuffer? DetachLights() {
        var trailing = TrailingLights;
        m_detached = true;
        return trailing;
    }
    // Grows the mask buffer to hold `bytes`. A replaced buffer the World sets bind trails until the job that keys its
    // replacement completes and the next upload binds it; one they never bound retires behind the jobs submitted before it.
    private void FitLights(ulong bytes) {
        if (!m_lights.NeedsFit(bytes: bytes)) { return; }
        // A new buffer holds no mask: the keying that follows rebuilds every level's (ChangedLevels).
        m_lightsKeyed = null;
        _ = m_lights.Fit(bytes: bytes, retirePrevious: replaced => {
            if (!ReferenceEquals(objA: replaced, objB: m_tables.BoundMeshIrradianceLights)) { m_tables.RetireMeshIrradianceLights(replaced: replaced); }
        });
    }
    // Converts a publish step's traced-light lists, which RecordScatters scattered into the list plane, into the
    // occluded-light masks (SdfMeshProbeLightMasks). A step whose tables are not the ones the masks were keyed under keys
    // them first: it uploads the keyed words and rebuilds the masks of every slot of each level whose table changed
    // (SdfMeshProbeLightTables.ChangedLevels), its own slots among them, in this submission, so no reader reads a mask
    // under another map; the other levels' masks stand where they are, under the same table. Where the World sets still
    // bind a trailing buffer, the step's slots are written there as well, under its own keying, so a view whose set names
    // it reads masks that match the records it reads. `slots` holds the volume's slot count, then the destinations.
    private void RecordLights(Job query, SdfMeshProbePublishStep step, IGpuRecorder recorder, nint command, nint set, IGpuStorageBuffer slots, IGpuStorageBuffer? keyedWords) {
        var lights = m_lights.Buffer!;
        var trailing = TrailingLights;
        var destinations = step.Destinations.AsSpan(start: 0, length: step.Count);
        var volumeSlots = (step.VolumeWords / SdfMeshIrradianceProbe.ProbeWords);
        var pipeline = m_tables.Pipeline(SdfKernel.ProbeLights);

        ArrayCapacity.EnsureLength(ref m_lightRows, (destinations.Length + 1));
        m_lightRows[0] = (uint)volumeSlots;
        for (var row = 0; (row < destinations.Length); row++) { m_lightRows[row + 1] = unchecked((uint)destinations[row]); }
        slots.Write<uint>(m_lightRows.AsSpan(start: 0, length: (destinations.Length + 1)));
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: lights.BufferHandle,
            sourceAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), sourceStageMask: (SdfWorldTables.TableReaders | GpuStage.ComputeShader),
            destinationAccessMask: ((keyedWords is null) ? (GpuAccess.ShaderRead | GpuAccess.ShaderWrite) : GpuAccess.CopyWrite),
            destinationStageMask: ((keyedWords is null) ? GpuStage.ComputeShader : GpuStage.Transfer));
        var changed = 0;
        if (keyedWords is not null) {
            changed = step.LightTables!.ChangedLevels(previous: m_lightsKeyed);
            keyedWords.Write<uint>(step.LightTables.Words);
            recorder.CopyBuffer(command, keyedWords.BufferHandle, lights.BufferHandle, (ulong)step.LightTables.Words.Length * sizeof(uint), 0UL, 0UL);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: lights.BufferHandle,
                sourceAccessMask: GpuAccess.CopyWrite, sourceStageMask: GpuStage.Transfer,
                destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader);
            m_lightsKeyed = step.LightTables;
            query.KeyedLights = lights;
        }
        recorder.BindPipeline(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, pipelineHandle: pipeline.Handle);
        recorder.BindDescriptorSet(bindPoint: GpuBindPoint.Compute, commandBufferHandle: command, descriptorSetHandle: set, group: (uint)ShaderInterfaceGroup.Pass, pipelineLayoutHandle: pipeline.LayoutHandle);
        // A keying rebuilds every slot of each changed level, the pushed index carrying the level's first slot past the
        // mode's two bits; the step's destinations then change, whatever their level. A thread past a level's last slot
        // keys a slot of the next level under the same tables, which writes what that slot's mask already holds.
        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            if ((changed & (1 << level)) == 0) { continue; }
            var (first, count) = step.LightTables!.SlotsOf(level: level);
            Dispatch(mode: ((uint)first << 2), threads: count);
        }
        Dispatch(mode: (1u | ((uint)destinations.Length << 2)), threads: destinations.Length);
        if (trailing is not null) {
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: trailing.BufferHandle,
                sourceAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), sourceStageMask: (SdfWorldTables.TableReaders | GpuStage.ComputeShader),
                destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader);
            Dispatch(mode: (3u | ((uint)destinations.Length << 2)), threads: destinations.Length);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: trailing.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: SdfWorldTables.TableReaders);
        }
        recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: lights.BufferHandle,
            sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
            destinationAccessMask: GpuAccess.ShaderRead, destinationStageMask: SdfWorldTables.TableReaders);

        // Each mask has one writer at a time: a dispatch's threads key distinct slots, and every dispatch's writes reach the
        // masks before the next one reads or clears a mask (a level's overshoot and a destination can name one slot), so no
        // read-or-write of a mask word interleaves with another's.
        void Dispatch(uint mode, int threads) {
            if (threads <= 0) { return; }
            recorder.DispatchStep(commandBufferHandle: command, pipelineLayoutHandle: pipeline.LayoutHandle, index: mode, groupCountX: (uint)threads.CeilingDivide(divisor: LightsGroupSize));
            var written = (((mode & 2u) != 0u) ? trailing! : lights);
            recorder.TransitionBuffer(commandBufferHandle: command, bufferHandle: written.BufferHandle,
                sourceAccessMask: GpuAccess.ShaderWrite, sourceStageMask: GpuStage.ComputeShader,
                destinationAccessMask: (GpuAccess.ShaderRead | GpuAccess.ShaderWrite), destinationStageMask: GpuStage.ComputeShader);
        }
    }
    // The slots a keying under `tables` rebuilds over the masks as keyed now: none where they are the tables keyed.
    private long KeyedSlotsOf(SdfMeshProbeLightTables? tables) {
        if ((tables is null) || ReferenceEquals(objA: tables, objB: m_lightsKeyed)) { return 0L; }
        var changed = tables.ChangedLevels(previous: m_lightsKeyed);
        var slots = 0L;
        for (var level = 0; (level < SdfMeshIrradianceProbe.Levels); level++) {
            if ((changed & (1 << level)) != 0) { slots += tables.SlotsOf(level: level).Count; }
        }
        return slots;
    }
    // The mask kernel's threads per group (SdfProbeLightsGroupSize in sdf-probe-lights.comp.hlsl).
    private const int LightsGroupSize = 64;

    public void Complete(object job, SdfGpuWorkReadback readback) {
        if (job is StructureJob structures) { CompleteStructures(job: structures, readback: readback); return; }
        var query = (Job)job;
        // The job ran: what it initialized stands.
        if (query.ClearsHitCache) { m_hitCacheOwed = false; }
        if (query.ClearsFeedback) { m_feedbackClearOwed = false; }
        if (query.CameraSample) {
            var first = CameraSampleFirst(query);
            var end = first + query.Origins.Length;
            if (m_cameraSampleFilled.Length < end.CeilingDivide(divisor: 64)) { Array.Resize(ref m_cameraSampleFilled, end.CeilingDivide(divisor: 64)); }
            for (var slot = first; slot < end; slot++) { m_cameraSampleFilled[slot >> 6] |= (1UL << slot); }
        }
        // The masks the job keyed hold every slot's mask: the World sets bind them, unless a later growth replaced them.
        if ((query.KeyedLights is { } keyed) && ReferenceEquals(objA: keyed, objB: m_lights.Buffer)) {
            m_tables.PublishKeyedLights(lights: keyed);
        }
        if (query.Step is { } step) { CompletePublish(query: query, readback: readback, step: step); return; }
        var words = readback.Length / sizeof(uint);
        var result = query.Result.Span;
        try {
            readback.Read(MemoryMarshal.AsBytes(result.Slice(0, words)));
        } finally {
            readback.Release();
        }
        var faults = result[words - 1];
        if (query.RecordSlots is not null) {
            m_volume.Counters.Add(SdfMeshIrradiance.QueryReadbackRecords, query.RecordSlots.Length);
            if (readback.GpuSeconds is { } readSeconds) { m_recordReadRate.Observe(seconds: readSeconds, units: (long)query.RecordSlots.Length * ReadRecordWords * sizeof(uint)); }
            lock (m_gate) { Land(query); }
            query.Scene.Dispose();
            query.Answer.SetResult(query.Result);
            return;
        }

        m_volume.Counters.Add(SdfMeshIrradiance.TraversalFaults, faults);
        // A walk stopped at its step or stack bound is a scene the hierarchy cannot answer; each costs a ray its whole
        // bound, which is what makes one probe's thread group long enough to hang the device.
        if (faults != 0) {
            EngineDiagnostics.For(source: "Puck.SdfVm")?.WriteLine(FormattableString.Invariant($"[sdf.mesh-gi] traversal faults={faults} {Describe(job: query)} gpu={((readback.GpuSeconds ?? 0.0) * 1000.0):0.0}ms"));
        }
        if (query.Lighting.IsEmpty) {
            var rays = query.Origins.Length * (query.VisibilityOnly ? 1 : SdfMeshProbeDepth.HitCount);
            m_volume.Counters.Add(SdfMeshIrradiance.GpuRays, rays);
            if (query.Top is not null) { m_volume.Counters.Add(SdfMeshIrradiance.GpuQueryRays, rays); }
        }
        if (readback.GpuSeconds is { } seconds) {
            var kind = KindOf(query);
            RateOf(kind: kind, rays: (query.Top is not null)).Observe(seconds: seconds, units: UnitsOf(query));
            m_volume.Counters.Add(kind switch {
                JobKind.CameraSample => SdfMeshIrradiance.GpuCameraSampleNanoseconds,
                JobKind.Select => SdfMeshIrradiance.GpuSelectNanoseconds,
                JobKind.Trace => SdfMeshIrradiance.GpuTraceNanoseconds,
                _ => SdfMeshIrradiance.GpuRelightNanoseconds,
            }, (long)(seconds * 1e9));
            // The share the ray hardware traced, against which the totals above read the software walk's.
            if ((query.Top is not null) && (kind is JobKind.Trace or JobKind.Relight)) {
                m_volume.Counters.Add(((kind == JobKind.Trace) ? SdfMeshIrradiance.GpuQueryTraceNanoseconds : SdfMeshIrradiance.GpuQueryRelightNanoseconds), (long)(seconds * 1e9));
            }
        }
        CountAnswered(query: query);
        if (query.CameraSample) {
            for (var i = SdfMeshProbeRelight.CameraSampleOutputWords - 1; i < words - 1; i += SdfMeshProbeRelight.CameraSampleOutputWords) {
                if ((result[i] & 4) != 0) { m_volume.Counters.Add(SdfMeshIrradiance.CameraTraces, 1); }
                if ((result[i] & 2) != 0) { m_volume.Counters.Add(SdfMeshIrradiance.CameraRelights, 1); }
            }
        }
        lock (m_gate) { Land(query: query); }
        query.Scene.Dispose();
        query.Answer.SetResult(query.Result);
        WakeCoordinator(job: query);
    }
    public void Abandon(object job) {
        if (job is StructureJob structures) { lock (m_gate) { AbandonStructures(job: structures); } return; }
        var query = (Job)job;

        // A keying that never ran leaves the masks keyed under the tables before it: the next step keys them again.
        if (query.KeyedLights is not null) {
            m_lightsKeyed = null;
            query.KeyedLights = null;
        }
        lock (m_gate) {
            Land(query: query);
            // A publish step handed back before anything of it reached the queue is offered again, ahead of every other
            // query: no job was recorded after it, so the order of the steps stands. One that was recorded and did not
            // complete, or that a stopping client hands back, ends its publication.
            if ((query.Step is { } step) && !query.Recorded && !m_stopping && !m_disposed) {
                query.Exclusive = false;
                query.Serial = 0L;
                m_retry = query;
                return;
            }
            if (query.Step is { } lost) { Lose(step: lost); }
        }
        query.Scene.Dispose();
        query.Answer.TrySetCanceled();
        WakeCoordinator(job: query);
    }
    /// <inheritdoc/>
    /// <remarks>A query handed back before it recorded anything is offered again ahead of every other query, its answer
    /// still owed: cancelled, its coordinator listed again only on a later grant, seconds on, by when the pool had given
    /// back the 64 MiB block its hits were made in, so a starved device deferred the same trace for good (the RTX 2060's
    /// waystation and highland boots never settled). A publish step goes back as <see cref="Abandon"/> sends it, and a
    /// structure build or a record read is abandoned.</remarks>
    public void Defer(object job) {
        if ((job is not Job query) || (query.Step is not null) || (query.RecordSlots is not null)) {
            Abandon(job: job);
            return;
        }
        lock (m_gate) {
            Land(query: query);
            if (!m_stopping && !m_disposed) {
                query.Exclusive = false;
                query.Serial = 0L;
                query.Top = null;
                var behind = m_pending.ToArray();

                m_pending.Clear();
                m_pending.Enqueue(item: query);
                foreach (var queued in behind) { m_pending.Enqueue(item: queued); }
                return;
            }
        }
        query.Scene.Dispose();
        query.Answer.TrySetCanceled();
        WakeCoordinator(job: query);
    }
    // Ends a taken query's flight, and the exclusivity it held. Under the gate.
    private void Land(Job query) {
        m_inFlight--;
        if (query.Exclusive) { m_exclusive = false; }
        Land(serial: query.Serial);
    }
    public GpuQueueCategory Category => GpuQueueCategory.Probe;
    // A floor's own convergence work is part of the floor: once the lighting reservation stands on its floor rung,
    // probe jobs reserve their slot workspace through the floor door so multi-job batches converge instead of
    // deferring and cancelling; optional ray-query structure builds still give way and fall back to the software walk.
    public bool IsFloorWork(object job) => ((job is not StructureJob) && m_tables.Lighting.AtFloor);
    // Counts an answered job in its volume's counters (SdfMeshIrradiance.GpuJobs, GpuJobUnits, GpuJobWaitNanoseconds), so
    // a reader sees whether the volume's work is bound by its jobs' count and round trips or by their GPU time; and the
    // round trip's two parts, in wall time and in the frames the presentation passed: from the worker's submission to the
    // service's take (GpuJobTakeNanoseconds, GpuJobTakeFrames), and from the take, which records and submits the job, to its
    // answer, read back once its fence signaled (GpuJobFlightNanoseconds, GpuJobFlightFrames). Its GPU time is the kind's
    // GPU counter (Complete).
    private void CountAnswered(Job query) {
        var kind = (int)KindOf(query);
        var now = Stopwatch.GetTimestamp();
        var frame = m_tables.GpuWork.FramesPassed;

        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobs[kind], 1);
        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobUnits[kind], UnitsOf(query));
        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobPriceNanoseconds[kind], (long)(query.Price * 1e9));
        if (query.SubmittedAt != 0L) { m_volume.Counters.Add(SdfMeshIrradiance.GpuJobWaitNanoseconds[kind], (long)Stopwatch.GetElapsedTime(startingTimestamp: query.SubmittedAt, endingTimestamp: now).TotalNanoseconds); }
        if ((query.SubmittedAt == 0L) || (query.TakenAt == 0L)) { return; }
        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobTakeNanoseconds[kind], (long)Stopwatch.GetElapsedTime(startingTimestamp: query.SubmittedAt, endingTimestamp: query.TakenAt).TotalNanoseconds);
        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobFlightNanoseconds[kind], (long)Stopwatch.GetElapsedTime(startingTimestamp: query.TakenAt, endingTimestamp: now).TotalNanoseconds);
        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobTakeFrames[kind], (query.TakenFrame - query.SubmittedFrame));
        m_volume.Counters.Add(SdfMeshIrradiance.GpuJobFlightFrames[kind], (frame - query.TakenFrame));
    }
    // The GPU time counter of each kind, indexed as JobKind.
    private static readonly WorkKind[] GpuNanoseconds = [SdfMeshIrradiance.GpuTraceNanoseconds, SdfMeshIrradiance.GpuRelightNanoseconds, SdfMeshIrradiance.GpuSelectNanoseconds, SdfMeshIrradiance.GpuCameraSampleNanoseconds];
    // Each kind's answered jobs and units, then the mean of one job's round trip: from submission to answer, and its parts,
    // the wait to be taken and the flight from take to answer, in milliseconds and frames, and the GPU time within the
    // flight; from the volume's counters.
    private string DescribeJobs() {
        var text = new System.Text.StringBuilder(capacity: 320);
        var counters = m_volume.Counters;

        _ = text.Append(value: "trace-jobs=[");
        for (var kind = 0; (kind < SdfMeshIrradiance.GpuJobs.Length); kind++) {
            var jobs = counters.Read(kind: SdfMeshIrradiance.GpuJobs[kind]);
            var each = ((jobs == 0L) ? 0.0 : (1.0 / jobs));

            _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture,
                handler: $"{((kind == 0) ? string.Empty : ",")}{((JobKind)kind).ToString().ToLowerInvariant()}:{jobs}/{counters.Read(kind: SdfMeshIrradiance.GpuJobUnits[kind])}u/{(counters.Read(kind: SdfMeshIrradiance.GpuJobWaitNanoseconds[kind]) * each * 1e-6):0.0}ms(take:{(counters.Read(kind: SdfMeshIrradiance.GpuJobTakeNanoseconds[kind]) * each * 1e-6):0.0}ms/{(counters.Read(kind: SdfMeshIrradiance.GpuJobTakeFrames[kind]) * each):0.0}f,flight:{(counters.Read(kind: SdfMeshIrradiance.GpuJobFlightNanoseconds[kind]) * each * 1e-6):0.0}ms/{(counters.Read(kind: SdfMeshIrradiance.GpuJobFlightFrames[kind]) * each):0.0}f,gpu:{(counters.Read(kind: GpuNanoseconds[kind]) * each * 1e-6):0.00}ms,price:{(counters.Read(kind: SdfMeshIrradiance.GpuJobPriceNanoseconds[kind]) * each * 1e-6):0.00}ms)");
        }
        _ = text.Append(value: "] take-refusals=[");
        lock (m_gate) {
            var first = true;

            foreach (var (reason, refusals) in m_takeRefusals) {
                _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"{(first ? string.Empty : ",")}{reason}:{refusals}");
                // An allowance refusal names the mean price it refused and the mean room left: a price far above the
                // kinds' measured GPU time is the estimate, a small room the work queued ahead.
                if ((reason == "allowance") && (refusals > 0)) {
                    _ = text.Append(provider: System.Globalization.CultureInfo.InvariantCulture, handler: $"(price:{(m_refusedPrice * 1000.0 / refusals):0.00}ms,room:{(m_refusedRoom * 1000.0 / refusals):0.00}ms)");
                }
                first = false;
            }
        }
        return text.Append(value: ']').ToString();
    }
    // The kinds of probe job, each with its own measured rates (Rates.Jobs, in this order, a pair a kind: RateOf).
    private enum JobKind { Trace, Relight, Select, CameraSample }

    /// <summary>The measured GPU cost of each probe job's unit on one device, which every residency's client prices and
    /// cuts its jobs by: what a unit costs is the device's, so a client a residency starts late prices its first jobs by
    /// what the device's other clients measured rather than by a prior. Each rate is safe to read and teach from any
    /// thread.</summary>
    internal sealed class Rates {
        /// <summary>Gets the rate of a record read's unit.</summary>
        internal SdfGpuWorkRate RecordRead { get; } = new(priorSecondsPerUnit: 1e-9);
        /// <summary>Gets the rate of a publish step's unit: a destination it scatters or a slot its keying rebuilds.</summary>
        internal SdfGpuWorkRate Publish { get; } = new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall);
        /// <summary>Gets each job kind's rate a path (<c>RateOf</c>): the software walk's, then the ray-query
        /// variant's.</summary>
        /// <remarks><para>A rate prices what a take charges a job and sizes every job to the live frame allowance; the
        /// recording thread teaches it and the coordinators read it as they cut jobs. A relight, select or camera-sample
        /// job holds many probes' rays or tests of many costs, each priced by what it will run, so those rates follow the
        /// mean (a rise of <see cref="SdfGpuWorkRate.Fall"/>): sized for the costliest job seen, every job was priced its
        /// whole allowance and measured a fraction of it. The two paths cost a unit tens of times apart, and a scene
        /// change runs the walk until its top level stands, so one rate fed by both would price either by the
        /// other.</para>
        /// <para>A trace's unit is an origin, which no prediction prices: its rays meet as much of the scene as stands
        /// about it, and the scene grows as a world lands. The trace rates rise at once to a costlier measurement and fall
        /// back by <see cref="SdfGpuWorkRate.Fall"/>, so one long trace cuts the next ones short. A first measurement
        /// replaces a prior, so the priors price only a device's first traces, and they sit past the slowest device's
        /// measurement: the software walk's origin measured 34 µs on the RTX 2060 and 26 µs on RADV's RDNA 3.</para></remarks>
        internal SdfGpuWorkRate[] Jobs { get; } = [
            new(priorSecondsPerUnit: 4e-5),
            new(priorSecondsPerUnit: 4e-6),
            new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall),
            new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall),
            new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall),
            new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall),
            new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall),
            new(priorSecondsPerUnit: 1e-8, rise: SdfGpuWorkRate.Fall),
        ];
        /// <summary>Gets each structure job's rate by its kind (<c>StructureKind</c>): a triangle of a bottom's build or
        /// of its compaction's copy, or an instance of a top's build.</summary>
        /// <remarks>Each kind is measured apart, since a compaction copies a built structure while a build sorts its
        /// triangles. Each rises at once, and its prior, which prices a device's first job of the kind, sits past the
        /// slowest device's measurement: a bottom's triangle measured 380 ns on the RTX 2060.</remarks>
        internal SdfGpuWorkRate[] Structures { get; } = [new(priorSecondsPerUnit: 4e-7), new(priorSecondsPerUnit: 1e-7), new(priorSecondsPerUnit: 2e-7)];
    }
    public string? KindOf(object job) => job switch {
        StructureJob { Kind: StructureKind.Bottoms } => "structure-bottoms",
        StructureJob { Kind: StructureKind.Compaction } => "structure-compaction",
        StructureJob => "structure-top",
        Job { RecordSlots: not null } => "record-read",
        Job { Step: not null } => "publish",
        Job query => KindOf(query: query) switch {
            JobKind.Trace => "trace",
            JobKind.Relight => "relight",
            JobKind.Select => "select",
            _ => "camera-sample",
        },
        _ => null,
    };
    private static JobKind KindOf(Job query) => query.CameraSample ? JobKind.CameraSample :
        query.Selection ? JobKind.Select : (!query.Lighting.IsEmpty) ? JobKind.Relight : JobKind.Trace;
    // The units a job's rate is measured in: a relight's or a camera sample's predicted rays (none for a relight of invalid
    // probes alone, which measures nothing), a selection's tests (SelectTestsOf), and a trace's origins.
    private static long UnitsOf(Job query) => KindOf(query) switch {
        JobKind.Relight or JobKind.CameraSample => query.Rays,
        JobKind.Select => query.Tests,
        JobKind.Trace when query.VisibilityOnly => query.Origins.Length.CeilingDivide(SdfMeshProbeDepth.HitCount),
        _ => query.Origins.Length,
    };
    public string Describe(object job) {
        if (job is StructureJob structures) { return FormattableString.Invariant($"structures kind={structures.Kind.ToString().ToLowerInvariant()} units={structures.Units}"); }
        var query = (Job)job;
        if (query.RecordSlots is { } slots) { return FormattableString.Invariant($"read-records records={slots.Length} bytes={(slots.Length * ReadRecordWords + 1) * sizeof(uint)}"); }
        if (query.Step is { } step) { return FormattableString.Invariant($"publish generation={step.Generation} rows={step.Count} stage={step.Stage} units={query.Rays}"); }
        var kind = KindOf(query).ToString().ToLowerInvariant() + ((query.Top is null) ? string.Empty : "-rays");
        var lights = (query.Lighting.Span is not { Length: > 0 } rows) ? string.Empty :
            query.Selection ? FormattableString.Invariant($" changes={rows[1].X} change-nodes={rows[1].Y} tests={query.Tests}") : FormattableString.Invariant($" lights={rows[0].Y} points={rows[0].Z}");
        return FormattableString.Invariant($"{kind} origins={query.Origins.Length} units={UnitsOf(query)} stage={(query.Batch?.Stage ?? -1)} hit-capacity={query.HitCapacity}{lights}{((KindOf(query) == JobKind.Relight) ? DescribeRelight(query) : string.Empty)}");
    }
    // What decides a relight's cost: the probes it shades and, for each, the shadowing point lights in range of its
    // origin, each of which a hit texel traces a ray toward (sdfProbeShade).
    private static string DescribeRelight(Job query) {
        var rows = query.Lighting.Span;
        var input = query.Input.Span;
        var origins = query.Origins.Span;
        var lightBase = SdfMeshProbeRelight.HeaderRows + ((int)rows[0].X * SdfMeshProbeRelight.MaterialRows);
        var lightCount = (int)(rows[0].Y + rows[0].Z);
        var valid = 0;
        var reused = 0;
        var most = 0;
        var total = 0L;
        var slots = 0u;

        for (var probe = 0; (probe < origins.Length) && (((probe + 1) * SdfMeshProbeRelight.InputWords) <= input.Length); probe++) {
            var flags = input[probe * SdfMeshProbeRelight.InputWords];

            if ((flags & 1u) == 0u) { continue; }
            valid++;
            if ((flags & 2u) != 0u) { reused++; continue; }
            slots = Math.Max(slots, input[(probe * SdfMeshProbeRelight.InputWords) + 3]);

            var near = 0;

            for (var light = 0; (light < lightCount) && ((lightBase + (light * SdfMeshProbeRelight.LightRows) + 3) < rows.Length); light++) {
                var position = rows[lightBase + (light * SdfMeshProbeRelight.LightRows)];
                var mode = rows[lightBase + (light * SdfMeshProbeRelight.LightRows) + 3];

                if ((mode.W != 0f) && (mode.Z != 0f) && (Vector3.DistanceSquared(new Vector3(position.X, position.Y, position.Z), new Vector3(origins[probe].X, origins[probe].Y, origins[probe].Z)) < (position.W * position.W))) { near++; }
            }
            most = Math.Max(most, near);
            total += near;
        }
        return FormattableString.Invariant($" valid={valid} reused={reused} shadowing-points-in-range-max={most} mean={((valid > reused) ? (total / (double)(valid - reused)) : 0.0):0.0} max-slot={slots}");
    }
    // The service's objects are the lighting's storage, which the residency reserves (SdfLightingHold); the ray-query
    // structures, which no estimate sizes before the driver measures them, are the tables' (StructureName).
    private static GpuObjectName Name(string part, int index = GpuObjectName.NoIndex) =>
        new(index: index, owner: SdfResidencySelector.LightingOwner, part: $"probe-trace {part}");
    private static GpuObjectName StructureName(string part) =>
        new(owner: SdfResidencySelector.LightingOwner, part: $"probe-trace {part}");
    public GpuMemoryBytes OwnedBytes {
        get {
            // The scene's words lie in the probe scenes every residency of the mesh region shares, which parking one
            // residency does not give back.
            var device = 0UL;
            var host = m_directions.SizeBytes + m_zero.SizeBytes + m_scatter.OwnedBytes.HostVisible;
            device += m_feedback?.OwnedBytes.DeviceLocal ?? 0;
            device += HitBytes + (m_cameraSampleCache.Buffer?.SizeBytes ?? 0) + StageBytes + (m_lights.Buffer?.SizeBytes ?? 0) + (ulong)Math.Max(val1: 0L, val2: Volatile.Read(location: ref m_structureBytes));
            host += m_feedback?.OwnedBytes.HostVisible ?? 0;
            return new GpuMemoryBytes(DeviceLocal: device, HostVisible: host);
        }
    }
    internal ulong HitBytes => m_hitCache.Buffer?.SizeBytes ?? 0;

    // The device bytes of the stages the relight batches fill.
    private ulong StageBytes {
        get {
            var bytes = 0UL;

            foreach (var stage in m_stages) { bytes += (stage.Buffer?.SizeBytes ?? 0UL); }
            return bytes;
        }
    }
    internal string DescribeMemory() {
        var feedback = m_feedback?.OwnedBytes ?? default;
        return FormattableString.Invariant($"trace-scene-root={m_sceneExport?.Prefix ?? -1} trace-scene-prefix-words={((m_sceneExport is { } export) ? (export.Changed[^1].Count + SdfMeshProbeTrace.RootWords) : 0)} trace-scene-changes={m_sceneUploads} trace-scene-stalls={m_uploadStalls} trace-scene-adoptions={m_sceneAdoptions} trace-scene-written-bytes={m_sceneWrittenBytes} trace-scene-last-change-bytes={m_sceneLastBytes} trace-hits-device-bytes={m_hitCache.Buffer?.SizeBytes ?? 0} trace-stage-device-bytes={StageBytes} trace-feedback-device-bytes={feedback.DeviceLocal} trace-feedback-upload-bytes={feedback.HostVisible} trace-feedback-shadow-bytes={m_feedback?.ShadowBytes ?? 0} trace-feedback-generation={m_feedbackGeneration} {DescribeJobs()} {DescribeStructures()}");
    }
    public void Stop() {
        lock (m_gate) {
            m_stopping = true;
            m_sceneUpload?.Cancel();
            if (m_retry is { } retried) {
                m_retry = null;
                Cancel(job: retried);
            }
            while (m_pending.TryDequeue(out var pending)) { Cancel(job: pending); }
        }
    }
    public void Dispose() {
        if (m_disposed) { return; }
        Stop();

        Answers[] orphans;

        // The service abandoned every job it held before it disposes its clients, so no part writes an orphan any more.
        lock (m_gate) {
            m_disposed = true;
            orphans = [.. m_orphans];
            m_orphans.Clear();
        }
        foreach (var orphan in orphans) { orphan.Dispose(); }
        ReleaseScene();
        m_feedback?.Dispose();
        TrailingLights?.Dispose();
        m_lights.Dispose();
        m_hitCache.Dispose();
        m_cameraSampleCache.Dispose();
        foreach (var stage in m_stages) { stage.Dispose(); }
        m_scene?.Dispose();
        m_directions.Dispose();
        m_zero.Dispose();
        m_scatter.Dispose();
        DisposeStructures();
        m_gpu.Bindings.DestroyPool(m_pool);
    }
    private sealed class Job(SdfMeshIrradianceScene scene, Memory<Vector4> origins) {
        internal ReadOnlyMemory<Vector4> Placement { get; init; }
        internal bool VisibilityOnly { get; init; }
        public readonly SdfMeshIrradianceScene Scene = scene;
        public readonly Memory<Vector4> Origins = origins;
        public readonly TaskCompletionSource<Memory<uint>> Answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public IGpuBuffer? Meshes;
        public ReadOnlyMemory<uint> Input;
        public ReadOnlyMemory<Vector4> Lighting;
        public int VolumeWords;

        public bool Selection;
        public bool CameraSample;
        public int[]? RecordSlots;
        // A relight's batch and the batch's probe its first origin is. A trace's or selection's First is its call's origin
        // its first origin is.
        public RelightBatch? Batch;
        public int First;
        public ReadOnlyMemory<uint> CacheSlots;
        // The step a publish job publishes (Publish), whether its recording ended (RecordPublish), after which it is never
        // offered again, and the mask buffer it keyed, null where it keyed none.
        public SdfMeshProbePublishStep? Step;
        public bool Recorded;
        public IGpuBuffer? KeyedLights;
        // The generation a record read read (ReadRecords), set as it is recorded.
        public long Generation;
        // The requester reserves the answer, including the fault word, before the job takes a device slot.
        public Memory<uint> Result;
        // A relight's or a camera sample's predicted rays, or a publish step's destinations and the slots its keying
        // rebuilds, set as it is taken: its rate's units (UnitsOf).
        public long Rays;
        public long Tests;
        public uint HitCapacity;
        // Whether the job recorded the hit cache's clear or the feedback table's, which its completion discharges.
        public bool ClearsHitCache;
        public bool ClearsFeedback;
        // Whether TryTake admitted the job alone (Exclusive).
        public bool Exclusive;
        // When a worker submitted the job (SubmitAsync) and when the service took it (TryTake), in Stopwatch ticks, zero for
        // neither yet; and the frames the presentation had passed at each (SdfGpuWork.FramesPassed), so its answer counts
        // the round trip's parts in time and in frames (CountAnswered).
        public long SubmittedAt;
        public long TakenAt;
        // The GPU time, in seconds, the take priced the job at.
        public double Price;
        public long SubmittedFrame;
        public long TakenFrame;
        // The coordinator call the job is a part of (Begin); null for a query submitted alone.
        public Call? Call;
        // The volume's publication a relight, selection, camera sample or record read was asked under
        // (SdfMeshIrradiance.KeepsGpuCommit).
        public int Publication;
        // The serial TryTake admitted the job under (zero before), and the top level its kernel's ray-query variant traces,
        // or null for the software walk.
        public long Serial;
        public Top? Top;
    }
    // One relight batch's jobs share it: its probes and the stage they fill.
    private sealed record RelightBatch(int Probes, int Stage);
    // A slot's two pass sets; the buffers a job binds in them are the service's (SdfGpuWorkRecording.HostBuffer).
    private sealed class Slot(nint set, nint relightSet) {
        public readonly nint Set = set;
        public readonly nint RelightSet = relightSet;
        // The ray-query interfaces' sets, zero on a device that runs no variant.
        public nint RaysSet;
        public nint RaysRelightSet;
    }
}
