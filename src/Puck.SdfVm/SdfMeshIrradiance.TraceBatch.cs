using Puck.Abstractions.Memory;

namespace Puck.SdfVm;

// A batch of the trace run (SdfMeshIrradiance.Trace.cs): traces and relights one batch of the listed probes, then lands it,
// a stage at a time (BatchStage). The batch reads the cache as it stood before the batch, so its probes' bounce does not
// depend on the order the pool runs them in, nor on how its relights are cut across units. A pass of zero or more is a
// drain's: zero relights with no bounce. Its results become the record only through Accept, row by row. The batch is a
// trace unit (BeginUnit) until it ends (EndBatch), so no scene is installed under a relight still queued.
// With `ahead`, a batch that traces nothing and relights on the device lands later (m_ahead, TryLandAhead): the run lists
// and submits the next batches of the same listing while its relight is in flight, keeping up to RelightsAhead of them on
// the device, so a relight's round trip through the probe service overlaps the next batches' instead of pacing them.
// Invariant: a batch whose landing waits shares nothing it writes with the batches built while it waits. Its probes are
// its own cells of one listing, since its run lands every waiting batch before it lists again (TryFinishAhead) and passes
// `ahead` only for the relights of one listing; it traces nothing, since a batch that traces lands every waiting batch
// first (BatchTraces), a trace moving the hit cache's owners; every array its relight reads until it lands is its own
// (BatchState); and on the device its relight writes a stage of its own, which no later batch is begun into before its
// publish step is submitted (EndBatch follows Accept). BeginBatch is the one door: m_ahead is filled only by BatchEnd.
// Invariant: what a batch's relight reads of the device's volume is a function of the batches begun before it alone. A
// batch is landed, and its publish step begun, only at fixed points of the run's own order (once more than RelightsAhead
// wait; before a batch that traces; as a listing or a pass ends; and where a scene waits to install, which ends a drain),
// never because an answer happened to arrive, and the probe service runs each call's parts after exactly the calls begun
// before it (SdfMeshProbeGpuWork.Begin). So within a drain's pass a batch reads the steps of the batches that had landed
// when it was begun, the same ones in every run, whichever thread ran which stage.
// With `seen`, the batch's end moves the relight cursor of the probes the views are owed (m_seenRelightCursor) past it.
public sealed partial class SdfMeshIrradiance {
    // Where the batch in progress stands, and the stage its run goes on at once it ends. The run's alone, as everything
    // below is.
    private BatchStage m_batchStage;
    private TraceStage m_batchAfter;
    // The batch's run of the list and how it lands: its first probe, its probes, its pass, the lighting it relights under,
    // whether its relight may land later and whether it moves the seen cursor.
    private int m_batchFirst;
    private int m_batchCount;
    private int m_batchPass;
    private Lighting? m_batchLighting;
    private bool m_batchAhead;
    private bool m_batchSeen;
    // The batch's storage once begun, the probe service it calls (none on the CPU), and the selection or placement trace in
    // flight, which the batch's failure path waits out before it frees what that call's jobs name.
    private BatchState? m_batch;
    private SdfMeshProbeGpuWork? m_batchService;
    private SdfMeshProbeGpuWork.Call? m_batchCall;
    // What the batch's stages decided and took: whether its relight lands later, whether it traces, whether its hit words
    // only pass through it and the buffer they borrow, whether its relight reads feedback, its placements, the probes its
    // relight stage has processed, the check entries its selection turned into traces before it asked the device, and
    // whether its relight waits on the device for its landing, in the queue.
    private bool m_batchHeldAhead;
    private bool m_batchTraces;
    private bool m_batchBorrowed;
    private OwnedBuffer<uint>? m_batchRented;
    private bool m_batchFeedback;
    private ProbeData[]? m_batchPrepared;
    private int m_batchProcessed;
    private int m_batchSelectTraces;
    private bool m_batchDeferred;
    private bool m_batchQueued;

    // Where a batch stands: landing the batches waiting before a batch that does not wait; begun; asking the device which
    // check entries trace, and waiting for its answer; landing the waiting batches before a batch that traces; its blocks;
    // its placement (PlaceStep); its relights; waiting for its relight on the device; its acceptance; its end; and, for a
    // batch whose relight waits, landing the oldest waiting batches past RelightsAhead.
    private enum BatchStage { None, LandBefore, Begin, Select, SelectWait, LandTraces, Blocks, Place, Process, RelightWait, Accept, End, LandAfter }

    // Begins a batch of `count` listed probes from `first` (the run's candidates), which the run goes on from at `after`
    // once it has ended.
    private void BeginBatch(TraceStage after, bool ahead, int first, int count, Lighting lighting, int pass, bool seen) {
        (m_batchAfter, m_batchAhead, m_batchFirst, m_batchCount, m_batchLighting, m_batchPass, m_batchSeen) = (after, ahead, first, count, lighting, pass, seen);
        m_batchStage = (ahead ? BatchStage.Begin : BatchStage.LandBefore);
        m_traceStage = TraceStage.Batch;
    }
    // Runs the stage the batch stands at.
    private TraceStep? BatchStep(in TraceSlice slice) {
        switch (m_batchStage) {
            case BatchStage.LandBefore:
                if (!TryLandAhead(keep: 0)) { return TraceStep.Parked; }
                m_batchStage = BatchStage.Begin;
                return null;
            case BatchStage.Begin:
                BatchBegin();
                return null;
            case BatchStage.Select:
                m_batchCall = BeginSelectBatch(batch: m_batch!, traces: out m_batchSelectTraces);
                if (m_batchCall is null) { return BatchSelected(made: m_batchSelectTraces); }
                m_batchStage = BatchStage.SelectWait;
                return null;
            case BatchStage.SelectWait: {
                if (!TryCall(call: m_batchCall!, service: m_batchService!)) { return TraceStep.Parked; }

                var call = m_batchCall!;

                m_batchCall = null;
                return BatchSelected(made: EndSelectBatch(batch: m_batch!, call: call, traces: m_batchSelectTraces));
            }
            case BatchStage.LandTraces:
                if (!TryLandAhead(keep: 0)) { return TraceStep.Parked; }
                m_batchStage = BatchStage.Blocks;
                return null;
            case BatchStage.Blocks:
                BatchBlocks();
                return null;
            case BatchStage.Place:
                return PlaceStep(batch: m_batch!, slice: in slice);
            case BatchStage.Process:
                return BatchProcess(slice: in slice);
            case BatchStage.RelightWait:
                if (!TryCall(call: m_batch!.Call!, service: m_batch.Service!)) { return TraceStep.Parked; }
                EndRelightGpu(batch: m_batch);
                m_batchStage = BatchStage.Accept;
                return null;
            case BatchStage.Accept:
                if (m_batchBorrowed || (m_batchService is not null)) { m_batch!.Hits?.ReleaseHits(); }
                Accept(batch: m_batch!);
                m_batchStage = BatchStage.End;
                return null;
            case BatchStage.End:
                BatchEnd();
                return null;
            case BatchStage.LandAfter:
                if (!TryLandAhead(keep: RelightsAhead)) { return TraceStep.Parked; }
                m_traceStage = m_batchAfter;
                ResetBatch();
                return null;
            default:
                throw new InvalidOperationException(message: "The trace run stands in a batch it never began.");
        }
    }
    // Begins the batch's storage: its probes, its reader hold and its unit, from the batches' free storage.
    private void BatchBegin() {
        var (candidates, first, count) = (m_candidates, m_batchFirst, m_batchCount);

        // The words of blocks no reader can still reach go back to the pool before this batch rents its own.
        _ = m_blocks.Reclaim(release: static item => item.Reclaim());

        var batch = (m_freeBatches.TryPop(out var free) ? free : new BatchState(index: m_batchesMade++));

        (batch.Candidates, batch.First, batch.Count, batch.Pass, batch.Snapshot, batch.Seen, batch.Era) = (candidates, first, count, m_batchPass, m_traceSnapshot, m_batchSeen, EraOf(epoch: m_batchLighting!.Epoch));
        batch.Deadline = long.MaxValue;
        for (var index = first; (index < (first + count)); index++) { batch.Deadline = Math.Min(val1: batch.Deadline, val2: candidates[index].Deadline); }
        BeginUnit();
        batch.Hold = m_blocks.Enter();
        m_batch = batch;
        m_batchService = GpuTrace;
        m_batchHeldAhead = (m_batchAhead && (m_batchService is not null));
        if (batch.Results.Length < count) { batch.Results = new ProbeData[Math.Max(val1: DrainBatchProbes, val2: count)]; }
        if ((m_batchService is not null) && (m_batchPass <= 0)) {
            m_batchStage = BatchStage.Select;
            return;
        }
        BatchTraces();
    }
    // Charges the trace bank for what the device's selection turned into traces (ChargeTraces), then decides the batch's
    // trace.
    private TraceStep? BatchSelected(int made) {
        var batch = m_batch!;

        if ((made > 0) && (batch.Pass < 0)) { ChargeTraces(era: batch.Era, publication: batch.Snapshot.Publication, traces: made); }
        BatchTraces();
        return null;
    }
    // Whether the batch traces: a trace adopts and frees the hit cache's slots, which a waiting batch's relight names, so
    // every waiting batch lands before it.
    private void BatchTraces() {
        var batch = m_batch!;
        var traces = false;

        for (var index = 0; (index < batch.Count); index++) { traces |= batch.Candidates![(batch.First + index)].Trace; }
        m_batchTraces = traces;
        m_batchStage = (traces ? BatchStage.LandTraces : BatchStage.Blocks);
    }
    // Takes the batch's hit and light blocks. A whole batch's hit block even for a short batch. On the GPU the hit words only
    // pass through the batch (ReleaseHits), so the block borrows a buffer allocated for the batch alone and freed when it
    // ends, as the GPU answers' arrays are given back as the run leaves its listing (TryFinishAhead): a volume whose
    // lighting has settled holds neither.
    private void BatchBlocks() {
        var batch = m_batch!;
        var count = batch.Count;
        var lighting = m_batchLighting!;
        var device = (m_batchService is not null);
        var blockProbes = Math.Max(val1: BatchProbes, val2: count);

        m_batchBorrowed = (m_batchTraces && device);
        m_batchRented = (m_batchBorrowed ? ProbeBlock.HitBuffer(allocator: m_allocator, count: blockProbes) : null);

        var hits = batch.Hits = (m_batchTraces ? new ProbeBlock(allocator: m_allocator, count: blockProbes, hits: m_batchRented) : null);
        var lights = batch.Lights = new LightBlock(allocator: m_allocator, count: count, inputs: lighting.Inputs, device: device);

        hits?.Charge(volume: this);
        lights.Charge(volume: this);
        m_batchFeedback = (lighting.Feedback && batch.Snapshot.Layout.Bounce && (batch.Pass != 0));
        _ = ArrayCapacity.EnsureScratch(array: ref m_gpuFresh, required: count);
        m_batchPrepared = null;
        m_batchProcessed = 0;
        if (m_batchTraces) {
            // A placed probe's fresh hit slot becomes its cell's only at Accept; the batch's end frees every one Accept did
            // not take (a refused cell, a refused batch, or a failure after the placement).
            PlaceBegin(batch: batch);
            m_batchStage = BatchStage.Place;
            return;
        }
        m_batchStage = BatchStage.Process;
    }
    // Relights the batch's probes ProcessRun at a time on the run's fork, resuming at the next run once a unit's bound
    // stops it; then, on the device, begins the batch's relight there, which a batch that may wait leaves to land later.
    private TraceStep? BatchProcess(in TraceSlice slice) {
        var batch = m_batch!;
        var (candidates, first, count, pass, results, hold) = (batch.Candidates!, batch.First, batch.Count, batch.Pass, batch.Results, batch.Hold);
        var (layout, lows, scene, geometry, changes, sweep) = (batch.Snapshot.Layout, batch.Snapshot.Lows, batch.Snapshot.Scene, batch.Snapshot.Geometry, batch.Snapshot.Changes, batch.Snapshot.Sweep);
        var (hits, lights, lighting, feedback, prepared) = (batch.Hits, batch.Lights!, m_batchLighting!, m_batchFeedback, m_batchPrepared);

        while (m_batchProcessed < count) {
            var start = m_batchProcessed;
            var run = Math.Min(val1: ProcessRun, val2: (count - start));

            slice.Fork.For(count: run, least: ForkProbes, body: offset => {
                var index = (start + offset);

                results[index] = Process(candidate: candidates[(first + index)], changes: changes, feedback: feedback, geometry: geometry, hits: hits, index: index, layout: layout, lighting: lighting,
                    lights: lights, lows: lows, pass: pass, prepared: prepared?[index], scene: scene, sweep: sweep, hold: in hold);
            });
            m_batchProcessed += run;
            if ((m_batchProcessed < count) && slice.Spent) { return TraceStep.Spent; }
        }
        if (m_batchService is null) {
            m_batchStage = BatchStage.Accept;
            return null;
        }
        // A relight not begun (its publication ended) lands nothing: every row of the batch is refused.
        if (!BeginRelightGpu(batch: batch, feedback: feedback, lighting: lighting)) {
            hits?.ReleaseHits();
            NoteRefused(deadline: batch.Deadline, rows: count);
            Array.Clear(array: results, index: 0, length: count);
            m_batchStage = BatchStage.End;
            return null;
        }
        // A batch that waits traced nothing (BatchTraces), so no hit words pass through it to release.
        m_batchDeferred = (m_batchHeldAhead && !m_batchTraces);
        m_batchStage = (m_batchDeferred ? BatchStage.End : BatchStage.RelightWait);
        return null;
    }
    // Ends the batch: the fresh hit slots no acceptance adopted are freed and the borrowed hit words given back; a batch whose
    // relight waits joins the queue of those landing later, and any other ends here (EndBatch).
    private void BatchEnd() {
        var batch = m_batch!;

        if (m_batchTraces && (m_batchService is not null)) { FreeUnadoptedGpuHits(candidates: batch.Candidates!, first: batch.First, fresh: m_gpuFresh.AsSpan(length: batch.Count, start: 0)); }
        if (m_batchRented is { } rented) {
            batch.Hits?.ReleaseHits();
            rented.Dispose();
            m_batchRented = null;
        }
        if (!m_batchDeferred) {
            EndBatch(batch: batch);
            m_traceStage = m_batchAfter;
            ResetBatch();
            return;
        }
        // The queue holds its most from the start, so this allocates nothing.
        m_ahead.Enqueue(item: batch);
        m_batchQueued = true;
        m_batchStage = BatchStage.LandAfter;
    }
    // Ends the batch a failure stopped, once nothing it began is still in flight (false while the selection, placement
    // trace or relight it waits for has not answered): then what its stages took is given back in the order their failure
    // paths gave it back: the placement's slots and saved hits, the fresh hit slots no acceptance adopted, the borrowed hit
    // words, and the batch itself, unless it waits in the queue, which the unwind lands.
    private bool TryEndFailedBatch() {
        if ((m_batchCall is { } call) && !TryCall(call: call, service: m_batchService!)) { return false; }
        m_batchCall = null;
        if ((m_batch is { Call: { } relight } waiting) && !m_batchQueued && !TryCall(call: relight, service: waiting.Service!)) { return false; }
        if (m_batch is { } batch) {
            if (m_batchStage == BatchStage.Place) { PlaceFailed(count: batch.Count); }
            if ((m_batchStage is BatchStage.Process or BatchStage.RelightWait or BatchStage.Accept) && m_batchTraces && (m_batchService is not null)) {
                FreeUnadoptedGpuHits(candidates: batch.Candidates!, first: batch.First, fresh: m_gpuFresh.AsSpan(length: batch.Count, start: 0));
            }
            if (m_batchRented is { } rented) {
                batch.Hits?.ReleaseHits();
                rented.Dispose();
            }
            if (!m_batchQueued) { EndBatch(batch: batch); }
        }
        ResetBatch();
        return true;
    }
    // Forgets the batch in progress, whose storage has ended or joined the queue.
    private void ResetBatch() {
        (m_batch, m_batchService, m_batchCall, m_batchRented, m_batchPrepared, m_batchLighting) = (null, null, null, null, null, null);
        (m_batchStage, m_batchTraces, m_batchBorrowed, m_batchDeferred, m_batchQueued, m_batchHeldAhead) = (BatchStage.None, false, false, false, false, false);
    }
}
